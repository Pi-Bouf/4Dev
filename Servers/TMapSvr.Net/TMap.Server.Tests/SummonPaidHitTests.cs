using TMap.Data;
using TMap.Protocol;
using TMap.Server.Map;
using Xunit;

namespace TMap.Server.Tests;

/// <summary>The hits of summons and placed objects need their cast too (MapService.PaidCasts.cs). A "skill" placed object never
/// announces a cast, so it is held to its skill's delay instead; a mine goes off once.</summary>
public class SummonPaidHitTests
{
    private const byte OtPc = 1, OtMon = 2, OtRecall = 7, OtSelf = 11, TcontryN = 3;
    private const byte Main = 1, AutoAi = 2, Mine = 3, Placed = 4, Crystal = 5;   // TRECALL_TYPE
    private const ushort Hit = 300, Poison = 310, PoisonTick = 311, Rain = 320, RainDrop = 321, Blast = 330, Aura = 340;
    private const uint Hero = 1, Obj = 900, MobId = 0x30001;

    /// <summary>Takes exactly 20 HP off its target.</summary>
    private static SkillTemplate Skill(ushort id, uint reuse = 0, ushort trigger = 0, uint duration = 0)
    {
        var t = new SkillTemplate(id, Kind: 0, UseMp: 0, UseMpType: 1, UseHp: 0, UseHpType: 0, StartLevel: 1, MaxLevel: 10, NextLevel: 1,
            ReuseDelay: reuse, ReuseDelayInc: 0, LoopDelay: reuse, KindDelay: 0, SpeedApply: 0, Positive: 0, MapId: 0xFFFF,
            Duration: duration, TargetHit: 1, TriggerId: trigger);
        t.Data.Add(new SkillDataRow(Action: 0, Type: 1, Attr: 1, Exec: 14, Inc: 2, Value: 20, ValueInc: 0, Calc: 0));
        return t;
    }

    private static SkillDataRow Status(byte exec, ushort skill) => new(Action: 0, Type: SkillTemplate.SdtStatus, Attr: 0, Exec: exec, Inc: 1, Value: skill, ValueInc: 0, Calc: 0);

    private static async Task<(MapTestHarness h, ClientSession s, RecallMon obj, Monster mob)> Setup(byte type, byte recallType, params ushort[] skills)
    {
        var store = new TemplateStore();
        var poison = Skill(Poison, duration: 4000);
        poison.Data.Add(Status(SkillTemplate.SdtStatusTimer, PoisonTick));
        var rain = Skill(Rain, reuse: 1000);
        rain.Data.Add(Status(SkillTemplate.SdtStatusLink, RainDrop));
        foreach (var t in new[] { Skill(Hit, reuse: 2000), poison, Skill(PoisonTick), rain, Skill(RainDrop, trigger: Rain), Skill(Blast) })
            store.Skills[t.Id] = t;
        var aura = new SkillTemplate(Aura, 0, 0, 0, 0, 0, 1, 10, 1, 0, 0, 0, 0, 0, Positive: 1, 0xFFFF, ORadius: 8);
        aura.Data.Add(new SkillDataRow(3, 1, 1, 12, 5, 180, 0, 0));
        store.Skills[Aura] = aura;
        var h = new MapTestHarness(store);
        h.Service.NowMs = 10_000;
        var ch = new Character { CharId = Hero, Name = "Hero", Level = 10, AidCountry = TcontryN };
        var (s, _) = await h.EnterAsync(Hero, 1, 1, x: 100, z: 100, preSeeded: ch);
        ch.Hp = Math.Max(ch.Hp, 50);
        var obj = new RecallMon
        {
            Id = Obj, ObjType = type, OwnerId = Hero, RecallType = recallType, Level = 10, MaxHp = 100, Hp = 100, MaxMp = 100, Mp = 100,
            Channel = 1, PosX = 100, PosZ = 100, AidCountry = TcontryN, InMap = true,
        };
        foreach (var id in skills) obj.Skills.Add(new Skill { SkillId = id, Level = 1, Template = store.Skills[id] });
        if (type == OtSelf) ch.SelfObjs[Obj] = obj; else ch.Recalls[Obj] = obj;
        var mob = new Monster
        {
            Id = MobId, ChartId = 500, Level = 5, MaxHp = 5000, Hp = 5000, MaxMp = 100, Mp = 100, PosX = 100, PosZ = 100, Region = 7, Channel = 1,
            Country = TcontryN,
        };
        h.Service.SpawnMonster(mob);
        h.World.Clear();
        return (h, s, obj, mob);
    }

    private static byte[] Finish(byte type, ushort skill)
    {
        var w = new PacketWriter(Msg.CS_FINISHSKILL_ACK);
        w.WriteUInt32(Hero); w.WriteUInt32(Obj); w.WriteByte(type);
        w.WriteFloat(100); w.WriteFloat(0); w.WriteFloat(100);
        w.WriteUInt16(skill); w.WriteUInt32(0); w.WriteUInt32(0); w.WriteUInt16(0);
        w.WriteByte(1); w.WriteUInt32(MobId); w.WriteByte(OtMon);
        return w.ToArray();
    }

    private static byte[] Defend(byte type, ushort skill) => MapTestHarness.DefendReq(Obj, MobId, attackType: type, targetType: OtMon, skillId: skill, hostId: Hero);

    /// <summary>How many times the monster was hit so far (20 HP each).</summary>
    private static uint Hits(Monster mob) => (mob.MaxHp - mob.Hp) / 20;

    [Fact]
    public async Task ASummonsHits_WithoutItsCast_DoNothing()
    {
        var (h, s, _, mob) = await Setup(OtRecall, Main, Hit);

        for (int i = 0; i < 20; i++)
        {
            await h.Service.DispatchClientAsync(s, Finish(OtRecall, Hit));
            await h.Service.DispatchClientAsync(s, Defend(OtRecall, Hit));
        }

        Assert.Equal(0u, Hits(mob));
        Assert.Equal(40u, s.RefusedHits);
    }

    [Theory, InlineData(OtRecall, Main), InlineData(OtSelf, AutoAi)]
    public async Task ACast_AllowsOneHit(byte type, byte recallType)
    {
        var (h, s, _, mob) = await Setup(type, recallType, Hit);

        await h.Service.DispatchClientAsync(s, MapTestHarness.SkillUseReq(Obj, Hit, attackType: type));
        for (int i = 0; i < 5; i++) await h.Service.DispatchClientAsync(s, Finish(type, Hit));

        Assert.Equal(1u, Hits(mob));
    }

    [Fact]
    public async Task ACastOnCooldown_AllowsNoMoreHits()
    {
        var (h, s, _, mob) = await Setup(OtRecall, Main, Hit);

        for (int i = 0; i < 5; i++)
        {
            await h.Service.DispatchClientAsync(s, MapTestHarness.SkillUseReq(Obj, Hit, attackType: OtRecall));
            await h.Service.DispatchClientAsync(s, Finish(OtRecall, Hit));
        }

        Assert.Equal(1u, Hits(mob));
    }

    [Fact]
    public async Task TheOwnersCast_DoesNotPayForItsSummon()
    {
        var (h, s, _, mob) = await Setup(OtRecall, Main, Hit);
        h.Service.PayCast(s.Paid, Hit, new[] { (MobId, OtMon) });

        await h.Service.DispatchClientAsync(s, Finish(OtRecall, Hit));

        Assert.Equal(0u, Hits(mob));
    }

    [Fact]
    public async Task ASummonsPoison_TicksOnceASecond()
    {
        var (h, s, obj, mob) = await Setup(OtRecall, Main, Poison);
        mob.MaintainSkills.Add(new MaintainSkill
        {
            SkillId = Poison, Level = 1, AttackId = Obj, AttackType = OtRecall, HostId = Hero, HostType = OtPc,
            StartTick = h.Service.NowMs, MaintainTick = 60_000, Template = obj.Skills[0].Template,
        });

        for (int i = 0; i < 10; i++)
        {
            h.Service.NowMs += 1000;
            await h.Service.DispatchClientAsync(s, Finish(OtRecall, PoisonTick));
        }
        Assert.Equal(10u, Hits(mob));                                       // the honest rate loses none

        for (int i = 0; i < 20; i++) await h.Service.DispatchClientAsync(s, Finish(OtRecall, PoisonTick));
        Assert.InRange(Hits(mob), 10u, 15u);
    }

    [Theory, InlineData(Rain), InlineData(RainDrop)]
    public async Task APlacedObject_HitsAtItsSkillsPace(ushort skill)
    {
        var (h, s, _, mob) = await Setup(OtSelf, Placed, Rain);

        for (int i = 0; i < 20; i++)
        {
            await h.Service.DispatchClientAsync(s, Finish(OtSelf, skill));      // no cast: its client never sends one
            h.Service.NowMs += 1000;
        }
        Assert.Equal(20u, Hits(mob));                                       // the honest rate loses none

        for (int i = 0; i < 100; i++) await h.Service.DispatchClientAsync(s, Finish(OtSelf, skill));
        Assert.InRange(Hits(mob), 20u, 25u);
    }

    [Fact]
    public async Task APlacedObject_HitsOnlyWithItsOwnSkills()
    {
        var (h, s, _, mob) = await Setup(OtSelf, Placed, Rain);
        await h.Service.DispatchClientAsync(s, Finish(OtSelf, Blast));
        Assert.Equal(0u, Hits(mob));
    }

    [Fact]
    public async Task AMine_GoesOffOnce()
    {
        var (h, s, _, mob) = await Setup(OtRecall, Mine, Blast);

        for (int i = 0; i < 5; i++)                                          // its skill has no cooldown
        {
            await h.Service.DispatchClientAsync(s, MapTestHarness.SkillUseReq(Obj, Blast, attackType: OtRecall));
            await h.Service.DispatchClientAsync(s, Defend(OtRecall, Blast));
        }

        Assert.Equal(1u, Hits(mob));
        var del = new PacketReader(h.World.Last(Msg.MW_RECALLMONDEL_ACK)!);
        Assert.Equal(Hero, del.ReadUInt32()); del.ReadUInt32(); Assert.Equal(Obj, del.ReadUInt32());
    }

    [Fact]
    public async Task AnotherPlayer_CannotReportASummonsHitOnAMonster()
    {
        var (h, s, _, mob) = await Setup(OtRecall, Main, Hit);
        var (other, _) = await h.EnterAsync(2, 2, 2, name: "Other", x: 100, z: 100);
        await h.Service.DispatchClientAsync(s, MapTestHarness.SkillUseReq(Obj, Hit, attackType: OtRecall));

        await h.Service.DispatchClientAsync(other, Defend(OtRecall, Hit));
        Assert.Equal(0u, Hits(mob));

        await h.Service.DispatchClientAsync(s, Finish(OtRecall, Hit));       // and the owner's own hit is still there
        Assert.Equal(1u, Hits(mob));
    }

    [Fact]
    public async Task TheCrystalsAura_NeedsNoCast()
    {
        var (h, s, _, _) = await Setup(OtSelf, Crystal, Aura);
        var raw = MapTestHarness.DefendReq(Obj, Hero, attackType: OtSelf, targetType: OtPc, skillId: Aura, hostId: Hero);
        BitConverter.GetBytes(25_000u).CopyTo(raw, raw.Length - 4);          // dwRemainTick

        await h.Service.DispatchClientAsync(s, raw);

        Assert.Equal(Aura, Assert.Single(s.Char!.MaintainSkills).SkillId);
    }
}
