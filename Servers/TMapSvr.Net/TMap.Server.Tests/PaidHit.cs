using TMap.Protocol;
using TMap.Server.Map;

namespace TMap.Server.Tests;

internal static class PaidHit
{
    /// <summary>Sends a player's hit (<c>CS_DEFEND_REQ</c> / <c>CS_FINISHSKILL_ACK</c>) as if its skill had just been cast: the map
    /// refuses a hit without its cast (PaidCastTests). For the tests about what the hit does, not about the cast.</summary>
    public static Task HitAsync(this MapService service, ClientSession s, byte[] packet)
    {
        var r = new PacketReader(packet);
        var targets = new List<(uint, byte)>();
        ushort skill = 0;
        if (r.Id == Msg.CS_DEFEND_REQ)
        {
            r.ReadUInt32(); r.ReadUInt32();
            uint target = r.ReadUInt32();
            r.ReadByte();
            targets.Add((target, r.ReadByte()));
            Skip(2 + 4 + 4 + 1 + 2 + 1 + 4 * 4 + 2 + 2 + 1 + 1 + 1 + 1 + 1 + 2 + 1);
            skill = r.ReadUInt16();
        }
        else if (r.Id == Msg.CS_FINISHSKILL_ACK)
        {
            Skip(4 + 4 + 1 + 12);
            skill = r.ReadUInt16();
            Skip(4 + 4 + 2);
            for (int n = r.ReadByte(); n > 0; n--) targets.Add((r.ReadUInt32(), r.ReadByte()));
        }
        if (targets.Count > 0) service.PayCast(s, skill, targets);
        return service.DispatchClientAsync(s, packet);

        void Skip(int bytes) { for (; bytes > 0; bytes--) r.ReadByte(); }
    }
}
