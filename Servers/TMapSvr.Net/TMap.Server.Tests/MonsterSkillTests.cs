using TMap.Data;
using TMap.Protocol;
using TMap.Server.Map;
using Xunit;

namespace TMap.Server.Tests;

/// <summary>
/// Monster combat (M2): the C++ <c>SelectSkill</c> pick (range band, reuse readiness, the <c>CS_MONSETSKILL_ACK</c> to the
/// host), the <c>BeginAtk</c> swing and its gates (<c>CheckAttack</c>, <c>CanSilenceAttack</c>), and the landed hit
/// resolved with the monster's own skill (magic, debuffs, self-buffs, the trigger skill).
/// </summary>
public class MonsterSkillTests
{
    private const ushort Melee = 700, Ranged = 710, Heavy = 720, Magic = 734, Hold = 750, Buff = 760, Base = 770;
    private const ushort HoldDebuff = 900, FearDebuff = 901, SilenceDebuff = 902, Orphan = 711, Borrowed = 713;

    private static SkillTemplate Skill(ushort id, ushort min = 0, ushort max = 2, uint reuse = 0, byte kind = 0,
        byte positive = 0, uint duration = 0, ushort trigger = 0)
        => new(id, kind, 0, 0, 0, 0, 1, 1, 0, reuse, 0, 0, 0, 0, positive, 0xFFFF, Duration: duration,
            MinRange: min, MaxRange: max, TriggerId: trigger == 0 ? id : trigger);

    private static SkillDataRow Damage(byte attr = 1) => new(0, 1 /* SDT_ABILITY */, attr, 30 /* MTYPE_DAMAGE */, 5, 100, 0, 0);
    private static SkillDataRow Status(byte exec, byte type = 6 /* SDT_STATUS */) => new(3 /* SA_BUFF */, type, 0, exec, 1, 0, 0, 0);

    private static TemplateStore Store(params ushort[] monSkills)
    {
        var t = new TemplateStore();
        void Add(SkillTemplate s, params SkillDataRow[] rows) { foreach (var r in rows) s.Data.Add(r); t.Skills[s.Id] = s; }
        Add(Skill(Melee, reuse: 1500), Damage());
        Add(Skill(Ranged, min: 3, max: 30, reuse: 5000), Damage(2));
        Add(Skill(Heavy, reuse: 6000), Damage());
        Add(Skill(Magic, max: 30), Damage(attr: 3));
        Add(Skill(Hold, duration: 5000), Damage(), Status(8 /* SDT_STATUS_HOLD */));
        Add(Skill(Buff, positive: 1, duration: 5000), new SkillDataRow(3, 1, 1, 12, 5, 180, 0, 0));
        Add(Skill(Base, kind: 101), Damage());
        Add(Skill(Orphan, trigger: 712), Damage());
        Add(Skill(Borrowed, trigger: Melee), Damage());
        Add(Skill(HoldDebuff, duration: 5000), Status(8));
        Add(Skill(FearDebuff, duration: 5000), Status(1 /* SDT_RUNAWAY */, type: 7 /* SDT_AI */));
        Add(Skill(SilenceDebuff, duration: 5000), Status(2 /* SDT_STATUS_SILENCE */));
        var skills = monSkills.Length == 0 ? new[] { Melee } : monSkills;
        t.MonsterTemplates[500] = new MonsterTemplate(500, 5, 0, Skill1: skills[0],
            Skill2: skills.Length > 1 ? skills[1] : (ushort)0, Skill3: skills.Length > 2 ? skills[2] : (ushort)0);
        return t;
    }

    private static AiCommandTemplate Cmd(uint id, AiCommandKind kind) => new(id, kind);

    /// <summary>The live engage chain: AT_ENTERLB → ChgHost → ChgMode → BeginAtk.</summary>
    private static AiScript Engage()
    {
        var s = new AiScript(1);
        s.Bind((byte)AiTrigger.EnterLb, 0, new AiBinding(Cmd(6, AiCommandKind.ChgHost), 0, false));
        s.Bind((byte)AiTrigger.AiComplete, 6, new AiBinding(Cmd(7, AiCommandKind.ChgMode), 0, false));
        s.Bind((byte)AiTrigger.AiComplete, 7, new AiBinding(Cmd(8, AiCommandKind.BeginAtk), 0, false));
        return s;
    }

    private static Monster Mob() => new()
    {
        Id = 0x50001, ChartId = 500, Level = 5, MaxHp = 1000, Hp = 1000, MaxMp = 50, Mp = 50,
        PosX = 100, PosZ = 100, StartX = 100, StartZ = 100, Status = 1, Country = 3, Region = 7, Channel = 1, MapId = 0,
        AtkMin = 20, AtkMax = 20, AttackLevel = 10, Ai = Engage(),
    };

    private static async Task<(MapTestHarness h, ClientSession s, FakeClientChannel c, Character ch, Monster mon)> Setup(
        TemplateStore store, float px = 101, Action<Monster>? tweak = null)
    {
        var h = new MapTestHarness(store);
        var ch = new Character { CharId = 1, Name = "Victim", MaxHp = 100, Hp = 100, MaxMp = 50, Mp = 50 };
        var (s, c) = await h.EnterAsync(1, 1, 1, x: px, z: 100, preSeeded: ch);
        var mon = Mob();
        tweak?.Invoke(mon);
        h.Service.SpawnMonster(mon);
        h.Service.CombatRng = new FixedRandom(0);
        await h.Service.OnTimerAsync();                                      // the clock off 0 (a reuse armed at 0 reads as unused)
        c.Clear();
        return (h, s, c, ch, mon);
    }

    private static void Engage(MapTestHarness h, Monster mon) => h.Service.OnAiEvent(mon, AiTrigger.EnterLb, 0, 1, 1, 1);

    private static List<(ushort Skill, ushort Range)> SetSkills(FakeClientChannel c) => c.WithId(Msg.CS_MONSETSKILL_ACK)
        .Select(p => { var r = new PacketReader(p); Assert.Equal(0x50001u, r.ReadUInt32()); return (r.ReadUInt16(), r.ReadUInt16()); })
        .ToList();

    private static ushort SwungSkill(FakeClientChannel c, out uint targetId, out byte targetType)
    {
        var r = new PacketReader(c.Last(Msg.CS_MONATTACK_ACK)!);
        r.ReadUInt32(); targetId = r.ReadUInt32(); r.ReadByte(); targetType = r.ReadByte();
        return r.ReadUInt16();
    }

    private static MaintainSkill On(TemplateStore t, ushort id) => new() { SkillId = id, Template = t.Skills[id] };

    // ================================ the pick ================================

    [Fact]
    public async Task AtRange_TheRangedSkillIsPicked_AnnouncedToTheHost_AndSwung()
    {
        var (h, _, c, _, mon) = await Setup(Store(Melee, Ranged), px: 110);   // 10 apart, 9 once both bodies are off

        Engage(h, mon);

        Assert.Equal((Ranged, (ushort)30), SetSkills(c)[0]);                  // CS_MONSETSKILL_ACK: the skill and its reach
        Assert.Equal(Ranged, SwungSkill(c, out var target, out var type));
        Assert.Equal((1u, (byte)1), (target, type));                         // at the player
    }

    [Fact]
    public async Task InMelee_TheMeleeSkillIsPicked()
    {
        var (h, _, c, _, mon) = await Setup(Store(Melee, Ranged), px: 101);

        Engage(h, mon);

        Assert.Equal(Melee, SetSkills(c)[0].Skill);
        Assert.Equal(Melee, SwungSkill(c, out _, out _));
    }

    [Fact]
    public async Task OfTwoReadySkills_TheLongerReuseGoesFirst_ThenTheReadyOneTakesOver()
    {
        var (h, _, c, _, mon) = await Setup(Store(Melee, Heavy));

        Engage(h, mon);

        Assert.Equal(Heavy, SwungSkill(c, out _, out _));                    // both ready: the longer reuse (6000 > 1500)
        Assert.Equal(new[] { Heavy, Melee }, SetSkills(c).Select(x => x.Skill));   // Heavy cools down: Melee is announced
        Assert.Same(mon.Skills[Melee], mon.NextSkill);
        Assert.False(mon.Skills[Heavy].CanUse((uint)h.Service.AiNowMs));
    }

    [Fact]
    public async Task AnAreaSkill_NamesTheMonsterItselfAsTheTarget()
    {
        var store = Store(Melee);
        store.Skills[Melee] = store.Skills[Melee] with { TargetRange = 4 };
        var (h, _, c, _, mon) = await Setup(store);

        Engage(h, mon);

        SwungSkill(c, out var target, out var type);
        Assert.Equal((mon.Id, Monster.OtMon), (target, type));
    }

    // ================================ the gates ================================

    [Fact]
    public async Task AMonsterThatMayNotAttack_NeverEngages()
    {
        var (h, _, c, _, mon) = await Setup(Store(), tweak: m => m.CanAttack = false);

        Engage(h, mon);

        Assert.Equal((byte)0, mon.Mode);                                     // ChgMode refused (C++ CheckAttack)
        Assert.False(c.Has(Msg.CS_MONATTACK_ACK));
    }

    [Theory]
    [InlineData(HoldDebuff)]
    [InlineData(FearDebuff)]
    public async Task AHeldOrFrightenedMonster_DoesNotSwing(ushort debuff)
    {
        var store = Store();
        var (h, _, c, _, mon) = await Setup(store, tweak: m => m.MaintainSkills.Add(On(store, debuff)));

        Engage(h, mon);

        Assert.False(c.Has(Msg.CS_MONATTACK_ACK));
    }

    [Fact]
    public async Task Silence_StopsASkill_ButNotTheBaseAttackKind()
    {
        var store = Store(Melee);
        var (h, _, c, _, mon) = await Setup(store, tweak: m => m.MaintainSkills.Add(On(store, SilenceDebuff)));
        Engage(h, mon);
        Assert.False(c.Has(Msg.CS_MONATTACK_ACK));

        var store2 = Store(Base);
        var (h2, _, c2, _, mon2) = await Setup(store2, tweak: m => m.MaintainSkills.Add(On(store2, SilenceDebuff)));
        Engage(h2, mon2);
        Assert.Equal(Base, SwungSkill(c2, out _, out _));                    // MONSTER_BASE_SKILL_KIND (101) still swings
    }

    // ================================ the landed hit ================================

    [Fact]
    public async Task AMagicSkill_HitsWithTheMonstersMagicPower()
    {
        var (h, s, c, ch, mon) = await Setup(Store(Magic), tweak: m => { m.MagicAp = 50; m.MagicAtkLevel = 10; });

        await h.Service.DispatchClientAsync(s, MapTestHarness.MonsterHitReq(mon.Id, 1, Magic));

        Assert.Equal(50u, ch.Hp);                                            // the magic band (50), not the melee 20
        var r = new PacketReader(c.Last(Msg.CS_DEFEND_ACK)!);
        r.ReadUInt32(); r.ReadUInt32(); r.ReadByte(); r.ReadByte(); r.ReadUInt32(); r.ReadByte();
        r.ReadUInt32(); r.ReadUInt32(); r.ReadByte(); r.ReadUInt32(); r.ReadByte(); r.ReadByte(); r.ReadUInt16(); r.ReadByte();
        Assert.Equal((20u, 20u, 50u, 50u), (r.ReadUInt32(), r.ReadUInt32(), r.ReadUInt32(), r.ReadUInt32()));   // all four powers
    }

    [Fact]
    public async Task AMonsterSkillsDebuff_StaysOnThePlayer()
    {
        var (h, s, c, ch, mon) = await Setup(Store(Hold));

        await h.Service.DispatchClientAsync(s, MapTestHarness.MonsterHitReq(mon.Id, 1, Hold));

        Assert.Equal(80u, ch.Hp);
        var held = Assert.Single(ch.MaintainSkills);
        Assert.Equal((Hold, mon.Id, Monster.OtMon), (held.SkillId, held.AttackId, held.AttackType));
        var r = new PacketReader(c.Last(Msg.CS_DEFEND_ACK)!);
        r.ReadUInt32(); r.ReadUInt32(); r.ReadByte(); r.ReadByte(); r.ReadUInt32(); r.ReadByte(); r.ReadUInt32(); r.ReadUInt32();
        Assert.Equal(1, r.ReadByte());                                       // bIsMaintain
    }

    [Fact]
    public async Task AMonstersBuffOnItself_Lands()
    {
        var (h, s, c, _, mon) = await Setup(Store(Buff));

        await h.Service.DispatchClientAsync(s, MapTestHarness.DefendReq(mon.Id, mon.Id, attackType: Monster.OtMon,
            targetType: Monster.OtMon, skillId: Buff));

        Assert.Equal(Buff, Assert.Single(mon.MaintainSkills).SkillId);
        Assert.Equal(1000u, mon.Hp);
        Assert.True(c.Has(Msg.CS_DEFEND_ACK));
    }

    [Fact]
    public async Task TheHitNeedsTheTriggerSkill_NotTheReportedOne()
    {
        // Orphan is the monster's, but its trigger (712) is not: refused. Borrowed is not the monster's, but its trigger
        // (700) is: it lands (C++ pATTACK->FindTSkill(m_wTriggerID)).
        var (h, s, _, ch, mon) = await Setup(Store(Melee, Orphan));

        await h.Service.DispatchClientAsync(s, MapTestHarness.MonsterHitReq(mon.Id, 1, Orphan));
        Assert.Equal(100u, ch.Hp);

        await h.Service.DispatchClientAsync(s, MapTestHarness.MonsterHitReq(mon.Id, 1, Borrowed));
        Assert.Equal(80u, ch.Hp);
    }

    [Fact]
    public async Task AServerOnlySkill_IsNeverTakenFromAReport()
    {
        var store = Store(Melee);
        store.Skills[Melee] = store.Skills[Melee] with { RunFromServer = 1 };
        var (h, s, _, ch, mon) = await Setup(store);

        await h.Service.DispatchClientAsync(s, MapTestHarness.MonsterHitReq(mon.Id, 1, Melee));

        Assert.Equal(100u, ch.Hp);
    }
}
