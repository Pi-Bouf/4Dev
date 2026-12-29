using System.Globalization;
using Microsoft.Extensions.Logging;
using TMap.Protocol;

namespace TMap.Server.Map;

/// <summary>
/// Chat, batch S8a (C++ <c>OnCS_CHAT_REQ</c> CSHandler.cpp:5206, <c>OnMW_CHAT_REQ</c> SSHandler.cpp:9620,
/// <c>CTPlayer::CanTalk</c> / <c>CheckChat</c> TPlayer.cpp:6294 / 6336).
/// <list type="bullet">
/// <item><b>Near</b>: everyone in view who may hear the speaker (<see cref="CanTalk"/>; anyone in a meeting room).</item>
/// <item><b>Whisper</b>: straight to a player on this map (by id, then by name) the speaker may talk to, else through the world.</item>
/// <item><b>Party / guild / tactics / corps / map / world / show</b>: through the world (<c>MW_CHAT_ACK</c>), which sends it back to
/// each listener's map (<c>MW_CHAT_REQ</c>); the listener's map checks <see cref="CanTalk"/> again.</item>
/// <item>An operator's line is shown as an operator's (<c>CHAT_OPERATOR</c>); a forged sender name is chat-banned (30000 minutes);
/// a shown item must carry the speaker's name and its length; anyone else typing too much or at a steady beat (a bot) is
/// chat-banned for 5 minutes (<see cref="CheckChat"/>).</item>
/// </list>
/// <para><b>Not ported:</b> the <c>localservicetest</c> hook (a character of that name chatting mailed itself the server's
/// <c>globalvar</c>, a back door; the variable is never set).</para>
/// <para><b>C++ bug fixed:</b> <c>strTalk.Left(1024)</c> threw its result away — a line is cut at 1024 characters.</para>
/// </summary>
public sealed partial class MapService
{
    private const int MaxChatLen = 1024;
    private const ushort ChatBanForgedMinutes = 30000, ChatBanFloodMinutes = 5;
    private const int ChatFloodWindowMs = 10000, ChatFloodMaxSize = 100, ChatBeatToleranceMs = 1000, ChatBeatMaxLines = 8;

    /// <summary>The ms clock <see cref="CheckChat"/> reads (C++ <c>GetTickCount</c>); tests set it.</summary>
    public Func<long> TickMs { get; set; } = () => Environment.TickCount64;

    private void OnCS_CHAT_REQ(ClientSession s, PacketReader r)
    {
        if (s.State != EnterState.InGame || !s.IsMain || s.Char is not { } ch) return;

        string sender = r.ReadString();
        var group = (ChatGroup)r.ReadByte();
        uint target = r.ReadUInt32();
        string name = r.ReadString();
        string talk = r.ReadString();

        if (group is ChatGroup.World or ChatGroup.Operator) return;                               // clients may not originate these
        if (talk.Length > MaxChatLen) talk = talk[..MaxChatLen];
        var type = IsOperator(ch.CharId) ? ChatGroup.Operator : group;

        if (!string.Equals(sender, ch.Name, StringComparison.Ordinal))
        {
            _log.LogWarning("Chat sender forged by char {Char} ('{Sender}' != '{Name}').", s.CharId, sender, ch.Name);
            SendMW_CHATBAN(ch.Name, ChatBanForgedMinutes);
            return;
        }
        if (group == ChatGroup.Show)
        {
            if (!talk.Contains(ch.Name, StringComparison.Ordinal) || target != (uint)talk.Length) return;
        }
        else CheckChat(s, ch, talk);
        if (ChatBanned(s, ch)) return;                                                          // MapService.Gm.cs

        switch (group)
        {
            case ChatGroup.Near:
            {
                bool inMeeting = IsMeetingRoom(ch.MapId, small: false);
                var msg = BuildCS_CHAT_ACK(group, s.CharId, ch.Name, talk);
                foreach (var o in _state.InView(s))
                    if (o.Char is { } other && (inMeeting || CanTalk(ch, group, other.Country, other.AidCountry)))
                        SendChat(o, msg, s.CharId);
                return;
            }
            case ChatGroup.Whisper:
            {
                var to = _state.FindByChar(target) is { Char: { } byId } t1 && CanTalk(ch, group, byId.Country, byId.AidCountry) ? t1 : null;
                to ??= FindByName(name) is { Char: { } byName } t2 && CanTalk(ch, group, byName.Country, byName.AidCountry) ? t2 : null;
                if (to is not null)
                {
                    SendChat(to, BuildCS_CHAT_ACK(type, s.CharId, ch.Name, talk), s.CharId);
                    s.Send(BuildCS_CHAT_ACK(group, s.CharId, to.Char!.Name, talk));                // the speaker sees whom it whispered to
                    return;
                }
                break;
            }
            case ChatGroup.Party: target = ch.GetPartyId(); break;
            case ChatGroup.Guild: target = ch.GuildId; break;
            case ChatGroup.Tactics: target = ch.TacticsId != 0 ? ch.TacticsId : ch.GuildId; break;   // C++ GetGuild
        }
        SendMW_CHAT_ACK(s, (byte)type, (byte)group, target, name, talk);
    }

    /// <summary>C++ <c>CTPlayer::CanTalk</c>: may <paramref name="ch"/> and someone of <paramref name="country"/> /
    /// <paramref name="aidCountry"/> talk? The peace kingdom and the neutrals talk to anyone; party, guild, tactics and corps lines
    /// always pass; the rest need the same side at war — or, near, a Broa on the Broa unit (map unit 3).</summary>
    private static bool CanTalk(Character ch, ChatGroup group, byte country, byte aidCountry)
    {
        if (ch.Country == TcontryPeace || country == TcontryPeace || country == TcontryN) return true;
        switch (group)
        {
            case ChatGroup.Near:
                if ((ch.Country == TcontryB || country == TcontryB)
                    && (int)ch.PosX / UnitSize == 3 && (int)ch.PosZ / UnitSize == 0) return true;   // MAKEWORD(x unit, z unit) == 3
                return WarCountryOf(ch) == GetAttackCountry(country, aidCountry);
            case ChatGroup.Whisper: case ChatGroup.Show: case ChatGroup.Map: case ChatGroup.World:
                return WarCountryOf(ch) == GetAttackCountry(country, aidCountry);
            case ChatGroup.Tactics: case ChatGroup.Force: case ChatGroup.Guild: case ChatGroup.Party:
                return true;
        }
        return false;
    }

    /// <summary>C++ <c>CTPlayer::CheckChat</c>: more than 100 characters within 10 s, or more than eight lines at a steady beat
    /// (each gap within a second of the one before), and the speaker is chat-banned for 5 minutes. The line itself still goes out,
    /// as in the C++ (its answer is not read).</summary>
    private void CheckChat(ClientSession s, Character ch, string talk)
    {
        var log = s.ChatLog;
        uint.TryParse(HexPrefix(talk), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out uint code);
        int size = (ushort)code;                                                                 // LOWORD of the net string's header
        long tick = TickMs();

        if (log.Recent != 0 && tick - log.Recent < ChatFloodWindowMs)
        {
            log.Size += size;
            if (log.Size > ChatFloodMaxSize)
            {
                SendMW_CHATBAN(ch.Name, ChatBanFloodMinutes);
                log.Recent = tick; log.Size = 0;
                return;
            }
        }
        else { log.Recent = tick; log.Size = 0; }

        log.Lines.Add(tick);
        long interval = 0;
        for (int i = 0; i < log.Lines.Count - 1; i++)
        {
            long gap = log.Lines[i + 1] - log.Lines[i];
            if (interval == 0) interval = gap;
            else if (Math.Abs(interval - gap) > ChatBeatToleranceMs) { log.Lines.Clear(); break; }
            else interval = gap;
        }
        if (log.Lines.Count > ChatBeatMaxLines)
        {
            SendMW_CHATBAN(ch.Name, ChatBanFloodMinutes);
            log.Lines.Clear();
        }
    }

    /// <summary>The leading hex digits of the first 8 characters (C++ <c>sscanf(strTalk.Left(8), "%X")</c>).</summary>
    private static string HexPrefix(string talk)
    {
        int n = 0;
        while (n < talk.Length && n < 8 && Uri.IsHexDigit(talk[n])) n++;
        return talk[..n];
    }

    /// <summary>C++ <c>SendMW_CHATBAN_ACK(name, minutes, 0, 0)</c>: the map's own ban, no operator to answer.</summary>
    private void SendMW_CHATBAN(string name, ushort minutes)
    {
        if (!_worldReady) return;
        var w = new PacketWriter(Msg.MW_CHATBAN_ACK);
        w.WriteString(name); w.WriteUInt16(minutes); w.WriteUInt32(0); w.WriteUInt32(0);
        _world.Send(w);
    }

    /// <summary>C++ <c>SendCS_CHAT_ACK</c>: nothing reaches a player who blocks the sender's chat (MapService.Social.cs).</summary>
    private static void SendChat(ClientSession to, byte[] msg, uint senderId)
    {
        if (to.Char is not { } ch || CheckProtected(ch, senderId, ProtectedChat)) to.Send(msg);
    }

    private static byte[] BuildCS_CHAT_ACK(ChatGroup group, uint senderId, string name, string talk)
    {
        var w = new PacketWriter(Msg.CS_CHAT_ACK);
        w.WriteByte((byte)group);
        w.WriteUInt32(senderId);
        w.WriteString(name);
        w.WriteString(talk);
        return w.ToArray();
    }

    private void SendMW_CHAT_ACK(ClientSession s, byte type, byte group, uint target, string name, string talk)
    {
        if (!_worldReady) return;
        var w = new PacketWriter(Msg.MW_CHAT_ACK);
        w.WriteByte(s.Channel);
        w.WriteUInt32(s.CharId);
        w.WriteUInt32(s.Key);
        w.WriteString(s.Char!.Name);
        w.WriteByte(type);
        w.WriteByte(group);
        w.WriteUInt32(target);
        w.WriteString(name);
        w.WriteString(talk);
        _world.Send(w);
    }

    /// <summary>C++ <c>OnMW_CHAT_REQ</c>: a line the world sends back — a map / world / show line to everyone here who may hear it,
    /// any other to its one listener (who sees its own echo under the chat's group, others under the speaker's type).</summary>
    private void OnMW_CHAT_REQ(PacketReader r)
    {
        uint charId = r.ReadUInt32(), key = r.ReadUInt32();
        r.ReadByte();                                                                            // bChannel
        uint senderId = r.ReadUInt32();
        string senderName = r.ReadString();
        byte country = r.ReadByte(), aidCountry = r.ReadByte();
        var type = (ChatGroup)r.ReadByte();
        var group = (ChatGroup)r.ReadByte();
        r.ReadUInt32();                                                                          // dwTarget
        string talk = r.ReadString();

        switch (group)
        {
            case ChatGroup.Show: case ChatGroup.Map: case ChatGroup.World:
            {
                var msg = BuildCS_CHAT_ACK(type, senderId, senderName, talk);
                foreach (var o in _state.AllInGame())
                    if (o.IsMain && o.Char is { } ch && CanTalk(ch, group, country, aidCountry)) SendChat(o, msg, senderId);
                break;
            }
            case ChatGroup.Tactics: case ChatGroup.Force: case ChatGroup.Guild: case ChatGroup.Party: case ChatGroup.Whisper:
                if (FindPlayer(charId, key) is { IsMain: true, Char: { } to } s && CanTalk(to, group, country, aidCountry))
                    SendChat(s, BuildCS_CHAT_ACK(charId == senderId ? group : type, senderId, senderName, talk), senderId);
                break;
        }
    }

    private ClientSession? FindByName(string name)
    {
        foreach (var s in _state.AllInGame())
            if (string.Equals(s.Char!.Name, name, StringComparison.OrdinalIgnoreCase))   // the C++ upper-cases both sides (m_mapPLAYERNAME)
                return s;
        return null;
    }
}

/// <summary>C++ <c>m_chatlog</c> / <c>m_vChatLog</c>: what <c>CheckChat</c> remembers of a player's recent lines.</summary>
public sealed class ChatFlood
{
    public long Recent { get; set; }
    public int Size { get; set; }
    public List<long> Lines { get; } = new();
}
