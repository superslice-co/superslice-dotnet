using System;
using System.Collections.Generic;
using System.Net;
using System.Net.Http;
using System.Text.Json;
using System.Threading.Tasks;
using Xunit;
using static Superslice.Tests.T;

namespace Superslice.Tests;

public class ClientTests
{
    [Fact]
    public async Task Sends_auth_and_user_agent()
    {
        var (c, h, _) = Make();
        h.Enqueue(HttpStatusCode.OK, SliceJson);
        var s = await c.Slices.GetAsync("job_1");
        var r = h.Requests[0];
        Assert.Equal("Bearer sk_test_123", r.Header("Authorization"));
        Assert.Equal("superslice-dotnet/" + SupersliceClient.Version, r.Header("User-Agent"));
        Assert.Equal("/v1/slices/job_1", r.Path);
        Assert.Equal(1234, s.Price!.TotalMinor);
        Assert.Equal(7.92, s.Result!.FilamentG);
        Assert.Equal("1042", s.Metadata!["order_id"].GetString()); // unknown field brand_new_field did not break parsing
    }

    [Fact]
    public void Missing_key_fails_at_construction()
    {
        var old = Environment.GetEnvironmentVariable("SUPERSLICE_API_KEY");
        try
        {
            Environment.SetEnvironmentVariable("SUPERSLICE_API_KEY", null);
            var e = Assert.Throws<ArgumentException>(() => new SupersliceClient());
            Assert.Contains("SUPERSLICE_API_KEY", e.Message);
            Environment.SetEnvironmentVariable("SUPERSLICE_API_KEY", "sk_env");
            Assert.NotNull(new SupersliceClient());
        }
        finally { Environment.SetEnvironmentVariable("SUPERSLICE_API_KEY", old); }
    }

    [Fact]
    public async Task Upload_is_multipart_with_file_and_request_parts()
    {
        var (c, h, _) = Make();
        h.Enqueue(HttpStatusCode.Accepted, SliceWithStatus("queued"));
        var file = SupersliceFile.FromBytes(System.Text.Encoding.ASCII.GetBytes("solid cube"), "cube.stl");
        await c.Slices.CreateAsync(Params(file: file));
        var r = h.Requests[0];
        Assert.Equal("POST", r.Method);
        Assert.StartsWith("multipart/form-data", r.Request.Content!.Headers.ContentType!.ToString());
        Assert.Matches("name=\"?file\"?; filename=\"?cube.stl\"?", r.Body);
        Assert.Matches("name=\"?request\"?", r.Body);
        Assert.Contains("solid cube", r.Body);
        Assert.Contains("Content-Type: application/json", r.Body);
        Assert.Contains("\"slicer\":\"bambu-studio\"", r.Body);
        Assert.Contains("\"printer\":\"Bambu Lab A1 0.4 nozzle\"", r.Body);
        Assert.Contains("\"filament\":{\"preset_id\":\"pst_1\"}", r.Body);
        Assert.DoesNotContain("\"model\"", r.Body);
    }

    [Fact]
    public async Task Json_body_with_source_url_and_id()
    {
        var (c, h, _) = Make();
        h.Enqueue(HttpStatusCode.Accepted, SliceWithStatus("awaiting_model")).Enqueue(HttpStatusCode.Accepted, SliceWithStatus("queued"));
        await c.Slices.CreateAsync(Params(model: ModelRef.FromUrl("https://x.test/a", "a.stl")));
        await c.Slices.CreateAsync(Params(model: ModelRef.FromId("mdl_1")));
        Assert.StartsWith("application/json", h.Requests[0].Request.Content!.Headers.ContentType!.ToString());
        using var d0 = JsonDocument.Parse(h.Requests[0].Body);
        Assert.Equal("https://x.test/a", d0.RootElement.GetProperty("model").GetProperty("source_url").GetString());
        Assert.Equal("a.stl", d0.RootElement.GetProperty("model").GetProperty("filename").GetString());
        using var d1 = JsonDocument.Parse(h.Requests[1].Body);
        Assert.Equal("mdl_1", d1.RootElement.GetProperty("model").GetProperty("id").GetString());
        Assert.False(d1.RootElement.TryGetProperty("engine_release", out _));
    }

    [Fact]
    public async Task Create_needs_exactly_one_model_source()
    {
        var (c, _, _) = Make();
        await Assert.ThrowsAsync<ArgumentException>(() => c.Slices.CreateAsync(Params()));
        await Assert.ThrowsAsync<ArgumentException>(() => c.Slices.CreateAsync(Params(SupersliceFile.FromBytes(new byte[1], "a.stl"), ModelRef.FromId("m"))));
    }

    [Fact]
    public async Task Release_with_at_and_plus_is_url_encoded()
    {
        var (c, h, _) = Make();
        h.Enqueue(HttpStatusCode.OK, "{\"data\":[]}").Enqueue(HttpStatusCode.OK, "{\"data\":[]}");
        const string rel = "bambu-studio@02.09.01.70+02.09.00.74";
        await c.Engines.PrintersAsync(rel);
        await c.Engines.ProcessesAsync(rel, "Bambu Lab A1 0.4 nozzle");
        Assert.Equal("/v1/engines/bambu-studio%4002.09.01.70%2B02.09.00.74/printers", h.Requests[0].PathAndQuery);
        Assert.Equal("/v1/engines/bambu-studio%4002.09.01.70%2B02.09.00.74/processes?printer=Bambu%20Lab%20A1%200.4%20nozzle", h.Requests[1].PathAndQuery);
    }

    [Theory]
    [InlineData(400, typeof(InvalidRequestException))]
    [InlineData(413, typeof(InvalidRequestException))]
    [InlineData(401, typeof(AuthenticationException))]
    [InlineData(402, typeof(PlanLimitException))]
    [InlineData(410, typeof(RetiredException))]
    [InlineData(403, typeof(PermissionException))]
    [InlineData(404, typeof(NotFoundException))]
    [InlineData(409, typeof(ConflictException))]
    [InlineData(429, typeof(RateLimitException))]
    [InlineData(500, typeof(ServerException))]
    [InlineData(503, typeof(ServerException))]
    [InlineData(418, typeof(SupersliceException))]
    public async Task Problem_json_maps_to_error_class(int status, Type expected)
    {
        var (c, h, _) = Make(maxRetries: 0);
        var body = $$"""{"type":"https://docs.superslice.co/errors/x","title":"nope","status":{{status}},"code":"some_code","errors":[{"path":"printer","message":"bad"}]}""";
        h.Enqueue((HttpStatusCode)status, body, "application/problem+json", ("Retry-After", "7"));
        var e = await Assert.ThrowsAnyAsync<SupersliceException>(() => c.Slices.GetAsync("x"));
        Assert.Equal(expected, e.GetType());
        Assert.Equal(status, e.Status);
        Assert.Equal("some_code", e.Code);
        Assert.Equal("nope", e.Title);
        Assert.Equal("printer", Assert.Single(e.Errors).Path);
        Assert.Equal(TimeSpan.FromSeconds(7), e.RetryAfter);
        Assert.Equal(body, e.Body);
    }

    [Fact]
    public async Task Non_json_error_body_still_maps()
    {
        var (c, h, _) = Make(maxRetries: 0);
        h.Enqueue(HttpStatusCode.NotFound, "<html>", "text/html");
        var e = await Assert.ThrowsAsync<NotFoundException>(() => c.Slices.GetAsync("x"));
        Assert.Equal("<html>", e.Body);
    }

    [Fact]
    public async Task Retries_429_waiting_retry_after()
    {
        var (c, h, delays) = Make();
        h.Enqueue(HttpStatusCode.TooManyRequests, "{}", "application/problem+json", ("Retry-After", "3"))
         .Enqueue(HttpStatusCode.TooManyRequests, "{}", "application/problem+json")
         .Enqueue(HttpStatusCode.OK, SliceJson);
        await c.Slices.GetAsync("job_1");
        Assert.Equal(3, h.Requests.Count);
        Assert.Equal(new[] { TimeSpan.FromSeconds(3), TimeSpan.FromSeconds(1) }, delays);
    }

    [Fact]
    public async Task Backs_off_on_5xx_then_gives_up()
    {
        var (c, h, delays) = Make();
        for (var i = 0; i < 3; i++) h.Enqueue(HttpStatusCode.BadGateway, "{}");
        await Assert.ThrowsAsync<ServerException>(() => c.Slices.GetAsync("job_1"));
        Assert.Equal(3, h.Requests.Count);
        Assert.Equal(new[] { TimeSpan.FromSeconds(0.5), TimeSpan.FromSeconds(1) }, delays);
    }

    [Fact]
    public async Task Retries_network_errors_then_throws_connection_exception()
    {
        var (c, h, delays) = Make();
        for (var i = 0; i < 3; i++) h.Enqueue(_ => throw new HttpRequestException("boom"));
        var e = await Assert.ThrowsAsync<ConnectionException>(() => c.Slices.GetAsync("job_1"));
        Assert.IsType<HttpRequestException>(e.InnerException);
        Assert.Equal(3, h.Requests.Count);
        Assert.Equal(2, delays.Count);
    }

    [Fact]
    public async Task Slow_server_throws_timeout()
    {
        var handler = new SlowHandler();
        var client = new SupersliceClient("k", new SupersliceClientOptions { BaseUrl = "https://api.test", HttpClient = new HttpClient(handler), MaxRetries = 0, Timeout = TimeSpan.FromMilliseconds(50) });
        await Assert.ThrowsAsync<SupersliceTimeoutException>(() => client.Slices.GetAsync("x"));
    }

    private sealed class SlowHandler : HttpMessageHandler
    {
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage r, System.Threading.CancellationToken ct)
        {
            await Task.Delay(TimeSpan.FromSeconds(10), ct);
            return new HttpResponseMessage();
        }
    }

    [Fact]
    public async Task Create_is_not_retried_without_idempotency_key()
    {
        var (c, h, delays) = Make();
        h.Enqueue(HttpStatusCode.BadGateway, "{}").Enqueue(HttpStatusCode.Accepted, SliceWithStatus("queued"));
        await Assert.ThrowsAsync<ServerException>(() => c.Slices.CreateAsync(Params(model: ModelRef.FromId("mdl_1"))));
        Assert.Single(h.Requests);
        Assert.Empty(delays);
        Assert.Equal("", h.Requests[0].Header("Idempotency-Key"));
    }

    [Fact]
    public async Task Create_is_retried_with_idempotency_key_and_resends_the_upload()
    {
        var (c, h, _) = Make();
        h.Enqueue(HttpStatusCode.BadGateway, "{}").Enqueue(HttpStatusCode.Accepted, SliceWithStatus("queued"));
        var file = SupersliceFile.FromBytes(System.Text.Encoding.ASCII.GetBytes("solid cube"), "cube.stl");
        var s = await c.Slices.CreateAsync(Params(file: file), idempotencyKey: "order-1042");
        Assert.Equal(2, h.Requests.Count);
        Assert.All(h.Requests, r => Assert.Equal("order-1042", r.Header("Idempotency-Key")));
        Assert.All(h.Requests, r => Assert.Contains("solid cube", r.Body));
        Assert.Equal("queued", s.Status);
    }

    [Fact]
    public async Task ListAll_follows_cursors()
    {
        var (c, h, _) = Make();
        string Page(string id, string? next) => $$"""{"data":[{{SliceWithStatus("queued", id)}}],"next_cursor":{{(next == null ? "null" : $"\"{next}\"")}}}""";
        h.Enqueue(HttpStatusCode.OK, Page("a", "c 1")).Enqueue(HttpStatusCode.OK, Page("b", "c2")).Enqueue(HttpStatusCode.OK, Page("c", null));
        var ids = new List<string>();
        await foreach (var s in c.Slices.ListAllAsync(pageSize: 1)) ids.Add(s.Id);
        Assert.Equal(new[] { "a", "b", "c" }, ids);
        Assert.Equal("/v1/slices?limit=1", h.Requests[0].PathAndQuery);
        Assert.Equal("/v1/slices?limit=1&cursor=c%201", h.Requests[1].PathAndQuery);
        Assert.Equal("/v1/slices?limit=1&cursor=c2", h.Requests[2].PathAndQuery);
    }

    [Fact]
    public async Task List_returns_page()
    {
        var (c, h, _) = Make();
        h.Enqueue(HttpStatusCode.OK, """{"data":[],"next_cursor":"abc"}""");
        var page = await c.Slices.ListAsync(new SliceListParams { Limit = 5 });
        Assert.Equal("abc", page.NextCursor);
        Assert.Empty(page.Data);
    }

    [Fact]
    public async Task Wait_polls_until_succeeded()
    {
        var (c, h, _) = Make();
        h.Enqueue(HttpStatusCode.OK, SliceWithStatus("queued")).Enqueue(HttpStatusCode.OK, SliceWithStatus("processing")).Enqueue(HttpStatusCode.OK, SliceWithStatus("succeeded"));
        var s = await c.Slices.WaitAsync("job_1", TimeSpan.FromMilliseconds(5));
        Assert.Equal("succeeded", s.Status);
        Assert.Equal(3, h.Requests.Count);
    }

    [Fact]
    public async Task Wait_returns_failed_slice_without_throwing()
    {
        var (c, h, _) = Make();
        var failed = SliceWithStatus("failed").Replace("\"error\":null", "\"error\":{\"code\":\"preset_incompatible\",\"message\":\"m\"}").Replace("\"result\":{", "\"result_x\":{");
        h.Enqueue(HttpStatusCode.OK, failed);
        var s = await c.Slices.WaitAsync("job_1", TimeSpan.FromMilliseconds(5));
        Assert.Equal("failed", s.Status);
        Assert.Equal("preset_incompatible", s.Error!.Code);
    }

    [Fact]
    public async Task Wait_times_out()
    {
        var (c, h, _) = Make();
        for (var i = 0; i < 100; i++) h.Enqueue(HttpStatusCode.OK, SliceWithStatus("queued"));
        await Assert.ThrowsAsync<SupersliceTimeoutException>(() => c.Slices.WaitAsync("job_1", TimeSpan.FromMilliseconds(10), TimeSpan.FromMilliseconds(60)));
    }

    [Fact]
    public async Task Other_resources_use_the_right_verbs_and_bodies()
    {
        var (c, h, _) = Make();
        const string preset = """{"id":"pst_1","slicer":"bambu-studio","kind":"process","name":"n","base":"b","settings":{"a":"1","b":["x"]},"status":"ready","releases":[],"used_in_pricing":[],"created_at":"2026-12-03T10:00:00Z"}""";
        h.Enqueue(HttpStatusCode.Created, $$"""{"data":[{{preset}}]}""")
         .Enqueue(HttpStatusCode.OK, preset)
         .Enqueue(HttpStatusCode.NoContent, "", "application/json")
         .Enqueue(HttpStatusCode.OK, """{"data":null}""")
         .Enqueue(HttpStatusCode.OK, """{"data":{"enabled":true,"currency":"USD","minimum":"1","lines":[],"updated_at":"2026-12-03T10:00:00Z"}}""")
         .Enqueue(HttpStatusCode.NoContent, "")
         .Enqueue(HttpStatusCode.OK, """{"slicer":"bambu-studio","mode":"pick","engine_releases":["r"],"default_engine_release":"r"}""")
         .Enqueue(HttpStatusCode.OK, SliceJson.Replace("\"job_1\"", "\"mdl_1\""));

        var made = await c.Presets.CreateAsync(SupersliceFile.FromBytes(new byte[] { 1 }, "p.json"), Slicers.BambuStudio);
        Assert.Equal("pst_1", made[0].Id);
        Assert.Equal("1", made[0].Settings["a"].GetString());
        Assert.Matches("name=\"?slicer\"?", h.Requests[0].Body);
        Assert.Contains("bambu-studio", h.Requests[0].Body);

        await c.Presets.UpdateAsync("pst_1", "new name");
        Assert.Equal("PATCH", h.Requests[1].Method);
        Assert.Equal("""{"name":"new name"}""", h.Requests[1].Body);

        await c.Presets.DeleteAsync("pst_1");
        Assert.Equal("DELETE", h.Requests[2].Method);

        Assert.Null(await c.Pricing.GetAsync());

        var rules = await c.Pricing.SetAsync(new PricingRulesRequest
        {
            Enabled = true, Currency = "USD", Minimum = "1",
            Lines = new[] { new PricingLineRequest { Name = "Filament", Basis = PricingBasis.Gram, Amount = "0.05" } },
        });
        Assert.Equal("PUT", h.Requests[4].Method);
        Assert.Equal("""{"enabled":true,"currency":"USD","minimum":"1","lines":[{"name":"Filament","basis":"gram","amount":"0.05","variations":[]}]}""", h.Requests[4].Body);
        Assert.Equal("USD", rules!.Currency);

        await c.Pricing.DeleteAsync();
        Assert.Equal("/v1/pricing", h.Requests[5].Path);

        var sl = await c.Slicers.UpdateAsync("bambu-studio", new SlicerUpdate
        {
            Mode = SlicerMode.Pick,
            Versions = new[] { new SlicerVersionChoice { AppVersion = "02.09.01.70", Presets = "latest" } },
        });
        Assert.Equal("PUT", h.Requests[6].Method);
        Assert.Equal("""{"mode":"pick","versions":[{"app_version":"02.09.01.70","presets":"latest"}]}""", h.Requests[6].Body);
        Assert.Equal("bambu-studio", sl.Name);

        await c.Models.DeleteAsync("mdl_1");
        Assert.Equal("DELETE", h.Requests[7].Method);
        Assert.Equal("/v1/models/mdl_1", h.Requests[7].Path);
    }
}
