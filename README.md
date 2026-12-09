<p align="center">
  <a href="https://superslice.co"><img src=".github/banner.png" alt="Superslice for .NET" width="100%"></a>
</p>

<p align="center">
  <a href="https://github.com/superslice-co/superslice-dotnet/actions/workflows/ci.yml"><img src="https://github.com/superslice-co/superslice-dotnet/actions/workflows/ci.yml/badge.svg" alt="CI"></a>
  <img src="https://img.shields.io/badge/.NET-8%20%7C%20netstandard2.0-121314" alt=".NET 8 | netstandard2.0">
  <img src="https://img.shields.io/badge/licence-MIT-97d9c2" alt="MIT licence">
</p>

<p align="center">
  <a href="https://docs.superslice.co">Docs</a> ·
  <a href="https://docs.superslice.co/api/post-slices">API reference</a> ·
  <a href="https://app.superslice.co/keys">Get an API key</a> ·
  <a href="https://status.superslice.co">Status</a>
</p>

# Superslice for .NET

Superslice is a slicing API for 3D print quotes: send a model and get print time, filament use and a price from the real Bambu Studio, PrusaSlicer, Creality Print, ElegooSlicer or OrcaSlicer engine.

## Install

```bash
dotnet add package Superslice
```

It targets net8.0 and netstandard2.0 (so .NET Framework 4.6.1+ and .NET Core 2.0+ work), and depends only on System.Text.Json on netstandard2.0.

## Quickstart

```csharp
using Superslice;

var client = new SupersliceClient("sk_live_...");   // or set SUPERSLICE_API_KEY and pass nothing

var slice = await client.Slices.CreateAsync(new SliceCreateParams
{
    Slicer = Slicers.BambuStudio,
    Printer = "Bambu Lab A1 0.4 nozzle",
    Process = "0.20mm Standard @BBL A1",
    Filament = "Bambu PLA Basic @BBL A1",
    PlateType = "Textured PEI Plate",
    File = SupersliceFile.FromPath("cube.stl"),
});

var result = await client.Slices.WaitAsync(slice.Id);   // polls every 2 s, up to 10 min
if (result.Status == SliceStatus.Succeeded)
{
    Console.WriteLine($"{result.Result!.PrintTimeS} s, {result.Result.FilamentG} g");
    if (result.Price is { } price)
        Console.WriteLine($"{price.TotalMinor} {price.Currency} (minor units)");
}
else
{
    Console.WriteLine($"failed: {result.Error!.Code}");
}
```

`WaitAsync` returns a failed slice instead of throwing, so read `Error`. To slice a model you already uploaded, set `Model = ModelRef.FromId("mdl_...")`. To have the API download a file, set `Model = ModelRef.FromUrl("https://...")`. Set exactly one of `File` and `Model`. `SupersliceFile` can also be made from bytes or a stream.

Prices are `TotalMinor`, a `long` in the currency's minor unit. There are no floats for money.

## Catalogue lookup

Preset names come from the catalogue:

```csharp
var engines  = await client.Engines.ListAsync();
var release  = engines.First(e => e.Slicer == Slicers.BambuStudio && e.Status == "active").Id;
var printers = await client.Engines.PrintersAsync(release);
var process  = await client.Engines.ProcessesAsync(release, printers[0].Name);
var filament = await client.Engines.FilamentsAsync(release, printers[0].Name);
var plates   = await client.Engines.PlateTypesAsync(release, printers[0].Name);
```

Release ids contain `@` and `+`. The library encodes them for you.

A partner preset is passed as `PresetRef.FromId("pst_...")`. A plain string is a system preset name.

## Listing slices

```csharp
var page = await client.Slices.ListAsync(new SliceListParams { Limit = 50 });
// page.Data, page.NextCursor

await foreach (var s in client.Slices.ListAllAsync())
    Console.WriteLine(s.Id);
```

## Idempotency

```csharp
var slice = await client.Slices.CreateAsync(request, idempotencyKey: "order-1042-line-1");
```

Repeating an idempotency key returns the same slice. Use one key per quote request, such as the order id plus the line item id, or a UUID you save with the line. A second file in the same order, or a shopper who changes the file or settings, needs a new key. The same key with a different file or settings throws `ConflictException` (`idempotency_conflict`). A `POST /v1/slices` is retried only when you pass an idempotency key, because a retry without one could slice twice.

## Errors

Every error extends `SupersliceException` and carries `Status`, `Code`, `Title`, `Errors`, `RetryAfter` and the raw `Body`.

| Class | When |
|---|---|
| `InvalidRequestException` | 400, 413 |
| `AuthenticationException` | 401 |
| `PlanLimitException` | 402 |
| `PermissionException` | 403 |
| `NotFoundException` | 404 |
| `ConflictException` | 409 |
| `RetiredException` | 410 |
| `RateLimitException` | 429 |
| `ServerException` | 5xx |
| `ConnectionException` | no answer from the API |
| `SupersliceTimeoutException` | a request or `WaitAsync` ran out of time |
| `WebhookSignatureException` | a callback did not verify |

```csharp
try
{
    await client.Slices.GetAsync("job_missing");
}
catch (NotFoundException e)
{
    Console.WriteLine($"{e.Code}: {e.Title}");
}
catch (SupersliceException e) when (e.Code == "slice_limit_reached")
{
    // ...
}
```

## Retries

On 429 the client waits for `Retry-After` (1 s if absent). On 5xx and network errors it backs off 0.5 s, 1 s, 2 s. It retries up to `MaxRetries` times (default 2). GET, PUT, PATCH and DELETE retry freely. `POST /v1/slices` retries only with an idempotency key. `POST /v1/presets` is not retried.

## Callbacks

The library calls them webhooks, so the code is in `client.Webhooks`.

Verify the raw request body before parsing it:

```csharp
// ASP.NET Core minimal API
app.MapPost("/superslice", async (HttpRequest req) =>
{
    using var ms = new MemoryStream();
    await req.Body.CopyToAsync(ms);
    try
    {
        var evt = client.Webhooks.Verify(secret, req.Headers["Superslice-Signature"], ms.ToArray());
        if (evt.Event == "slice.completed")
            Console.WriteLine(evt.GetSlice()!.Result!.PrintTimeS);
        return Results.Ok();
    }
    catch (WebhookSignatureException)
    {
        return Results.BadRequest();
    }
});
```

`Verify` checks the HMAC-SHA256 of `{t}.{body}` in constant time, accepts any matching `v1` value, and rejects a timestamp more than 300 seconds from now (change it with `toleranceSeconds`). It returns the event or throws `WebhookSignatureException`. `Webhook.Verify` does the same without a client. The same event can arrive twice: ignore an `EventId` you have seen.

## Configuration

```csharp
var client = new SupersliceClient("sk_live_...", new SupersliceClientOptions
{
    BaseUrl = "https://api.superslice.co",   // default
    Timeout = TimeSpan.FromSeconds(60),      // default, per attempt
    MaxRetries = 2,                          // default
    HttpClient = myHttpClient,               // optional
});
```

Without an API key argument the client reads `SUPERSLICE_API_KEY` and throws `ArgumentException` at construction if that is missing. Create one client and reuse it.

Other resources: `client.Models` (`GetAsync`, `DeleteAsync`), `client.Presets` (`CreateAsync`, `ListAsync`, `GetAsync`, `UpdateAsync`, `DeleteAsync`), `client.Pricing` (`GetAsync`, `SetAsync`, `DeleteAsync`), `client.Slicers` (`ListAsync`, `UpdateAsync`). Every async method takes a `CancellationToken`.

To choose slicer versions, list them and give each a preset version, or `latest` to follow new ones:

```csharp
await client.Slicers.UpdateAsync(Slicers.BambuStudio, new SlicerUpdate
{
    Mode = SlicerMode.Pick,
    Versions = new[]
    {
        new SlicerVersionChoice { AppVersion = "02.09.01.70", Presets = "latest" },
        new SlicerVersionChoice { AppVersion = "02.08.00.67", Presets = "02.08.00.60" },
    },
});
```

`client.Engines.ListAllAsync()` also returns retired releases, with their dates and the vendor's change notes. A slice's `EngineRelease` also accepts a bare slicer version such as `"02.09.02.62"`.

## Tests

```bash
dotnet test --filter "Category!=Live"      # unit tests
SUPERSLICE_API_KEY=... SUPERSLICE_BASE_URL=http://localhost:8080 dotnet test --filter "Category=Live"   # live smoke test
```

## Links

- Docs: https://docs.superslice.co
- API reference: https://docs.superslice.co/api/post-slices
- Status: https://status.superslice.co
- Support: hello@superslice.co

MIT licence.
