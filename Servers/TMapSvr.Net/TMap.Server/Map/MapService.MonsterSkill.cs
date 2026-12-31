using System.Diagnostics;
using TMap.Data;
using TMap.Protocol;

namespace TMap.Server.Map;

/// <summary>
/// Monster combat (M2): the monster's own skills and how it picks, gates and spends them — C++ <c>CTMonster::SelectSkill</c>
/// (TMonster.cpp:1461), <c>CanUseSkillNOW</c>, <c>GetTargetDistance</c>, <c>CanSilenceAttack</c>, <c>CTObjBase::CheckAttack</c>,
/// <c>CheckPrevAct</c> and <c>SkillUse</c>, plus the swing that <c>CTAICmdBeginAtk</c> / <c>CTAICmdAttack</c> announce.
///
/// <para>The damage itself is not dealt here: the host client plays the swing and reports where it lands with
/// <c>CS_DEFEND_REQ</c> (MapService.MonsterDefend.cs).</para>
/// </summary>
public sealed partial class MapService
{
    private const byte MonsterBaseSkillKind = 101;   // C++ MONSTER_BASE_SKILL_KIND (TMapType.h:89): silence does not stop it
    private const byte SdtStatusSilence = 2, SdtStatusFlash = 12, SdtStatusDark = 45, SdtStatusHypnosis = 53;   // SDT_STATUS_TYPE
    private const byte SdtRunaway = 1;                // SDT_AI_TYPE SDT_RUNAWAY

    // ======================================================================================
    // The AI clock
    // ======================================================================================

    private Func<long>? _aiClock;

    /// <summary>The clock the AI queue and the monsters' skill reuse run on, in ms. The C++ times both on
    /// <c>m_dwTick</c> (to the millisecond); by default (tests, DB-free) it is the 1 s map clock, and
    /// <see cref="UseRealAiClock"/> switches it to a real millisecond clock that <see cref="RunAiTick"/> drains.</summary>
    public long AiNowMs => _aiClock?.Invoke() ?? _tickSeconds * 1000L;

    /// <summary>Run the AI on a real millisecond clock (the live server): the queue is then drained by
    /// <see cref="RunAiTick"/>, called every few ms by the worker, instead of once a second.</summary>
    public void UseRealAiClock()
    {
        var sw = Stopwatch.StartNew();
        _aiClock = () => 1 + sw.ElapsedMilliseconds;   // never 0: a skill used at tick 0 would read as never used (m_dwUseTick)
    }

    /// <summary>Drain the AI commands that came due since the last call (the worker's fast AI timer).</summary>
    public void RunAiTick() => RunScheduledAi(AiNowMs);

    // ======================================================================================
    // The monster's skills
    // ======================================================================================

    /// <summary>C++ <c>CTAICmdRegen</c> (TAICmdRegen.cpp:87): the monster gets the chart's skills that exist in the skill
    /// chart, at level 1 (a <c>std::map</c> insert, so a skill listed twice is kept once).</summary>
    private void InitMonsterSkills(Monster mon, MonsterTemplate tpl)
    {
        mon.Skills.Clear();
        mon.NextSkill = null;
        foreach (var id in tpl.Skills)
            if (!mon.Skills.ContainsKey(id) && _templates.Skills.TryGetValue(id, out var t))
                mon.Skills[id] = new Skill { SkillId = id, Level = 1, Template = t };
    }

    /// <summary>C++ <c>CTObjBase::CheckPrevAct</c> (TObjBase.cpp:2939): no requirement, or the owner carries that buff.</summary>
    private static bool CheckPrevAct(IReadOnlyList<MaintainSkill> maintains, ushort actId)
    {
        if (actId == 0) return true;
        foreach (var m in maintains)
            if (m.SkillId == actId) return true;
        return false;
    }

    /// <summary>C++ <c>CTMonster::CanUseSkillNOW</c> (TMonster.cpp:1453): ready, affordable and its prerequisite buff on.
    /// (<c>m_dwAtkWaitTick</c> is only ever reset to 0 in the C++, so it adds nothing.)</summary>
    private bool CanUseSkillNow(Monster mon, Skill sk) =>
        sk.CanUse((uint)AiNowMs)
        && sk.GetRequiredHp(mon.MaxHp) <= mon.Hp
        && sk.GetRequiredMp(mon.MaxMp) <= mon.Mp
        && CheckPrevAct(mon.MaintainSkills, sk.Template!.PrevActiveId);

    /// <summary>C++ <c>CTMonster::GetTargetDistance()</c> (TMonster.cpp:1554): the distance to the target, both body sizes
    /// taken off. For a player target the C++ measures to the <b>host</b> (the player it is fighting is its host); a
    /// summon target is one of the host's. 0xFFFF with no host or no such target.</summary>
    private float MonsterTargetDistance(Monster mon)
    {
        const float none = 0xFFFF;
        if (FindHost(mon, mon.HostId)?.Char is not { } host) return none;
        float x, z, size;
        switch (mon.TargetType != 0 ? mon.TargetType : OtPc)
        {
            case OtPc: x = host.PosX; z = host.PosZ; size = ObjectSize / 2; break;
            case RecallMon.OtRecall or RecallMon.OtSelf or RecallMon.OtCompanion:
                var own = mon.TargetType switch
                {
                    RecallMon.OtRecall => host.Recalls.GetValueOrDefault(mon.TargetId),
                    RecallMon.OtSelf => host.SelfObjs.GetValueOrDefault(mon.TargetId),
                    _ => host.CompanionObjs.GetValueOrDefault(mon.TargetId),
                };
                if (own is null) return none;
                x = own.PosX; z = own.PosZ;
                size = _templates.MonsterTemplates.TryGetValue(own.ChartId, out var st) ? st.Size / 2 : ObjectSize / 2;
                break;
            default: return none;
        }
        float dx = x - mon.PosX, dz = z - mon.PosZ, pad = mon.Size + size;
        float dist = MathF.Sqrt(dx * dx + dz * dz);
        return dist > pad ? dist - pad : 0;
    }

    private const float ObjectSize = 1.0f;   // C++ OBJECT_SIZE (TMapType.h:68)

    /// <summary>
    /// C++ <c>CTMonster::SelectSkill</c> (TMonster.cpp:1461), line for line. Of the skills whose prerequisite buff is on,
    /// the ones whose range band holds the target compete first: a ready one beats one still cooling down, then the
    /// longer reuse wins among ready ones; among unready ones the larger minimum range, then the shorter reuse. A skill
    /// out of range but with a smaller minimum range is the fallback (<c>p2ND</c>), taken when nothing is in range or when
    /// the in-range pick is cooling down and the fallback is ready. The pick is announced to the host with
    /// <c>CS_MONSETSKILL_ACK</c> when <paramref name="isNew"/> or when it changed.
    /// </summary>
    private ushort SelectSkill(Monster mon, ClientSession? host, bool isNew)
    {
        if (host is null) return 0;

        ushort prev = mon.NextSkill?.SkillId ?? 0;
        float dist = MonsterTargetDistance(mon);
        Skill? next = null, second = null;

        foreach (var sk in mon.Skills.Values)
        {
            var t = sk.Template!;
            if (!CheckPrevAct(mon.MaintainSkills, t.PrevActiveId)) continue;

            if (dist >= t.MinRange && dist <= t.MaxRange)
            {
                var n = next?.Template;
                if (next is null) next = sk;
                else if (CanUseSkillNow(mon, next))
                {
                    if (CanUseSkillNow(mon, sk) && n!.ReuseDelay < t.ReuseDelay) next = sk;
                }
                else if (CanUseSkillNow(mon, sk)) next = sk;
                else if (n!.MinRange < t.MinRange) next = sk;
                else if (t.MinRange == n.MinRange && t.ReuseDelay < n.ReuseDelay) next = sk;
            }
            else if (t.MinRange < dist)
            {
                var p = second?.Template;
                if (second is null) second = sk;
                else if (CanUseSkillNow(mon, second))
                {
                    if (CanUseSkillNow(mon, sk) && (p!.ReuseDelay < t.ReuseDelay
                        || (p.ReuseDelay == t.ReuseDelay && p.MaxRange < t.MaxRange)))
                        second = sk;
                }
                else if (CanUseSkillNow(mon, sk)) second = sk;
                else if (p!.MinRange < t.MinRange) second = sk;
                else if (t.MinRange == p.MinRange && t.ReuseDelay < p.ReuseDelay) second = sk;
            }
        }

        if (next is not null && second is not null && !CanUseSkillNow(mon, next) && CanUseSkillNow(mon, second)
            && next.Template!.MinRange <= second.Template!.MinRange)
            next = second;
        next ??= second;
        mon.NextSkill = next;
        if (next is null) return 0;

        if (isNew || next.SkillId != prev)
            host.Send(BuildMonSetSkillAck(mon.Id, next.SkillId, next.Template!.MaxRange));
        return next.SkillId;
    }

    /// <summary>C++ <c>CTPlayer::SendCS_MONSETSKILL_ACK</c> (CSSender.cpp:3812): <c>dwMonID · wSkillID · wAtkRange</c>.</summary>
    internal static byte[] BuildMonSetSkillAck(uint monId, ushort skillId, ushort atkRange)
    {
        var w = new PacketWriter(Msg.CS_MONSETSKILL_ACK, capacity: 8);
        w.WriteUInt32(monId);
        w.WriteUInt16(skillId);
        w.WriteUInt16(atkRange);
        return w.ToArray();
    }

    /// <summary>C++ <c>CTObjBase::SkillUse</c> (TObjBase.cpp:4568): the skill's own reuse (with the attack speed of its
    /// kind), then the shared kind delay on every skill of the same kind.</summary>
    private void MonsterSkillUse(Monster mon, Skill sk, uint now)
    {
        var t = sk.Template!;
        uint rate = StatEngine.MonsterAtkSpeedRate(mon.MaintainSkills, t.SpeedApply);
        sk.UseSkill(now, StatEngine.MonsterAtkSpeed(mon.Race, mon.Class, t.SpeedApply, _templates), rate);
        if (t.KindDelay == 0) return;
        foreach (var other in mon.Skills.Values)
            if (other.Template!.Kind == t.Kind) other.UseKind(now, t.KindDelay, rate);
    }

    /// <summary>C++ <c>CTMonster::CanSilenceAttack</c> (TMonster.cpp:2347): a silence debuff stops every skill but the
    /// monster's base attack kind; an unknown skill can never be used.</summary>
    private bool CanSilenceAttack(Monster mon, ushort skillId)
    {
        if (!_templates.Skills.TryGetValue(skillId, out var tpl)) return false;
        if (tpl.Kind == MonsterBaseSkillKind) return true;
        foreach (var m in mon.MaintainSkills)
            if (m.Template is { } mt)
                foreach (var d in mt.Data)
                    if (d.Type == SkillTemplate.SdtStatus && d.Exec == SdtStatusSilence) return false;
        return true;
    }

    /// <summary>C++ <c>CTObjBase::CheckAttack</c> (TObjBase.cpp:2594) for a monster: not while fleeing for help, not for a
    /// monster that may never attack (<c>bCanAttack</c>), not while stunned, held, hypnotised, blinded (flash, dark) or
    /// running away from a fear.</summary>
    private static bool CheckAttack(Monster mon)
    {
        if (mon.Getaway || !mon.CanAttack) return false;
        foreach (var m in mon.MaintainSkills)
            if (m.Template is { } mt)
                foreach (var d in mt.Data)
                {
                    if (d.Type == SkillTemplate.SdtStatus && d.Exec is SdtStatusBlock or SdtStatusHold or SdtStatusHypnosis
                        or SdtStatusFlash or SdtStatusDark)
                        return false;
                    if (d.Type == SkillTemplate.SdtAi && d.Exec == SdtRunaway) return false;
                }
        return true;
    }

    /// <summary>The swing of C++ <c>CTAICmdBeginAtk</c> / <c>CTAICmdAttack</c>: <c>CS_MONATTACK_ACK</c> to the host alone (an
    /// area skill — <c>m_bTargetRange</c> — names the monster itself as the target), then <c>SkillUse</c>.</summary>
    private void MonsterSwing(Monster mon, ClientSession host, Skill sk)
    {
        bool self = sk.Template!.TargetRange != 0;
        host.Send(BuildMonsterAttackAck(mon, self ? mon.Id : mon.TargetId, self ? Monster.OtMon : mon.TargetType, sk.SkillId));
        MonsterSkillUse(mon, sk, (uint)AiNowMs);
    }
}
