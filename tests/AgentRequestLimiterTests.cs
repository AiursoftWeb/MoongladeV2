using System.Net;
using Aiursoft.MoongladeV2.Controllers;
using Aiursoft.MoongladeV2.Services.Agents;

namespace Aiursoft.MoongladeV2.Tests;

[TestClass]
public sealed class AgentRequestLimiterTests
{
    private sealed class FakeTimeProvider(DateTimeOffset start) : TimeProvider
    {
        private DateTimeOffset current = start;
        public override DateTimeOffset GetUtcNow() => current;
        public void Advance(TimeSpan delta) => current += delta;
    }

    [TestMethod]
    public async Task AnonymousPerIpLimit_AllowsFourPerFifteenMinutesThenRateLimits()
    {
        var clock = new FakeTimeProvider(new DateTimeOffset(2026, 12, 14, 12, 0, 0, TimeSpan.Zero));
        var limiter = new AgentRequestLimiter(clock);

        for (var i = 0; i < 4; i++)
        {
            var acquired = await limiter.AcquireAsync($"anon:{i}", "ip:2001:db8:abcd:1::/64", isAnonymous: true);
            Assert.AreEqual(AgentLimitStatus.Acquired, acquired.Status);
            acquired.Lease!.Dispose();
        }

        var fifth = await limiter.AcquireAsync("anon:4", "ip:2001:db8:abcd:1::/64", isAnonymous: true);
        Assert.AreEqual(AgentLimitStatus.RateLimited, fifth.Status);
        Assert.IsNull(fifth.Lease);
        Assert.IsNotNull(fifth.RetryAfter);
        Assert.IsTrue(fifth.RetryAfter.Value > TimeSpan.FromMinutes(14));

        clock.Advance(TimeSpan.FromMinutes(15) + TimeSpan.FromSeconds(1));
        var afterWindow = await limiter.AcquireAsync("anon:5", "ip:2001:db8:abcd:1::/64", isAnonymous: true);
        Assert.AreEqual(AgentLimitStatus.Acquired, afterWindow.Status);
        afterWindow.Lease!.Dispose();
    }

    [TestMethod]
    public async Task AuthenticatedUserLimit_AllowsTwentyPerFifteenMinutesThenRateLimits()
    {
        var clock = new FakeTimeProvider(new DateTimeOffset(2026, 12, 14, 12, 0, 0, TimeSpan.Zero));
        var limiter = new AgentRequestLimiter(clock);

        for (var i = 0; i < 20; i++)
        {
            var acquired = await limiter.AcquireAsync("user-1", "user-1", isAnonymous: false);
            Assert.AreEqual(AgentLimitStatus.Acquired, acquired.Status);
            acquired.Lease!.Dispose();
        }

        var blocked = await limiter.AcquireAsync("user-1", "user-1", isAnonymous: false);
        Assert.AreEqual(AgentLimitStatus.RateLimited, blocked.Status);
        Assert.IsNotNull(blocked.RetryAfter);
    }

    [TestMethod]
    public void NormalizeIpForRateLimit_BucketsIpv6ToSlash64AndMapsIpv4()
    {
        var a = AgentController.NormalizeIpForRateLimit(IPAddress.Parse("2001:db8:1234:5678::1"));
        var b = AgentController.NormalizeIpForRateLimit(IPAddress.Parse("2001:db8:1234:5678:ffff:ffff:ffff:ffff"));
        Assert.AreEqual("2001:db8:1234:5678::/64", a);
        Assert.AreEqual(a, b);

        var mapped = AgentController.NormalizeIpForRateLimit(IPAddress.Parse("::ffff:203.0.113.7"));
        Assert.AreEqual("203.0.113.7", mapped);
    }
}
