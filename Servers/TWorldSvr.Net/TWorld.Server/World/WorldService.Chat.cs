using TWorld.Protocol;

namespace TWorld.Server.World;

/// <summary>
/// Chat through the world, batch S8a (C++ <c>OnMW_CHAT_ACK</c> SSHandler.cpp:5248, <c>SendMW_CHAT_REQ</c>): a line a map could not
/// deliver itself goes to each listener's map (<c>MW_CHAT_REQ</c>), which checks the kingdom again.
/// <list type="bullet">
/// <item><b>Tactics</b>: the guild's members and its mercenaries; <b>guild</b>: its members; <b>corps</b> (<c>CHAT_FORCE</c>): every
/// member of every party of the speaker's corps; <b>party</b>: its members.</item>
/// <item><b>Map / world / show</b>: every map, which shows it to all its players who may hear it.</item>
/// <item><b>Whisper</b>: to the target (by id, then by name) when both are on the same side at war (or one is of the peace
/// kingdom), and the speaker gets its echo under the target's name; to the operator's name: every online operator of the speaker's
/// kingdom, the speaker's echo under that name — or, with none online, a "logged out" line from the operator.</item>
/// </list>
/// <para><b>C++ bug fixed:</b> this world used to send the map's packet back to every map unchanged, so no party, guild, corps,
/// map, world line or whisper to another map ever reached anyone.</para>
/// </summary>
public sealed partial class WorldService
{
    private const byte ChatWhisper = 0, ChatMap = 2, ChatWorld = 3, ChatParty = 4, ChatGuild = 5, ChatForce = 6, ChatOperator = 7,
        ChatTactics = 8, ChatShow = 9;

    private void OnMW_CHAT_ACK(ServerSession session, PacketReader r)
    {
        byte channel = r.ReadByte();
        uint senderId = r.ReadUInt32(), senderKey = r.ReadUInt32();
        string senderName = r.ReadString();
        byte type = r.ReadByte(), group = r.ReadByte();
        uint target = r.ReadUInt32();
        string name = r.ReadString(), talk = r.ReadString();

        if (!_state.Characters.TryGetValue(senderId, out var sd)) return;

        byte[] Line(uint charId, uint key, uint from, string fromName, byte lineType, string text)
        {
            var w = new PacketWriter(Msg.MW_CHAT_REQ);
            w.WriteUInt32(charId); w.WriteUInt32(key); w.WriteByte(channel); w.WriteUInt32(from); w.WriteString(fromName);
            w.WriteByte(sd.Country); w.WriteByte(sd.AidCountry); w.WriteByte(lineType); w.WriteByte(group); w.WriteUInt32(target);
            w.WriteString(text);
            return w.ToArray();
        }
        void To(Character? ch)
        {
            if (ch is not null) _state.FindMapSvr(ch.MainId)?.Send(Line(ch.CharId, ch.Key, senderId, senderName, type, talk));
        }

        switch (group)
        {
            case ChatTactics:
                if (_state.FindGuild(target) is not { } tg) return;
                foreach (var m in tg.Members.Values) To(m.OnlineChar);
                foreach (var t in tg.Tactics.Values) To(t.OnlineChar);
                break;
            case ChatGuild:
                if (_state.FindGuild(target) is not { } g) return;
                foreach (var m in g.Members.Values) To(m.OnlineChar);
                break;
            case ChatShow: case ChatMap: case ChatWorld:
                BroadcastServers(Line(0, 0, senderId, senderName, type, talk));
                break;
            case ChatForce:
                if (_state.FindChar(senderId, senderKey)?.Party is { CorpsId: not 0 } own && _state.FindCorps(own.CorpsId) is { } corps)
                    foreach (var p in corps.Parties.Values)
                        foreach (var m in p.Members) To(m);
                break;
            case ChatParty:
                if (_state.FindParty((ushort)target) is { } party)
                    foreach (var m in party.Members) To(m);
                break;
            case ChatWhisper:
                Whisper(session, sd, senderKey, type, name, talk, target, Line);
                break;
        }
    }

    private void Whisper(ServerSession session, Character sd, uint senderKey, byte type, string name, string talk, uint target,
        Func<uint, uint, uint, string, byte, string, byte[]> line)
    {
        if (name == _state.GetSvrMsg((uint)SvrMsg.NameOperator))
        {
            int count = 0;
            foreach (uint id in _state.Operators)
                if (_state.Characters.TryGetValue(id, out var op) && op.Country == sd.Country
                    && _state.FindMapSvr(op.MainId) is { } con)
                {
                    con.Send(line(op.CharId, op.Key, sd.CharId, sd.Name, type, talk));
                    count++;
                }
            uint from = sd.CharId;
            if (count == 0)
            {
                talk = BuildNetString("", _state.GetSvrMsg((uint)SvrMsg.CharLogout));
                type = ChatOperator;
                from = 0;
            }
            session.Send(line(sd.CharId, senderKey, from, name, type, talk));
            return;
        }

        bool Refused(Character to) => GetWarCountry(sd) != GetWarCountry(to)
            && sd.Country != (byte)Contry.Peace && to.Country != (byte)Contry.Peace;
        bool Deliver(Character to)
        {
            if (_state.FindMapSvr(to.MainId) is not { } con) return false;
            con.Send(line(to.CharId, to.Key, sd.CharId, sd.Name, type, talk));
            session.Send(line(sd.CharId, senderKey, sd.CharId, to.Name, type, talk));
            return true;
        }

        if (_state.Characters.TryGetValue(target, out var byId))
        {
            if (Refused(byId)) return;
            if (Deliver(byId)) return;
        }
        if (_state.CharactersByName.TryGetValue(name, out var byName))
        {
            if (Refused(byName)) return;
            Deliver(byName);
        }
    }
}
