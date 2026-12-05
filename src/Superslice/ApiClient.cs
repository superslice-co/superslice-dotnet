using System;
using System.Collections.Generic;
using System.Globalization;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace Superslice
{
    internal sealed class ApiClient
    {
        private readonly HttpClient _http;
        private readonly string _apiKey;
        private readonly string _baseUrl;
        private readonly TimeSpan _timeout;
        private readonly int _maxRetries;
        private readonly Func<TimeSpan, CancellationToken, Task> _delay;

        public ApiClient(HttpClient http, string apiKey, string baseUrl, TimeSpan timeout, int maxRetries,
            Func<TimeSpan, CancellationToken, Task> delay)
        {
            _http = http; _apiKey = apiKey; _baseUrl = baseUrl.TrimEnd('/');
            _timeout = timeout; _maxRetries = maxRetries; _delay = delay;
        }

        public static string Esc(string s) => Uri.EscapeDataString(s);

        public async Task<T> SendAsync<T>(HttpMethod method, string path, Func<HttpContent>? content = null,
            string? idempotencyKey = null, bool retry = true, CancellationToken ct = default)
        {
            var body = await SendAsync(method, path, content, idempotencyKey, retry, ct).ConfigureAwait(false);
            try { return JsonSerializer.Deserialize<T>(body, Json.Options)!; }
            catch (JsonException e) { throw new SupersliceException("The API returned a body that is not valid JSON.", new ApiProblem { Body = body }, e); }
        }

        public async Task<string> SendAsync(HttpMethod method, string path, Func<HttpContent>? content = null,
            string? idempotencyKey = null, bool retry = true, CancellationToken ct = default)
        {
            for (var attempt = 0; ; attempt++)
            {
                var canRetry = retry && attempt < _maxRetries;
                using var req = new HttpRequestMessage(method, new Uri(_baseUrl + path));
                req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", _apiKey);
                req.Headers.UserAgent.ParseAdd(SupersliceClient.UserAgent);
                req.Headers.Accept.ParseAdd("application/json");
                if (idempotencyKey != null) req.Headers.TryAddWithoutValidation("Idempotency-Key", idempotencyKey);
                if (content != null) req.Content = content();

                using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
                cts.CancelAfter(_timeout);
                SupersliceException transport;
                try
                {
                    using var resp = await _http.SendAsync(req, HttpCompletionOption.ResponseContentRead, cts.Token).ConfigureAwait(false);
                    var text = await resp.Content.ReadAsStringAsync().ConfigureAwait(false);
                    var status = (int)resp.StatusCode;
                    if (status < 400) return text;

                    var retryAfter = ParseRetryAfter(resp.Headers.RetryAfter);
                    var problem = ParseProblem(status, text, retryAfter);
                    if (canRetry && (status == 429 || status >= 500))
                    {
                        await _delay(status == 429 ? retryAfter ?? TimeSpan.FromSeconds(1) : Backoff(attempt), ct).ConfigureAwait(false);
                        continue;
                    }
                    throw ErrorFor(problem);
                }
                catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
                catch (OperationCanceledException e)
                {
                    transport = new SupersliceTimeoutException($"The request timed out after {_timeout.TotalSeconds:0.##} s.", e);
                }
                catch (HttpRequestException e)
                {
                    transport = new ConnectionException("Could not reach the Superslice API: " + e.Message, e);
                }

                if (!canRetry) throw transport;
                await _delay(Backoff(attempt), ct).ConfigureAwait(false);
            }
        }

        // 0.5 s, 1 s, 2 s, then 4 s and so on
        private static TimeSpan Backoff(int attempt) => TimeSpan.FromSeconds(0.5 * Math.Pow(2, attempt));

        private static TimeSpan? ParseRetryAfter(RetryConditionHeaderValue? h)
        {
            if (h?.Delta is { } d) return d;
            if (h?.Date is { } date) { var w = date - DateTimeOffset.UtcNow; return w > TimeSpan.Zero ? w : TimeSpan.Zero; }
            return null;
        }

        private static ApiProblem ParseProblem(int status, string text, TimeSpan? retryAfter)
        {
            string? type = null, title = null, code = null;
            var errors = new List<FieldError>();
            try
            {
                using var doc = JsonDocument.Parse(text);
                var root = doc.RootElement;
                if (root.ValueKind == JsonValueKind.Object)
                {
                    type = Str(root, "type"); title = Str(root, "title"); code = Str(root, "code");
                    if (root.TryGetProperty("errors", out var arr) && arr.ValueKind == JsonValueKind.Array)
                        foreach (var e in arr.EnumerateArray())
                            errors.Add(new FieldError(Str(e, "path") ?? "", Str(e, "message") ?? ""));
                }
            }
            catch (JsonException) { }
            return new ApiProblem { Status = status, Type = type, Title = title, Code = code, Errors = errors, RetryAfter = retryAfter, Body = text };
        }

        private static string? Str(JsonElement e, string name) =>
            e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;

        private static SupersliceException ErrorFor(ApiProblem p)
        {
            var msg = $"{p.Title ?? "HTTP " + p.Status} ({p.Code ?? "unknown"}, HTTP {p.Status})";
            return p.Status switch
            {
                401 => new AuthenticationException(msg, p),
                403 => new PermissionException(msg, p),
                404 => new NotFoundException(msg, p),
                409 => new ConflictException(msg, p),
                429 => new RateLimitException(msg, p),
                400 or 413 => new InvalidRequestException(msg, p),
                402 => new PlanLimitException(msg, p),
                410 => new RetiredException(msg, p),
                >= 500 => new ServerException(msg, p),
                _ => new SupersliceException(msg, p),
            };
        }

        public static StringContent JsonBody(object value) =>
            new(JsonSerializer.Serialize(value, value.GetType(), Json.Options), Encoding.UTF8, "application/json");

        public static ByteArrayContent FileContent(SupersliceFile f)
        {
            var c = new ByteArrayContent(f.Bytes);
            c.Headers.ContentType = new MediaTypeHeaderValue("application/octet-stream");
            return c;
        }
    }
}
