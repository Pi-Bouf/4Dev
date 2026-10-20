using TLogin.Protocol;

namespace TBot;

/// <summary>
/// <c>--Bot:Scenario=meetingroom</c>: the small conference rooms. A and B stand in the conference hall (map 0, by NPC 26179); A has
/// an entry ticket. A goes through the first room's portal (map 1101) and is its chief; B is refused the taken room. A invites B,
/// B accepts and is moved into the room by the world. A leaves for the hall: the room is closed and B is sent to the hall too, and
/// the room is free again (B is no longer refused). Positions, the ticket and the last portal are put back. No server restart.
/// </summary>
public static partial class Scenarios
{
    private const ushort CS_MEETINGROOM_REQ = M + 0x024E, CS_MEETINGROOM_ACK = M + 0x024F;
    private const ushort ConferenceNpc = 26179, ConferenceRoom = 16501, ConferenceHall = 15500, RoomTicket = 9868, RoomMap = 1101;
    private const long RoomTicketDlId = 7_700_000_001;
    private const byte RoomTicketSlot = 47;

    private static async Task<int> RunMeetingRoomAsync(BotConfig cfg)
    {
        var db = new GameDb(cfg.GameConnectionString);
        uint idA = await FirstChar(db, cfg.Account), idB = await FirstChar(db, cfg.Account2);
        const string Cols = "SELECT wMapID, fPosX, fPosY, fPosZ, wLastSpawnID, dwLastDestination FROM TCHARTABLE WHERE dwCharID=@p0";
        var savedA = await db.RowAsync(Cols, (int)idA);
        var savedB = await db.RowAsync(Cols, (int)idB);
        try
        {
            await db.ExecAsync("DELETE FROM TITEMTABLE WHERE dlID=@p0 OR (bOwnerType=0 AND dwOwnerID=@p1 AND bStorageType=0 AND dwStorageID=255 AND bItemID=@p2)",
                RoomTicketDlId, (int)idA, (int)RoomTicketSlot);
            await db.ExecAsync(@"INSERT INTO TITEMTABLE (dlID, bStorageType, dwStorageID, bOwnerType, dwOwnerID, bItemID, wItemID, bLevel,
                bCount, bGLevel, dwDuraMax, dwDuraCur, bRefineCur, dEndTime, bGradeEffect, bMagic1, bMagic2, bMagic3, bMagic4, bMagic5,
                bMagic6, wValue1, wValue2, wValue3, wValue4, wValue5, wValue6, dwTime1, dwTime2, dwTime3, dwTime4, dwTime5, dwTime6,
                bGem, wMoggItemID)
                VALUES (@p0, 0, 255, 0, @p1, @p2, @p3, 0, 1, 0, 0, 0, 0, '1900-01-01', 0, 0,0,0,0,0,0, 0,0,0,0,0,0, 0,0,0,0,0,0, 0, 0)",
                RoomTicketDlId, (int)idA, (int)RoomTicketSlot, (int)RoomTicket);
            await db.ExecAsync("UPDATE TCHARTABLE SET wMapID=0, fPosX=@p1, fPosY=141.2, fPosZ=495 WHERE dwCharID=@p0", (int)idA, 3236);
            await db.ExecAsync("UPDATE TCHARTABLE SET wMapID=0, fPosX=@p1, fPosY=141.2, fPosZ=495 WHERE dwCharID=@p0", (int)idB, 3234);
            MeetingRoom(cfg);
        }
        finally
        {
            await Task.Delay(2500);
            await db.ExecAsync("DELETE FROM TITEMTABLE WHERE dlID=@p0", RoomTicketDlId);
            foreach (var (id, s) in new[] { (idA, savedA), (idB, savedB) })
                if (s is not null)
                    await db.ExecAsync("UPDATE TCHARTABLE SET wMapID=@p1, fPosX=@p2, fPosY=@p3, fPosZ=@p4, wLastSpawnID=@p5, dwLastDestination=@p6 WHERE dwCharID=@p0",
                        (int)id, s[0], s[1], s[2], s[3], s[4], s[5]);
            Console.WriteLine($"[{DateTime.Now:HH:mm:ss}] positions, the ticket and the last portal put back");
        }
        return PrintResults();
    }

    /// <summary>A teleport through the world, to its end: the client loads the map, is let in again and is ready. The map reached.</summary>
    private static ushort? Arrive(Bot bot)
    {
        var tp = bot.TryWait(CS_TELEPORT_ACK, p => p.ReadByte() == 0, 8000);
        if (tp is null) return null;
        ushort map = Read(tp, r => { r.ReadByte(); r.ReadUInt32(); r.ReadByte(); r.ReadUInt32(); ushort m = r.ReadUInt16(); r.ReadFloat(); r.ReadFloat(); r.ReadFloat(); return m; });
        var con = bot.TryWait(GameMsg.CS_CONNECT_ACK, timeoutMs: 8000);
        if (con is null) return null;
        bot.Send(GamePackets.BuildConReady());
        Thread.Sleep(500);
        return map;
    }

    private static void MeetingRoom(BotConfig cfg)
    {
        using var a = new Bot(Clone(cfg, cfg.Account, "[A]"));
        using var b = new Bot(Clone(cfg, cfg.Account2, "[B]"));
        a.Enter(); b.Enter();
        Thread.Sleep(1500);
        string nameA = a.Spawn.Name, nameB = b.Spawn.Name;
        PacketWriter Door() => Req(CS_TELEPORT_REQ, w => { w.WriteUInt16(ConferenceNpc); w.WriteUInt16(ConferenceRoom); });

        a.Send(Door());
        var inA = Arrive(a);
        Check("meeting room: A goes through the room's portal with a ticket (map 1101)", inA == RoomMap, $"map {inA}");

        b.Send(Door());
        var used = b.TryWait(CS_TELEPORT_ACK);
        Check("meeting room: the taken room is refused to B (TPR_USED)", used is not null && used.ReadByte() == 7, Describe(used));

        a.Send(Req(CS_MEETINGROOM_REQ, w => { w.WriteByte(0); w.WriteByte(0); w.WriteString(nameB); }));
        var invite = b.TryWait(CS_MEETINGROOM_ACK);
        Check("meeting room: the chief's invite reaches B through the world", invite is not null
            && Read(invite, r => (r.ReadByte(), r.ReadByte(), r.ReadString())) == (0, 0, nameA), Describe(invite));

        b.Send(Req(CS_MEETINGROOM_REQ, w => { w.WriteByte(1); w.WriteByte(0); w.WriteString(nameA); }));
        var inB = Arrive(b);
        Check("meeting room: B accepts and is moved into the room", inB == RoomMap, $"map {inB}");

        a.Send(Req(CS_TELEPORT_REQ, w => { w.WriteUInt16(0); w.WriteUInt16(ConferenceHall); }));
        var outA = Arrive(a);
        var outB = Arrive(b);
        Check("meeting room: the chief leaves, and B is sent to the hall with it (room closed)", outA == 0 && outB == 0, $"A {outA}, B {outB}");

        b.Send(Door());
        var free = b.TryWait(CS_TELEPORT_ACK);
        Check("meeting room: the room is free again (B is not refused as used)", free is not null && free.ReadByte() != 7, Describe(free));

        foreach (var bot in new[] { a, b })
            Check($"byte check: every packet to {bot.Tag} decodes with a valid checksum", bot.BadPackets == 0, $"{bot.BadPackets} of {bot.Received.Count} corrupt");
    }
}
