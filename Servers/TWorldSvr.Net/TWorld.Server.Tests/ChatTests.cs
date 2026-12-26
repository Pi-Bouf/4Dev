using TWorld.Protocol;
using TWorld.Server.World;
using Xunit;

namespace TWorld.Server.Tests;

/// <summary>Batch S8a: chat through the world (C++ <c>OnMW_CHAT_ACK</c>, SSHandler.cpp:5248) — each line goes to its listeners' maps
/// as <c>MW_CHAT_REQ</c>.</summary>
public class ChatTests
{
    private const uint Ann = 8001, Bob = 8002, Cid = 8003, Dan = 8004;   // Ann, Bob, Dan: Defugel; Cid: Craxion
    private const byte Whisper = 0, Map = 2, Party = 4, Guild = 5, Force = 6, Operator = 7, Tactics = 8;
    private static uint Key(uint id) => 0xC4A70000 + id;

    private static async Task<(WorldTestHost Host, TcpTestClient Client)> Open()
    {
        var host = new WorldTestHost();
        var client = await host.ConnectAsync();
        GuildTests.Connect(client);
        var chars = new[] { (Ann, "Ann", (byte)0), (Bob, "Bob", (byte)0), (Cid, "Cid", (byte)1), (Dan, "Dan", (byte)0) };
        foreach (var (id, _, country) in chars)
        {
            GuildTests.EnterChar(client, id, Key(id), level: 20, country: country);
            GuildTests.ConfirmEnter(client, id, Key(id));
        }
        await Task.Delay(100);
        foreach (var (id, name, country) in chars)
        {
            var ch = host.State.Characters[id];
            ch.Name = name; ch.Country = country; ch.AidCountry = (byte)Contry.None;
            host.State.CharactersByName[name] = ch;
        }
        host.State.ServerMessages[(uint)SvrMsg.NameOperator] = "Operator";
        host.State.ServerMessages[(uint)SvrMsg.CharLogout] = "logged out";
        Drain(client, 300);
        return (host, client);
    }

    private static PacketWriter Say(uint from, string fromName, byte group, uint target, string name, string talk, byte? type = null)
        => new PacketWriter(Msg.MW_CHAT_ACK).WriteByte(1).WriteUInt32(from).WriteUInt32(Key(from)).WriteString(fromName)
            .WriteByte(type ?? group).WriteByte(group).WriteUInt32(target).WriteString(name).WriteString(talk);

    private sealed record Line(uint CharId, uint Key, uint Sender, string SenderName, byte Country, byte Type, byte Group, string Talk);

    private static List<Line> Lines(TcpTestClient c, int ms = 500)
        => Drain(c, ms).Where(p => p.Id == Msg.MW_CHAT_REQ).Select(p =>
        {
            uint id = p.ReadUInt32(), key = p.ReadUInt32(); p.ReadByte();
            uint from = p.ReadUInt32(); string fromName = p.ReadString();
            byte country = p.ReadByte(); p.ReadByte();
            byte type = p.ReadByte(), group = p.ReadByte(); p.ReadUInt32();
            return new Line(id, key, from, fromName, country, type, group, p.ReadString());
        }).ToList();

    private static List<PacketReader> Drain(TcpTestClient c, int ms)
    {
        var list = new List<PacketReader>();
        var until = DateTime.UtcNow.AddMilliseconds(ms);
        while (DateTime.UtcNow < until)
            try { list.Add(c.Receive(TimeSpan.FromMilliseconds(150))); } catch (IOException) { }
        return list;
    }

    [Fact]
    public async Task APartyLine_ReachesEachMember()
    {
        var (host, client) = await Open();
        await using var _h = host; using var _c = client;
        var p = new Party { Id = 0x601, ChiefId = Ann };
        p.AddMember(host.State.Characters[Ann]); p.AddMember(host.State.Characters[Cid]);
        host.State.Parties[p.Id] = p;

        client.Send(Say(Ann, "Ann", Party, p.Id, "", "go"));
        var lines = Lines(client);
        Assert.Equal(new[] { Ann, Cid }, lines.Select(l => l.CharId).Order());
        Assert.All(lines, l => Assert.Equal((Ann, "Ann", (byte)0, Party, "go"), (l.Sender, l.SenderName, l.Country, l.Group, l.Talk)));
        Assert.Equal(Key(Cid), lines.Single(l => l.CharId == Cid).Key);
    }

    [Fact]
    public async Task GuildAndTacticsLines_ReachMembers_AndMercenariesForTactics()
    {
        var (host, client) = await Open();
        await using var _h = host; using var _c = client;
        var g = new Guild { Id = 900, Name = "G" };
        g.Members[Ann] = new GuildMember { CharId = Ann, OnlineChar = host.State.Characters[Ann] };
        g.Members[Bob] = new GuildMember { CharId = Bob, OnlineChar = host.State.Characters[Bob] };
        g.Members[Dan] = new GuildMember { CharId = Dan };                                            // offline
        g.Tactics[Cid] = new TacticsMember { CharId = Cid, OnlineChar = host.State.Characters[Cid] };
        host.State.Guilds[g.Id] = g;

        client.Send(Say(Ann, "Ann", Guild, g.Id, "", "guild"));
        Assert.Equal(new[] { Ann, Bob }, Lines(client).Select(l => l.CharId).Order());
        client.Send(Say(Ann, "Ann", Tactics, g.Id, "", "tactics"));
        Assert.Equal(new[] { Ann, Bob, Cid }, Lines(client).Select(l => l.CharId).Order());
    }

    [Fact]
    public async Task ACorpsLine_ReachesEveryPartyOfTheCorps()
    {
        var (host, client) = await Open();
        await using var _h = host; using var _c = client;
        Party Make(ushort id, uint a, uint b)
        {
            var p = new Party { Id = id, ChiefId = a };
            p.AddMember(host.State.Characters[a]); p.AddMember(host.State.Characters[b]);
            host.State.Parties[id] = p;
            return p;
        }
        var corps = new Corps { Id = 0x70, Commander = 0x601 };
        corps.Enter(Make(0x601, Ann, Bob)); corps.Enter(Make(0x602, Cid, Dan));
        host.State.CorpsMap[corps.Id] = corps;

        client.Send(Say(Bob, "Bob", Force, 0, "", "attack"));
        Assert.Equal(new[] { Ann, Bob, Cid, Dan }, Lines(client).Select(l => l.CharId).Order());
    }

    [Fact]
    public async Task AMapLine_GoesToEveryMap()
    {
        var (host, client) = await Open();
        await using var _h = host; using var _c = client;
        client.Send(Say(Ann, "Ann", Map, 0, "", "shout"));
        var l = Assert.Single(Lines(client));
        Assert.Equal((0u, Ann, "Ann", Map, "shout"), (l.CharId, l.Sender, l.SenderName, l.Group, l.Talk));
    }

    [Fact]
    public async Task AWhisper_ReachesItsTarget_AndEchoesItsName()
    {
        var (host, client) = await Open();
        await using var _h = host; using var _c = client;
        client.Send(Say(Ann, "Ann", Whisper, 0, "dan", "psst"));
        var lines = Lines(client);
        Assert.Equal(2, lines.Count);
        Assert.Contains(lines, l => l.CharId == Dan && l.Sender == Ann && l.SenderName == "Ann");
        Assert.Contains(lines, l => l.CharId == Ann && l.Key == Key(Ann) && l.Sender == Ann && l.SenderName == "Dan");
    }

    [Fact]
    public async Task AWhisperToTheOtherKingdom_IsDropped_UnlessOneIsAtPeace()
    {
        var (host, client) = await Open();
        await using var _h = host; using var _c = client;
        client.Send(Say(Ann, "Ann", Whisper, Cid, "Cid", "psst"));
        Assert.Empty(Lines(client));
        host.State.Characters[Cid].Country = (byte)Contry.Peace;
        client.Send(Say(Ann, "Ann", Whisper, Cid, "Cid", "psst"));
        Assert.Equal(2, Lines(client).Count);
    }

    [Fact]
    public async Task AWhisperToTheOperator_ReachesTheOperatorsOfTheKingdom_OrSaysTheyAreOut()
    {
        var (host, client) = await Open();
        await using var _h = host; using var _c = client;

        client.Send(Say(Ann, "Ann", Whisper, 0, "Operator", "help"));
        var none = Assert.Single(Lines(client));
        Assert.Equal((Ann, 0u, "Operator", Operator), (none.CharId, none.Sender, none.SenderName, none.Type));
        Assert.EndsWith("logged out", none.Talk);

        host.State.Operators.AddRange(new[] { Bob, Cid });                                            // Cid is of the other kingdom
        client.Send(Say(Ann, "Ann", Whisper, 0, "Operator", "help"));
        var lines = Lines(client);
        Assert.Equal(new[] { Ann, Bob }, lines.Select(l => l.CharId).Order());
        var echo = lines.Single(l => l.CharId == Ann);
        Assert.Equal((Ann, "Operator", Whisper, "help"), (echo.Sender, echo.SenderName, echo.Type, echo.Talk));
    }

    [Fact]
    public async Task ALineFromSomeoneUnknown_IsDropped()
    {
        var (host, client) = await Open();
        await using var _h = host; using var _c = client;
        client.Send(Say(4242, "Ghost", Map, 0, "", "boo"));
        Assert.Empty(Lines(client));
    }
}
