using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Net.Http;
using System.Runtime.CompilerServices;
using System.Threading;
using System.Threading.Tasks;
using static Superslice.ApiClient;

namespace Superslice
{
    internal sealed record DataList<T>
    {
        public IReadOnlyList<T> Data { get; init; } = Array.Empty<T>();
    }

    internal sealed record DataOne<T>
    {
        public T? Data { get; init; }
    }

    public sealed class SlicesResource
    {
        private readonly ApiClient _api;
        internal SlicesResource(ApiClient api) => _api = api;

        /// <summary>
        /// Queue a slice. With <see cref="SliceCreateParams.File"/> the model is uploaded as multipart; otherwise
        /// <see cref="SliceCreateParams.Model"/> names a model or a URL. Retries only happen when
        /// <paramref name="idempotencyKey"/> is set, so a retry can never slice twice.
        /// </summary>
        public Task<Slice> CreateAsync(SliceCreateParams request, string? idempotencyKey = null, CancellationToken cancellationToken = default)
        {
            if (request is null) throw new ArgumentNullException(nameof(request));
            if (request.File is null == request.Model is null)
                throw new ArgumentException("Set exactly one of File (upload) and Model (an id or a source URL).", nameof(request));

            Func<HttpContent> content;
            if (request.File is { } file)
            {
                var json = System.Text.Json.JsonSerializer.Serialize(request with { Model = null }, Json.Options);
                content = () =>
                {
                    var form = new MultipartFormDataContent();
                    form.Add(FileContent(file), "file", file.FileName);
                    form.Add(new StringContent(json, System.Text.Encoding.UTF8, "application/json"), "request");
                    return form;
                };
            }
            else content = () => JsonBody(request);

            return _api.SendAsync<Slice>(HttpMethod.Post, "/v1/slices", content, idempotencyKey, retry: idempotencyKey != null, ct: cancellationToken);
        }

        public Task<Slice> GetAsync(string id, CancellationToken cancellationToken = default) =>
            _api.SendAsync<Slice>(HttpMethod.Get, "/v1/slices/" + Esc(id), ct: cancellationToken);

        /// <summary>One page, newest first. Pass the previous page's NextCursor to continue.</summary>
        public Task<SliceList> ListAsync(SliceListParams? options = null, CancellationToken cancellationToken = default)
        {
            var q = new List<string>();
            if (options?.Limit is { } l) q.Add("limit=" + l);
            if (options?.Cursor is { } c) q.Add("cursor=" + Esc(c));
            return _api.SendAsync<SliceList>(HttpMethod.Get, "/v1/slices" + (q.Count > 0 ? "?" + string.Join("&", q) : ""), ct: cancellationToken);
        }

        /// <summary>Every slice, newest first, fetching pages as you go.</summary>
        public async IAsyncEnumerable<Slice> ListAllAsync(int? pageSize = null, [EnumeratorCancellation] CancellationToken cancellationToken = default)
        {
            string? cursor = null;
            do
            {
                var page = await ListAsync(new SliceListParams { Limit = pageSize, Cursor = cursor }, cancellationToken).ConfigureAwait(false);
                foreach (var s in page.Data) yield return s;
                cursor = page.NextCursor;
            } while (cursor != null);
        }

        /// <summary>
        /// Poll until the slice is succeeded or failed and return it. A failed slice is returned, not thrown:
        /// read <see cref="Slice.Error"/>. Throws <see cref="SupersliceTimeoutException"/> when time runs out.
        /// </summary>
        public async Task<Slice> WaitAsync(string id, TimeSpan? interval = null, TimeSpan? timeout = null, CancellationToken cancellationToken = default)
        {
            var every = interval ?? TimeSpan.FromSeconds(2);
            var limit = timeout ?? TimeSpan.FromMinutes(10);
            var clock = Stopwatch.StartNew();
            while (true)
            {
                var slice = await GetAsync(id, cancellationToken).ConfigureAwait(false);
                if (slice.Status == SliceStatus.Succeeded || slice.Status == SliceStatus.Failed) return slice;
                if (clock.Elapsed + every > limit)
                    throw new SupersliceTimeoutException($"Slice {id} was still {slice.Status} after {limit.TotalSeconds:0.##} s.");
                await Task.Delay(every, cancellationToken).ConfigureAwait(false);
            }
        }
    }

    public sealed class ModelsResource
    {
        private readonly ApiClient _api;
        internal ModelsResource(ApiClient api) => _api = api;

        public Task<Model> GetAsync(string id, CancellationToken cancellationToken = default) =>
            _api.SendAsync<Model>(HttpMethod.Get, "/v1/models/" + Esc(id), ct: cancellationToken);

        /// <summary>Removes the file now. Throws ConflictException (model_in_use) while a slice needs it.</summary>
        public Task<Model> DeleteAsync(string id, CancellationToken cancellationToken = default) =>
            _api.SendAsync<Model>(HttpMethod.Delete, "/v1/models/" + Esc(id), ct: cancellationToken);
    }

    public sealed class EnginesResource
    {
        private readonly ApiClient _api;
        internal EnginesResource(ApiClient api) => _api = api;

        private async Task<IReadOnlyList<T>> ListAsync<T>(string path, CancellationToken ct) =>
            (await _api.SendAsync<DataList<T>>(HttpMethod.Get, path, ct: ct).ConfigureAwait(false)).Data;

        public Task<IReadOnlyList<Engine>> ListAsync(CancellationToken cancellationToken = default) =>
            ListAsync<Engine>("/v1/engines", cancellationToken);

        /// <summary>Lists every release, retired ones included (status "retired"), for a changelog.</summary>
        public Task<IReadOnlyList<Engine>> ListAllAsync(CancellationToken cancellationToken = default) =>
            ListAsync<Engine>("/v1/engines?status=all", cancellationToken);

        /// <remarks>The release is an engine id such as bambu-studio@02.09.01.70+02.09.00.74.</remarks>
        public Task<IReadOnlyList<Printer>> PrintersAsync(string release, CancellationToken cancellationToken = default) =>
            ListAsync<Printer>($"/v1/engines/{Esc(release)}/printers", cancellationToken);

        public Task<IReadOnlyList<ProcessPreset>> ProcessesAsync(string release, string printer, CancellationToken cancellationToken = default) =>
            ListAsync<ProcessPreset>($"/v1/engines/{Esc(release)}/processes?printer={Esc(printer)}", cancellationToken);

        public Task<IReadOnlyList<FilamentPreset>> FilamentsAsync(string release, string printer, CancellationToken cancellationToken = default) =>
            ListAsync<FilamentPreset>($"/v1/engines/{Esc(release)}/filaments?printer={Esc(printer)}", cancellationToken);

        public Task<IReadOnlyList<string>> PlateTypesAsync(string release, string printer, CancellationToken cancellationToken = default) =>
            ListAsync<string>($"/v1/engines/{Esc(release)}/plate-types?printer={Esc(printer)}", cancellationToken);
    }

    public sealed class PresetsResource
    {
        private readonly ApiClient _api;
        internal PresetsResource(ApiClient api) => _api = api;

        /// <summary>Upload preset files. <paramref name="slicer"/> is needed except for .ini files.</summary>
        public async Task<IReadOnlyList<Preset>> CreateAsync(SupersliceFile file, string? slicer = null, CancellationToken cancellationToken = default)
        {
            if (file is null) throw new ArgumentNullException(nameof(file));
            HttpContent Build()
            {
                var form = new MultipartFormDataContent();
                form.Add(FileContent(file), "file", file.FileName);
                if (slicer != null) form.Add(new StringContent(slicer), "slicer");
                return form;
            }
            return (await _api.SendAsync<DataList<Preset>>(HttpMethod.Post, "/v1/presets", Build, retry: false, ct: cancellationToken).ConfigureAwait(false)).Data;
        }

        public async Task<IReadOnlyList<Preset>> ListAsync(CancellationToken cancellationToken = default) =>
            (await _api.SendAsync<DataList<Preset>>(HttpMethod.Get, "/v1/presets", ct: cancellationToken).ConfigureAwait(false)).Data;

        public Task<Preset> GetAsync(string id, CancellationToken cancellationToken = default) =>
            _api.SendAsync<Preset>(HttpMethod.Get, "/v1/presets/" + Esc(id), ct: cancellationToken);

        public Task<Preset> UpdateAsync(string id, string name, CancellationToken cancellationToken = default) =>
            _api.SendAsync<Preset>(new HttpMethod("PATCH"), "/v1/presets/" + Esc(id), () => JsonBody(new { name }), ct: cancellationToken);

        public Task DeleteAsync(string id, CancellationToken cancellationToken = default) =>
            _api.SendAsync(HttpMethod.Delete, "/v1/presets/" + Esc(id), ct: cancellationToken);
    }

    public sealed class PricingResource
    {
        private readonly ApiClient _api;
        internal PricingResource(ApiClient api) => _api = api;

        /// <summary>The current rules, or null when none are set.</summary>
        public async Task<PricingRules?> GetAsync(CancellationToken cancellationToken = default) =>
            (await _api.SendAsync<DataOne<PricingRules>>(HttpMethod.Get, "/v1/pricing", ct: cancellationToken).ConfigureAwait(false)).Data;

        public async Task<PricingRules?> SetAsync(PricingRulesRequest rules, CancellationToken cancellationToken = default) =>
            (await _api.SendAsync<DataOne<PricingRules>>(HttpMethod.Put, "/v1/pricing", () => JsonBody(rules), ct: cancellationToken).ConfigureAwait(false)).Data;

        public Task DeleteAsync(CancellationToken cancellationToken = default) =>
            _api.SendAsync(HttpMethod.Delete, "/v1/pricing", ct: cancellationToken);
    }

    public sealed class SlicersResource
    {
        private readonly ApiClient _api;
        internal SlicersResource(ApiClient api) => _api = api;

        public async Task<IReadOnlyList<Slicer>> ListAsync(CancellationToken cancellationToken = default) =>
            (await _api.SendAsync<DataList<Slicer>>(HttpMethod.Get, "/v1/slicers", ct: cancellationToken).ConfigureAwait(false)).Data;

        public Task<Slicer> UpdateAsync(string slicer, SlicerUpdate update, CancellationToken cancellationToken = default) =>
            _api.SendAsync<Slicer>(HttpMethod.Put, "/v1/slicers/" + Esc(slicer), () => JsonBody(update), ct: cancellationToken);
    }
}
