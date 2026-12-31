using TMap.Data;
using TMap.Protocol;
using TMap.Server.Map;
using Xunit;

namespace TMap.Server.Tests;

/// <summary>A hit needs the cast that goes with it (MapService.PaidCasts.cs): a modified client that sends only the hits gets
/// nothing, and everything an honest client sends for one cast still lands.</summary>
public class PaidCastTests
{
    private const byte OtPc = 1, OtMon = 2, TcontryN = 3;
    private const ushort Hit = 200, Linked = 201, Triggered = 202, Poison = 210, PoisonTick = 211;
    private const uint Hero = 1, MonA = 0x30001, MonB = 0x30002;

    /// <summary>Takes exactly 20 HP off its target.</summary>
    private static SkillTemplate Skill(ushort id, uint reuse = 0, uint useMp = 0, ushort trigger = 0, uint duration = 0, byte targetHit = 1)
    {
        var t = new SkillTemplate(id, Kind: 0, UseMp: useMp, UseMpType: 1, UseHp: 0, UseHpType: 0, StartLevel: 1, MaxLevel: 10, NextLevel: 1,
            ReuseDelay: reuse, ReuseDelayInc: 0, LoopDelay: 0, KindDelay: 0, SpeedApply: 0, Positive: 0, MapId: 0xFFFF,
            Duration: duration, TargetHit: targetHit, TriggerId: trigger);
        t.Data.Add(new SkillDataRow(Action: 0, Type: 1, Attr: 1, Exec: 14, Inc: 2, Value: 20, ValueInc: 0, Calc: 0));
        return t;
    }

    private static SkillDataRow Status(byte exec, ushort skill) => new(Action: 0, Type: SkillTemplate.SdtStatus, Attr: 0, Exec: exec, Inc: 1, Value: skill, ValueInc: 0, Calc: 0);

    private static async Task<(MapTestHarness h, ClientSession s, Monster a, Monster b)> Setup(uint reuse = 0, uint useMp = 0)
    {
        var store = new TemplateStore();
        var hit = Skill(Hit, reuse, useMp);
        hit.Data.Add(Status(SkillTemplate.SdtStatusLink, Linked));
        var poison = Skill(Poison, duration: 4000);
        poison.Data.Add(Status(SkillTemplate.SdtStatusTimer, PoisonTick));
        foreach (var t in new[] { hit, Skill(Linked), Skill(Triggered, trigger: Hit), poison, Skill(PoisonTick) }) store.Skills[t.Id] = t;
        var ch = new Character { CharId = Hero, Name = "Hero", Level = 10, AidCountry = TcontryN };
        // All learned, so that a hit that lands is always worth 20 HP.
        foreach (var t in store.Skills.Values) ch.Skills.Add(new Skill { SkillId = t.Id, Level = 1, Template = t });
        var h = new MapTestHarness(store);
        h.Service.NowMs = 10_000;
        var (s, _) = await h.EnterAsync(Hero, 1, 1, x: 100, z: 100, preSeeded: ch);
        Monster Mob(uint id) => new()
        {
            Id = id, ChartId = 500, Level = 5, MaxHp = 1000, Hp = 1000, MaxMp = 100, Mp = 100, PosX = 100, PosZ = 100, Region = 7, Channel = 1,
            Country = TcontryN,
        };
        var (a, b) = (Mob(MonA), Mob(MonB));
        h.Service.SpawnMonster(a); h.Service.SpawnMonster(b);
        ch.Hp = Math.Max(ch.Hp, 50); ch.Mp = Math.Max(ch.Mp, 50);
        return (h, s, a, b);
    }

    private static Task Cast(MapTestHarness h, ClientSession s, ushort skill, params uint[] mons)
    {
        var w = new PacketWriter(Msg.CS_SKILLUSE_REQ);
        w.WriteUInt32(Hero); w.WriteByte(OtPc); w.WriteByte(1); w.WriteUInt16(0); w.WriteUInt16(skill); w.WriteByte(0);
        w.WriteUInt32(0); w.WriteUInt32(0); w.WriteFloat(100); w.WriteFloat(0); w.WriteFloat(100);
        w.WriteByte((byte)mons.Length);
        foreach (uint m in mons) { w.WriteUInt32(m); w.WriteByte(OtMon); w.WriteByte(1); }
        return h.Service.DispatchClientAsync(s, w.ToArray());
    }

    private static Task Finish(MapTestHarness h, ClientSession s, ushort skill, params uint[] mons)
    {
        var w = new PacketWriter(Msg.CS_FINISHSKILL_ACK);
        w.WriteUInt32(Hero); w.WriteUInt32(Hero); w.WriteByte(OtPc); w.WriteFloat(100); w.WriteFloat(0); w.WriteFloat(100);
        w.WriteUInt16(skill); w.WriteUInt32(0); w.WriteUInt32(0); w.WriteUInt16(0); w.WriteByte((byte)mons.Length);
        foreach (uint m in mons) { w.WriteUInt32(m); w.WriteByte(OtMon); }
        return h.Service.DispatchClientAsync(s, w.ToArray());
    }

    private static uint Lost(Monster m) => 1000 - m.Hp;

    [Fact]
    public async Task HitsWithoutACast_DoNothing()
    {
        var (h, s, a, _) = await Setup();
        for (int i = 0; i < 5; i++)
        {
            await Finish(h, s, Hit, MonA);
            await h.Service.DispatchClientAsync(s, MapTestHarness.DefendReq(Hero, MonA, skillId: Hit));
            await h.Service.DispatchClientAsync(s, MapTestHarness.DefendReq(Hero, MonA));                 // and with no skill at all
            await h.Service.DispatchClientAsync(s, MapTestHarness.DefendReq(99, MonA, skillId: Hit));     // or under another name
        }
        Assert.Equal(0u, Lost(a));
        Assert.Equal(20u, s.RefusedHits);
    }

    [Fact]
    public async Task OneCast_LandsOnce_WhicheverPacketCarriesIt()
    {
        var (h, s, a, _) = await Setup();
        await Cast(h, s, Hit, MonA);
        await Finish(h, s, Hit, MonA);
        await Finish(h, s, Hit, MonA);
        await h.Service.DispatchClientAsync(s, MapTestHarness.DefendReq(Hero, MonA, skillId: Hit));
        Assert.Equal(20u, Lost(a));

        await Cast(h, s, Hit, MonA);
        await h.Service.DispatchClientAsync(s, MapTestHarness.DefendReq(Hero, MonA, skillId: Hit));
        Assert.Equal(40u, Lost(a));
    }

    [Fact]
    public async Task ARefusedCast_PaysForNothing()
    {
        var (h, s, a, _) = await Setup(reuse: 5000);
        await Cast(h, s, Hit, MonA);
        await Cast(h, s, Hit, MonA);                       // still on cooldown
        await Finish(h, s, Hit, MonA);
        await Finish(h, s, Hit, MonA);
        Assert.Equal(20u, Lost(a));

        (h, s, a, _) = await Setup(useMp: 1_000_000);
        await Cast(h, s, Hit, MonA);                       // not enough MP
        await Finish(h, s, Hit, MonA);
        Assert.Equal(0u, Lost(a));
    }

    [Fact]
    public async Task ACancel_GivesTheCooldownBack_OnlyForACastThatDidNotHit()
    {
        var (h, s, a, _) = await Setup(reuse: 5000);
        Task Cancel() => h.Service.DispatchClientAsync(s,
            new PacketWriter(Msg.CS_CANCELSKILL_REQ).WriteByte(OtPc).WriteUInt32(Hero).WriteUInt16(Hit).ToArray());

        await Cast(h, s, Hit, MonA);
        await Cancel();
        await Finish(h, s, Hit, MonA);                     // cancelled: its hit is gone
        Assert.Equal(0u, Lost(a));

        await Cast(h, s, Hit, MonA);                       // and it can be cast again at once
        await Finish(h, s, Hit, MonA);
        Assert.Equal(20u, Lost(a));

        await Cancel();                                    // too late, it has hit: still on cooldown
        await Cast(h, s, Hit, MonA);
        await Finish(h, s, Hit, MonA);
        Assert.Equal(20u, Lost(a));
    }

    [Fact]
    public async Task EveryListedTarget_IsHit_InOnePacketOrSeveral()
    {
        var (h, s, a, b) = await Setup();
        await Cast(h, s, Hit, MonA, MonB);
        await Finish(h, s, Hit, MonA, MonB);
        await Cast(h, s, Hit, MonA, MonB);                 // arrows: each lands with its own packet
        await Finish(h, s, Hit, MonB);
        await Finish(h, s, Hit, MonA);
        Assert.Equal((40u, 40u), (Lost(a), Lost(b)));

        await Cast(h, s, Hit, MonA);                       // one listed: one hit
        await Finish(h, s, Hit, MonA, MonB);
        Assert.Equal((60u, 40u), (Lost(a), Lost(b)));
    }

    [Fact]
    public async Task ATargetListedTwice_IsHitTwice()
    {
        var (h, s, a, _) = await Setup();
        await Cast(h, s, Hit, MonA, MonA);
        for (int i = 0; i < 3; i++) await Finish(h, s, Hit, MonA);
        Assert.Equal(40u, Lost(a));
    }

    [Fact]
    public async Task CastsInARow_KeepTheirHits_UntilTooLate()
    {
        var (h, s, a, _) = await Setup();
        await Cast(h, s, Hit, MonA);
        await Cast(h, s, Hit, MonA);
        h.Service.NowMs += 10_000;                         // a long charge
        await Finish(h, s, Hit, MonA);
        Assert.Equal(20u, Lost(a));
        h.Service.NowMs += 21_000;
        await Finish(h, s, Hit, MonA);
        Assert.Equal(20u, Lost(a));
    }

    [Theory]
    [InlineData(Linked)]
    [InlineData(Triggered)]
    public async Task TheSkillsACastSetsOff_Land_EvenBeforeIt_ButNotAlone(ushort other)
    {
        var (h, s, _, b) = await Setup();
        await Finish(h, s, other, MonB);
        Assert.Equal(0u, Lost(b));

        await Cast(h, s, Hit, MonA);
        await Finish(h, s, other, MonB);                   // an explosion reaches a monster the cast did not list
        Assert.Equal(20u, Lost(b));
        for (int i = 0; i < 10; i++) await Finish(h, s, other, MonB);
        Assert.Equal(40u, Lost(b));                        // at most one from the cast and one per projectile
    }

    [Fact]
    public async Task ADebuffTicks_OnceASecond_UpToItsLastTick()
    {
        var (h, s, a, _) = await Setup();
        await Finish(h, s, PoisonTick, MonA);              // no poison yet
        Assert.Equal(0u, Lost(a));

        a.MaintainSkills.Add(new MaintainSkill
        {
            SkillId = Poison, Level = 1, AttackId = Hero, AttackType = OtPc, StartTick = h.Service.NowMs, MaintainTick = 4000,
            Template = s.Char!.Skills.First(k => k.SkillId == Poison).Template,
        });
        for (int i = 1; i <= 3; i++)
        {
            h.Service.NowMs += 1000;
            await Finish(h, s, PoisonTick, MonA);
            Assert.Equal(20u * (uint)i, Lost(a));
        }
        h.Service.NowMs += 1000;
        a.MaintainSkills.Clear();                          // it ended here just before the client's last tick
        await Finish(h, s, PoisonTick, MonA);
        Assert.Equal(80u, Lost(a));

        uint before = Lost(a);
        for (int i = 0; i < 50; i++) await Finish(h, s, PoisonTick, MonA);
        Assert.InRange(Lost(a) - before, 0u, 40u);         // no more than what was saved up
        h.Service.NowMs += 10_000;
        before = Lost(a);
        await Finish(h, s, PoisonTick, MonA);
        Assert.Equal(before, Lost(a));
    }

    [Fact]
    public async Task SomeoneElsesDebuff_GivesNoTicks()
    {
        var (h, s, a, _) = await Setup();
        a.MaintainSkills.Add(new MaintainSkill
        {
            SkillId = Poison, Level = 1, AttackId = 99, AttackType = OtPc, StartTick = h.Service.NowMs, MaintainTick = 4000,
            Template = s.Char!.Skills.First(k => k.SkillId == Poison).Template,
        });
        await Finish(h, s, PoisonTick, MonA);
        Assert.Equal(0u, Lost(a));
    }

    [Fact]
    public async Task LeavingTheMap_DropsTheCastsLeft()
    {
        var (h, s, _, _) = await Setup();
        await Cast(h, s, Hit, MonA);
        Assert.Single(s.Paid.Casts);
        h.State.LeaveWorld(s);
        Assert.Empty(s.Paid.Casts);
    }
}
