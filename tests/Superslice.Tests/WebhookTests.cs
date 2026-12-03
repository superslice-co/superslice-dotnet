using System;
using System.Security.Cryptography;
using System.Text;
using Xunit;

namespace Superslice.Tests;

public class WebhookTests
{
    private const string Secret = "whsec_test";
    private const string Body = """{"event":"slice.completed","event_id":"evt_1","created_at":"2026-12-03T10:00:04Z","data":{"id":"job_1","status":"succeeded"}}""";

    private static string Sign(string secret, long t, string body)
    {
        using var h = new HMACSHA256(Encoding.UTF8.GetBytes(secret));
        return Convert.ToHexString(h.ComputeHash(Encoding.UTF8.GetBytes($"{t}.{body}"))).ToLowerInvariant();
    }

    private static long Now => DateTimeOffset.UtcNow.ToUnixTimeSeconds();
    private static string Header(long t, params string[] v1) => $"t={t}," + string.Join(",", Array.ConvertAll(v1, s => "v1=" + s));

    [Fact]
    public void Valid_signature_returns_event()
    {
        var t = Now;
        var e = new SupersliceClient("k").Webhooks.Verify(Secret, Header(t, Sign(Secret, t, Body)), Body);
        Assert.Equal("slice.completed", e.Event);
        Assert.Equal("evt_1", e.EventId);
        Assert.Equal("job_1", e.GetSlice()!.Id);
    }

    [Fact]
    public void Bytes_overload_works()
    {
        var t = Now;
        Webhook.Verify(Secret, Header(t, Sign(Secret, t, Body)), Encoding.UTF8.GetBytes(Body));
    }

    [Fact]
    public void Tampered_body_fails()
    {
        var t = Now;
        Assert.Throws<WebhookSignatureException>(() => Webhook.Verify(Secret, Header(t, Sign(Secret, t, Body)), Body.Replace("job_1", "job_2")));
    }

    [Fact]
    public void Wrong_secret_fails()
    {
        var t = Now;
        Assert.Throws<WebhookSignatureException>(() => Webhook.Verify("other", Header(t, Sign(Secret, t, Body)), Body));
    }

    [Theory]
    [InlineData(-301)]
    [InlineData(301)]
    public void Timestamp_outside_tolerance_fails(int offset)
    {
        var t = Now + offset;
        Assert.Throws<WebhookSignatureException>(() => Webhook.Verify(Secret, Header(t, Sign(Secret, t, Body)), Body));
    }

    [Fact]
    public void Custom_tolerance_is_honoured()
    {
        var t = Now - 1000;
        Webhook.Verify(Secret, Header(t, Sign(Secret, t, Body)), Body, toleranceSeconds: 2000);
    }

    [Fact]
    public void Any_of_two_v1_values_may_match()
    {
        var t = Now;
        var good = Sign(Secret, t, Body);
        Webhook.Verify(Secret, Header(t, new string('0', 64), good), Body);
        Webhook.Verify(Secret, Header(t, good, new string('0', 64)), Body);
        Assert.Throws<WebhookSignatureException>(() => Webhook.Verify(Secret, Header(t, new string('0', 64), "short"), Body));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("garbage")]
    [InlineData("t=abc,v1=00")]
    [InlineData("v1=00")]
    public void Missing_or_malformed_header_fails(string? header)
    {
        Assert.Throws<WebhookSignatureException>(() => Webhook.Verify(Secret, header, Body));
    }
}
