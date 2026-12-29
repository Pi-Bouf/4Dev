using System.Data;
using Microsoft.Data.SqlClient;

namespace TMap.Data;

/// <summary>The account's security code row (<c>TGLOBAL_GSP.dbo.TSECURECODE</c>, C++ <c>CTBLSecureCode</c>). <c>LockUntil</c> is
/// the column <c>iLockTick</c>: the C++ kept a <c>GetTickCount</c> deadline there (meaningless once the server restarts); the
/// port keeps the unix time the lock ends.</summary>
public sealed record SecureCodeRow(string Code, bool Enabled, byte Tries, long LockUntil);

/// <summary>The security-code and cloak reads and writes the map makes (MapService.SecureCode.cs, MapService.Cloak.cs).</summary>
public interface ISecureStore
{
    /// <summary>C++ <c>CTBLSecureCode</c>: the account's code, null when it has none.</summary>
    Task<SecureCodeRow?> LoadSecureCodeAsync(uint userId);

    /// <summary><c>TSaveSecureCode</c> (C++ <c>CSPSaveSecureCode</c>): insert or update the account's code.</summary>
    Task SaveSecureCodeAsync(uint userId, SecureCodeRow row);

    /// <summary>C++ <c>CTBLCustomCloakTable</c>: the account's custom cloaks (id, unix time made).</summary>
    Task<List<(ushort Id, long Created)>> LoadCustomCloaksAsync(uint userId);
}

public sealed partial class GameDatabase : ISecureStore
{
    public async Task<SecureCodeRow?> LoadSecureCodeAsync(uint userId)
    {
        await using var c = await OpenAsync(default);
        await using var cmd = new SqlCommand(
            "SELECT strSecurityCode, bEnabled, bTries, iLockTick FROM TGLOBAL_GSP.dbo.TSECURECODE WHERE dwUserID = @u", c);
        cmd.Parameters.Add(SqlProc.In("@u", SqlDbType.Int, unchecked((int)userId)));
        await using var r = await cmd.ExecuteReaderAsync();
        if (!await r.ReadAsync()) return null;
        return new SecureCodeRow(r.GetStringSafe(0), r.GetIntSafe(1) != 0, (byte)Math.Clamp(r.GetIntSafe(2), 0, 255), r.GetIntSafe(3));
    }

    public async Task SaveSecureCodeAsync(uint userId, SecureCodeRow row)
    {
        await using var c = await OpenAsync(default);
        await SqlProc.ExecAsync(c, "TSaveSecureCode", null, new[]
        {
            SqlProc.In("@dwUserID", SqlDbType.Int, unchecked((int)userId)),
            SqlProc.In("@strCode", SqlDbType.VarChar, row.Code, 50),
            SqlProc.In("@bTries", SqlDbType.TinyInt, row.Tries),
            SqlProc.In("@bEnabled", SqlDbType.TinyInt, (byte)(row.Enabled ? 1 : 0)),
            SqlProc.In("@dwLockTick", SqlDbType.Int, (int)Math.Clamp(row.LockUntil, 0, int.MaxValue)),
        }, default);
    }

    public async Task<List<(ushort Id, long Created)>> LoadCustomCloaksAsync(uint userId)
    {
        await using var c = await OpenAsync(default);
        await using var cmd = new SqlCommand("SELECT wID, dDateCreate FROM TCUSTOMCLOAKTABLE WHERE dwUserID = @u", c);
        cmd.Parameters.Add(SqlProc.In("@u", SqlDbType.Int, unchecked((int)userId)));
        await using var r = await cmd.ExecuteReaderAsync();
        var list = new List<(ushort, long)>();
        while (await r.ReadAsync()) list.Add((r.GetUShortSafe(0), ToTime64(r, 1)));
        return list;
    }
}
