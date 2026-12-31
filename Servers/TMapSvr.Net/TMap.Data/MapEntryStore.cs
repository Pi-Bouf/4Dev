using System.Data;
using Microsoft.Data.SqlClient;

namespace TMap.Data;

/// <summary>What a client claims when it connects to the map (<c>CS_CONNECT_REQ</c>).</summary>
public readonly record struct MapEntry(uint UserId, uint CharId, uint Key, byte GroupId, byte Channel, string Ip, ushort Port);

public interface IMapEntryStore
{
    /// <summary>True when the login key is the account's current one and the character belongs to that account.</summary>
    Task<bool> EnterAsync(MapEntry entry);
}

public sealed partial class GameDatabase : IMapEntryStore
{
    /// <summary>C++ <c>CSPEnterServer</c>: <c>TEnterServer</c> checks the key against the login's <c>TCURRENTUSER</c> row, then records where
    /// the account plays. It never looks at who owns the character, so that is checked first.</summary>
    public async Task<bool> EnterAsync(MapEntry entry)
    {
        await using var c = await OpenAsync(default);
        await using (var owner = new SqlCommand(
            "SELECT 1 FROM TCHARTABLE WHERE dwCharID = @char AND dwUserID = @user AND bDelete = 0", c))
        {
            owner.Parameters.Add(SqlProc.In("@char", SqlDbType.Int, unchecked((int)entry.CharId)));
            owner.Parameters.Add(SqlProc.In("@user", SqlDbType.Int, unchecked((int)entry.UserId)));
            if (await owner.ExecuteScalarAsync() is null) return false;
        }

        var ret = SqlProc.Ret();
        await SqlProc.ExecAsync(c, "TEnterServer", ret, new[]
        {
            SqlProc.In("@dwKEY", SqlDbType.Int, unchecked((int)entry.Key)),
            SqlProc.In("@dwUserID", SqlDbType.Int, unchecked((int)entry.UserId)),
            SqlProc.In("@dwCharID", SqlDbType.Int, unchecked((int)entry.CharId)),
            SqlProc.In("@bGroupID", SqlDbType.TinyInt, entry.GroupId),
            SqlProc.In("@bChannel", SqlDbType.TinyInt, entry.Channel),
            SqlProc.In("@szIPAddr", SqlDbType.VarChar, entry.Ip, 50),
            SqlProc.In("@wPort", SqlDbType.SmallInt, unchecked((short)entry.Port)),
        }, default);
        return ret.Value is int and 0;
    }
}
