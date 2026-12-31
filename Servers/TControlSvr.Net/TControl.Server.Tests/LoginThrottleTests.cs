using TControl.Server.Control;
using Xunit;

namespace TControl.Server.Tests;

public class LoginThrottleTests
{
    [Fact]
    public void TenWrongPasswords_LockThePair_ForFiveMinutes()
    {
        long now = 0;
        var t = new LoginThrottle(() => now);
        for (int i = 0; i < LoginThrottle.MaxFailures; i++) Assert.True(t.TryBegin("1.1.1.1", "bob", out _));

        now = 60_000;
        Assert.False(t.TryBegin("1.1.1.1", "BOB ", out var left));            // the same account for SQL Server
        Assert.Equal(TimeSpan.FromMinutes(4), left);
        Assert.True(t.TryBegin("1.1.1.1", "alice", out _));                   // another account behind the same address
        Assert.True(t.TryBegin("2.2.2.2", "bob", out _));                     // the same account from elsewhere

        now = 300_000;
        Assert.True(t.TryBegin("1.1.1.1", "bob", out _));                     // refused tries did not extend the lock
    }

    [Fact]
    public void AGoodPassword_ForgetsTheFailures()
    {
        var t = new LoginThrottle(() => 0);
        for (int i = 0; i < 9; i++) t.TryBegin("a", "bob", out _);
        t.Clear("a", "bob");
        Assert.Equal(0, t.Count);
        for (int i = 0; i < 10; i++) Assert.True(t.TryBegin("a", "bob", out _));
    }

    [Fact]
    public void Table_DropsExpiredEntries_AndStaysBounded()
    {
        long now = 0;
        var t = new LoginThrottle(() => now);
        for (int i = 0; i < LoginThrottle.MaxEntries + 500; i++) { now = i / 100; t.TryBegin("a", "u" + i, out _); }
        Assert.InRange(t.Count, 1, LoginThrottle.MaxEntries);
        now += 600_000;
        t.TryBegin("a", "last", out _);
        Assert.Equal(1, t.Count);
    }
}
