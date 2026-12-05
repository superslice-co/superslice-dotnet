using System;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;

namespace Superslice
{
    public sealed class SupersliceClientOptions
    {
        public string BaseUrl { get; init; } = SupersliceClient.DefaultBaseUrl;
        /// <summary>Per attempt. Default 60 s.</summary>
        public TimeSpan Timeout { get; init; } = TimeSpan.FromSeconds(60);
        /// <summary>Retries after the first attempt. Default 2.</summary>
        public int MaxRetries { get; init; } = 2;
        /// <summary>Your own HttpClient (a shared instance, a proxy, a test handler). It is not disposed.</summary>
        public HttpClient? HttpClient { get; init; }
        internal Func<TimeSpan, CancellationToken, Task>? Delay { get; init; }
    }

    /// <summary>Entry point. Create one per application and reuse it.</summary>
    public sealed class SupersliceClient : IDisposable
    {
        public const string Version = "1.1.0";
        public const string DefaultBaseUrl = "https://api.superslice.co";
        internal const string UserAgent = "superslice-dotnet/" + Version;

        private static readonly HttpClient SharedHttp = new() { Timeout = System.Threading.Timeout.InfiniteTimeSpan };

        /// <param name="apiKey">Your API key. Falls back to the SUPERSLICE_API_KEY environment variable.</param>
        /// <param name="options">Base URL, timeout, retries and HttpClient.</param>
        public SupersliceClient(string? apiKey = null, SupersliceClientOptions? options = null)
        {
            options ??= new SupersliceClientOptions();
            apiKey = string.IsNullOrWhiteSpace(apiKey) ? Environment.GetEnvironmentVariable("SUPERSLICE_API_KEY") : apiKey;
            if (string.IsNullOrWhiteSpace(apiKey))
                throw new ArgumentException("No API key. Pass one to SupersliceClient or set the SUPERSLICE_API_KEY environment variable.", nameof(apiKey));
            if (options.MaxRetries < 0) throw new ArgumentOutOfRangeException(nameof(options), "MaxRetries cannot be negative.");

            var api = new ApiClient(options.HttpClient ?? SharedHttp, apiKey!, options.BaseUrl, options.Timeout,
                options.MaxRetries, options.Delay ?? ((d, ct) => Task.Delay(d, ct)));
            Slices = new SlicesResource(api);
            Models = new ModelsResource(api);
            Engines = new EnginesResource(api);
            Presets = new PresetsResource(api);
            Pricing = new PricingResource(api);
            Slicers = new SlicersResource(api);
            Webhooks = new WebhooksResource();
        }

        public SlicesResource Slices { get; }
        public ModelsResource Models { get; }
        public EnginesResource Engines { get; }
        public PresetsResource Presets { get; }
        public PricingResource Pricing { get; }
        public SlicersResource Slicers { get; }
        public WebhooksResource Webhooks { get; }

        // The shared HttpClient lives for the process; nothing to release. Kept so `using var client` works.
        public void Dispose() { }
    }
}
