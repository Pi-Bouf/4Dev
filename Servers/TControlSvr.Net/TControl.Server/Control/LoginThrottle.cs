namespace TControl.Server.Control;

/// <summary>
/// Stops password guessing: after <see cref="MaxFailures"/> wrong passwords for one (address, account) pair, that pair is refused for
/// <see cref="Window"/>. The account is part of the key because every player can show the same address behind Docker's port
/// forwarding. An attempt is counted before the password is checked, so parallel connections cannot slip past the limit.
/// Expired entries are swept, and the table never holds more than <see cref="MaxEntries"/>.
/// </summary>
public sealed class LoginThrottle
{
    public const int MaxFailures = 10, MaxEntries = 10_000;
    public static readonly TimeSpan Window = TimeSpan.FromMinutes(5);

    private readonly Func<long> _nowMs;
    private readonly Dictionary<(string Address, string Account), (int Count, long Until)> _entries = new();
    private readonly object _lock = new();
    private long _nextSweep;

    /// <param name="nowMs">The ms clock; tests set it.</param>
    public LoginThrottle(Func<long>? nowMs = null) => _nowMs = nowMs ?? (() => Environment.TickCount64);

    public int Count { get { lock (_lock) return _entries.Count; } }

    /// <summary>Counts an attempt. False when the pair is locked; <paramref name="retryAfter"/> is then the time left.</summary>
    public bool TryBegin(string address, string account, out TimeSpan retryAfter)
    {
        lock (_lock)
        {
            long now = _nowMs();
            Sweep(now);
            var key = Key(address, account);
            int count = 0;
            if (_entries.TryGetValue(key, out var e) && now < e.Until)
            {
                if (e.Count >= MaxFailures) { retryAfter = TimeSpan.FromMilliseconds(e.Until - now); return false; }
                count = e.Count;
            }
            _entries[key] = (count + 1, now + (long)Window.TotalMilliseconds);
            retryAfter = TimeSpan.Zero;
            return true;
        }
    }

    /// <summary>The attempt was not a wrong password: forget the pair.</summary>
    public void Clear(string address, string account)
    {
        lock (_lock) _entries.Remove(Key(address, account));
    }

    private void Sweep(long now)
    {
        if (now < _nextSweep && _entries.Count < MaxEntries) return;
        _nextSweep = now + 60_000;
        foreach (var (k, e) in _entries) if (now >= e.Until) _entries.Remove(k);
        // Still full of live entries (a flood of made-up names): drop the oldest tenth.
        if (_entries.Count >= MaxEntries)
            foreach (var k in _entries.OrderBy(p => p.Value.Until).Take(MaxEntries / 10).Select(p => p.Key).ToList()) _entries.Remove(k);
    }

    // SQL Server compares names without case or trailing spaces.
    private static (string, string) Key(string address, string account) => (address, account.TrimEnd(' ').ToUpperInvariant());
}
