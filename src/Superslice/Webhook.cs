using System;
using System.Collections.Generic;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace Superslice
{
    /// <summary>Callback signature checks. Usable without a client.</summary>
    public static class Webhook
    {
        public const int DefaultToleranceSeconds = 300;

        /// <summary>
        /// Checks the Superslice-Signature header against the raw request body and returns the parsed event.
        /// Pass the bytes exactly as received, before any JSON parsing.
        /// </summary>
        public static WebhookEvent Verify(string secret, string? signatureHeader, byte[] rawBody,
            int toleranceSeconds = DefaultToleranceSeconds) =>
            Verify(secret, signatureHeader, rawBody, toleranceSeconds, DateTimeOffset.UtcNow);

        public static WebhookEvent Verify(string secret, string? signatureHeader, string rawBody,
            int toleranceSeconds = DefaultToleranceSeconds) =>
            Verify(secret, signatureHeader, Encoding.UTF8.GetBytes(rawBody), toleranceSeconds, DateTimeOffset.UtcNow);

        internal static WebhookEvent Verify(string secret, string? header, byte[] rawBody, int toleranceSeconds, DateTimeOffset now)
        {
            if (secret is null) throw new ArgumentNullException(nameof(secret));
            long? t = null;
            var signatures = new List<string>();
            foreach (var part in (header ?? "").Split(','))
            {
                var kv = part.Trim().Split(new[] { '=' }, 2);
                var value = kv.Length > 1 ? kv[1] : "";
                if (kv[0] == "t" && value.Length > 0 && IsDigits(value) && long.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out var ts)) t = ts;
                if (kv[0] == "v1" && value.Length > 0) signatures.Add(value);
            }
            if (t is null || signatures.Count == 0)
                throw new WebhookSignatureException("The Superslice-Signature header is missing or malformed.");
            if (Math.Abs(now.ToUnixTimeSeconds() - t.Value) > toleranceSeconds)
                throw new WebhookSignatureException("The signature timestamp is outside the tolerance.");

            var prefix = Encoding.UTF8.GetBytes(t.Value.ToString(CultureInfo.InvariantCulture) + ".");
            var signed = new byte[prefix.Length + rawBody.Length];
            Buffer.BlockCopy(prefix, 0, signed, 0, prefix.Length);
            Buffer.BlockCopy(rawBody, 0, signed, prefix.Length, rawBody.Length);
            byte[] mac;
            using (var hmac = new HMACSHA256(Encoding.UTF8.GetBytes(secret))) mac = hmac.ComputeHash(signed);
            var expected = Encoding.ASCII.GetBytes(ToHex(mac));

            var ok = false;
            foreach (var s in signatures) ok |= ConstantTimeEquals(Encoding.UTF8.GetBytes(s), expected);
            if (!ok) throw new WebhookSignatureException("No signature matches the payload.");

            try { return JsonSerializer.Deserialize<WebhookEvent>(rawBody, Json.Options)!; }
            catch (JsonException e) { throw new SupersliceException("The webhook payload is not valid JSON.", null, e); }
        }

        private static bool IsDigits(string s)
        {
            foreach (var c in s) if (c < '0' || c > '9') return false;
            return true;
        }

        private static string ToHex(byte[] b)
        {
            var sb = new StringBuilder(b.Length * 2);
            foreach (var x in b) sb.Append(x.ToString("x2", CultureInfo.InvariantCulture));
            return sb.ToString();
        }

        // CryptographicOperations.FixedTimeEquals is missing on netstandard2.0.
        private static bool ConstantTimeEquals(byte[] a, byte[] b)
        {
            if (a.Length != b.Length) return false;
            var diff = 0;
            for (var i = 0; i < a.Length; i++) diff |= a[i] ^ b[i];
            return diff == 0;
        }
    }

    /// <summary><c>client.Webhooks</c>: the same checks as <see cref="Webhook"/>.</summary>
    public sealed class WebhooksResource
    {
        internal WebhooksResource() { }

        public WebhookEvent Verify(string secret, string? signatureHeader, byte[] rawBody, int toleranceSeconds = Webhook.DefaultToleranceSeconds) =>
            Webhook.Verify(secret, signatureHeader, rawBody, toleranceSeconds);

        public WebhookEvent Verify(string secret, string? signatureHeader, string rawBody, int toleranceSeconds = Webhook.DefaultToleranceSeconds) =>
            Webhook.Verify(secret, signatureHeader, rawBody, toleranceSeconds);
    }
}
