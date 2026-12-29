using System.Diagnostics;
using TLogin.Protocol;

namespace TBot;

/// <summary>
/// <c>--Bot:Scenario=respawn</c>: a field monster's death to respawn, on the live AI chart. A stands by spawn 4200 (map 0) and
/// kills a level-2 monster (770) without looting it. The corpse stays until the chart's Leave (45 s; it went at 30 s before),
/// then the same slot's monster is back one spawn delay later. A's position is put back.
/// </summary>
public static partial class Scenarios
{
    private const int ChartLeaveMs = 45_000;

    private static async Task<int> RunRespawnAsync(BotConfig cfg)
    {
        var db = new GameDb(cfg.GameConnectionString);
        uint idA = await FirstChar(db, cfg.Account);
        var pos = await db.RowAsync("SELECT wMapID, fPosX, fPosY, fPosZ FROM TCHARTABLE WHERE dwCharID=@p0", (int)idA);
        try
        {
            await db.ExecAsync("UPDATE TCHARTABLE SET wMapID=0, fPosX=3716, fPosY=87.23, fPosZ=548 WHERE dwCharID=@p0", (int)idA);
            await Respawn(cfg, db);
        }
        finally
        {
            await Task.Delay(2500);
            if (pos is not null)
                await db.ExecAsync("UPDATE TCHARTABLE SET wMapID=@p1, fPosX=@p2, fPosY=@p3, fPosZ=@p4 WHERE dwCharID=@p0", (int)idA, pos[0], pos[1], pos[2], pos[3]);
            Console.WriteLine($"[{DateTime.Now:HH:mm:ss}] A's position put back");
        }
        return PrintResults();
    }

    private static async Task Respawn(BotConfig cfg, GameDb db)
    {
        using var a = new Bot(Clone(cfg, cfg.Account, "[A]"));
        a.Enter();
        Thread.Sleep(2000);

        uint mon = KillFieldMon(a);
        var clock = Stopwatch.StartNew();
        a.Discard(CS_ADDMON_ACK); a.Discard(CS_DELMON_ACK);   // the inbox still holds the first sightings
        Check("respawn: A kills a 770", mon != 0, $"id {mon:X}");
        if (mon == 0) return;
        var row = await db.RowAsync("SELECT dwDelay FROM TMONSPAWNCHART WHERE wID=@p0", (int)(mon >> 16));
        int delay = row is null ? 0 : Convert.ToInt32(row[0]);

        var early = a.TryWait(CS_DELMON_ACK, r => r.ReadUInt32() == mon, ChartLeaveMs - 5000);
        Check("respawn: the corpse is still there 40 s on (fixed: it went at 30 s)", early is null, $"gone after {clock.ElapsedMilliseconds / 1000.0:0.0} s");
        var gone = early ?? a.TryWait(CS_DELMON_ACK, r => r.ReadUInt32() == mon, 15000);
        double goneAt = clock.ElapsedMilliseconds / 1000.0;
        Check("respawn: it leaves at the chart's 45 s, its loot with it", gone is not null && goneAt is > 43 and < 49, $"after {goneAt:0.0} s");

        var back = a.TryWait(CS_ADDMON_ACK, r => r.ReadUInt32() == mon, delay + 5000);
        double backAt = clock.ElapsedMilliseconds / 1000.0 - goneAt;
        Check($"respawn: the slot's monster is back one spawn delay later ({delay} ms)", back is not null && backAt < delay / 1000.0 + 2.5,
            back is null ? "not back" : $"{backAt:0.0} s after leaving");
        Check("byte check: every packet to A decodes with a valid checksum", a.BadPackets == 0, $"{a.BadPackets} of {a.Received.Count} corrupt");
    }
}
