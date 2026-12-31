using System.Diagnostics;
using TLogin.Protocol;

namespace TBot;

/// <summary>
/// <c>--Bot:Scenario=monstercombat</c>: a monster fighting back, on the live chart. A stands by spawn 4200 (map 0) and strikes a
/// level-2 monster (770) once; it follows, and A reports it within reach (<c>CS_ENTERAB_REQ</c>, as the client does). The monster picks its skill and tells A (<c>CS_MONSETSKILL_ACK</c>), swings at A
/// (<c>CS_MONATTACK_ACK</c>) at its skill's pace, and A reports each swing back the way the client does (<c>CS_DEFEND_REQ</c>):
/// the hit is resolved with the monster's own skill and figures. A report with a skill the monster lacks is refused.
/// A's position and HP are put back.
/// </summary>
public static partial class Scenarios
{
    private const ushort CS_DEFEND_REQ = M + 0x0020, CS_ENTERAB_REQ = M + 0x001A, CS_MONATTACK_ACK = M + 0x0031, CS_MONSETSKILL_ACK = M + 0x00DC;

    private static async Task<int> RunMonsterCombatAsync(BotConfig cfg)
    {
        var db = new GameDb(cfg.GameConnectionString);
        uint idA = await FirstChar(db, cfg.Account);
        var pos = await db.RowAsync("SELECT wMapID, fPosX, fPosY, fPosZ, dwHP FROM TCHARTABLE WHERE dwCharID=@p0", (int)idA);
        try
        {
            await db.ExecAsync("UPDATE TCHARTABLE SET wMapID=0, fPosX=3716, fPosY=87.23, fPosZ=548 WHERE dwCharID=@p0", (int)idA);
            await MonsterCombat(cfg, db);
        }
        finally
        {
            await Task.Delay(2500);
            if (pos is not null)
                await db.ExecAsync("UPDATE TCHARTABLE SET wMapID=@p1, fPosX=@p2, fPosY=@p3, fPosZ=@p4, dwHP=@p5 WHERE dwCharID=@p0",
                    (int)idA, pos[0], pos[1], pos[2], pos[3], pos[4]);
            Console.WriteLine($"[{DateTime.Now:HH:mm:ss}] A's position and HP put back");
        }
        return PrintResults();
    }

    /// <summary>A monster's hit as the client reports it (CSSender.cpp SendCS_DEFEND_REQ, attacker OT_MON → target A).</summary>
    private static PacketWriter MonsterHit(Bot a, uint mon, ushort skill) => Req(CS_DEFEND_REQ, w =>
    {
        w.WriteUInt32(a.CharId); w.WriteUInt32(mon); w.WriteUInt32(a.CharId);   // host, attacker, target
        w.WriteByte(2); w.WriteByte(1); w.WriteUInt16(0);                       // OT_MON → OT_PC, party
        w.WriteUInt32(0); w.WriteUInt32(0); w.WriteByte(1); w.WriteUInt16(0);   // act, ani, channel, map
        w.WriteByte(2);                                                         // attacker level
        for (int i = 0; i < 4; i++) w.WriteUInt32(0);                           // powers: the server takes the monster's own
        w.WriteUInt16(0); w.WriteUInt16(0); w.WriteByte(0); w.WriteByte(0);     // trans HP/MP, curse, equip special
        w.WriteByte(1); w.WriteByte(0); w.WriteByte(0); w.WriteUInt16(0); w.WriteByte(0);   // select, countries, AL, CP
        w.WriteUInt16(skill); w.WriteByte(1);
        for (int i = 0; i < 6; i++) w.WriteFloat(i % 3 == 1 ? a.Spawn.Y : i % 3 == 0 ? a.Spawn.X : a.Spawn.Z);
        w.WriteUInt32(0);
    });

    private static async Task MonsterCombat(BotConfig cfg, GameDb db)
    {
        var owned = new List<ushort>();
        var row = await db.RowAsync("SELECT wSkill1, wSkill2, wSkill3, wSkill4 FROM TMONSTERCHART WHERE wID=@p0", (int)FieldMon);
        if (row is not null) owned.AddRange(row.Select(Convert.ToUInt16).Where(s => s != 0));

        using var a = new Bot(Clone(cfg, cfg.Account, "[A]"));
        a.Enter();
        Thread.Sleep(2000);

        uint mon = LivingMonsters(a, FieldMon).FirstOrDefault();
        Check("monster combat: a living 770 by A", mon != 0, $"skills {string.Join(",", owned)}");
        if (mon == 0) return;

        a.Discard(CS_MONATTACK_ACK);   // CS_MONSETSKILL_ACK is kept: the first pick comes as A becomes its host (SetHost on sight)
        a.Send(FinishSkill(a, a.CharId, 1, BasicMelee, a.Spawn.X, a.Spawn.Z, (mon, 2)));

        Thread.Sleep(800);                                                      // the monster follows (Defend → ChgHost → Follow)
        a.Send(Req(CS_ENTERAB_REQ, w =>                                         // …and reaches A: the client reports it (AT_ENTERAB → BeginAtk)
        {
            w.WriteUInt32(a.CharId); w.WriteUInt32(a.CharId); w.WriteByte(1); w.WriteUInt32(mon); w.WriteByte(1); w.WriteUInt16(0);
        }));
        var set = a.TryWait(CS_MONSETSKILL_ACK, r => r.ReadUInt32() == mon, 5000);
        var (picked, reach) = set is null ? ((ushort)0, (ushort)0) : Read(set, r => { r.ReadUInt32(); return (r.ReadUInt16(), r.ReadUInt16()); });
        Check("monster combat: the monster names its skill to A (CS_MONSETSKILL_ACK)", set is not null && owned.Contains(picked),
            set is null ? "none" : $"skill {picked}, reach {reach}");

        var clock = Stopwatch.StartNew();
        var swings = new List<(ushort Skill, long At)>();
        int acks = 0;
        long hpMax = -1, hpNow = -1;
        while (swings.Count < 3 && clock.ElapsedMilliseconds < 15000)
        {
            var atk = a.TryWait(CS_MONATTACK_ACK, r => r.ReadUInt32() == mon, 6000);
            if (atk is null) break;
            ushort skill = Read(atk, r => { r.ReadUInt32(); r.ReadUInt32(); r.ReadByte(); r.ReadByte(); return r.ReadUInt16(); });
            swings.Add((skill, clock.ElapsedMilliseconds));

            a.Discard(CS_DEFEND_ACK);
            a.Send(MonsterHit(a, mon, skill));
            var hit = a.TryWait(CS_DEFEND_ACK, r => r.ReadUInt32() == mon && r.ReadUInt32() == a.CharId, 2000);
            if (hit is null) continue;
            acks++;
            var hp = a.TryWait(CS_HPMP_ACK, r => r.ReadUInt32() == a.CharId, 500);   // none on a miss (nothing changed)
            if (hp is not null) Read(hp, r => { r.ReadByte(); hpMax = r.ReadUInt32(); hpNow = r.ReadUInt32(); return 0; });
        }
        Report("monster combat", string.Join(", ", swings.Select(s => $"{s.Skill}@{s.At / 1000.0:0.0}s")));
        Check("monster combat: it swings at A with its own skills (CS_MONATTACK_ACK)", swings.Count >= 2 && swings.All(s => owned.Contains(s.Skill)),
            $"{swings.Count} swing(s)");
        bool paced = swings.Count >= 2 && swings.Zip(swings.Skip(1)).All(p => p.Second.At - p.First.At >= 700);
        Check("monster combat: the swings keep the skill's pace (not every AI tick)", paced,
            string.Join(" ", swings.Zip(swings.Skip(1)).Select(p => $"{p.Second.At - p.First.At} ms")));
        Check("monster combat: A's report of each swing is resolved (CS_DEFEND_ACK)", swings.Count > 0 && acks == swings.Count, $"{acks} of {swings.Count}");
        Check("monster combat: the monster's skill takes A's HP", hpNow >= 0 && hpNow < hpMax, hpNow < 0 ? "no HP change" : $"{hpNow}/{hpMax}");

        ushort foreign = (ushort)(owned.Count == 0 || owned.Max() < 1000 ? 31 : 1);   // a player skill (basic melee): not the monster's
        a.Discard(CS_DEFEND_ACK);
        a.Send(MonsterHit(a, mon, foreign));
        var refused = a.TryWait(CS_DEFEND_ACK, r => r.ReadUInt32() == mon && r.ReadUInt32() == a.CharId, 1500);
        Check("monster combat: a report with a skill the monster lacks is refused", refused is null, refused is null ? "no ack" : "landed");
        Check("byte check: every packet to A decodes with a valid checksum", a.BadPackets == 0, $"{a.BadPackets} of {a.Received.Count} corrupt");
    }
}
