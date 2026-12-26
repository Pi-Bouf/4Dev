using TLogin.Protocol;

namespace TBot;

/// <summary>
/// <c>--Bot:Scenario=chat</c> (needs <c>--Bot:Account3</c>): chat through the map and the world, with the kingdom checks. A and B
/// are of one kingdom; C, standing with them, is made an enemy (its kingdom changed while offline and put back after). A's nearby
/// line reaches B, not C; A's map line goes through the world and back, to B, not C; A's whisper reaches B (A's echo carries B's
/// name), one to C is dropped; A and B make a party and A's party line reaches B through the world, not C; a whisper to
/// "Administrator" with no operator online answers that none is; A's trade with C is refused (CANTDEAL), with B it is asked.
/// Lines start with a letter past F, so the flood check reads no size, and A sends fewer than nine (no steady-beat ban).
/// </summary>
public static partial class Scenarios
{
    private const byte ChatWhisper = 0, ChatNear = 1, ChatMap = 2, ChatParty = 4, ChatOperator = 7;
    private const byte EnemyCountry = 0, DealCantDeal = 13;

    private static async Task<int> RunChatAsync(BotConfig cfg)
    {
        if (cfg.Account3.Length == 0) { Console.Error.WriteLine("the chat scenario needs --Bot:Account3"); return 2; }
        var db = new GameDb(cfg.GameConnectionString);
        uint idC = await FirstChar(db, cfg.Account3);
        var saved = await db.RowAsync("SELECT bCountry FROM TCHARTABLE WHERE dwCharID=@p0", (int)idC);
        if (saved is null) { Console.Error.WriteLine("C has no character"); return 2; }
        try
        {
            await db.ExecAsync("UPDATE TCHARTABLE SET bCountry=@p1 WHERE dwCharID=@p0", (int)idC, (int)EnemyCountry);
            ChatLife(cfg);
        }
        finally
        {
            await Task.Delay(2500);                                              // the logout saves land first
            await db.ExecAsync("UPDATE TCHARTABLE SET bCountry=@p1 WHERE dwCharID=@p0", (int)idC, saved[0]);
            Console.WriteLine($"[{DateTime.Now:HH:mm:ss}] C's kingdom put back ({saved[0]})");
        }
        return PrintResults();
    }

    private static PacketWriter Chat(string from, byte group, string to, string talk)
        => Req(CS_CHAT_REQ, w => { w.WriteString(from); w.WriteByte(group); w.WriteUInt32(0); w.WriteString(to); w.WriteString(talk); });

    private static (byte Group, uint Sender, string Name, string Talk) ChatLine(PacketReader p)
        => Read(p, r => (r.ReadByte(), r.ReadUInt32(), r.ReadString(), r.ReadString()));

    private static void ChatLife(BotConfig cfg)
    {
        using var a = new Bot(Clone(cfg, cfg.Account, "[A]"));
        using var b = new Bot(Clone(cfg, cfg.Account2, "[B]"));
        using var c = new Bot(Clone(cfg, cfg.Account3, "[C]"));
        a.Enter(); b.Enter(); c.Enter();
        Thread.Sleep(1500);
        string nameA = a.Spawn.Name, nameB = b.Spawn.Name, nameC = c.Spawn.Name;
        var bots = new[] { a, b, c };
        void Clear() { foreach (var x in bots) x.Discard(CS_CHAT_ACK); }
        PacketReader? Heard(Bot x, string talk, int ms = 5000) => x.TryWait(CS_CHAT_ACK, p => ChatLine(p).Talk == talk, ms);

        // Nearby: the map itself, B hears, C (an enemy) does not.
        Clear();
        a.Send(Chat(nameA, ChatNear, "", "near line"));
        var nearB = Heard(b, "near line");
        var nearC = Heard(c, "near line", 1500);
        Check("chat: A's nearby line reaches B (group near, A's id and name)", nearB is not null && ChatLine(nearB) is var n
            && (n.Group, n.Sender, n.Name) == (ChatNear, a.CharId, nameA), Describe(nearB));
        Check("chat: … but not C, of the other kingdom (CanTalk, missing before)", nearC is null, Describe(nearC));

        // Map line: through the world and back (it never reached anyone before S8a).
        Clear();
        a.Send(Chat(nameA, ChatMap, "", "map line"));
        var mapB = Heard(b, "map line");
        var mapA = Heard(a, "map line");
        var mapC = Heard(c, "map line", 1500);
        Check("chat: A's map line comes back through the world to B (group map)", mapB is not null && ChatLine(mapB) is var m
            && (m.Group, m.Sender, m.Name) == (ChatMap, a.CharId, nameA), Describe(mapB));
        Check("chat: … and to A itself", mapA is not null, Describe(mapA));
        Check("chat: … not to C, of the other kingdom", mapC is null, Describe(mapC));

        // Whispers.
        Clear();
        a.Send(Chat(nameA, ChatWhisper, nameB, "psst line"));
        var wB = Heard(b, "psst line");
        var wA = Heard(a, "psst line");
        Check("chat: A's whisper reaches B (A's name)", wB is not null && ChatLine(wB) is var wb
            && (wb.Group, wb.Sender, wb.Name) == (ChatWhisper, a.CharId, nameA), Describe(wB));
        Check("chat: A's own echo carries B's name (fixed: it carried A's)", wA is not null && ChatLine(wA).Name == nameB, Describe(wA));

        Clear();
        a.Send(Chat(nameA, ChatWhisper, nameC, "secret line"));
        var wC = Heard(c, "secret line", 2500);
        var wAc = Heard(a, "secret line", 500);
        Check("chat: A's whisper to C, an enemy, is dropped (the world refuses it, no echo)", wC is null && wAc is null, $"{Describe(wC)} / {Describe(wAc)}");

        // Party line through the world.
        a.Send(Req(CS_PARTYADD_REQ, w => { w.WriteString(nameB); w.WriteByte(0); }));
        b.TryWait(CS_PARTYJOINASK_ACK);
        b.Send(Req(CS_PARTYJOIN_REQ, w => { w.WriteString(nameA); w.WriteByte(0); w.WriteByte(0); }));
        var joined = b.TryWait(CS_PARTYJOIN_ACK);
        a.TryWait(CS_PARTYJOIN_ACK);
        Check("chat: A and B make a party", joined is not null, Describe(joined));
        Thread.Sleep(700);
        Clear();
        a.Send(Chat(nameA, ChatParty, "", "team line"));
        var pB = Heard(b, "team line");
        var pA = Heard(a, "team line");
        var pC = Heard(c, "team line", 1500);
        Check("chat: A's party line reaches B through the world (group party)", pB is not null && ChatLine(pB) is var pb
            && (pb.Group, pb.Sender, pb.Name) == (ChatParty, a.CharId, nameA), Describe(pB));
        Check("chat: … A sees its own, C does not", pA is not null && pC is null, $"{Describe(pA)} / {Describe(pC)}");

        // A whisper to the operators, none online.
        Clear();
        a.Send(Chat(nameA, ChatWhisper, "Administrator", "help line"));
        var op = a.TryWait(CS_CHAT_ACK, p => ChatLine(p).Group == ChatOperator, 5000);
        Check("chat: a whisper to Administrator with no operator online is answered by an operator line from no one",
            op is not null && ChatLine(op) is var o && o.Sender == 0 && o.Name == "Administrator", op is null ? "none" : $"{ChatLine(op)}");

        // Trades: the kingdom check on the invite.
        a.Send(Req(CS_DEALITEMASK_REQ, w => w.WriteString(nameC)));
        var refused = a.TryWait(CS_DEALITEMEND_ACK);
        Check("chat: A's trade with C, an enemy, is refused (CANTDEAL, missing before)", refused is not null
            && Read(refused, r => (r.ReadByte(), r.ReadString())) == (DealCantDeal, nameC) && c.TryWait(CS_DEALITEMASK_ACK, timeoutMs: 500) is null, Describe(refused));
        a.Send(Req(CS_DEALITEMASK_REQ, w => w.WriteString(nameB)));
        var asked = b.TryWait(CS_DEALITEMASK_ACK);
        Check("chat: A's trade with B is asked", asked is not null && Read(asked, r => r.ReadString()) == nameA, Describe(asked));

        foreach (var bot in bots)
            Check($"byte check: every packet to {bot.Tag} decodes with a valid checksum", bot.BadPackets == 0, $"{bot.BadPackets} of {bot.Received.Count} corrupt");
    }
}
