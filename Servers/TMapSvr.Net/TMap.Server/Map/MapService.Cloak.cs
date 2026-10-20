using TMap.Protocol;

namespace TMap.Server.Map;

/// <summary>
/// Cloaks, batch S7e (C++ CSHandler.cpp:16352 and 20874–20995, CSSender.cpp:5692 and 6863–6945).
/// <list type="bullet">
/// <item><b>The guild mark</b> (<c>CS_REGGUILDCLOAK_REQ</c>): a guild member puts its guild's mark on a cloak (or takes it off) —
/// the cloak keeps the wearer's id in <c>IEV_GUILD</c>; leaving the guild takes it off (<c>ResetCloak</c>, MapService.Guild.cs).</item>
/// <item><b>Custom cloaks</b>: the account's looks (<c>TCUSTOMCLOAKTABLE</c>, <c>CS_CUSTOMCLOAK_LIST_REQ</c>) put on the worn cloak
/// (<c>IEV_CUSTOMTEX</c>) for 4000 medals, or taken off with look 0; shown around.</item>
/// </list>
/// <para><b>C++ bugs fixed:</b> the custom look's check (<c>TGetCustomCloak</c>) ignored the look asked for — owning any look let one
/// wear every look — and the medals were taken even when the look was refused; not enough medals got no answer at all (now a
/// refusal). The cloaks' new marks and looks are saved with the item (the C++ waited for the next full save).</para>
/// </summary>
public sealed partial class MapService
{
    private const byte ItDefensiveCloak = 2, IkBackCloak = 19, EsBack = 4;                     // IT_DEFENSIVE, IK_BACK, ES_BACK
    private const uint CustomCloakPrice = 4000;

    /// <summary>C++ <c>OnCS_REGGUILDCLOAK_REQ</c>.</summary>
    private void OnCS_REGGUILDCLOAK_REQ(ClientSession s, PacketReader r)
    {
        byte invenId = r.ReadByte(), itemId = r.ReadByte(), reg = r.ReadByte();
        if (s.State != EnterState.InGame || !s.IsMain || s.Char is not { } ch || ch.GuildId == 0) return;
        if (ch.FindInven(invenId) is not { } inv || inv.Items.FirstOrDefault(i => i.ItemSlot == itemId) is not { Count: > 0 } item) return;
        if (item.Template is not { Type: ItDefensiveCloak, Kind: IkBackCloak }) return;
        if (reg != 0 && item.Ext[Item.IevGuild] == ch.CharId) return;

        item.Ext[Item.IevGuild] = reg != 0 ? ch.CharId : 0;
        EnqueueItemSave(s, invenId, item);
        var w = new PacketWriter(Msg.CS_REGGUILDCLOAK_ACK, capacity: 4);
        w.WriteByte(0); w.WriteByte(invenId); w.WriteByte(itemId); w.WriteByte(reg);
        s.Send(w);
    }

    /// <summary>C++ <c>OnCS_CUSTOMCLOAK_LIST_REQ</c>: read again on each ask.</summary>
    private async Task OnCS_CUSTOMCLOAK_LIST_REQ(ClientSession s)
    {
        if (s.State != EnterState.InGame || !s.IsMain || s.Char is not { } ch) return;
        if (!await LoadCustomCloaks(s, ch)) return;
        var w = new PacketWriter(Msg.CS_CUSTOMCLOAK_LIST_ACK, capacity: 2 + ch.CustomCloaks.Count * 10);
        w.WriteUInt16((ushort)ch.CustomCloaks.Count);
        foreach (var (id, created) in ch.CustomCloaks) { w.WriteUInt16(id); w.WriteInt64(created); }
        s.Send(w);
    }

    /// <summary>C++ <c>OnCS_CUSTOMCLOAK_CHANGE_REQ</c>: an owned look (read again, as the C++ asks <c>TGetCustomCloak</c>) or 0 put
    /// on the worn cloak.</summary>
    private async Task OnCS_CUSTOMCLOAK_CHANGE_REQ(ClientSession s, PacketReader r)
    {
        ushort lookId = r.ReadUInt16();
        if (s.State != EnterState.InGame || !s.IsMain || s.Char is not { } ch) return;
        if (lookId != 0 && !await LoadCustomCloaks(s, ch)) return;
        if (ch.FindInven(Proto.InvenEquip)?.Items.FirstOrDefault(i => i.ItemSlot == EsBack) is not { } cloak) return;
        if (ch.Medals < CustomCloakPrice || (lookId != 0 && !ch.CustomCloaks.ContainsKey(lookId)))
        {
            SendCS_CUSTOMCLOAK_CHANGE_ACK(s, ch.CharId, 0, 0);
            return;
        }

        cloak.Ext[Item.IevCustomTex] = lookId;
        EnqueueItemSave(s, Proto.InvenEquip, cloak);
        ch.Medals -= CustomCloakPrice;
        s.Send(new PacketWriter(Msg.CS_UPDATEMEDALS_REQ, capacity: 4).WriteUInt32(ch.Medals));
        SendCS_CUSTOMCLOAK_CHANGE_ACK(s, ch.CharId, lookId, 1);
        foreach (var p in _state.Neighbors(s)) SendCS_CUSTOMCLOAK_CHANGE_ACK(p, ch.CharId, lookId, 1);
    }

    /// <summary>C++ <c>CTBLCustomCloakTable</c>: the account's looks. False when the player left meanwhile.</summary>
    private async Task<bool> LoadCustomCloaks(ClientSession s, Character ch)
    {
        var rows = SecureStore is { } db ? await Safe(() => db.LoadCustomCloaksAsync(s.UserId), new List<(ushort, long)>()) : new();
        if (s.Char != ch) return false;
        ch.CustomCloaks.Clear();
        foreach (var (id, created) in rows) ch.CustomCloaks[id] = created;
        return true;
    }

    private static void SendCS_CUSTOMCLOAK_CHANGE_ACK(ClientSession s, uint charId, ushort lookId, byte ret)
    {
        var w = new PacketWriter(Msg.CS_CUSTOMCLOAK_CHANGE_ACK, capacity: 7);
        w.WriteUInt32(charId); w.WriteUInt16(lookId); w.WriteByte(ret);
        s.Send(w);
    }
}
