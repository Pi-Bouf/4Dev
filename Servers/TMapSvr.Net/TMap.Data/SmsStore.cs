using System.Data;

namespace TMap.Data;

/// <summary>The SMS letters the map queues (MapService.MiscLeftovers.cs).</summary>
public interface ISmsStore
{
    /// <summary><c>TSaveSMS</c> (C++ <c>CSPSaveSMS</c>): a message for a character (type 1) or the sender's guild, queued in
    /// <c>TGLOBAL_GSP.TSMSTABLE</c> for the SMS gateway. 0 done, else <c>SMS_RESULT</c> (4 no such target). Null when the call failed.</summary>
    Task<int?> SaveSmsAsync(byte world, byte type, uint senderId, uint guildId, string target, string message);
}

public sealed partial class GameDatabase : ISmsStore
{
    public async Task<int?> SaveSmsAsync(byte world, byte type, uint senderId, uint guildId, string target, string message)
    {
        try
        {
            await using var c = await OpenAsync(default);
            var ret = SqlProc.Ret();
            await SqlProc.ExecAsync(c, "TSaveSMS", ret, new[]
            {
                SqlProc.In("@bWorld", SqlDbType.TinyInt, world),
                SqlProc.In("@bType", SqlDbType.TinyInt, type),
                SqlProc.In("@dwSenderID", SqlDbType.Int, unchecked((int)senderId)),
                SqlProc.In("@dwGuildID", SqlDbType.Int, unchecked((int)guildId)),
                SqlProc.In("@szTarget", SqlDbType.VarChar, target, 50),
                SqlProc.In("@szMessage", SqlDbType.VarChar, message, 80),
            }, default);
            return ret.AsInt();
        }
        catch { return null; }
    }
}
