using System.Runtime.InteropServices;
using TMap.Data;

namespace TMap.Server.Map;

/// <summary>
/// A hit from a player or its summon lands only when it goes with a skill it paid for. <c>CS_SKILLUSE_REQ</c> checks and
/// takes the HP, MP and cooldown; the hit comes later in its own packet (<c>CS_FINISHSKILL_ACK</c>, or <c>CS_DEFEND_REQ</c> for the client's
/// exceptions list). Without this link a modified client sends only the hits, in a loop, for free.
///
/// <para>The C++ has a ledger too (<c>m_vUsedSkill</c>), but for ordinary skills a miss is only logged. Here it is refused.</para>
///
/// <para>What an honest client sends, and what allows it:</para>
/// <list type="bullet">
/// <item><b>The skill itself</b>, once per target the cast listed (a missile skill lists a target several times), plus once
/// on oneself (client <c>CheckAttackMaintain</c>).</item>
/// <item><b>Its linked skills</b> (<c>SDT_STATUS_LINK</c>, or <c>wTriggerID</c>): an explosion around the target, say. The
/// client picks those targets itself, so only the hits per target are limited.</item>
/// <item><b>The ticks of a buff or debuff</b> (<c>SDT_STATUS_TIMMER</c>), one a second while this player's effect is on the
/// target — see <see cref="TakeTick"/>. This also covers effects from an item or loaded at login.</item>
/// <item><b>An aura</b>: the client of whoever stands in it reports it, while its owner has it on.</item>
/// <item><b>A "skill" placed object</b> (Rain of Arrows, Ice Rain…): its client never announces its hits, it hits once per
/// skill delay for as long as the object lives — see <see cref="TakePulse"/>.</item>
/// </list>
/// <para>A summon keeps its own paid casts: a buff or a hit of its own can be reported by another player's client.</para>
/// </summary>
public sealed partial class MapService
{
    private const uint CastLifeMs = 30_000;     // the longest charge is 10 s, then the animation and the projectile
    private const uint TickLifeMs = 5_000;      // a tick's own linked hits; also how late a last tick may come
    private const uint DotTickMs = 1_000;       // client TDOT_TICK
    private const int MaxPaidCasts = 256, FirstTicks = 2, MaxSavedTicks = 5;   // saved ticks: a lagging client sends several at once
    private const ushort BattleMarkSkill = 803; // client TBATTLE_SKILL: a report on oneself that changes nothing

    /// <summary>Skill → the skills a cast of it sets off, linked or triggered.</summary>
    private Dictionary<ushort, HashSet<ushort>>? _setsOff;

    /// <summary>Records a cast that went through, so its hits are accepted.</summary>
    public void PayCast(PaidHits paid, ushort skillId, IReadOnlyCollection<(uint Id, byte Type)> targets, uint lifeMs = CastLifeMs)
    {
        paid.Casts.RemoveAll(c => Past(c.Until));
        if (paid.Casts.Count >= MaxPaidCasts) paid.Casts.RemoveAt(0);

        int listed = Math.Max(1, targets.Count);
        int perTarget = targets.Count == 0 ? 1 : targets.GroupBy(t => t).Max(g => g.Count());
        var cast = new PaidCast(skillId, NowMs + lifeMs) { OwnHitsLeft = listed };
        cast.PerTarget[skillId] = perTarget;
        // Linked skills go off from the cast itself and from each projectile that lands.
        var open = new Queue<ushort>();
        open.Enqueue(skillId);
        while (open.TryDequeue(out ushort from))
            foreach (ushort next in SetsOff(from))
                if (cast.PerTarget.TryAdd(next, Math.Min(cast.PerTarget[from] * (listed + 1), byte.MaxValue)))
                    open.Enqueue(next);
        paid.Casts.Add(cast);
    }

    /// <summary>Takes back the last cast of a skill, for a cancel; false when there is none or it has already hit.</summary>
    private static bool TakeBackCast(ClientSession s, ushort skillId)
    {
        var casts = s.Paid.Casts;
        int i = casts.FindLastIndex(c => c.SkillId == skillId);
        if (i < 0 || casts[i].Used.Count > 0) return false;
        casts.RemoveAt(i);
        return true;
    }

    private bool Past(uint tick) => unchecked((int)(tick - NowMs)) < 0;

    private IReadOnlyCollection<ushort> SetsOff(ushort skillId)
    {
        if (_setsOff is null)
        {
            var all = new Dictionary<ushort, HashSet<ushort>>();
            void Add(ushort from, ushort to)
            {
                if (!all.TryGetValue(from, out var set)) all[from] = set = new();
                set.Add(to);
            }
            foreach (var t in _templates.Skills.Values)
            {
                if (t.TriggerId != 0 && t.TriggerId != t.Id) Add(t.TriggerId, t.Id);
                foreach (var d in t.Data)
                    if (d.Type == SkillTemplate.SdtStatus && d.Exec == SkillTemplate.SdtStatusLink) Add(t.Id, d.Value);
            }
            _setsOff = all;
        }
        return _setsOff.TryGetValue(skillId, out var found) ? found : Array.Empty<ushort>();
    }

    /// <summary>Whether the sender's hit is one it may make, using it up. A refused one is logged.</summary>
    private bool TakeHit(ClientSession s, Character ch, uint attackId, ushort skillId, uint targetId, byte targetType)
    {
        if (skillId == BattleMarkSkill && targetType == OtPc && targetId == ch.CharId) return true;
        if (IsAuraOf(s, ch, attackId, skillId)) return true;
        if (attackId == ch.CharId && (TakeCastHit(s.Paid, ch.CharId, OtPc, skillId, targetId, targetType)
            || TakeTick(s.Paid, ch.CharId, OtPc, skillId, targetId, targetType)))
            return true;
        return RefuseHit(s, attackId, OtPc, skillId, targetId, targetType);
    }

    /// <summary><see cref="TakeHit"/> for a summon or placed object; <paramref name="s"/> is whoever reports the hit.</summary>
    private bool TakeSummonHit(ClientSession s, RecallMon m, ushort skillId, uint targetId, byte targetType)
        => !(m.RecallType == TrecallMine && m.DeleteAsked)            // it went off already (ExplodeMine)
              && (IsAuraOf(m, skillId)
                  || TakePulse(m, skillId, targetId, targetType)
                  || TakeCastHit(m.Paid, m.Id, m.ObjType, skillId, targetId, targetType)
                  || TakeTick(m.Paid, m.Id, m.ObjType, skillId, targetId, targetType))
           || RefuseHit(s, m.Id, m.ObjType, skillId, targetId, targetType);

    private bool RefuseHit(ClientSession s, uint attackId, byte attackType, ushort skillId, uint targetId, byte targetType)
    {
        // One line for the first, then one every hundred: a cheating client must not fill the log.
        if (s.RefusedHits++ % 100 == 0)
            _log.LogWarning("Hit from char {Char} without a cast: {AttackType}:{Attack} skill {Skill} on {Type}:{Target}; dropped ({Count} so far).",
                s.CharId, attackType, attackId, skillId, targetType, targetId, s.RefusedHits);
        return false;
    }

    private bool TakeCastHit(PaidHits paid, uint attackId, byte attackType, ushort skillId, uint targetId, byte targetType)
    {
        bool self = targetType == attackType && targetId == attackId;
        foreach (var cast in paid.Casts)
        {
            if (Past(cast.Until) || !cast.PerTarget.TryGetValue(skillId, out int most)) continue;
            bool counted = skillId == cast.SkillId && !self;
            if (counted && cast.OwnHitsLeft == 0) continue;
            ref int used = ref CollectionsMarshal.GetValueRefOrAddDefault(cast.Used, (skillId, targetType, targetId), out _);
            if (used >= most) continue;
            used++;
            if (counted) cast.OwnHitsLeft--;
            return true;
        }
        return false;
    }

    /// <summary>A tick of the attacker's effect on the target: one a second, a few saved up for a client that lags, and the
    /// last one may come just after the effect ended here.</summary>
    private bool TakeTick(PaidHits paid, uint attackId, byte attackType, ushort skillId, uint targetId, byte targetType)
    {
        var key = (skillId, targetType, targetId);
        var effect = MaintainsOn(targetId, targetType)?.FirstOrDefault(m => m.AttackId == attackId && m.AttackType == attackType
            && m.Template is { } t && t.Data.Any(d => d.Type == SkillTemplate.SdtStatus && d.Exec == SkillTemplate.SdtStatusTimer && d.Value == skillId));
        uint until;
        if (effect is not null) until = (effect.StartTick == 0 ? NowMs : effect.StartTick + effect.MaintainTick) + TickLifeMs;
        else if (paid.Ticks.TryGetValue(key, out var known) && !Past(known.Until)) until = known.Until;
        else return false;

        if (!TakeSaved(paid, key, DotTickMs, until)) return false;
        if (SetsOff(skillId).Count > 0) PayCast(paid, skillId, Array.Empty<(uint, byte)>(), TickLifeMs);   // a poison cloud's tick spreads around
        return true;
    }

    /// <summary>A hit of a "skill" placed object, or of the skill it sets off around it: one per target each time the skill's
    /// delay goes by (client <c>CalcRECALL</c>: <c>m_dwDelay</c>, the same number as <c>dwReuseDelay</c>).</summary>
    private bool TakePulse(RecallMon m, ushort skillId, uint targetId, byte targetType)
    {
        if (!m.IsSelf || m.RecallType != TrecallSkill || MaintainsOn(targetId, targetType) is null) return false;
        if (m.Skills.FirstOrDefault(k => k.SkillId == skillId || SetsOff(k.SkillId).Contains(skillId))?.Template is not { ReuseDelay: > 0 } tpl)
            return false;
        return TakeSaved(m.Paid, (skillId, targetType, targetId), tpl.ReuseDelay, NowMs + MaxSavedTicks * tpl.ReuseDelay);
    }

    /// <summary>Uses one of the hits that come back one per <paramref name="period"/>, up to <see cref="MaxSavedTicks"/>.</summary>
    private bool TakeSaved(PaidHits paid, (ushort, byte, uint) key, uint period, uint until)
    {
        if (!paid.Ticks.TryGetValue(key, out var ticks))
        {
            if (paid.Ticks.Count >= MaxPaidCasts)
                foreach (var old in paid.Ticks.Where(t => Past(t.Value.Until)).Select(t => t.Key).ToList()) paid.Ticks.Remove(old);
            ticks = (FirstTicks, NowMs, 0);
        }
        uint gained = (NowMs - ticks.Since) / period;
        ticks.Left = (int)Math.Min(ticks.Left + (long)gained, MaxSavedTicks);
        ticks.Since += gained * period;
        ticks.Until = until;
        bool ok = ticks.Left > 0;
        if (ok) ticks.Left--;
        paid.Ticks[key] = ticks;
        return ok;
    }

    private List<MaintainSkill>? MaintainsOn(uint targetId, byte targetType) => targetType switch
    {
        OtPc => _state.FindByChar(targetId)?.Char?.MaintainSkills,
        Monster.OtMon => _state.FindMonster(targetId)?.MaintainSkills,
        _ => _state.FindRecall(targetType, targetId)?.MaintainSkills,
    };

    /// <summary>An aura spreading from a player on the sender's map that has it on.</summary>
    private bool IsAuraOf(ClientSession s, Character ch, uint attackId, ushort skillId)
        => _templates.Skill(skillId) is { IsPositive: true, ORadius: > 0 }
           && _state.FindByChar(attackId) is { Char: { } owner } os && os.Channel == s.Channel && owner.MapId == ch.MapId
           && owner.MaintainSkills.Any(m => m.SkillId == skillId);

    /// <summary>A summon's own aura. The Protection Crystal has it from the start; another summon turns it on first.</summary>
    private bool IsAuraOf(RecallMon m, ushort skillId)
        => _templates.Skill(skillId) is { IsPositive: true, ORadius: > 0 } && m.Skills.Any(k => k.SkillId == skillId)
           && (m.RecallType == TrecallMaintain || m.MaintainSkills.Any(b => b.SkillId == skillId));
}

/// <summary>What a player or a summon may still hit with (MapService.PaidCasts.cs).</summary>
public sealed class PaidHits
{
    public List<PaidCast> Casts { get; } = new();
    /// <summary>Hits that come back with time: an effect's ticks, a placed object's pulses.</summary>
    public Dictionary<(ushort Skill, byte Type, uint Id), (int Left, uint Since, uint Until)> Ticks { get; } = new();

    public void Clear() { Casts.Clear(); Ticks.Clear(); }
}

/// <summary>A cast that went through, and the hits it still allows (MapService.PaidCasts.cs).</summary>
public sealed class PaidCast(ushort skillId, uint until)
{
    public ushort SkillId { get; } = skillId;
    public uint Until { get; } = until;
    /// <summary>Hits of the cast skill itself still to come, over all targets but the caster.</summary>
    public int OwnHitsLeft { get; set; }
    /// <summary>The cast skill and the ones it sets off → the most hits on one target.</summary>
    public Dictionary<ushort, int> PerTarget { get; } = new();
    public Dictionary<(ushort Skill, byte Type, uint Id), int> Used { get; } = new();
}
