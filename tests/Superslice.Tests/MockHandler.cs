using System;
using System.Collections.Generic;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace Superslice.Tests;

public sealed record Recorded(HttpRequestMessage Request, string Body, byte[] BodyBytes)
{
    public string Method => Request.Method.Method;
    public string Path => Request.RequestUri!.AbsolutePath;
    public string PathAndQuery => Request.RequestUri!.PathAndQuery;
    public string Header(string name) => Request.Headers.TryGetValues(name, out var v) ? string.Join(",", v) : "";
}

public sealed class MockHandler : HttpMessageHandler
{
    private readonly Queue<Func<HttpRequestMessage, Task<HttpResponseMessage>>> _queue = new();
    public List<Recorded> Requests { get; } = new();

    public MockHandler Enqueue(HttpStatusCode status, string body = "{}", string contentType = "application/json", params (string, string)[] headers) =>
        Enqueue(_ =>
        {
            var r = new HttpResponseMessage(status) { Content = new StringContent(body, Encoding.UTF8, contentType) };
            foreach (var (k, v) in headers) r.Headers.TryAddWithoutValidation(k, v);
            return Task.FromResult(r);
        });

    public MockHandler Enqueue(Func<HttpRequestMessage, Task<HttpResponseMessage>> f) { _queue.Enqueue(f); return this; }

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
    {
        var bytes = request.Content == null ? Array.Empty<byte>() : await request.Content.ReadAsByteArrayAsync(ct);
        Requests.Add(new Recorded(request, Encoding.UTF8.GetString(bytes), bytes));
        if (_queue.Count == 0) throw new InvalidOperationException("No response queued.");
        return await _queue.Dequeue()(request);
    }
}

public static class T
{

    public static (SupersliceClient Client, MockHandler Handler, List<TimeSpan> Delays) Make(int maxRetries = 2, TimeSpan? timeout = null)
    {
        var h = new MockHandler();
        var delays = new List<TimeSpan>();
        var c = new SupersliceClient("sk_test_123", new SupersliceClientOptions
        {
            BaseUrl = "https://api.test",
            HttpClient = new HttpClient(h),
            MaxRetries = maxRetries,
            Timeout = timeout ?? TimeSpan.FromSeconds(60),
            Delay = (d, _) => { delays.Add(d); return Task.CompletedTask; },
        });
        return (c, h, delays);
    }

    public const string SliceJson = """
    {"id":"job_1","status":"succeeded","model":{"id":"mdl_1","filename":"cube.stl","bytes":1207},
     "engine":{"release":"bambu-studio@1+2","slicer":"bambu-studio","version":"1","profiles":"2"},
     "preset":{"printer":"P","process":"Q","filament":"F","plate":null},"overrides":{},
     "result":{"print_time_s":1208,"model_time_s":null,"silent_time_s":null,"filament_g":7.92,"filament_mm":2655,
       "support":{"enabled":false,"type":null,"build_plate_only":null,"filament_g":0,"print_time_s":0},
       "plates":[{"index":1,"print_time_s":1208,"model_time_s":null,"silent_time_s":null,"filament_g":7.92,"filament_mm":2655,"support_filament_g":0}],"applied":{}},
     "error":null,
     "price":{"currency":"USD","total_minor":1234,"lines":[{"name":"Filament","basis":"gram","amount":"0.05","amount_minor":40}],"minimum_adjustment_minor":0},
     "settings_source":null,"paired_slice":null,"metadata":{"order_id":"1042"},"created_at":"2026-12-03T10:00:02Z","finished_at":"2026-12-03T10:00:04Z","brand_new_field":{"x":1}}
    """;

    public static string SliceWithStatus(string status, string id = "job_1") =>
        SliceJson.Replace("\"status\":\"succeeded\"", $"\"status\":\"{status}\"").Replace("\"job_1\"", $"\"{id}\"");

    public static SliceCreateParams Params(SupersliceFile? file = null, ModelRef? model = null) => new()
    {
        Slicer = Slicers.BambuStudio,
        Printer = "Bambu Lab A1 0.4 nozzle",
        Process = "0.20mm Standard @BBL A1",
        Filament = PresetRef.FromId("pst_1"),
        File = file,
        Model = model,
    };
}
