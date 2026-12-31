using TMap.Data;
using TMap.Protocol;
using TMap.Server.Map;
using Xunit;

namespace TMap.Server.Tests;

/// <summary>The login key and the character's owner are checked before the map loads or announces anything (C++ TEnterServer).</summary>
public class EntryCheckTests
{
    private sealed class FakeEntryStore : IMapEntryStore
    {
        public List<MapEntry> Asked { get; } = new();
        public bool Down { get; init; }

        public Task<bool> EnterAsync(MapEntry e)
        {
            Asked.Add(e);
            if (Down) throw new InvalidOperationException("database down");
            return Task.FromResult(e is { UserId: 9, CharId: 42, Key: 0x1234 });
        }
    }

    [Theory]
    [InlineData(42, 9, 0x9999)]   // someone else's character id with a made-up key
    [InlineData(43, 9, 0x1234)]   // a real login, another account's character
    public async Task WrongKeyOrOwner_IsRefused_AndNeverAnnounced(uint charId, uint userId, uint key)
        => await AssertRefused(new MapTestHarness { Service = { EntryStore = new FakeEntryStore() } }, charId, userId, key, ConnectResult.NoChar);

    [Fact]
    public async Task DatabaseError_Refuses()
        => await AssertRefused(new MapTestHarness { Service = { EntryStore = new FakeEntryStore { Down = true } } }, 42, 9, 0x1234, ConnectResult.Internal);

    [Fact]
    public async Task ConfiguredDatabase_UnavailableAtStartup_Refuses()
        => await AssertRefused(new MapTestHarness { Options = { Db = { GameConnectionString = "Server=down" } } }, 42, 9, 0x1234, ConnectResult.Internal);

    [Fact]
    public async Task RightKeyAndOwner_Enters()
    {
        var store = new FakeEntryStore();
        var h = new MapTestHarness { Service = { EntryStore = store } };
        var (s, _) = await h.EnterAsync(charId: 42, userId: 9, key: 0x1234);
        Assert.Equal(EnterState.InGame, s.State);
        Assert.Equal(new MapEntry(9, 42, 0x1234, 1, 1, "127.0.0.1", 5000), Assert.Single(store.Asked));
    }

    private static async Task AssertRefused(MapTestHarness h, uint charId, uint userId, uint key, ConnectResult expected)
    {
        var client = new FakeClientChannel();
        var s = new ClientSession(client);
        await h.Service.DispatchClientAsync(s, MapTestHarness.ConnectReq(charId, userId, key));

        Assert.Equal((byte)expected, new PacketReader(client.Last(Msg.CS_CONNECT_ACK)!).ReadByte());
        Assert.True(client.Closed);
        Assert.False(h.World.Has(Msg.MW_ADDCHAR_ACK));
        Assert.Null(h.State.FindByChar(charId));
        Assert.Null(s.Char);
    }
}
