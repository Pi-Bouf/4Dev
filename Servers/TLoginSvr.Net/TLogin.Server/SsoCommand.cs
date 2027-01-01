using TLogin.Data;

namespace TLogin.Server;

/// <summary>
/// <c>TLogin.Server sso create &lt;account&gt; [character] [--days N] [--channel N]</c> and <c>sso revoke &lt;account&gt;</c>: makes and
/// revokes login tokens instead of running the server. Only the token goes to the standard output, so a script can capture it.
/// </summary>
public static class SsoCommand
{
    public const int DefaultDays = 90;
    private const int MaxDays = 3650;

    private const string Usage =
        "usage: sso create <account> [character] [--days N] [--channel N]\n" +
        "       sso revoke <account>";

    public sealed record Args(string Action, string Account, string? Character, int Days, byte Channel);

    /// <summary>The parsed arguments (after "sso"), or null when they are wrong.</summary>
    public static Args? Parse(IReadOnlyList<string> args)
    {
        var names = new List<string>();
        int days = DefaultDays;
        byte channel = 1;
        for (int i = 0; i < args.Count; i++)
        {
            switch (args[i])
            {
                case "--days":
                    if (++i >= args.Count || !int.TryParse(args[i], out days) || days is < 1 or > MaxDays) return null;
                    break;
                case "--channel":
                    if (++i >= args.Count || !byte.TryParse(args[i], out channel) || channel == 0) return null;
                    break;
                case var a when a.StartsWith("--", StringComparison.Ordinal): return null;
                default: names.Add(args[i]); break;
            }
        }
        return names switch
        {
            ["create", var account] => new Args("create", account, null, days, channel),
            ["create", var account, var character] => new Args("create", account, character, days, channel),
            ["revoke", var account] => new Args("revoke", account, null, days, channel),
            _ => null,
        };
    }

    public static async Task<int> RunAsync(string[] args, LoginDbOptions db)
    {
        if (Parse(args) is not { } a) return Fail(Usage);

        var tokens = new SsoTokens(db.GlobalConnectionString);
        if (await tokens.FindAccountAsync(a.Account) is not { } userId) return Fail($"No account '{a.Account}'.");

        if (a.Action == "revoke")
        {
            Console.Error.WriteLine($"{await tokens.RevokeAsync(userId)} token(s) of '{a.Account}' revoked.");
            return 0;
        }

        byte group = 0;
        uint charId = 0;
        if (a.Character is not null)
        {
            foreach (var g in await new GlobalDatabase(db.GlobalConnectionString).LoadGroupsAsync())
            {
                var found = (await new GameDatabase(db.GameConnectionFor(g)).CharListAsync(userId))
                    .Find(c => string.Equals(c.Name, a.Character, StringComparison.OrdinalIgnoreCase));
                if (found is null) continue;
                (group, charId) = (g.GroupId, found.CharId);
                break;
            }
            if (charId == 0) return Fail($"The account '{a.Account}' has no character '{a.Character}'.");
        }

        string token = await tokens.CreateAsync(userId, TimeSpan.FromDays(a.Days), group, a.Channel, charId);
        Console.Error.WriteLine(charId != 0
            ? $"Token for '{a.Account}', entering with '{a.Character}' on channel {a.Channel}, valid {a.Days} day(s). It is shown only once:"
            : $"Token for '{a.Account}', valid {a.Days} day(s). It is shown only once:");
        Console.WriteLine(token);
        return 0;
    }

    private static int Fail(string message)
    {
        Console.Error.WriteLine(message);
        return 1;
    }
}
