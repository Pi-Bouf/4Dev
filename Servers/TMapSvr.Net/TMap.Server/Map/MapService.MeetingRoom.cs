using TMap.Data;
using TMap.Protocol;

namespace TMap.Server.Map;

/// <summary>
/// Meeting rooms, batch S7f (C++ CSHandler.cpp:5948–6162 and 17308, SSHandler.cpp:18844–18915, TMapSvr.cpp:6320 and 11785–11863,
/// SSSender.cpp:834 / 990, CSSender.cpp:6012).
/// <list type="bullet">
/// <item><b>Taking a room</b>: a conference portal's destination with a <c>PCT_MEETING</c> condition (the five small rooms, maps
/// 1101–1105, for an entry ticket) is free while its condition holds 0; going through it makes the player the room's chief (its id
/// in the condition) for an hour. A taken room is refused (<c>TPR_USED</c>).</item>
/// <item><b>Inviting</b> (<c>CS_MEETINGROOM_REQ</c> type 0, the chief only — else <c>MTR_NOTCHIEF</c>): the world finds the player at
/// the conference hall and asks it (<c>MW_MEETINGROOM_REQ</c>); one that is busy (blocked, tutorial, duel, store, trade) answers
/// <c>MTR_BUSY</c> by itself. The answer (type 1) goes back through the world, which moves an accepting player into the room.</item>
/// <item><b>Closing</b>: when the chief leaves the room (a teleport, logging out, a call to battle) or its hour is over, everyone in
/// it is sent to the hall (spawn 15500) and the room is free again.</item>
/// <item>A player saved inside a small room is saved at the hall; every meeting room (the large one too) is a peace zone; no
/// member recall from a small room.</item>
/// </list>
/// <para><b>C++ bugs fixed:</b> closing the room by force (logging out, the call to battle) moved everyone on the chief's map out,
/// even when the chief was not in the room any more — only a small room is emptied now; the chief leaving through a teleport was
/// itself teleported out again in the middle of its own teleport — it is left alone; the hour's check closed one room per tick at
/// most — every room past its hour closes; the world moved any player answering "yes" into a taken room, invited or not (it now
/// keeps the pending invites, WorldService.Minigame.cs).</para>
/// </summary>
public sealed partial class MapService
{
    private const ushort MeetingMapId = 1100, MeetingRoomOutPos = 15500;                       // MEETING_MAPID, MEETINGROOM_OUTPOS
    private const int MeetingSRoomCount = 5;                                                     // MEETING_SROOM_COUNT
    private const byte MtrSuccess = 0, MtrBusy = 2, MtrNotChief = 4;                            // MEETING_RESULT
    private const long MeetingRoomSeconds = 3600;

    /// <summary>C++ <c>m_mapMeetingRoomTime</c>: each chief, and when it took its room (unix time).</summary>
    private readonly Dictionary<uint, long> _meetingRoomTime = new();

    /// <summary>C++ <c>IsMeetingRoom</c>: the hall and the small rooms, or only the small rooms.</summary>
    private static bool IsMeetingRoom(ushort mapId, bool small)
        => mapId is >= MeetingMapId and <= MeetingMapId + MeetingSRoomCount && !(small && mapId == MeetingMapId);

    /// <summary>The room the player is chief of: the destination it last came through (<c>m_dwLastDestination</c>) and the
    /// <c>PCT_MEETING</c> slot holding its id.</summary>
    private (PortalDestination Dest, int Slot)? ChiefRoomOf(Character ch)
    {
        uint last = ch.Persist.LastDestination;
        if (last == 0 || !_templates.Portals.TryGetValue((ushort)(last & 0xFFFF), out var portal)
            || !portal.Destinations.TryGetValue((ushort)(last >> 16), out var dest)) return null;
        for (int i = 0; i < dest.Conditions.Length; i++)
            if (dest.Conditions[i].Type == PctMeeting && dest.Conditions[i].Id == ch.CharId) return (dest, i);
        return null;
    }

    /// <summary>C++ <c>IsChiefMeetingRoom</c>.</summary>
    private bool IsChiefMeetingRoom(Character ch) => IsMeetingRoom(ch.MapId, small: true) && ChiefRoomOf(ch) is not null;

    /// <summary>C++ <c>OnCS_TELEPORT_REQ</c>, after the move: the room taken by its chief (and <c>SM_MEETINGROOM_REQ</c>'s clock).</summary>
    private void TakeMeetingRoom(Character ch, PortalDestination dest, int slot)
    {
        dest.Conditions[slot] = dest.Conditions[slot] with { Id = ch.CharId };
        _meetingRoomTime[ch.CharId] = UnixNow();
    }

    /// <summary>C++ <c>CheckMeetingRoom</c>: a chief leaving (or forced out of) its room frees it and sends everyone in it to the hall.
    /// <paramref name="moveChief"/>: the chief goes too (its hour is over) — otherwise it is already leaving.</summary>
    private void CheckMeetingRoom(ClientSession s, Character ch, bool force, bool moveChief = false)
    {
        if (ch.Persist.LastDestination == 0) return;
        bool inRoom = IsMeetingRoom(ch.MapId, small: true);
        if (!force && !inRoom) return;
        if (ChiefRoomOf(ch) is not var (dest, slot)) return;

        dest.Conditions[slot] = dest.Conditions[slot] with { Id = 0 };
        _meetingRoomTime.Remove(ch.CharId);
        if (!inRoom) return;
        foreach (var o in _state.AllInGame().ToList())
            if (o.Char is { } other && other.MapId == ch.MapId && o.Channel == s.Channel && (moveChief || !ReferenceEquals(o, s)))
                Teleport(o, other, MeetingRoomOutPos);
    }

    /// <summary>C++ <c>SM_MEETINGROOM_ACK</c> from the timer (TMapSvr.cpp:6320): a room taken for an hour is closed.</summary>
    private void MeetingRoomTick()
    {
        foreach (var (chiefId, since) in _meetingRoomTime.ToList())
        {
            if (UnixNow() - since <= MeetingRoomSeconds) continue;
            _meetingRoomTime.Remove(chiefId);
            if (_state.FindByChar(chiefId) is { Char: { } chief } s) CheckMeetingRoom(s, chief, force: false, moveChief: true);
        }
    }

    /// <summary>A player saved inside a small room is saved at the hall (SSSender.cpp:834 / 990).</summary>
    private CharSaveData MeetingRoomSavePlace(Character ch, CharSaveData data)
        => IsMeetingRoom(ch.MapId, small: true) && _templates.SpawnPositions.TryGetValue(MeetingRoomOutPos, out var hall)
            ? data with { MapId = hall.MapId, PosX = hall.PosX, PosY = hall.PosY, PosZ = hall.PosZ, LastDestination = 0 }
            : data;

    /// <summary>C++ <c>OnCS_MEETINGROOM_REQ</c>: an invite (type 0, the chief only) or an answer (type 1), through the world.</summary>
    private void OnCS_MEETINGROOM_REQ(ClientSession s, PacketReader r)
    {
        byte type = r.ReadByte(), value = r.ReadByte();
        string name = r.ReadString();
        if (s.State != EnterState.InGame || !s.IsMain || s.Char is not { } ch) return;
        if (type == 0 && !IsChiefMeetingRoom(ch)) { SendCS_MEETINGROOM_ACK(s, type, MtrNotChief, name); return; }
        SendMW_MEETINGROOM_ACK(ch.CharId, s.Key, type, value, name);
    }

    /// <summary>C++ <c>OnMW_MEETINGROOM_REQ</c>: the world's invite or answer for a player here — a busy one refuses an invite at once.</summary>
    private void OnMW_MEETINGROOM_REQ(PacketReader r)
    {
        uint charId = r.ReadUInt32(), key = r.ReadUInt32();
        byte type = r.ReadByte(), result = r.ReadByte();
        string name = r.ReadString();
        if (FindPlayer(charId, key) is not { Char: { } ch } s) return;
        if (result == MtrSuccess && type == 0
            && (IsActionBlock(ch) || IsTutorial(ch) || ch.DuelId != 0 || s.Store.IsOpen || s.Deal.Status >= DealStart))
        {
            SendMW_MEETINGROOM_ACK(charId, key, 1, MtrBusy, name);
            return;
        }
        SendCS_MEETINGROOM_ACK(s, type, result, name);
    }

    private void SendMW_MEETINGROOM_ACK(uint charId, uint key, byte type, byte value, string name)
    {
        var w = new PacketWriter(Msg.MW_MEETINGROOM_ACK);
        w.WriteUInt32(charId); w.WriteUInt32(key); w.WriteByte(type); w.WriteByte(value); w.WriteString(name);
        _world.Send(w);
    }

    private static void SendCS_MEETINGROOM_ACK(ClientSession s, byte type, byte result, string name)
    {
        var w = new PacketWriter(Msg.CS_MEETINGROOM_ACK);
        w.WriteByte(type); w.WriteByte(result); w.WriteString(name);
        s.Send(w);
    }
}
