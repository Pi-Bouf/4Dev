using System.Data;
using System.Security.Cryptography;
using System.Text;
using Microsoft.Data.SqlClient;

namespace TLogin.Data;

/// <summary>A valid token: the account it logs in and, when <see cref="CharId"/> is not 0, the character to enter with.</summary>
public sealed record SsoTokenRow(uint UserId, string UserName, string Password, byte GroupId, byte Channel, uint CharId);

/// <summary>
/// Login tokens (<c>TSSOTOKEN</c>, migration 024). A token is a random secret given on the client's command line; the database
/// only keeps its SHA-256, so reading the table gives no usable token.
/// </summary>
public sealed class SsoTokens
{
    public const string Prefix = "sso_";
    private const int SecretBytes = 32;
    private const int TokenLength = 4 + SecretBytes * 2;

    private readonly string _cs;
    public SsoTokens(string connectionString) => _cs = connectionString;

    public static string NewToken() => Prefix + Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(SecretBytes));

    public static bool IsWellFormed(string token) =>
        token.Length == TokenLength && token.StartsWith(Prefix, StringComparison.Ordinal) && token.AsSpan(Prefix.Length).IndexOfAnyExcept("0123456789abcdef") < 0;

    private static byte[] Hash(string token) => SHA256.HashData(Encoding.ASCII.GetBytes(token));

    /// <summary>The account behind a token, or null when it is unknown, expired or revoked. Notes the use.</summary>
    public async Task<SsoTokenRow?> UseAsync(string token, CancellationToken ct = default)
    {
        if (!IsWellFormed(token)) return null;
        await using var c = await OpenAsync(ct);
        await using var cmd = new SqlCommand(@"
UPDATE t SET dLastUsed = SYSUTCDATETIME()
OUTPUT a.dwUserID, a.szUserID, a.szPasswd, inserted.bGroupID, inserted.bChannel, inserted.dwCharID
FROM dbo.TSSOTOKEN t JOIN dbo.TACCOUNT_PW a ON a.dwUserID = t.dwUserID
WHERE t.binHash = @hash AND t.dRevoked IS NULL AND t.dExpires > SYSUTCDATETIME()", c);
        cmd.Parameters.Add(SqlProc.In("@hash", SqlDbType.Binary, Hash(token), 32));
        await using var r = await cmd.ExecuteReaderAsync(ct);
        if (!await r.ReadAsync(ct)) return null;
        return new SsoTokenRow(r.GetUIntSafe(0), r.GetStringSafe(1), r.GetStringSafe(2), r.GetByteSafe(3), r.GetByteSafe(4), r.GetUIntSafe(5));
    }

    /// <summary>Makes a token and returns it: the only time it can be read. <paramref name="charId"/> 0 = login only.</summary>
    public async Task<string> CreateAsync(uint userId, TimeSpan validity, byte groupId = 0, byte channel = 0, uint charId = 0, CancellationToken ct = default)
    {
        string token = NewToken();
        await using var c = await OpenAsync(ct);
        await using var cmd = new SqlCommand(@"
INSERT INTO dbo.TSSOTOKEN (binHash, dwUserID, bGroupID, bChannel, dwCharID, dExpires)
VALUES (@hash, @user, @group, @channel, @char, DATEADD(SECOND, @seconds, SYSUTCDATETIME()))", c);
        bool enter = charId != 0;
        cmd.Parameters.Add(SqlProc.In("@hash", SqlDbType.Binary, Hash(token), 32));
        cmd.Parameters.Add(SqlProc.In("@user", SqlDbType.Int, unchecked((int)userId)));
        cmd.Parameters.Add(SqlProc.In("@group", SqlDbType.TinyInt, enter ? groupId : null));
        cmd.Parameters.Add(SqlProc.In("@channel", SqlDbType.TinyInt, enter ? channel : null));
        cmd.Parameters.Add(SqlProc.In("@char", SqlDbType.Int, enter ? unchecked((int)charId) : null));
        cmd.Parameters.Add(SqlProc.In("@seconds", SqlDbType.Int, (int)validity.TotalSeconds));
        await cmd.ExecuteNonQueryAsync(ct);
        return token;
    }

    /// <summary>Revokes every live token of an account; returns how many.</summary>
    public async Task<int> RevokeAsync(uint userId, CancellationToken ct = default)
    {
        await using var c = await OpenAsync(ct);
        await using var cmd = new SqlCommand(
            "UPDATE dbo.TSSOTOKEN SET dRevoked = SYSUTCDATETIME() WHERE dwUserID = @user AND dRevoked IS NULL AND dExpires > SYSUTCDATETIME()", c);
        cmd.Parameters.Add(SqlProc.In("@user", SqlDbType.Int, unchecked((int)userId)));
        return await cmd.ExecuteNonQueryAsync(ct);
    }

    /// <summary>The id of an account, or null.</summary>
    public async Task<uint?> FindAccountAsync(string userName, CancellationToken ct = default)
    {
        await using var c = await OpenAsync(ct);
        await using var cmd = new SqlCommand("SELECT TOP 1 dwUserID FROM dbo.TACCOUNT_PW WHERE szUserID = @name", c);
        cmd.Parameters.Add(SqlProc.In("@name", SqlDbType.VarChar, userName, Protocol.Proto.MaxName));
        return await cmd.ExecuteScalarAsync(ct) is int id ? unchecked((uint)id) : null;
    }

    private async Task<SqlConnection> OpenAsync(CancellationToken ct)
    {
        var c = new SqlConnection(_cs);
        await c.OpenAsync(ct).ConfigureAwait(false);
        return c;
    }
}
