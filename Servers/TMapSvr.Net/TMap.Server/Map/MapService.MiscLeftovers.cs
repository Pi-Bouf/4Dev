using TMap.Data;
using TMap.Protocol;

namespace TMap.Server.Map;

/// <summary>
/// The last leftovers, batch S7g (C++ SSHandler.cpp:2281–2390 and 12550–12650, CSHandler.cpp:1694–1735, 10112, 12112 and 12424,
/// CSSender.cpp:528 and 4385).
/// <list type="bullet">
/// <item><b>Blood</b> (<c>MW_GETBLOOD_REQ</c>): the HP or MP a drain skill took (<c>MTYPE_HI</c> / <c>MTYPE_MI</c>) comes back
/// through the world to the attacker — the player, its summon, placed object or companion — up to its maximum, shown around.
/// The map sent the drain since the combat port, but nothing gave it back: draining did nothing. A monster's drain skill now sends
/// it too (MonsterHitsPlayer), as the C++ PerformSkill does for any attacker.</item>
/// <item><b>The magic mirror</b> (<c>SDT_STATUS_MAGICMIRROR</c>, "Wind Blessing" 311): a hostile physical skill that misses a
/// player under the mirror turns on its attacker — a player or a monster — as a normal hit from the mirror's holder.</item>
/// <item><b>The other self</b> (<c>CS_OTHERSELF_REQ</c>): the client asks how to draw another player's doppelganger — the host's
/// looks and gear.</item>
/// <item><b>SMS letters</b> (<c>CS_SMSSEND_REQ</c>, items 8301 / 8302): a message to a character or to one's own guild, queued in
/// <c>TGLOBAL_GSP.TSMSTABLE</c> for an SMS gateway (none in this stack); the item is used, and given back when the database
/// refuses.</item>
/// <item><c>CS_RESETHOST_REQ</c> does nothing (its C++ body is commented out).</item>
/// </list>
/// <para><b>Not ported:</b> <c>MW_MONTEMPT_REQ</c> (taming is set directly, MapService.Tame.cs) and <c>MW_MONTEMPTEVO_REQ</c> (5.0's
/// three-copy Evocate, left out by choice there); <c>MW_MAGICMIRROR_REQ</c> (only when the attacker is on another map server);
/// the mirror for a summon's hit and the mirror-type auto skill (<c>MTYPE_DAMAGE</c> back to the attacker — auto skills are not
/// ported).</para>
/// <para><b>C++ bugs fixed:</b> the SMS message was never cut to 80 characters (<c>strMsg.Left</c>'s result was dropped) — a longer
/// one failed in the database, and the item came back.</para>
/// </summary>
public sealed partial class MapService
{
    private const byte StatusMagicMirror = 17;                                                   // SDT_STATUS_MAGICMIRROR
    private const byte IkSmsGuild = 34, IkSmsPerson = 35;
    private const byte SmsNoInven = 1, SmsNoItem = 2, SmsNoGuild = 3, SmsInvalidItem = 5, SmsNotMyGuild = 6, SmsInternal = 7;   // SMS_RESULT
    private const int MaxSmsMsg = 80, MaxNameLength = 50;

    public ISmsStore? SmsStore { get; set; }

    // ================================ blood ================================

    /// <summary>C++ <c>OnMW_GETBLOOD_REQ</c>.</summary>
    private void OnMW_GETBLOOD_REQ(PacketReader r)
    {
        uint charId = r.ReadUInt32(), key = r.ReadUInt32(), atkId = r.ReadUInt32();
        byte atkType = r.ReadByte(), bloodType = r.ReadByte();
        uint blood = r.ReadUInt32();
        if (FindPlayer(charId, key) is not { IsMain: true, State: EnterState.InGame, Char: { } ch } s) return;

        if (atkType == OtPc)
        {
            if (ch.Hp == 0) return;
            uint maxHp = MaxHpFor(ch), maxMp = MaxMpFor(ch);
            ch.Hp = Blood(ch.Hp, maxHp, bloodType == MtypeHi ? blood : 0, bloodType == MtypeDamage ? blood : 0);
            if (bloodType == MtypeMi) ch.Mp = (uint)Math.Min((long)ch.Mp + blood, maxMp);
            BroadcastHpMp(s, ch);
            return;
        }
        if (atkType == Monster.OtMon)
        {
            if (_state.FindMonster(atkId) is not { Hp: > 0 } mon || mon.MapId != ch.MapId) return;
            mon.Hp = Blood(mon.Hp, mon.MaxHp, bloodType == MtypeHi ? blood : 0, bloodType == MtypeDamage ? blood : 0);
            if (bloodType == MtypeMi) mon.Mp = (uint)Math.Min((long)mon.Mp + blood, mon.MaxMp);
            foreach (var p in _state.PlayersAround(mon)) SendMonsterHpMp(p, mon);
            return;
        }
        IReadOnlyDictionary<uint, RecallMon>? own = atkType switch
        {
            RecallMon.OtRecall => ch.Recalls,
            RecallMon.OtSelf => ch.SelfObjs,
            RecallMon.OtCompanion => ch.CompanionObjs,
            _ => null,
        };
        if (own is null || !own.TryGetValue(atkId, out var m) || m is not { InMap: true, Hp: > 0 }) return;
        m.Hp = Blood(m.Hp, m.MaxHp, bloodType == MtypeHi ? blood : 0, bloodType == MtypeDamage ? blood : 0);
        if (bloodType == MtypeMi) m.Mp = (uint)Math.Min((long)m.Mp + blood, m.MaxMp);
        foreach (var p in _state.PlayersAround(m)) SendSummonHpMp(p, m);
    }

    /// <summary>HP after a drain's gain (up to the maximum) or a reflected loss (never below 1).</summary>
    private static uint Blood(uint hp, uint maxHp, uint gain, uint loss)
        => loss != 0 ? (hp > loss ? hp - loss : 1) : (uint)Math.Min((long)hp + gain, maxHp);

    // ================================ the magic mirror ================================

    /// <summary>C++ <c>OnCS_DEFEND_REQ</c> (CSHandler.cpp:1694): a miss that the defender's mirror turns back — a hostile physical
    /// skill, from someone else.</summary>
    private static bool MirrorTurns(Character defender, uint attackId, byte attackType, SkillTemplate? tpl, byte hitType)
        => hitType == HtMiss && tpl is { IsNegative: true } && tpl.GetAttackType() == SkillTemplate.SatPhysic
           && !(attackType == OtPc && attackId == defender.CharId)
           && BuffLayer.HasStatus(defender.MaintainSkills, StatusMagicMirror);

    /// <summary>A monster's own figures, for its skill turned back on it by a mirror.</summary>
    private static AttackerPower MonsterPower(Monster mon, Character holder) => new(
        mon.GetMinAp(), mon.GetMaxAp(), mon.GetMinAp(), mon.GetMaxAp(), 0, 0, mon.GetAttackLevel(), mon.GetCritProb(),
        IsMagic: false, IsLong: false, mon.Level, holder.Country, holder.AidCountry, TclassCount);

    // ================================ the other self ================================

    /// <summary>C++ <c>OnCS_OTHERSELF_REQ</c> → <c>SendCS_OTHERSELF_ACK</c>; then (as the C++ does) the asker's own summoned
    /// companion slot.</summary>
    private void OnCS_OTHERSELF_REQ(ClientSession s, PacketReader r)
    {
        uint hostId = r.ReadUInt32(), monId = r.ReadUInt32();
        if (s.State != EnterState.InGame || !s.IsMain || s.Char is not { } ch) return;
        if (_state.FindByChar(hostId)?.Char is not { } host) return;
        if (host.Recalls.TryGetValue(monId, out var mon))
        {
            var w = new PacketWriter(Msg.CS_OTHERSELF_ACK, capacity: 256);
            w.WriteUInt32(mon.Id); w.WriteUInt32(host.CharId); w.WriteString(host.Name);
            w.WriteUInt32(host.GuildId); w.WriteUInt32(host.Fame); w.WriteUInt32(host.FameColor); w.WriteString(host.GuildName);
            w.WriteByte(host.GuildPeer); w.WriteUInt32(host.TacticsId); w.WriteString(host.TacticsName);
            w.WriteByte(host.Class); w.WriteByte(host.Race); w.WriteByte(host.Country); w.WriteByte(host.AidCountry);
            w.WriteByte(host.Sex); w.WriteByte(host.Hair); w.WriteByte(host.Face); w.WriteByte(host.Body); w.WriteByte(host.Pants);
            w.WriteByte(host.Hand); w.WriteByte(host.Foot); w.WriteByte(host.HelmetHide); w.WriteByte(host.Level);
            w.WriteUInt32(host.GetPartyChiefId()); w.WriteUInt16(host.GetPartyId()); w.WriteUInt16(host.GetCommanderId());
            var gear = host.FindInven(Proto.InvenEquip)?.Items.OrderBy(i => i.ItemSlot).ToList() ?? new List<Item>();
            w.WriteByte((byte)gear.Count);
            foreach (var it in gear) it.WrapPacketClient(w, host.CharId);
            s.Send(w);
        }
        SendCS_UPDATESPAWNEDCOMPANION_REQ(s, ch.CompanionSlot);
    }

    // ================================ SMS letters ================================

    /// <summary>C++ <c>OnCS_SMSSEND_REQ</c> → <c>DM_SMSSEND</c>.</summary>
    private async Task OnCS_SMSSEND_REQ(ClientSession s, PacketReader r)
    {
        byte invenId = r.ReadByte(), slot = r.ReadByte(), type = r.ReadByte();
        string target = r.ReadString(), message = r.ReadString();
        if (s.State != EnterState.InGame || !s.IsMain || s.Char is not { } ch) return;
        if (s.Store.IsOpen || s.Deal.Status >= DealStart || target.Length > MaxNameLength) return;
        if (message.Length > MaxSmsMsg) message = message[..MaxSmsMsg];

        if (ch.FindInven(invenId) is not { } bag) { SendCS_SMSSEND_ACK(s, SmsNoInven, type, target); return; }
        if (bag.Items.FirstOrDefault(i => i.ItemSlot == slot) is not { } item) { SendCS_SMSSEND_ACK(s, SmsNoItem, type, target); return; }
        if (item.Template is not { Type: ItUse, Kind: IkSmsGuild or IkSmsPerson } tpl) { SendCS_SMSSEND_ACK(s, SmsInvalidItem, type, target); return; }
        if (tpl.Kind == IkSmsGuild)
        {
            if (ch.GuildId == 0) { SendCS_SMSSEND_ACK(s, SmsNoGuild, type, target); return; }
            if (ch.GuildName != target) { SendCS_SMSSEND_ACK(s, SmsNotMyGuild, type, target); return; }
        }

        ushort itemId = item.TemplateId;
        UseItemStack(s, invenId, bag, item, 1);
        int? ret = SmsStore is { } db ? await db.SaveSmsAsync(_opt.GroupId, type, ch.CharId, ch.GuildId, target, message) : null;
        if (s.Char != ch) return;
        byte result = ret is { } v ? (byte)v : SmsInternal;
        if (result != 0 && _templates.Item(itemId) is { } back)                               // DM_SMSSEND_ACK: the item back
        {
            var again = new Item { TemplateId = itemId, Template = back, Count = 1 };
            LinkItemAttr(again);
            if (CanPush(ch, new[] { again })) { PushTItem(s, new[] { again }); SendCS_MOVEITEM_ACK(s, MoveItemResult.Success); }
        }
        SendCS_SMSSEND_ACK(s, result, type, target);
    }

    private static void SendCS_SMSSEND_ACK(ClientSession s, byte result, byte type, string target)
    {
        var w = new PacketWriter(Msg.CS_SMSSEND_ACK);
        w.WriteByte(result); w.WriteByte(type); w.WriteString(target);
        s.Send(w);
    }
}
