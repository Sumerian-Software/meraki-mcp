using MerakiMcp.Modules.Authentication.Services;
using MerakiMcp.Tests.TestDoubles;
using Xunit;

namespace MerakiMcp.Tests;

public class SignInThrottleTests {
    private readonly ManualTimeProvider _clock = new();

    [Fact]
    public void Attempts_are_reserved_up_front_and_refunded_when_the_password_was_not_tested() {
        var throttle = new SignInThrottle(_clock);
        for (var i = 0; i < SignInThrottle.MaxFailures; i++) {
            Assert.True(throttle.TryReserve("bob@example.com"));
        }

        Assert.False(throttle.TryReserve("BOB@example.com"));
        Assert.True(throttle.TryReserve("alice@example.com"));
        throttle.Refund("bob@example.com");
        Assert.True(throttle.TryReserve("bob@example.com"));
        Assert.False(throttle.TryReserve("bob@example.com"));
        _clock.Advance(SignInThrottle.Window + TimeSpan.FromSeconds(1));
        Assert.True(throttle.TryReserve("bob@example.com"));
    }

    [Fact]
    public void A_successful_sign_in_clears_the_count() {
        var throttle = new SignInThrottle(_clock);
        for (var i = 0; i < SignInThrottle.MaxFailures; i++) {
            throttle.TryReserve("bob@example.com");
        }

        throttle.Succeeded("bob@example.com");

        Assert.True(throttle.TryReserve("bob@example.com"));
    }
}
