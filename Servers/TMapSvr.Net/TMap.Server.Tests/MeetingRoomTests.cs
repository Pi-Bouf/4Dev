using TMap.Data;
using TMap.Protocol;
using TMap.Server.Map;
using Xunit;

namespace TMap.Server.Tests;

/// <summary>Batch S7f: meeting rooms — taking a small room through its portal, the chief's invites and the world's, and the room
/// closed (everyone sent to the hall) when its chief leaves, logs out or its hour is over.</summary>
public class MeetingRoomTests
{
    private const uint A = 1, B = 2;
    private const ushort Door = 15501, Room = 16501, Hall = 15500, Ticket = 9868, RoomMap = 1101;

    private sealed record Setup(TemplateStore T, MapTestHarness H, ClientSession Sa, FakeClientChannel Ca, Character A,
        ClientSession Sb, FakeClientChannel Cb, Character B)
    {
        public PortalCondition Lock => T.Portals[Door].Destinations[Room].Conditions[0];
    }

    private static async Task<Setup> Open()
    {
        var t = new TemplateStore();
        t.SpawnPositions[Hall] = new SpawnPosRow(Hall, 0, 3225, 141, 472, 0);
        t.SpawnPositions[Door] = new SpawnPosRow(Door, 0, 3238, 141, 500, 0);
        t.SpawnPositions[Room] = new SpawnPosRow(Room, RoomMap, 250, 0, 531, 0);
        var door = new PortalRow(Door, 3, 0, Door, 0);
        t.Portals[Door] = door;
        t.Portals[Room] = new PortalRow(Room, 3, 0, Room, 0);
        door.Destinations[Room] = new PortalDestination(Room, 0, 1,
            new[] { new PortalCondition(12 /* PCT_MEETING */, 0), new PortalCondition(2 /* PCT_HAVEITEM */, Ticket), new PortalCondition(0, 0) });
        t.Items[Ticket] = new ItemTemplate(Ticket, 0, new float[4], Type: 41);
        var h = new MapTestHarness(t);
        Character Pc(uint id, string name)
        {
            var ch = new Character { CharId = id, Name = name, Level = 20, Country = 3, MaxHp = 100, Hp = 100 };
            var bag = new Inven { InvenId = 0 };
            bag.Items.Add(new Item { ItemSlot = 0, TemplateId = Ticket, Template = t.Items[Ticket], Count = 2 });
            ch.Invens.Add(bag);
            return ch;
        }
        var a = Pc(A, "Ann"); var b = Pc(B, "Bob");
        var (sa, ca) = await h.EnterAsync(A, 11, 21, name: "Ann", x: 3230, z: 490, preSeeded: a);
        var (sb, cb) = await h.EnterAsync(B, 12, 22, name: "Bob", x: 3232, z: 490, preSeeded: b);
        h.Service.AddNpc(new Npc { Id = 70, Type = 8 /* TNPC_PORTAL */, Country = 3, PortalId = Door });
        h.World.Clear(); ca.Clear(); cb.Clear();
        return new Setup(t, h, sa, ca, a, sb, cb, b);
    }

    private static Task Client(ClientSession s, MapTestHarness h, PacketWriter w) => h.Service.DispatchClientAsync(s, w.ToArray());

    private static PacketWriter Through() => new PacketWriter(Msg.CS_TELEPORT_REQ).WriteUInt16(70).WriteUInt16(Room);

    /// <summary>A takes the room, and (as the world would) lands in it; B too, when asked.</summary>
    private static async Task InRoom(Setup x, bool withB = false)
    {
        await Client(x.Sa, x.H, Through());
        x.A.MapId = RoomMap; x.A.PosX = 250; x.A.PosZ = 531;
        if (withB) { x.B.MapId = RoomMap; x.B.PosX = 252; x.B.PosZ = 531; }
        x.H.World.Clear(); x.Ca.Clear(); x.Cb.Clear();
    }

    [Fact]
    public async Task ThePortal_TakesTheRoom_ForItsChief_AndRefusesItThen()
    {
        var x = await Open();
        await Client(x.Sa, x.H, Through());
        Assert.True(x.H.World.Has(Msg.MW_BEGINTELEPORT_ACK));
        Assert.Equal(A, x.Lock.Id);
        Assert.Equal(1, x.A.FindInven(0)!.Items[0].Count);                                     // the ticket used

        await Client(x.Sb, x.H, Through());
        Assert.Equal(7, new PacketReader(x.Cb.Last(Msg.CS_TELEPORT_ACK)!).ReadByte());          // TPR_USED
        Assert.Equal(2, x.B.FindInven(0)!.Items[0].Count);
    }

    [Fact]
    public async Task OnlyTheChief_Invites_ThroughTheWorld()
    {
        var x = await Open();
        await Client(x.Sb, x.H, new PacketWriter(Msg.CS_MEETINGROOM_REQ).WriteByte(0).WriteByte(0).WriteString("Ann"));
        var no = new PacketReader(x.Cb.Last(Msg.CS_MEETINGROOM_ACK)!);
        Assert.Equal((0, 4, "Ann"), (no.ReadByte(), no.ReadByte(), no.ReadString()));          // MTR_NOTCHIEF
        Assert.False(x.H.World.Has(Msg.MW_MEETINGROOM_ACK));

        await InRoom(x);
        await Client(x.Sa, x.H, new PacketWriter(Msg.CS_MEETINGROOM_REQ).WriteByte(0).WriteByte(0).WriteString("Bob"));
        var w = new PacketReader(x.H.World.Last(Msg.MW_MEETINGROOM_ACK)!);
        Assert.Equal((A, 21u, 0, 0, "Bob"), (w.ReadUInt32(), w.ReadUInt32(), w.ReadByte(), w.ReadByte(), w.ReadString()));
    }

    [Fact]
    public async Task TheWorldsInvite_IsShown_OrRefusedWhenBusy()
    {
        var x = await Open();
        var invite = new PacketWriter(Msg.MW_MEETINGROOM_REQ).WriteUInt32(B).WriteUInt32(22).WriteByte(0).WriteByte(0).WriteString("Ann");
        await x.H.Service.DispatchWorldAsync(invite.ToArray());
        var shown = new PacketReader(x.Cb.Last(Msg.CS_MEETINGROOM_ACK)!);
        Assert.Equal((0, 0, "Ann"), (shown.ReadByte(), shown.ReadByte(), shown.ReadString()));

        x.Cb.Clear();
        x.B.DuelId = 5;
        await x.H.Service.DispatchWorldAsync(invite.ToArray());
        Assert.False(x.Cb.Has(Msg.CS_MEETINGROOM_ACK));
        var busy = new PacketReader(x.H.World.Last(Msg.MW_MEETINGROOM_ACK)!);
        Assert.Equal((B, 22u, 1, 2, "Ann"), (busy.ReadUInt32(), busy.ReadUInt32(), busy.ReadByte(), busy.ReadByte(), busy.ReadString()));   // MTR_BUSY

        await x.H.Service.DispatchWorldAsync(new PacketWriter(Msg.MW_MEETINGROOM_REQ).WriteUInt32(B).WriteUInt32(22).WriteByte(1)
            .WriteByte(1 /* MTR_DENY */).WriteString("Ann").ToArray());
        var deny = new PacketReader(x.Cb.Last(Msg.CS_MEETINGROOM_ACK)!);
        Assert.Equal((1, 1), (deny.ReadByte(), deny.ReadByte()));
    }

    private static uint MovedChar(MapTestHarness h) => new PacketReader(h.World.Last(Msg.MW_BEGINTELEPORT_ACK)!).ReadUInt32();

    [Fact]
    public async Task TheChiefLeaving_FreesTheRoom_AndSendsTheOthersToTheHall()
    {
        var x = await Open();
        await InRoom(x, withB: true);
        var start = new PacketWriter(Msg.MW_STARTTELEPORT_REQ).WriteUInt32(A).WriteUInt32(21).WriteByte(x.Sa.Channel).WriteUInt16(0)
            .WriteFloat(3000).WriteFloat(0).WriteFloat(500);
        await x.H.Service.DispatchWorldAsync(start.ToArray());

        Assert.Equal(0u, x.Lock.Id);
        var moved = x.H.World.WithId(Msg.MW_BEGINTELEPORT_ACK).Select(p => new PacketReader(p).ReadUInt32()).ToList();
        Assert.Equal(new[] { B }, moved);                                                        // the chief is not moved again
    }

    [Fact]
    public async Task TheChiefLoggingOut_FreesTheRoom()
    {
        var x = await Open();
        await InRoom(x, withB: true);
        x.H.Service.OnClientDisconnect(x.Sa);
        Assert.Equal(0u, x.Lock.Id);
        Assert.Equal(B, MovedChar(x.H));
    }

    [Fact]
    public async Task AfterAnHour_EveryoneIsSentToTheHall()
    {
        var x = await Open();
        await InRoom(x, withB: true);
        long now = x.H.Service.UnixNow();
        x.H.Service.UnixNow = () => now + 3600 - 5;
        await x.H.Service.OnTimerAsync();
        Assert.Equal(A, x.Lock.Id);

        x.H.Service.UnixNow = () => now + 3600 + 5;
        await x.H.Service.OnTimerAsync();
        Assert.Equal(0u, x.Lock.Id);
        var moved = x.H.World.WithId(Msg.MW_BEGINTELEPORT_ACK).Select(p => new PacketReader(p).ReadUInt32()).OrderBy(i => i).ToList();
        Assert.Equal(new[] { A, B }, moved);
    }

    [Fact]
    public async Task NoMemberRecall_FromASmallRoom()
    {
        var x = await Open();
        await InRoom(x);
        await Client(x.Sa, x.H, new PacketWriter(Msg.CS_PARTYMEMBERRECALL_REQ).WriteByte(0).WriteByte(0).WriteString("Bob"));
        var r = new PacketReader(x.Ca.Last(Msg.CS_PARTYMEMBERRECALL_ACK)!);
        Assert.Equal(10, r.ReadByte());                                                          // IU_TARGETBUSY
    }
}
