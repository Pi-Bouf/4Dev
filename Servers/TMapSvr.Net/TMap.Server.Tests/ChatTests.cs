using TMap.Data;
using TMap.Protocol;
using TMap.Server.Map;
using Xunit;

namespace TMap.Server.Tests;

/// <summary>Batch S8a: chat on the map — the kingdom check (<c>CanTalk</c>), the world's lines delivered back (<c>MW_CHAT_REQ</c>),
/// operators' lines, the forged-name and flood bans, shown items, and the deal invite's gates.</summary>
public class ChatTests
{
    private const uint Alice = 1, Bob = 2, Carl = 3;
    private const byte Defugel = 0, Craxion = 1, Peace = 4;

    private sealed record Setup(MapTestHarness H, ClientSession Sa, FakeClientChannel Ca, Character A,
        ClientSession Sb, FakeClientChannel Cb, Character B, ClientSession Sc, FakeClientChannel Cc, Character C);

    /// <summary>Alice and Bob are Defugel, Carl is Craxion (or <paramref name="carlCountry"/>), all side by side.</summary>
    private static async Task<Setup> Open(byte carlCountry = Craxion, ushort mapId = 0, Action<TemplateStore>? seed = null)
    {
        var t = new TemplateStore();
        seed?.Invoke(t);
        var h = new MapTestHarness(t);
        await h.Service.OnWorldConnectedAsync();
        Character Pc(uint id, string name, byte country) => new() { CharId = id, Name = name, Level = 20, Country = country, MaxHp = 100, Hp = 100 };
        var a = Pc(Alice, "Alice", Defugel); var b = Pc(Bob, "Bob", Defugel); var c = Pc(Carl, "Carl", carlCountry);
        var (sa, ca) = await h.EnterAsync(Alice, 11, 21, name: "Alice", mapId: mapId, x: 100, z: 100, preSeeded: a);
        var (sb, cb) = await h.EnterAsync(Bob, 12, 22, name: "Bob", mapId: mapId, x: 104, z: 100, preSeeded: b);
        var (sc, cc) = await h.EnterAsync(Carl, 13, 23, name: "Carl", mapId: mapId, x: 108, z: 100, preSeeded: c);
        sa.Char!.Country = Defugel; sb.Char!.Country = Defugel; sc.Char!.Country = carlCountry;      // the harness enters everyone as Craxion
        h.World.Clear(); ca.Clear(); cb.Clear(); cc.Clear();
        return new Setup(h, sa, ca, sa.Char, sb, cb, sb.Char, sc, cc, sc.Char!);
    }

    private static Task Say(Setup x, ClientSession s, string sender, ChatGroup g, string talk, uint target = 0, string name = "")
        => x.H.Service.DispatchClientAsync(s, MapTestHarness.ChatReq(sender, g, target, name, talk));

    private static (byte Type, uint Sender, string Name, string Talk) Chat(FakeClientChannel c)
    {
        var r = new PacketReader(c.Last(Msg.CS_CHAT_ACK)!);
        return (r.ReadByte(), r.ReadUInt32(), r.ReadString(), r.ReadString());
    }

    private static byte[] WorldLine(uint charId, uint key, uint senderId, string senderName, byte country, ChatGroup type, ChatGroup group, string talk)
        => new PacketWriter(Msg.MW_CHAT_REQ).WriteUInt32(charId).WriteUInt32(key).WriteByte(1).WriteUInt32(senderId).WriteString(senderName)
            .WriteByte(country).WriteByte(3).WriteByte((byte)type).WriteByte((byte)group).WriteUInt32(0).WriteString(talk).ToArray();

    // ================================ near ================================

    [Fact]
    public async Task NearChat_IsNotHeardByTheOtherKingdom()
    {
        var x = await Open();
        await Say(x, x.Sa, "Alice", ChatGroup.Near, "hello");
        Assert.True(x.Cb.Has(Msg.CS_CHAT_ACK));
        Assert.True(x.Ca.Has(Msg.CS_CHAT_ACK));                                                     // the speaker's own line
        Assert.False(x.Cc.Has(Msg.CS_CHAT_ACK));
    }

    [Fact]
    public async Task NearChat_OfThePeaceKingdom_IsHeardByAll()
    {
        var x = await Open(carlCountry: Peace);
        await Say(x, x.Sc, "Carl", ChatGroup.Near, "peace");
        Assert.True(x.Ca.Has(Msg.CS_CHAT_ACK));
        Assert.True(x.Cb.Has(Msg.CS_CHAT_ACK));
    }

    [Fact]
    public async Task NearChat_InAMeetingRoom_IsHeardByAll()
    {
        var x = await Open(mapId: 1100);
        await Say(x, x.Sa, "Alice", ChatGroup.Near, "welcome");
        Assert.True(x.Cc.Has(Msg.CS_CHAT_ACK));
    }

    [Fact]
    public async Task NearChat_FollowsTheAidCountry()
    {
        var x = await Open();
        x.C.AidCountry = Defugel;                                                                     // Carl fights on Defugel's side
        await Say(x, x.Sa, "Alice", ChatGroup.Near, "ally");
        Assert.True(x.Cc.Has(Msg.CS_CHAT_ACK));
    }

    // ================================ whispers ================================

    [Fact]
    public async Task Whisper_EchoesTheTargetsName()
    {
        var x = await Open();
        await Say(x, x.Sa, "Alice", ChatGroup.Whisper, "psst", name: "bob");
        Assert.Equal(((byte)ChatGroup.Whisper, Alice, "Alice", "psst"), Chat(x.Cb));
        Assert.Equal(((byte)ChatGroup.Whisper, Alice, "Bob", "psst"), Chat(x.Ca));
        Assert.False(x.H.World.Has(Msg.MW_CHAT_ACK));
    }

    [Fact]
    public async Task Whisper_ToTheOtherKingdom_IsLeftToTheWorld()
    {
        var x = await Open();
        await Say(x, x.Sa, "Alice", ChatGroup.Whisper, "psst", name: "Carl");
        Assert.False(x.Cc.Has(Msg.CS_CHAT_ACK));
        Assert.True(x.H.World.Has(Msg.MW_CHAT_ACK));                                                // which refuses it too
    }

    [Fact]
    public async Task AnOperatorsWhisper_ArrivesAsAnOperatorsLine()
    {
        var x = await Open(seed: t => t.Operators.Add(Alice));
        await Say(x, x.Sa, "Alice", ChatGroup.Whisper, "gm here", name: "Bob");
        Assert.Equal((byte)ChatGroup.Operator, Chat(x.Cb).Type);
        Assert.Equal((byte)ChatGroup.Whisper, Chat(x.Ca).Type);
    }

    // ================================ through the world ================================

    [Fact]
    public async Task PartyGuildAndTacticsLines_CarryTheirIds()
    {
        var x = await Open();
        x.A.PartyId = 77; x.A.PartyType = 0; x.A.GuildId = 500; x.A.TacticsId = 0;
        uint Target() { var r = new PacketReader(x.H.World.Last(Msg.MW_CHAT_ACK)!); r.ReadByte(); r.ReadUInt32(); r.ReadUInt32(); r.ReadString(); r.ReadByte(); r.ReadByte(); return r.ReadUInt32(); }
        await Say(x, x.Sa, "Alice", ChatGroup.Party, "p", target: 999);
        Assert.Equal(77u, Target());
        await Say(x, x.Sa, "Alice", ChatGroup.Guild, "g");
        Assert.Equal(500u, Target());
        await Say(x, x.Sa, "Alice", ChatGroup.Tactics, "t");
        Assert.Equal(500u, Target());
        x.A.TacticsId = 600;
        await Say(x, x.Sa, "Alice", ChatGroup.Tactics, "t");
        Assert.Equal(600u, Target());
    }

    [Fact]
    public async Task AWorldLine_ReachesItsKingdomOnly()
    {
        var x = await Open();
        await x.H.Service.DispatchWorldAsync(WorldLine(0, 0, 99, "Dan", Defugel, ChatGroup.Map, ChatGroup.Map, "shout"));
        Assert.Equal(((byte)ChatGroup.Map, 99u, "Dan", "shout"), Chat(x.Ca));
        Assert.True(x.Cb.Has(Msg.CS_CHAT_ACK));
        Assert.False(x.Cc.Has(Msg.CS_CHAT_ACK));
    }

    [Fact]
    public async Task AnOperatorsWorldLine_ReachesAll()
    {
        var x = await Open();
        await x.H.Service.DispatchWorldAsync(WorldLine(0, 0, 0, "Operator", 3, ChatGroup.World, ChatGroup.World, "event!"));
        Assert.True(x.Ca.Has(Msg.CS_CHAT_ACK));
        Assert.True(x.Cc.Has(Msg.CS_CHAT_ACK));
    }

    [Fact]
    public async Task APartyLine_GoesToItsListener_TheSpeakerSeesItsGroup()
    {
        var x = await Open();
        await x.H.Service.DispatchWorldAsync(WorldLine(Bob, 22, 99, "Dan", Craxion, ChatGroup.Operator, ChatGroup.Party, "hi"));
        Assert.Equal(((byte)ChatGroup.Operator, 99u, "Dan", "hi"), Chat(x.Cb));                   // another's line: the speaker's type
        Assert.False(x.Ca.Has(Msg.CS_CHAT_ACK));
        await x.H.Service.DispatchWorldAsync(WorldLine(Bob, 22, Bob, "Bob", Defugel, ChatGroup.Operator, ChatGroup.Party, "me"));
        Assert.Equal((byte)ChatGroup.Party, Chat(x.Cb).Type);                                       // its own echo: the group
        await x.H.Service.DispatchWorldAsync(WorldLine(Bob, 99, 99, "Dan", Defugel, ChatGroup.Party, ChatGroup.Party, "bad key"));
        Assert.Equal("me", Chat(x.Cb).Talk);
    }

    [Fact]
    public async Task AWhisperFromTheOtherKingdom_IsRefusedHere()
    {
        var x = await Open();
        await x.H.Service.DispatchWorldAsync(WorldLine(Alice, 21, 99, "Dan", Craxion, ChatGroup.Whisper, ChatGroup.Whisper, "psst"));
        Assert.False(x.Ca.Has(Msg.CS_CHAT_ACK));
    }

    // ================================ bans and checks ================================

    private static (string Name, ushort Minutes) Ban(MapTestHarness h)
    {
        var r = new PacketReader(h.World.Last(Msg.MW_CHATBAN_ACK)!);
        return (r.ReadString(), r.ReadUInt16());
    }

    [Fact]
    public async Task AForgedName_IsChatBanned()
    {
        var x = await Open();
        await Say(x, x.Sa, "Mallory", ChatGroup.Near, "spoof");
        Assert.False(x.Cb.Has(Msg.CS_CHAT_ACK));
        Assert.Equal(("Alice", (ushort)30000), Ban(x.H));
    }

    [Fact]
    public async Task NineLinesAtASteadyBeat_AreChatBannedFor5Minutes()
    {
        var x = await Open();
        long now = 1_000_000;
        x.H.Service.TickMs = () => now;
        for (int i = 0; i < 8; i++) { await Say(x, x.Sa, "Alice", ChatGroup.Near, "00000001a"); now += 11_000; }
        Assert.False(x.H.World.Has(Msg.MW_CHATBAN_ACK));
        await Say(x, x.Sa, "Alice", ChatGroup.Near, "00000001a");
        Assert.Equal(("Alice", (ushort)5), Ban(x.H));
        Assert.True(x.Cb.Has(Msg.CS_CHAT_ACK));                                                     // the line itself still goes out
    }

    [Fact]
    public async Task AnUnevenBeat_IsNotBanned()
    {
        var x = await Open();
        long now = 1_000_000;
        x.H.Service.TickMs = () => now;
        for (int i = 0; i < 12; i++) { await Say(x, x.Sa, "Alice", ChatGroup.Near, "00000001a"); now += i % 2 == 0 ? 11_000 : 15_000; }
        Assert.False(x.H.World.Has(Msg.MW_CHATBAN_ACK));
    }

    [Fact]
    public async Task MoreThan100CharactersIn10Seconds_AreChatBanned()
    {
        var x = await Open();
        long now = 1_000_000;
        x.H.Service.TickMs = () => now;
        await Say(x, x.Sa, "Alice", ChatGroup.Near, "00000032" + new string('a', 50));               // starts the window (not counted)
        now += 1000; await Say(x, x.Sa, "Alice", ChatGroup.Near, "00000032" + new string('a', 50));
        now += 3000; await Say(x, x.Sa, "Alice", ChatGroup.Near, "00000032" + new string('a', 50));
        Assert.False(x.H.World.Has(Msg.MW_CHATBAN_ACK));
        now += 500; await Say(x, x.Sa, "Alice", ChatGroup.Near, "00000002ab");
        Assert.Equal(("Alice", (ushort)5), Ban(x.H));
    }

    [Fact]
    public async Task AShownItem_NeedsTheSpeakersNameAndLength()
    {
        var x = await Open();
        const string ok = "Alice:[Sword]";
        await Say(x, x.Sa, "Alice", ChatGroup.Show, ok, target: (uint)ok.Length + 1);
        Assert.False(x.H.World.Has(Msg.MW_CHAT_ACK));
        await Say(x, x.Sa, "Alice", ChatGroup.Show, "Bob:[Sword]", target: 11);
        Assert.False(x.H.World.Has(Msg.MW_CHAT_ACK));
        await Say(x, x.Sa, "Alice", ChatGroup.Show, ok, target: (uint)ok.Length);
        Assert.True(x.H.World.Has(Msg.MW_CHAT_ACK));
    }

    // ================================ deal invite ================================

    private static byte DealEnd(FakeClientChannel c) => new PacketReader(c.Last(Msg.CS_DEALITEMEND_ACK)!).ReadByte();

    [Fact]
    public async Task ADealWithTheOtherKingdom_IsRefused()
    {
        var x = await Open();
        await x.H.Service.DispatchClientAsync(x.Sa, MapTestHarness.DealAskReq("Carl"));
        Assert.Equal((byte)DealResult.CantDeal, DealEnd(x.Ca));
        Assert.False(x.Cc.Has(Msg.CS_DEALITEMASK_ACK));
        await x.H.Service.DispatchClientAsync(x.Sa, MapTestHarness.DealAskReq("Bob"));
        Assert.True(x.Cb.Has(Msg.CS_DEALITEMASK_ACK));
    }

    [Fact]
    public async Task ADealWithAStoreKeeper_IsIgnored()
    {
        var x = await Open();
        x.Sb.Store.IsOpen = true;
        await x.H.Service.DispatchClientAsync(x.Sa, MapTestHarness.DealAskReq("Bob"));
        Assert.False(x.Cb.Has(Msg.CS_DEALITEMASK_ACK));
        Assert.False(x.Ca.Has(Msg.CS_DEALITEMEND_ACK));
    }
}
