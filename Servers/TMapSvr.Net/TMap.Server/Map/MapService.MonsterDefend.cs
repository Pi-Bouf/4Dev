using TMap.Data;
using TMap.Protocol;

namespace TMap.Server.Map;

/// <summary>
/// Monster combat (M2), the landed half of a monster's swing: C++ <c>OnCS_DEFEND_REQ</c> with a monster attacker
/// (CSHandler.cpp:1438) → <c>Defend</c> on whatever it hit. The host client reports where the skill lands; the server
/// takes the skill, its level and every figure from the monster (<c>pATTACK</c>), never from the report, and runs the same
/// <c>CalcDamage</c> as a player's skill: physical or magic, the skill's own damage rows, its debuff, its dispel and its
/// drain. A monster's heal or buff lands on itself or on another monster.
/// </summary>
public sealed partial class MapService
{
    /// <summary>
    /// C++ <c>OnCS_DEFEND_REQ</c>, monster attacker (CSHandler.cpp:1522-1700). The reporter is the host. The skill must
    /// exist, not be server-only (<c>bRunFromServer == 1</c>), fit the map, and the monster must own its trigger skill
    /// (<c>pATTACK-&gt;FindTSkill(m_wTriggerID)</c>), whose level (1) the hit uses.
    /// <para>Kept from before as guards, not in the C++: a dead monster lands nothing, and a report naming a monster
    /// that is not on the map is dropped (the C++ goes on with the client's own figures when it cannot find the attacker —
    /// a hole: a client could then send any power it likes against a player).</para>
    /// </summary>
    private void OnMonsterHitReport(ClientSession s, Character reporter, uint monId, uint targetId, byte targetType,
        ushort skillId, byte canSelect, uint actId, uint aniId,
        float atkX, float atkY, float atkZ, float defX, float defY, float defZ)
    {
        if (!_templates.Skills.TryGetValue(skillId, out var tpl)) return;                     // FindTSkill
        if (tpl.RunFromServer == 1 || (tpl.MapId != 0xFFFF && tpl.MapId != reporter.MapId)) return;
        if (_state.FindMonster(monId) is not { Hp: > 0 } mon || mon.MapId != reporter.MapId || mon.Channel != s.Channel)
        {
            _log.LogDebug("[mon] DEFEND report from char {Char}: no living mon {Mon} on its map/channel.", reporter.CharId, monId);
            return;
        }
        if (!mon.Skills.TryGetValue(tpl.TriggerId, out var atkSkill))                       // the monster's own trigger skill
        {
            _log.LogDebug("[mon] DEFEND report from char {Char}: mon {Mon} lacks trigger skill {Skill}.", reporter.CharId, monId, tpl.TriggerId);
            return;
        }
        if (tpl.CheckAttacker == 3 && targetType == Monster.OtMon && targetId == monId) return;

        var p = MonsterAttackPower(mon, tpl, atkSkill.Template!);
        byte level = atkSkill.Level;

        switch (targetType)
        {
            case OtPc:
                // FindTarget(pPlayer, OT_PC, id): a player on the reporter's map.
                if (_state.FindByChar(targetId) is not { State: EnterState.InGame, Char: { } target } ts
                    || ts.Channel != s.Channel || target.MapId != reporter.MapId)
                    return;
                if (!CanDuel(target, reporter)) return;                                           // C++ CanDuel(pAtkHost)
                if (target.Hp == 0 && !tpl.CanDefendAtDie()) return;
                if (!CheckPrevAct(target.MaintainSkills, tpl.TargetActiveId)) return;
                if (PickRandomSkill(tpl) is not { } cast) return;                                 // RandTransSkill / RandBuffSkill
                MonsterHitsPlayer(s, mon, p, cast, level, cast.Id, canSelect, ts, target, actId, aniId,
                    atkX, atkY, atkZ, defX, defY, defZ);
                return;

            case Monster.OtMon:
                // FindTarget(pPlayer, OT_MON, id): any monster on the map — the attacker itself for a self-buff or heal.
                if (_state.FindMonster(targetId) is not { } def || def.MapId != reporter.MapId || def.Channel != s.Channel) return;
                if (def == mon && reporter.Riding != 0) return;                                  // C++: a riding host can't report a self-cast
                // C++: no hostile skill on a monster of the attacker's country (or from a country-B attacker), unless neutral.
                byte atkCountry = GetAttackCountry(mon.Country, mon.AidCountry);
                if (def.Country != TcontryN && (atkCountry == TcontryB || atkCountry == def.Country) && tpl.IsNegative)
                    return;
                if (def.Hp == 0 && !tpl.CanDefendAtDie()) return;
                if (!CheckPrevAct(def.MaintainSkills, tpl.TargetActiveId)) return;
                if (PickRandomSkill(tpl) is not { } castM) return;
                MonsterHitsMonster(s, mon, p, castM, level, castM.Id, canSelect, def, actId, aniId, atkX, atkY, atkZ, defX, defY, defZ);
                return;

            case RecallMon.OtRecall or RecallMon.OtSelf or RecallMon.OtCompanion:
                // FindTarget(pPlayer, type, id): only the reporter's own summons.
                IReadOnlyDictionary<uint, RecallMon> own = targetType switch
                {
                    RecallMon.OtRecall => reporter.Recalls,
                    RecallMon.OtSelf => reporter.SelfObjs,
                    _ => reporter.CompanionObjs,
                };
                if (!own.TryGetValue(targetId, out var summon) || !summon.InMap) return;
                if (summon.Hp == 0 && !tpl.CanDefendAtDie()) return;
                if (!CheckPrevAct(summon.MaintainSkills, tpl.TargetActiveId)) return;
                if (PickRandomSkill(tpl) is not { } castS) return;
                MonsterHitsSummon(s, reporter, mon, p, castS, level, castS.Id, canSelect, summon, actId, aniId,
                    atkX, atkY, atkZ, defX, defY, defZ);
                return;
        }
    }

    /// <summary>C++ <c>OnCS_DEFEND_REQ</c> (CSHandler.cpp:1556-1582), a monster attacker: the physical band by the skill's
    /// range (<c>GetMinAP(bIsPysLong)</c>), the magic band, and the attack level and critical rate by the <b>trigger</b>
    /// skill's attack type (<c>GetCritical(pAtkSkill)</c>). The attack class is <c>TCLASS_COUNT</c> (not a player).</summary>
    private static AttackerPower MonsterAttackPower(Monster mon, SkillTemplate tpl, SkillTemplate trigger)
    {
        bool isLong = tpl.IsLongAttack();
        bool trigMagic = trigger.GetAttackType() == SkillTemplate.SatMagic;
        uint pMin = mon.GetMinAp(isLong), pMax = mon.GetMaxAp(isLong);
        return new AttackerPower(pMin, pMax, pMin, pMax, mon.GetMinMagicAp(), mon.GetMaxMagicAp(),
            trigMagic ? mon.GetMagicAtkLevel() : mon.GetAttackLevel(),
            trigMagic ? mon.GetCritMagicProb() : mon.GetCritProb(),
            IsMagic: tpl.GetAttackType() == SkillTemplate.SatMagic, IsLong: isLong, mon.Level, mon.Country, mon.AidCountry,
            TclassCount);
    }

    /// <summary>The four C++ <c>Defend</c> powers a monster hit's <c>CS_DEFEND_ACK</c> carries (all four, as computed).</summary>
    private static (uint, uint, uint, uint) MonsterAckPowers(in AttackerPower p) => (p.PysMin, p.PysMax, p.MgMin, p.MgMax);

    /// <summary>
    /// C++ <c>CTPlayer::Defend</c> with a monster attacker: the hit roll (<c>GetAtkHitType</c> on a player), the magic mirror,
    /// <c>CalcDamage</c> with the skill (physical or magic rows, the shield, the damage sharing), the skill's dispel, its
    /// debuff or buff, its drain, the player into battle, and its death (no PvP points: a monster killed it).
    /// </summary>
    private void MonsterHitsPlayer(ClientSession reporter, Monster mon, AttackerPower p, SkillTemplate tpl, byte level,
        ushort skillId, byte canSelect, ClientSession ts, Character target, uint actId, uint aniId,
        float atkX, float atkY, float atkZ, float defX, float defY, float defZ)
    {
        uint hostId = reporter.CharId;
        bool isMagic = p.IsMagic, isLong = p.IsLong;
        byte hitType = HitTypeVsPlayer(CombatRng, p.Crit, p.AttackLevel);
        if (MirrorTurns(target, mon.Id, Monster.OtMon, tpl, hitType))
        {   // the magic mirror: the monster takes its own skill, from the mirror's holder (MapService.MiscLeftovers.cs)
            HitMonster(target, p with { Country = target.Country, AidCountry = target.AidCountry }, target.CharId, OtPc,
                target.CharId, tpl, level, canSelect, mon, actId, aniId, skillId, forceMiss: false, triple: false,
                atkX, atkY, atkZ, defX, defY, defZ, forceHit: true);
            return;
        }

        target.EnterBattle(NowMs, RecoverInit);                                          // CTPlayer::Defend ChgMode(MT_BATTLE)
        uint maxHp = MaxHpFor(target), maxMp = MaxMpFor(target);
        var def = DamageTarget.Of(target, self: false, maxHp, maxMp, CombatRng, _templates, v => DistributeSkill(ts, target, v));
        var dmg = CalcDamage(p, def, tpl, level, hitType, isMagic, isLong);
        uint hpBefore = target.Hp, mpBefore = target.Mp;
        ApplyPlayerDamage(target, dmg, maxHp, maxMp);
        if (dmg.DamageHp > 0 && target.Hp != 0) CheckSoulHp(ts, target);                // C++ OnDamage (MapService.Soulmate.cs)

        byte atkHit = hitType == HtMiss ? HtMiss : target.Hp == 0 ? HtLastHit : dmg.Blocked ? HtBlock : hitType;
        if (hitType != HtMiss) SendLifeDrain(tpl, level, mon.Id, Monster.OtMon, hostId, dmg);

        // C++ Defend: a hostile skill, hit or miss, first ends the target's buffs that stop on being hit.
        if (tpl.IsNegative) EraseBuffByDefend(target.MaintainSkills, tpl, i => EraseMaintainPlayer(ts, target, i));
        // PerformSkill's SDT_CURE on a landed hit (a dispel), before the skill's own debuff lands.
        if (hitType != HtMiss && hpBefore != 0)
            foreach (var d in tpl.Data)
                if (d.Type == SkillTemplate.SdtCure && d.Exec is SctPosRemove or SctNegRemove)
                    StripMaintains(ts, target, positive: d.Exec == SctPosRemove);

        byte isMaintain = 0; uint maintainTick = 0;
        if (hitType != HtMiss && hpBefore != 0 && tpl.IsMaintainType())
        {
            uint apMin = p.ApMin(isMagic, isLong), apMax = p.ApMax(isMagic, isLong);
            var snap = new MaintainSnapshot(mon.Id, Monster.OtMon, hostId, OtPc, p.Crit, p.AttackLevel, p.Level,
                isMagic ? 0 : apMin, isMagic ? 0 : apMax, isMagic ? apMin : 0, isMagic ? apMax : 0,
                canSelect, p.Country, atkX, atkY, atkZ);
            if (ApplyMaintainToPlayer(ts, target, tpl, level, 0, snap, NowMs) is { } applied)
            {
                isMaintain = 1;
                maintainTick = applied.MaintainTick;
            }
        }

        var ack = BuildCS_DEFEND_ACK(mon.Id, hostId, target.CharId, OtPc, Monster.OtMon, actId, aniId,
            p.AttackLevel, p.Level, p.ApMin(isMagic, isLong), p.ApMax(isMagic, isLong), isMagic, p.Crit, canSelect,
            p.Country, p.AidCountry, skillId, level, atkHit, hitType != HtMiss, atkX, atkY, atkZ, defX, defY, defZ, dmg.Map,
            isMaintain, maintainTick, powers: MonsterAckPowers(p));
        // C++ Defend: CS_HPMP_ACK only when the hit changed something (bHPMP), with MP shown as 0 on a kill.
        bool hpmp = target.Hp != hpBefore || target.Mp != mpBefore;
        var viewers = _state.InView(ts).ToList();
        foreach (var v in viewers)
        {
            v.Send(ack);
            if (hpmp) SendSelfHpMp(v, target.CharId, maxHp, target.Hp, maxMp, target.Hp != 0 ? target.Mp : 0);
        }

        if (hitType == HtMiss || target.Hp != 0 || hpBefore == 0) return;
        PlayerDied(target, viewers);
        DropAggro(mon, _tickSeconds * 1000L);   // the corpse isn't a target — leave battle + clear the hate table
    }

    /// <summary>
    /// C++ <c>CTMonster::Defend</c> with a monster attacker: a monster's heal or buff on itself (an area skill names the
    /// monster itself) or on another monster, or — rarely — a hostile skill on a monster of another country. No hate (the
    /// C++ <c>SetAggro</c> ignores a monster attacker) and no loot credit (<c>m_mapDamage</c> only counts players).
    /// </summary>
    private void MonsterHitsMonster(ClientSession reporter, Monster atk, AttackerPower p, SkillTemplate tpl, byte level,
        ushort skillId, byte canSelect, Monster def, uint actId, uint aniId,
        float atkX, float atkY, float atkZ, float defX, float defY, float defZ)
    {
        uint hostId = reporter.CharId;
        bool isMagic = p.IsMagic, isLong = p.IsLong;
        bool corpse = def.Hp == 0;
        // GetAtkHitType on the defending monster: a going-home monster is always missed, else the level-scaled roll.
        byte hitType = def.Mode == MtGohome ? HtMiss
            : HitTypeVsMonster(CombatRng, _templates.Formula(isMagic ? FtypeMar : FtypePar), p.Level, def.Level,
                isMagic ? def.GetMagicDefLevel() : def.GetDefendLevel(), p.Crit, p.AttackLevel);
        var dmg = corpse ? new DamageResult(0, 0, new()) : CalcDamage(p, DamageTarget.Of(def), tpl, level, hitType, isMagic, isLong);

        if (!corpse && tpl.IsNegative) EraseBuffByDefend(def.MaintainSkills, tpl, i => EraseMaintainMonster(def, i));
        ApplyMonsterDamage(def, dmg);

        byte isMaintain = 0; uint maintainTick = 0;
        if (hitType != HtMiss && !corpse && tpl.IsMaintainType())
        {
            uint apMin = p.ApMin(isMagic, isLong), apMax = p.ApMax(isMagic, isLong);
            var snap = new MaintainSnapshot(atk.Id, Monster.OtMon, hostId, OtPc, p.Crit, p.AttackLevel, p.Level,
                isMagic ? 0 : apMin, isMagic ? 0 : apMax, isMagic ? apMin : 0, isMagic ? apMax : 0,
                canSelect, p.Country, atkX, atkY, atkZ);
            if (ApplyMaintainToMonster(def, tpl, level, 0, snap, NowMs) is { } applied)
            {
                isMaintain = 1;
                maintainTick = applied.MaintainTick;
            }
        }

        byte atkHit = hitType == HtMiss || corpse ? hitType : def.Hp == 0 ? HtLastHit : hitType;
        var ack = BuildCS_DEFEND_ACK(atk.Id, hostId, def.Id, Monster.OtMon, Monster.OtMon, actId, aniId,
            p.AttackLevel, p.Level, p.ApMin(isMagic, isLong), p.ApMax(isMagic, isLong), isMagic, p.Crit, canSelect,
            p.Country, p.AidCountry, skillId, level, atkHit, hitType != HtMiss, atkX, atkY, atkZ, defX, defY, defZ, dmg.Map,
            isMaintain, maintainTick, powers: MonsterAckPowers(p));
        foreach (var v in _state.PlayersAround(def))
        {
            v.Send(ack);
            SendMonsterHpMp(v, def);
        }

        if (hitType != HtMiss && !corpse && def.Hp == 0) OnMonsterDeath(def);
    }

    /// <summary>C++ <c>CTRecallMon::Defend</c> with a monster attacker, on one of the reporter's summons: the hit roll on
    /// the summon's defence levels, <c>CalcDamage</c> with the skill, its debuff, the summon into battle, and its death.</summary>
    private void MonsterHitsSummon(ClientSession reporter, Character owner, Monster mon, AttackerPower p, SkillTemplate tpl,
        byte level, ushort skillId, byte canSelect, RecallMon target, uint actId, uint aniId,
        float atkX, float atkY, float atkZ, float defX, float defY, float defZ)
    {
        bool isMagic = p.IsMagic, isLong = p.IsLong;
        uint defLevel = SummonDefendLevel(target, owner, _templates, magic: isMagic);
        byte hitType = HitTypeVsMonster(CombatRng, _templates.Formula(isMagic ? FtypeMar : FtypePar), p.Level, target.Level,
            defLevel, p.Crit, p.AttackLevel);
        var dmg = CalcDamage(p, DamageTarget.Of(target, owner, _templates), tpl, level, hitType, isMagic, isLong);
        uint hpBefore = target.Hp;
        if (dmg.DamageHp > 0) target.Hp = target.Hp > (uint)dmg.DamageHp ? target.Hp - (uint)dmg.DamageHp : 0;   // C++ OnDamage
        else if (dmg.DamageHp < 0) target.Hp = (uint)Math.Min((long)target.MaxHp, (long)target.Hp - dmg.DamageHp);
        if (dmg.DamageMp > 0) target.Mp = target.Mp > (uint)dmg.DamageMp ? target.Mp - (uint)dmg.DamageMp : 0;
        else if (dmg.DamageMp < 0) target.Mp = (uint)Math.Min((long)target.MaxMp, (long)target.Mp - dmg.DamageMp);
        SummonEnterBattle(target);                                      // CTRecallMon::OnDamage → ChgMode(MT_BATTLE)

        byte isMaintain = 0; uint maintainTick = 0;
        if (hitType != HtMiss && hpBefore != 0 && tpl.IsMaintainType())
        {
            uint apMin = p.ApMin(isMagic, isLong), apMax = p.ApMax(isMagic, isLong);
            var snap = new MaintainSnapshot(mon.Id, Monster.OtMon, reporter.CharId, OtPc, p.Crit, p.AttackLevel, p.Level,
                isMagic ? 0 : apMin, isMagic ? 0 : apMax, isMagic ? apMin : 0, isMagic ? apMax : 0,
                canSelect, p.Country, atkX, atkY, atkZ);
            if (ApplyMaintainToSummon(target, tpl, level, 0, snap) is { } applied)
            {
                isMaintain = 1;
                maintainTick = applied.MaintainTick;
            }
        }

        byte atkHit = hitType == HtMiss ? HtMiss : target.Hp == 0 ? HtLastHit : dmg.Blocked ? HtBlock : hitType;
        var ack = BuildCS_DEFEND_ACK(mon.Id, reporter.CharId, target.Id, target.ObjType, Monster.OtMon, actId, aniId,
            p.AttackLevel, p.Level, p.ApMin(isMagic, isLong), p.ApMax(isMagic, isLong), isMagic, p.Crit, canSelect,
            p.Country, p.AidCountry, skillId, level, atkHit, hitType != HtMiss, atkX, atkY, atkZ, defX, defY, defZ, dmg.Map,
            isMaintain, maintainTick, powers: MonsterAckPowers(p));
        foreach (var v in _state.PlayersAround(mon))
        {
            v.Send(ack);
            if (target.Hp != hpBefore) SendSummonHpMp(v, target);
        }
        if (hpBefore != 0 && target.Hp == 0) SummonDied(reporter, owner, target);
    }
}
