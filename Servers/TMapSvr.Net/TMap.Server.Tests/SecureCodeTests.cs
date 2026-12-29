using System.Collections.Concurrent;
using TMap.Data;
using TMap.Protocol;
using TMap.Server.Map;
using Xunit;

namespace TMap.Server.Tests;

internal sealed class FakeSecureStore : ISecureStore
{
    public Dictionary<uint, SecureCodeRow> Codes { get; } = new();
    public ConcurrentQueue<(uint User, SecureCodeRow Row)> Saves { get; } = new();
    public Dictionary<uint, List<(ushort, long)>> Cloaks { get; } = new();

    public Task<SecureCodeRow?> LoadSecureCodeAsync(uint userId) => Task.FromResult(Codes.TryGetValue(userId, out var r) ? r : null);
    public Task SaveSecureCodeAsync(uint userId, SecureCodeRow row) { Saves.Enqueue((userId, row)); return Task.CompletedTask; }
    public Task<List<(ushort Id, long Created)>> LoadCustomCloaksAsync(uint userId)
        => Task.FromResult(Cloaks.TryGetValue(userId, out var l) ? l.ToList() : new List<(ushort, long)>());

    /// <summary>The saves go through the map's DB lane, in the background.</summary>
    public async Task<SecureCodeRow> LastSave(int count)
    {
        for (int i = 0; i < 200 && Saves.Count < count; i++) await Task.Delay(10);
        Assert.Equal(count, Saves.Count);
        return Saves.Last().Row;
    }
}

/// <summary>Batch S7d/S7e: the security code (made, changed, switched off and on, unlocked, checked, locked by wrong tries) and the
/// lock it puts on the guarded requests; the guild mark on a cloak and the custom cloak looks.</summary>
public class SecureCodeTests
{
    private const uint A = 1, B = 2, UserA = 11, UserB = 12;
    private const byte Bag = 1;
    private const ushort Cloak = 500;

    private sealed record Setup(TemplateStore T, MapTestHarness H, FakeSecureStore Db, ClientSession Sa, FakeClientChannel Ca, Character A,
        ClientSession Sb, FakeClientChannel Cb, Character B);

    private static async Task<Setup> Open(SecureCodeRow? codeA = null)
    {
        var t = new TemplateStore();
        t.Items[Cloak] = new ItemTemplate(Cloak, 0, new[] { 1f, 0f, 0f, 0f }, Type: 2, Kind: 19);
        var h = new MapTestHarness(t);
        var db = new FakeSecureStore();
        if (codeA is not null) db.Codes[UserA] = codeA;
        h.Service.SecureStore = db;
        h.Service.UnixNow = () => 1_800_000_000;
        Character Pc(uint id, string name)
        {
            var ch = new Character { CharId = id, Name = name, Level = 20, Country = 1, MaxHp = 100, Hp = 100 };
            ch.Invens.Add(new Inven { InvenId = Bag });
            ch.Invens.Add(new Inven { InvenId = Proto.InvenEquip });
            return ch;
        }
        var a = Pc(A, "Ann"); var b = Pc(B, "Bob");
        var (sa, ca) = await h.EnterAsync(A, UserA, 21, name: "Ann", x: 100, z: 100, preSeeded: a);
        var (sb, cb) = await h.EnterAsync(B, UserB, 22, name: "Bob", x: 104, z: 100, preSeeded: b);
        h.World.Clear(); ca.Clear(); cb.Clear();
        return new Setup(t, h, db, sa, ca, a, sb, cb, b);
    }

    private static Task Client(ClientSession s, MapTestHarness h, PacketWriter w) => h.Service.DispatchClientAsync(s, w.ToArray());

    private static (byte Result, byte Tries) Ack(FakeClientChannel c, ushort id)
    {
        var r = new PacketReader(c.Last(id)!);
        return (r.ReadByte(), r.ReadByte());
    }

    [Fact]
    public async Task TheCode_IsReadOnEntering_AndLocksTheGuardedRequests()
    {
        var x = await Open(new SecureCodeRow("1234", Enabled: true, Tries: 0, LockUntil: 0));
        Assert.Equal("1234", x.A.Secure!.Code);
        Assert.False(x.A.SecureUnlocked);

        await Client(x.Sa, x.H, new PacketWriter(Msg.CS_MOVEITEM_REQ).WriteByte(Bag).WriteByte(0).WriteByte(Bag).WriteByte(1).WriteByte(1));
        Assert.Equal((0, 0), Ack(x.Ca, Msg.CS_SC_UNLOCK_ACK));                                   // TSC_ACK_NONE: the client asks the code
        Assert.True(x.Ca.Has(Msg.CS_MOVEITEM_ACK));                                              // and the held item goes back
        x.Ca.Clear();
        await Client(x.Sa, x.H, new PacketWriter(Msg.CS_ITEMSELL_REQ).WriteUInt32(0).WriteByte(Bag).WriteByte(0).WriteByte(1));
        Assert.True(x.Ca.Has(Msg.CS_SC_UNLOCK_ACK));

        x.Ca.Clear();
        await Client(x.Sa, x.H, new PacketWriter(Msg.CS_CASHITEMPUTIN_REQ).WriteByte(Bag).WriteByte(0));
        Assert.True(x.Ca.Has(Msg.CS_SC_UNLOCK_ACK));
        Assert.Equal(8, new PacketReader(x.Ca.Last(Msg.CS_CASHITEMPUTIN_ACK)!).ReadByte());      // CASHSHOP_INTERNAL, as the C++ answers

        // No code (Bob): nothing held back.
        await Client(x.Sb, x.H, new PacketWriter(Msg.CS_ITEMSELL_REQ).WriteUInt32(0).WriteByte(Bag).WriteByte(0).WriteByte(1));
        Assert.False(x.Cb.Has(Msg.CS_SC_UNLOCK_ACK));
    }

    [Fact]
    public async Task Unlocking_LiftsTheLock_AndAWrongCodeCountsATry()
    {
        var x = await Open(new SecureCodeRow("1234", true, 0, 0));
        await Client(x.Sa, x.H, new PacketWriter(Msg.CS_SC_UNLOCK_REQ).WriteString("9999"));
        Assert.Equal((7, 1), Ack(x.Ca, Msg.CS_SC_UNLOCK_ACK));                                   // TSC_ACK_WRONGCODE, 1 try
        Assert.Equal(1, (await x.Db.LastSave(1)).Tries);

        await Client(x.Sa, x.H, new PacketWriter(Msg.CS_SC_UNLOCK_REQ).WriteString("1234"));
        Assert.Equal((8, 0), Ack(x.Ca, Msg.CS_SC_UNLOCK_ACK));                                   // TSC_ACK_CODEUNLOCKED
        Assert.True(x.A.SecureUnlocked);

        // Unlocking again with the right code is no wrong try (a C++ bug).
        await Client(x.Sa, x.H, new PacketWriter(Msg.CS_SC_UNLOCK_REQ).WriteString("1234"));
        Assert.Equal((8, 0), Ack(x.Ca, Msg.CS_SC_UNLOCK_ACK));

        x.Ca.Clear();
        await Client(x.Sa, x.H, new PacketWriter(Msg.CS_ITEMSELL_REQ).WriteUInt32(0).WriteByte(Bag).WriteByte(0).WriteByte(1));
        Assert.False(x.Ca.Has(Msg.CS_SC_UNLOCK_ACK));
    }

    [Fact]
    public async Task MakingACode_UnlocksAtOnce_AndIsSaved()
    {
        var x = await Open();
        await Client(x.Sa, x.H, new PacketWriter(Msg.CS_SC_CREATECODE_REQ).WriteString(""));
        Assert.Equal(3, new PacketReader(x.Ca.Last(Msg.CS_SC_CREATECODE_ACK)!).ReadByte());     // TSC_ACK_CODECREATEFAIL
        await Client(x.Sa, x.H, new PacketWriter(Msg.CS_SC_CREATECODE_REQ).WriteString("4321"));
        Assert.Equal(2, new PacketReader(x.Ca.Last(Msg.CS_SC_CREATECODE_ACK)!).ReadByte());     // TSC_ACK_CODECREATESUCCESS
        Assert.True(x.A.SecureUnlocked);
        Assert.Equal(new SecureCodeRow("4321", true, 0, 0), await x.Db.LastSave(1));
        Assert.Equal(UserA, x.Db.Saves.Last().User);

        await Client(x.Sa, x.H, new PacketWriter(Msg.CS_SC_CREATECODE_REQ).WriteString("5555"));
        Assert.Equal(1, new PacketReader(x.Ca.Last(Msg.CS_SC_CREATECODE_ACK)!).ReadByte());     // TSC_ACK_CODEEXIST
    }

    [Fact]
    public async Task Changing_SwitchingOffAndOn_AndChecking()
    {
        var x = await Open(new SecureCodeRow("1234", true, 0, 0));
        await Client(x.Sa, x.H, new PacketWriter(Msg.CS_SC_CHANGECODE_REQ).WriteString("0000").WriteString("7777"));
        Assert.Equal((7, 1), Ack(x.Ca, Msg.CS_SC_CHANGECODE_ACK));
        await Client(x.Sa, x.H, new PacketWriter(Msg.CS_SC_CHANGECODE_REQ).WriteString("1234").WriteString("7777"));
        Assert.Equal((5, 0), Ack(x.Ca, Msg.CS_SC_CHANGECODE_ACK));                               // TSC_ACK_CODECHANGED
        Assert.Equal("7777", x.A.Secure!.Code);

        await Client(x.Sa, x.H, new PacketWriter(Msg.CS_SC_CHECKCODE_REQ).WriteString("7777"));
        Assert.Equal((9, 0), Ack(x.Ca, Msg.CS_SC_CHECKCODE_ACK));                                // TSC_ACK_CORRECTCODE

        await Client(x.Sa, x.H, new PacketWriter(Msg.CS_SC_DISABLECODE_REQ).WriteString("7777"));
        Assert.Equal((6, 0), Ack(x.Ca, Msg.CS_SC_DISABLECODE_ACK));                              // TSC_ACK_CODEDISABLED
        Assert.False((await x.Db.LastSave(3)).Enabled);

        await Client(x.Sa, x.H, new PacketWriter(Msg.CS_SC_ENABLECODE_REQ));
        Assert.Equal(4, new PacketReader(x.Ca.Last(Msg.CS_SC_ENABLECODE_ACK)!).ReadByte());     // TSC_ACK_ENABLED
        Assert.True((await x.Db.LastSave(4)).Enabled);
    }

    [Fact]
    public async Task ASwitchedOffCode_LocksNothing()
    {
        var x = await Open(new SecureCodeRow("1234", Enabled: false, 0, 0));
        Assert.True(x.A.Secure!.Disabled);
        await Client(x.Sa, x.H, new PacketWriter(Msg.CS_ITEMSELL_REQ).WriteUInt32(0).WriteByte(Bag).WriteByte(0).WriteByte(1));
        Assert.False(x.Ca.Has(Msg.CS_SC_UNLOCK_ACK));
    }

    [Fact]
    public async Task TenWrongTries_LockTheCodeForADay()
    {
        var x = await Open(new SecureCodeRow("1234", true, 0, 0));
        for (int i = 0; i < 10; i++) await Client(x.Sa, x.H, new PacketWriter(Msg.CS_SC_UNLOCK_REQ).WriteString("0000"));
        Assert.Equal(10, x.A.Secure!.Tries);
        Assert.Equal(1_800_000_000 + 86400, x.A.Secure.LockUntil);
        Assert.Equal((10, 10), Ack(x.Ca, Msg.CS_SC_CHECKCODE_ACK));                              // TSC_ACK_TOOMANYWRONGATTEMPTS

        x.Ca.Clear();
        await Client(x.Sa, x.H, new PacketWriter(Msg.CS_SC_UNLOCK_REQ).WriteString("1234"));    // the right code, but locked
        Assert.Equal((10, 10), Ack(x.Ca, Msg.CS_SC_CHECKCODE_ACK));
        Assert.False(x.A.SecureUnlocked);

        x.H.Service.UnixNow = () => 1_800_000_000 + 3600 + 120;                                  // 22 h 58 min left
        await Client(x.Sa, x.H, new PacketWriter(Msg.CS_SC_GETLOCKTIME_REQ));
        var r = new PacketReader(x.Ca.Last(Msg.CS_SC_GETLOCKTIME_ACK)!);
        Assert.Equal((22, 58), (r.ReadByte(), r.ReadByte()));

        x.H.Service.UnixNow = () => 1_800_000_000 + 86400;                                       // over: lifted on the next try
        await Client(x.Sa, x.H, new PacketWriter(Msg.CS_SC_UNLOCK_REQ).WriteString("1234"));
        Assert.Equal((8, 0), Ack(x.Ca, Msg.CS_SC_UNLOCK_ACK));
        Assert.True(x.A.SecureUnlocked);
    }

    [Fact]
    public async Task AGuildMember_MarksACloak()
    {
        var x = await Open();
        var cloak = new Item { TemplateId = Cloak, ItemSlot = 3, Count = 1, Template = x.T.Items[Cloak] };
        x.A.FindInven(Bag)!.Items.Add(cloak);
        await Client(x.Sa, x.H, new PacketWriter(Msg.CS_REGGUILDCLOAK_REQ).WriteByte(Bag).WriteByte(3).WriteByte(1));
        Assert.False(x.Ca.Has(Msg.CS_REGGUILDCLOAK_ACK));                                        // no guild

        x.A.GuildId = 9;
        await Client(x.Sa, x.H, new PacketWriter(Msg.CS_REGGUILDCLOAK_REQ).WriteByte(Bag).WriteByte(3).WriteByte(1));
        var r = new PacketReader(x.Ca.Last(Msg.CS_REGGUILDCLOAK_ACK)!);
        Assert.Equal((0, Bag, 3, 1), (r.ReadByte(), r.ReadByte(), r.ReadByte(), r.ReadByte()));
        Assert.Equal(A, cloak.Ext[Item.IevGuild]);

        await Client(x.Sa, x.H, new PacketWriter(Msg.CS_REGGUILDCLOAK_REQ).WriteByte(Bag).WriteByte(3).WriteByte(0));
        Assert.Equal(0u, cloak.Ext[Item.IevGuild]);
    }

    [Fact]
    public async Task ACustomLook_CostsMedals_OnlyWhenOwnedAndPutOn()
    {
        var x = await Open();
        x.Db.Cloaks[UserA] = new() { (69, 1_534_295_220), (192, 1_534_295_220) };
        var cloak = new Item { TemplateId = Cloak, ItemSlot = 4, Count = 1, Template = x.T.Items[Cloak] };      // ES_BACK
        x.A.FindInven(Proto.InvenEquip)!.Items.Add(cloak);
        x.A.Medals = 5000;

        await Client(x.Sa, x.H, new PacketWriter(Msg.CS_CUSTOMCLOAK_LIST_REQ));
        var l = new PacketReader(x.Ca.Last(Msg.CS_CUSTOMCLOAK_LIST_ACK)!);
        Assert.Equal((2, 69, 1_534_295_220L, 192), (l.ReadUInt16(), l.ReadUInt16(), l.ReadInt64(), l.ReadUInt16()));

        await Client(x.Sa, x.H, new PacketWriter(Msg.CS_CUSTOMCLOAK_CHANGE_REQ).WriteUInt16(238));                // not owned
        var no = new PacketReader(x.Ca.Last(Msg.CS_CUSTOMCLOAK_CHANGE_ACK)!);
        Assert.Equal((A, 0, 0), (no.ReadUInt32(), no.ReadUInt16(), no.ReadByte()));
        Assert.Equal(5000u, x.A.Medals);                                                         // the C++ took them anyway

        await Client(x.Sa, x.H, new PacketWriter(Msg.CS_CUSTOMCLOAK_CHANGE_REQ).WriteUInt16(192));
        Assert.Equal(192u, cloak.Ext[Item.IevCustomTex]);
        Assert.Equal(1000u, x.A.Medals);
        Assert.Equal(1000u, new PacketReader(x.Ca.Last(Msg.CS_UPDATEMEDALS_REQ)!).ReadUInt32());
        var seen = new PacketReader(x.Cb.Last(Msg.CS_CUSTOMCLOAK_CHANGE_ACK)!);
        Assert.Equal((A, 192, 1), (seen.ReadUInt32(), seen.ReadUInt16(), seen.ReadByte()));

        x.Ca.Clear();
        await Client(x.Sa, x.H, new PacketWriter(Msg.CS_CUSTOMCLOAK_CHANGE_REQ).WriteUInt16(0));                  // not enough medals left
        var poor = new PacketReader(x.Ca.Last(Msg.CS_CUSTOMCLOAK_CHANGE_ACK)!);
        Assert.Equal((A, 0, 0), (poor.ReadUInt32(), poor.ReadUInt16(), poor.ReadByte()));
        Assert.Equal(192u, cloak.Ext[Item.IevCustomTex]);
    }
}
