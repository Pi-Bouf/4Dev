using TMap.Data;
using TMap.Protocol;
using TMap.Server.Map;
using Xunit;

namespace TMap.Server.Tests;

/// <summary>
/// Batch M1: a scripted monster's death to respawn, the way the live AI chart runs it (both scripts:
/// <c>AT_DEAD</c> → Leave after 45 s, <c>AT_DELETE</c> → Regen (the spawn's delay, looping), <c>AT_TIMEOUT</c> → Remove).
/// Before, a 30-second corpse timer beat the chart's Leave on every corpse and re-armed the slot itself: corpses went
/// 15 s early, and the monsters of spawns with no delay — every spawn of maps 3–17, 2200 and 2201, gone for good in
/// the C++ — came straight back. Had the chart's Leave run, the Regen it chained was dropped (the corpse was off the
/// map), so nothing would have respawned.
/// </summary>
public class MonsterRespawnTests
{
    private const uint LeaveMs = 45_000;

    /// <summary>A Random whose rolls over 100 come from a list (the spawn probability rolls); others give 0.</summary>
    private sealed class ScriptedRolls(params int[] rolls) : Random
    {
        private readonly Queue<int> _rolls = new(rolls);
        public override int Next(int maxValue) => maxValue == 100 && _rolls.Count > 0 ? _rolls.Dequeue() : 0;
    }

    private static AiScript ChartScript()
    {
        var s = new AiScript(TemplateStore.DefaultAiType);
        s.Bind((byte)AiTrigger.Dead, 0, new AiBinding(new AiCommandTemplate(2, AiCommandKind.Leave), LeaveMs, true));
        s.Bind((byte)AiTrigger.Delete, 0, new AiBinding(new AiCommandTemplate(1, AiCommandKind.Regen), 0, true));
        s.Bind((byte)AiTrigger.Timeout, 0, new AiBinding(new AiCommandTemplate(15, AiCommandKind.Remove), 0, false));
        return s;
    }

    // One slot (spawn 7) of a MaxHP-10 / DP-100 monster at (100,100), run by the chart's script.
    private static TemplateStore Store(uint delay, byte prob = 100, byte chartRemove = 0)
    {
        const ushort monId = 500, attrId = 900; const byte level = 5;
        var t = new TemplateStore();
        t.MonsterTemplates[monId] = new MonsterTemplate(monId, level, attrId, Remove: chartRemove);
        t.MonAttrs[TemplateStore.MonAttrKey(attrId, level)] = new MonAttrRow(attrId, level, 10, 50, 100);
        t.MonsterSpawns.Add(new MonsterSpawnDef(
            new MonSpawnRow(Id: 7, MapId: 0, PosX: 100, PosY: 0, PosZ: 100, Dir: 0, Country: 0,
                Count: 1, Range: 0, Prob: prob, Region: 7, Delay: delay, Event: 0),
            new List<MapMonRow> { new(7, monId, 0, 0, 50) }));   // type weight 50: its pick never rolls over 100
        t.AiScripts[TemplateStore.DefaultAiType] = ChartScript();
        return t;
    }

    private static readonly uint MonId = Monster.MakeId(7, 1, 0);

    /// <summary>Spawns the slot, then a player kills its monster (two hits of 5–6). Returns the corpse.</summary>
    private static async Task<Monster> Kill(MapTestHarness h)
    {
        h.Service.InitMonsterSpawns();
        h.Service.RunMonsterRegen(0);
        var mon = h.State.FindMonster(MonId)!;
        var (s, _) = await h.EnterAsync(1, 1, 1, x: 100, z: 100);
        h.Service.CombatRng = new Random(1);
        await h.Service.DispatchClientAsync(s, MapTestHarness.DefendReq(1, MonId));
        await h.Service.DispatchClientAsync(s, MapTestHarness.DefendReq(1, MonId));
        Assert.True(mon.Dead);
        return mon;
    }

    private static async Task Ticks(MapTestHarness h, int seconds)
    {
        for (int i = 0; i < seconds; i++) await h.Service.OnTimerAsync();
    }

    [Fact]
    public async Task TheCorpseStays45Seconds_ThenTheMonsterComesBackOneSpawnDelayLater()
    {
        var h = new MapTestHarness(Store(delay: 5000));
        var corpse = await Kill(h);

        await Ticks(h, 44);
        Assert.Same(corpse, h.State.FindMonster(MonId));          // fixed: gone at 30 s before

        await Ticks(h, 1);                                        // 45 s: the chart's Leave
        Assert.Null(h.State.FindMonster(MonId));

        await Ticks(h, 4);
        Assert.Null(h.State.FindMonster(MonId));                  // one spawn delay, not two
        await Ticks(h, 1);
        var back = h.State.FindMonster(MonId);
        Assert.NotNull(back);                                     // fixed: the Regen used to be dropped
        Assert.NotSame(corpse, back);
        Assert.False(back!.Dead);
        Assert.Equal(10u, back.Hp);
    }

    [Fact]
    public async Task ASpawnWithNoDelay_LosesItsMonsterForGood()
    {
        var h = new MapTestHarness(Store(delay: 0));
        await Kill(h);

        await Ticks(h, 45);
        Assert.Null(h.State.FindMonster(MonId));                  // Leave → AT_TIMEOUT → Remove
        await Ticks(h, 120);
        Assert.Null(h.State.FindMonster(MonId));                  // fixed: it came straight back
    }

    [Fact]
    public async Task ARemovedMonster_DoesNotComeBack()
    {
        var h = new MapTestHarness(Store(delay: 5000));
        var corpse = await Kill(h);
        corpse.Remove = true;                                     // forced out: its Leave chains AT_TIMEOUT

        await Ticks(h, 120);
        Assert.Null(h.State.FindMonster(MonId));
    }

    [Fact]
    public async Task LootLeftOnTheCorpse_GoesWithIt()
    {
        var h = new MapTestHarness(Store(delay: 5000));
        var corpse = await Kill(h);
        corpse.CorpseMoney = 100;                                 // nobody picked it up

        await Ticks(h, 45);
        Assert.Null(h.State.FindMonster(MonId));                  // fixed: a corpse with loot waited for the 30 s timer
        await Ticks(h, 5);
        Assert.NotNull(h.State.FindMonster(MonId));
    }

    [Fact]
    public async Task AnItemInALotteryDraw_HoldsTheCorpse()
    {
        var h = new MapTestHarness(Store(delay: 5000));
        var corpse = await Kill(h);
        corpse.CorpseInven.Items.Add(new Item { MaxRouting = 1 });

        await Ticks(h, 60);
        Assert.Same(corpse, h.State.FindMonster(MonId));          // C++ m_bMaxRouting: Leave retries

        corpse.CorpseInven.Items[0].MaxRouting = 0;               // the draw is over
        await Ticks(h, 30);                                       // the looping Leave retries at 90 s
        Assert.Null(h.State.FindMonster(MonId));
    }

    [Fact]
    public async Task AFailedSpawnRoll_TriesAgainOneSpawnDelayLater()
    {
        var h = new MapTestHarness(Store(delay: 5000, prob: 50));
        h.Service.SpawnRng = new ScriptedRolls(0, 99, 0);         // first spawn, failed respawn, then a success
        await Kill(h);

        await Ticks(h, 50);                                       // Leave at 45, the roll at 50 fails
        Assert.Null(h.State.FindMonster(MonId));
        await Ticks(h, 4);
        Assert.Null(h.State.FindMonster(MonId));
        await Ticks(h, 1);                                        // 55: the looping Regen rolls again
        Assert.NotNull(h.State.FindMonster(MonId));
    }

    [Fact]
    public async Task ASuspendedSpawn_KeepsItsCorpseUntilReleased()
    {
        var h = new MapTestHarness(Store(delay: 5000));
        var corpse = await Kill(h);
        h.Service.SuspendSpawn(7, 1, true);                       // a territory at war

        await Ticks(h, 120);
        Assert.Same(corpse, h.State.FindMonster(MonId));          // fixed: it left at 45 s and came back mid-war
    }

    [Fact]
    public async Task AChartRemoveMonster_LeavesNoCorpse()
    {
        var h = new MapTestHarness(Store(delay: 5000, chartRemove: 1));
        var corpse = await Kill(h);
        h.Service.SuspendSpawn(7, 1, true);                       // C++: its Leave runs even then

        await Ticks(h, 1);
        Assert.Null(h.State.FindMonster(MonId));                  // fixed: TMONSTERCHART.bRemove was not loaded
        await Ticks(h, 5);
        Assert.NotNull(h.State.FindMonster(MonId));               // the monster's own Remove is not set: it respawns
    }

    [Fact]
    public async Task ASpawnWithNoDelay_GetsOneRollAtBoot()
    {
        var h = new MapTestHarness(Store(delay: 0, prob: 50));
        h.Service.SpawnRng = new ScriptedRolls(99, 0, 0, 0);      // the boot roll fails, every later one would pass
        h.Service.InitMonsterSpawns();

        h.Service.RunMonsterRegen(0);
        Assert.Null(h.State.FindMonster(MonId));
        await Ticks(h, 30);
        Assert.Null(h.State.FindMonster(MonId));                  // fixed: it rolled again every second
    }

    [Fact]
    public async Task ASpawnWithADelay_RetriesAFailedBootRoll()
    {
        var h = new MapTestHarness(Store(delay: 5000, prob: 50));
        h.Service.SpawnRng = new ScriptedRolls(99, 0);
        h.Service.InitMonsterSpawns();

        h.Service.RunMonsterRegen(0);
        Assert.Null(h.State.FindMonster(MonId));
        h.Service.RunMonsterRegen(5000);                          // the C++ never retries (a bug kept fixed)
        Assert.NotNull(h.State.FindMonster(MonId));
    }
}
