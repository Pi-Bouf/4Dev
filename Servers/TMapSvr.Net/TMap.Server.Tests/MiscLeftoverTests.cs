using TMap.Data;
using TMap.Protocol;
using TMap.Server.Map;
using Xunit;

namespace TMap.Server.Tests;

internal sealed class FakeSmsStore : ISmsStore
{
    public int? Ret { get; set; } = 0;
    public List<(byte World, byte Type, uint Sender, uint Guild, string Target, string Message)> Sent { get; } = new();
    public Task<int?> SaveSmsAsync(byte world, byte type, uint senderId, uint guildId, string target, string message)
    { Sent.Add((world, type, senderId, guildId, target, message)); return Task.FromResult(Ret); }
}

/// <summary>Batch S7g: the drained HP/MP given back to the attacker, the magic mirror, the doppelganger's looks and SMS letters.</summary>
public class MiscLeftoverTests
{
    private const ushort Letter = 8301, GuildLetter = 8302, Mirror = 311;
    private const byte Bag = 1;

    private sealed record Setup(TemplateStore T, MapTestHarness H, FakeSmsStore Sms, ClientSession Sa, FakeClientChannel Ca, Character A,
        ClientSession Sb, FakeClientChannel Cb, Character B);

    private static async Task<Setup> Open()
    {
        var t = MapTestHarness.WithMonsterMelee();
        t.Skills[MapTestHarness.MonsterMelee].Data.Add(new SkillDataRow(Action: 0, Type: SkillTemplate.SdtAbility, Attr: 1 /* SATT_PHYSIC */,
            Exec: 30, Inc: 0, Calc: 0, Value: 0, ValueInc: 0));
        t.Skills[Mirror] = new SkillTemplate(Mirror, Kind: 0, UseMp: 0, UseMpType: 0, UseHp: 0, UseHpType: 0, StartLevel: 1, MaxLevel: 1,
            NextLevel: 0, ReuseDelay: 0, ReuseDelayInc: 0, LoopDelay: 0, KindDelay: 0, SpeedApply: 0, Positive: 1, MapId: 0xFFFF);
        t.Skills[Mirror].Data.Add(new SkillDataRow(Action: 3, Type: SkillTemplate.SdtStatus, Attr: 1, Exec: 17, Inc: 5, Calc: 1, Value: 100, ValueInc: 10));
        t.Items[Letter] = new ItemTemplate(Letter, 0, new float[4], Type: 7, Kind: 35);
        t.Items[GuildLetter] = new ItemTemplate(GuildLetter, 0, new float[4], Type: 7, Kind: 34);
        var h = new MapTestHarness(t);
        var sms = new FakeSmsStore();
        h.Service.SmsStore = sms;
        Character Pc(uint id, string name)
        {
            var ch = new Character { CharId = id, Name = name, Level = 20, Country = 1, MaxHp = 100, Hp = 100, MaxMp = 50, Mp = 50 };
            ch.Invens.Add(new Inven { InvenId = Bag });
            ch.Invens.Add(new Inven { InvenId = Proto.InvenEquip });
            return ch;
        }
        var a = Pc(1, "Ann"); var b = Pc(2, "Bob");
        var (sa, ca) = await h.EnterAsync(1, 11, 21, name: "Ann", x: 120, z: 100, preSeeded: a);
        var (sb, cb) = await h.EnterAsync(2, 12, 22, name: "Bob", x: 124, z: 100, preSeeded: b);
        ca.Clear(); cb.Clear(); h.World.Clear();
        return new Setup(t, h, sms, sa, ca, a, sb, cb, b);
    }

    private static Task Client(ClientSession s, MapTestHarness h, PacketWriter w) => h.Service.DispatchClientAsync(s, w.ToArray());

    private static Task Blood(MapTestHarness h, uint charId, uint key, uint atkId, byte atkType, byte bloodType, uint blood)
        => h.Service.DispatchWorldAsync(new PacketWriter(Msg.MW_GETBLOOD_REQ).WriteUInt32(charId).WriteUInt32(key).WriteUInt32(atkId)
            .WriteByte(atkType).WriteByte(bloodType).WriteUInt32(blood).ToArray());

    [Fact]
    public async Task TheDrain_GivesTheAttackerItsHpAndMp_UpToTheMax()
    {
        var x = await Open();
        x.A.Hp = 50; x.A.Mp = 10;
        await Blood(x.H, 1, 21, 1, 1 /* OT_PC */, 38 /* MTYPE_HI */, 30);
        Assert.Equal(80u, x.A.Hp);
        await Blood(x.H, 1, 21, 1, 1, 38, 500);
        Assert.Equal(100u, x.A.Hp);
        await Blood(x.H, 1, 21, 1, 1, 40 /* MTYPE_MI */, 15);
        Assert.Equal(25u, x.A.Mp);
        var r = new PacketReader(x.Cb.Last(Msg.CS_HPMP_ACK)!);
        Assert.Equal((1u, (byte)1), (r.ReadUInt32(), r.ReadByte()));                            // shown around
        await Blood(x.H, 1, 21, 1, 1, 30 /* MTYPE_DAMAGE */, 500);
        Assert.Equal(1u, x.A.Hp);                                                               // a reflected loss never kills
    }

    [Fact]
    public async Task TheDrain_GoesToAMonsterAttacker()
    {
        var x = await Open();
        var mon = new Monster { Id = 0x50001, ChartId = 500, Level = 5, MaxHp = 100, Hp = 40, PosX = 110, PosZ = 100, Channel = 1, MapId = 0 };
        x.H.Service.SpawnMonster(mon);
        await Blood(x.H, 1, 21, mon.Id, 2 /* OT_MON */, 38, 25);
        Assert.Equal(65u, mon.Hp);
    }

    [Fact]
    public async Task TheMirror_TurnsAMissedMonsterSwing_OnTheMonster()
    {
        var x = await Open();
        var mon = new Monster
        {
            Id = 0x50002, ChartId = 500, Level = 5, MaxHp = 100, Hp = 100, PosX = 110, PosZ = 100, StartX = 110, StartZ = 100, Mode = 1,
            TargetId = 1, HostId = 1, AtkMin = 20, AtkMax = 20, AttackLevel = 1 /* always misses a player */, Channel = 1, MapId = 0,
        };
        x.H.Service.SpawnMonster(mon);
        await x.H.Service.DispatchClientAsync(x.Sa, MapTestHarness.MonsterHitReq(mon.Id, 1));
        Assert.Equal(100u, x.A.Hp);
        Assert.Equal(100u, mon.Hp);                                                             // no mirror: a plain miss

        x.A.MaintainSkills.Add(new MaintainSkill { SkillId = Mirror, Template = x.T.Skills[Mirror], RemainTick = 600_000 });
        await x.H.Service.DispatchClientAsync(x.Sa, MapTestHarness.MonsterHitReq(mon.Id, 1));
        Assert.Equal(100u, x.A.Hp);
        Assert.True(mon.Hp < 100, $"the monster took its own swing ({mon.Hp})");
    }

    [Fact]
    public async Task TheOtherSelf_ShowsItsHostsLooks()
    {
        var x = await Open();
        var clone = new RecallMon { Id = 0x70001, MaxHp = 10, Hp = 10 };
        x.B.Recalls[clone.Id] = clone;
        x.B.Hair = 4; x.B.Level = 33;
        await Client(x.Sa, x.H, new PacketWriter(Msg.CS_OTHERSELF_REQ).WriteUInt32(2).WriteUInt32(clone.Id));
        var r = new PacketReader(x.Ca.Last(Msg.CS_OTHERSELF_ACK)!);
        Assert.Equal((clone.Id, 2u, "Bob"), (r.ReadUInt32(), r.ReadUInt32(), r.ReadString()));
        Assert.True(x.Ca.Has(Msg.CS_UPDATESPAWNEDCOMPANION_REQ));
    }

    [Fact]
    public async Task AnSmsLetter_IsQueued_AndTheItemUsed()
    {
        var x = await Open();
        x.A.FindInven(Bag)!.Items.Add(new Item { TemplateId = Letter, ItemSlot = 0, Count = 2, Template = x.T.Items[Letter] });
        string longText = new('x', 120);
        await Client(x.Sa, x.H, new PacketWriter(Msg.CS_SMSSEND_REQ).WriteByte(Bag).WriteByte(0).WriteByte(1).WriteString("Bob").WriteString(longText));
        var r = new PacketReader(x.Ca.Last(Msg.CS_SMSSEND_ACK)!);
        Assert.Equal((0, 1, "Bob"), (r.ReadByte(), r.ReadByte(), r.ReadString()));
        var sent = x.Sms.Sent.Last();
        Assert.Equal((1u, "Bob", 80), (sent.Sender, sent.Target, sent.Message.Length));         // cut to 80 (a C++ bug)
        Assert.Equal(1, x.A.FindInven(Bag)!.Items[0].Count);
    }

    [Fact]
    public async Task ARefusedSms_GivesTheItemBack_AndAGuildLetterNeedsOnesGuild()
    {
        var x = await Open();
        x.A.FindInven(Bag)!.Items.Add(new Item { TemplateId = Letter, ItemSlot = 0, Count = 1, Template = x.T.Items[Letter] });
        x.Sms.Ret = 4;                                                                           // SMS_NOTARGET
        await Client(x.Sa, x.H, new PacketWriter(Msg.CS_SMSSEND_REQ).WriteByte(Bag).WriteByte(0).WriteByte(1).WriteString("Nobody").WriteString("hi"));
        Assert.Equal(4, new PacketReader(x.Ca.Last(Msg.CS_SMSSEND_ACK)!).ReadByte());
        Assert.Contains(x.A.Invens.SelectMany(i => i.Items), i => i.TemplateId == Letter);

        x.A.FindInven(Bag)!.Items.Add(new Item { TemplateId = GuildLetter, ItemSlot = 5, Count = 1, Template = x.T.Items[GuildLetter] });
        await Client(x.Sa, x.H, new PacketWriter(Msg.CS_SMSSEND_REQ).WriteByte(Bag).WriteByte(5).WriteByte(2).WriteString("Knights").WriteString("hi"));
        Assert.Equal(3, new PacketReader(x.Ca.Last(Msg.CS_SMSSEND_ACK)!).ReadByte());           // SMS_NOGUILD
        x.A.GuildId = 9; x.A.GuildName = "Rangers";
        await Client(x.Sa, x.H, new PacketWriter(Msg.CS_SMSSEND_REQ).WriteByte(Bag).WriteByte(5).WriteByte(2).WriteString("Knights").WriteString("hi"));
        Assert.Equal(6, new PacketReader(x.Ca.Last(Msg.CS_SMSSEND_ACK)!).ReadByte());           // SMS_NOTMYGUILD
    }
}

