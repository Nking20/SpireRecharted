using SpireRecharted;
using System.Text.Json;

var settings = new Settings();
settings.Validate();
int failures = 0;
CheckBalance();
CheckSettings();
CheckBossIntermission();
for (int act = 1; act <= 3; act++) Run(act, 10000, false, false);
Run(2, 1000, true, false);
Run(2, 1000, false, true);
Run(2, 1000, true, true);
for (int act = 1; act <= 3; act++) Run(act, 1000, false, false, swarming: true);
Run(2, 1000, true, true, swarming: true);
Run(2, 1000, false, true, swarming: true);
Run(2, 1000, false, true, swarming: true, extraAncients: false);
Run(3, 1000, false, false, swarming: true, extraAncients: false);
Run(2, 1000, true, false, extraAncients: false);
for (int act = 1; act <= 3; act++)
{
    CompareWidths(act, 1000, swarming: false);
    CompareWidths(act, 1000, swarming: true);
}
CheckShortPoisonMap();
Run(2, 1000, true, false, columns: 7);
Run(3, 1000, true, false);
Run(3, 1000, true, false, swarming: true, columns: 7);
Run(3, 1000, true, false, extraAncients: false);
Run(2, 1000, false, true, swarming: true, columns: 7);
Run(3, 1000, false, false, swarming: true, extraAncients: false, columns: 7);
return failures == 0 ? 0 : 1;

void CheckBossIntermission()
{
    var legacy = settings with { XWeights = [25, 25, 25, 20, 5] };
    if (!legacy.BossIntermissionWeights().SequenceEqual(new[] { 20, 30, 20, 20, 10 }))
    {
        failures++;
        Console.Error.WriteLine("FAIL legacy default intermission weights did not migrate");
    }
    Room[] roomsByWeight = [Room.Rest, Room.Shop, Room.Rest, Room.Monster, Room.Elite];
    for (int act = 1; act <= 3; act++)
    {
        for (int index = 0; index < roomsByWeight.Length; index++)
        {
            int[] weights = new int[roomsByWeight.Length];
            weights[index] = 1;
            Layout map = MapGenerator.Generate(1, act, settings with { XWeights = weights });
            Site beforeFinal = map.Sites.Values.Single(site => site.Children.Contains(map.FinalBoss));
            Room expected = act == 3 ? Room.Boss : roomsByWeight[index];
            if (beforeFinal.Room == expected && beforeFinal.IsX == (act <= 2)) continue;
            failures++;
            Console.Error.WriteLine($"FAIL Act {act} room before the final Boss did not use {expected}");
        }
    }
}

void CheckShortPoisonMap()
{
    foreach (int columns in new[] { 5, 7 })
    {
        var config = settings with { ActOneFloors = 17, MapColumns = columns, PoisonPercent = [100, 0, 0], ThirdBossPercent = 100 };
        Layout map = MapGenerator.Generate(1, 1, config);
        if (!map.Poison || map.Floors != 17 || MapValidator.Error(map) is not null)
        {
            failures++;
            Console.Error.WriteLine($"FAIL Act 1 short poison map, columns={columns}");
        }
    }
}

void CompareWidths(int act, int count, bool swarming)
{
    var sevenColumns = settings with { MapColumns = 7 };
    sevenColumns.Validate();
    var totals = new (int Rooms, int Rows, int Junctions, int BothEdges, int EliteFloors, int ElitePairs, int EliteSpacing)[2];
    int failed = 0;
    for (ulong seed = 0; seed < (ulong)count; seed++)
    {
        try
        {
            var pair = new[]
            {
                MapGenerator.Generate(seed, act, settings, swarmingElites: swarming),
                MapGenerator.Generate(seed, act, sevenColumns, swarmingElites: swarming)
            };
            for (int i = 0; i < pair.Length; i++)
            {
                Layout map = pair[i];
                if (map.Columns != 5 + 2 * i || map.Floors != pair[0].Floors ||
                    map.Start.Cell.Col != map.Columns / 2 || MapValidator.Error(map) is not null)
                    throw new InvalidOperationException($"Invalid {map.Columns}-column map");
                int lastFloor = map.Floors - (act == 1 ? 3 : 4);
                var rooms = map.Sites.Values.Where(site => site.Cell.Floor >= 2 && site.Cell.Floor <= lastFloor).ToArray();
                var elites = rooms.Where(site => MapGenerator.IsPostTreasureElite(map, site))
                    .GroupBy(site => site.Cell.Floor).ToArray();
                var pairs = elites.Where(row => row.Count() == 2).ToArray();
                if (swarming && (elites.Sum(row => row.Count()) != (act == 3 ? 6 : 10) ||
                    elites.GroupBy(row => MapGenerator.EliteSection(map, row.Key)).Count() != 3 ||
                    elites.GroupBy(row => MapGenerator.EliteSection(map, row.Key))
                        .Any(section => section.Sum(row => row.Count()) is < 2 or > 5)))
                    throw new InvalidOperationException("Post-treasure elite count or coverage changed");
                ref var total = ref totals[i];
                total.Rooms += rooms.Length;
                total.Rows += lastFloor - 1;
                total.Junctions += rooms.Count(site => site.Room != Room.Boss && site.Children.Count > 1);
                total.BothEdges += rooms.Any(site => site.Cell.Col == 0) &&
                    rooms.Any(site => site.Cell.Col == map.Columns - 1) ? 1 : 0;
                total.EliteFloors += elites.Length;
                total.ElitePairs += pairs.Length;
                total.EliteSpacing += pairs.Sum(row => row.Max(site => site.Cell.Col) - row.Min(site => site.Cell.Col));
            }
        }
        catch (InvalidOperationException error)
        {
            if (failed++ < 5) Console.Error.WriteLine($"FAIL Act {act} width seed={seed} swarming={swarming}: {error.Message}");
        }
    }

    Console.WriteLine($"Act {act} width comparison: paired seeds={count}, swarming={swarming}, failed={failed}");
    for (int i = 0; i < totals.Length; i++)
    {
        var total = totals[i];
        double separation = total.ElitePairs == 0 ? 0 : (double)total.EliteSpacing / total.ElitePairs;
        Console.WriteLine($"  {5 + 2 * i} columns: rooms/row {(double)total.Rooms / total.Rows:F2}, " +
            $"junctions/map {(double)total.Junctions / count:F2}, both edges {total.BothEdges}/{count}, " +
            $"optional elite floors/map {(double)total.EliteFloors / count:F2}, same-row elite separation {separation:F2} columns");
    }
    if (totals[1].Junctions <= totals[0].Junctions || totals[1].Rooms <= totals[0].Rooms)
    {
        Console.Error.WriteLine($"FAIL Act {act}: seven columns should add rooms and junctions");
        failed++;
    }

    if (act != 1)
    {
        failures += failed;
        return;
    }
    foreach (int floors in new[] { 17, 36 })
    {
        var extreme = sevenColumns with { ActOneFloors = floors, ThirdBossPercent = 100 };
        for (ulong seed = 0; seed < 12; seed++)
        {
            try
            {
                Layout map = MapGenerator.Generate(seed, 1, extreme, swarmingElites: swarming);
                if (map.Columns != 7 || map.Floors != floors || MapValidator.Error(map) is not null)
                    throw new InvalidOperationException("Invalid map at a supported floor limit");
            }
            catch (InvalidOperationException error)
            {
                if (failed++ < 5) Console.Error.WriteLine($"FAIL Act 1 {floors} floors seed={seed} swarming={swarming}: {error.Message}");
            }
        }
    }
    failures += failed;
}

void Run(int act, int count, bool compass, bool spoils, bool swarming = false, bool extraAncients = true, int columns = 5)
{
    var config = settings with { EnableExtraAncients = extraAncients, MapColumns = columns };
    int failed = 0;
    var maxElite = new Dictionary<int, int>();
    var minElite = new Dictionary<int, int>();
    var minCombat = new Dictionary<int, int>();
    var bosses = new Dictionary<int, int>();
    var longColumns = new Dictionary<int, int>();
    var xRooms = new Dictionary<Room, int>();
    var xFloors = new Dictionary<int, int>();
    var rooms = new Dictionary<Room, int>();
    long junctions = 0;
    var diag = new Dictionary<int, int>();
    ulong? capSeed = null;
    int cap = act == 1 ? 6 : 4;
    for (ulong seed = 0; seed < (ulong)count; seed++)
    {
        try
        {
            Layout map = MapGenerator.Generate(seed, act, config, compass, spoils, swarming);
            string? error = MapValidator.Error(map);
            if (error is not null) throw new InvalidOperationException(error);
            if (map.Columns != columns || map.Compass != compass || compass && map.Sites.Keys.Any(cell => cell.Col != columns / 2))
                throw new InvalidOperationException("Invalid map width or compass column");
            if (map.Floors != (act == 3 ? 23 : compass ? 25 : 27))
                throw new InvalidOperationException("Unexpected floor count");
            if (act == 1 && map.Start.Children.Any(child => child.Room != Room.Monster))
                throw new InvalidOperationException("Neow branches must all begin with a normal fight");
            if (act > 1 && (map.Start.Room != Room.Ancient ||
                map.Sites[new Cell(12, columns / 2)].Room != (extraAncients ? Room.Ancient : Room.Monster)))
                throw new InvalidOperationException("Extra Ancient setting changed the starting Ancient or left an invalid room");
            if (act == 3 && !map.Sites.Values.Any(site => site.Room == Room.Treasure && site.Cell.Floor == 11))
                throw new InvalidOperationException("Act III treasure should be available on floor 11 before the second Ancient");
            if (act == 3 && (map.Sites.Values.Any(site => site.Room == Room.Elite && site.Cell.Floor < 8) ||
                !map.Sites.Values.Any(site => site.Cell.Floor == 7 && site.Room == Room.Rest &&
                    site.Children.Any(child => child.Cell.Floor == 8 && child.Room == Room.Elite))))
                throw new InvalidOperationException("Act III should have a campfire leading to the floor 8 elite");
            var optionalElites = map.Sites.Values.Where(site => site.Room == Room.Elite && !site.IsX &&
                site.Cell.Floor != (act == 1 ? 9 : act == 3 ? 8 : -1)).ToArray();
            if (compass && act == 2 && (!optionalElites.Select(site => site.Cell.Floor).Order().SequenceEqual(new[] { 8, 16 }) ||
                map.Sites[new Cell(7, columns / 2)].Room != Room.Shop ||
                map.Sites[new Cell(15, columns / 2)].Room != Room.Rest ||
                map.Sites[new Cell(24, columns / 2)].Room != Room.Rest ||
                map.Sites.Values.Count(site => site.Room == Room.Boss) != 2))
                throw new InvalidOperationException("Act II Golden Compass must provide two elites, supplies, and a rest between bosses");
            if (compass && act == 3)
            {
                var floorsByRoom = map.Sites.Values.ToLookup(site => site.Room, site => site.Cell.Floor);
                if (!floorsByRoom[Room.Elite].Order().SequenceEqual(new[] { 8, 14, 19 }) ||
                    !floorsByRoom[Room.Rest].Order().SequenceEqual(new[] { 7, 13, 18, 21 }) ||
                    !floorsByRoom[Room.Shop].Order().SequenceEqual(new[] { 6, 17 }) ||
                    !floorsByRoom[Room.Monster].Order().SequenceEqual(extraAncients ? new[] { 2, 4, 16 } : new[] { 2, 4, 12, 16 }) ||
                    !floorsByRoom[Room.Unknown].Order().SequenceEqual(new[] { 3, 5, 9, 10, 15, 20 }) ||
                    !floorsByRoom[Room.Boss].Order().SequenceEqual(new[] { 22, 23 }))
                    throw new InvalidOperationException("Incorrect Act III Golden Compass itinerary");
            }
            if (!compass && !optionalElites.Any(site => site.Cell.Floor > map.Floors / 2))
                throw new InvalidOperationException("No optional elite in the second half");
            if (act == 3 && !compass && !swarming && !map.Poison && optionalElites.Length > 1)
                throw new InvalidOperationException("Act III normal maps should have at most one optional exploration elite");
            if (swarming && !compass)
            {
                int chest = MapGenerator.TreasureFloor(act);
                var postTreasureElites = optionalElites.Where(site => site.Cell.Floor > chest).ToHashSet();
                if (postTreasureElites.Count != (act == 3 ? 6 : 10))
                    throw new InvalidOperationException("Incorrect post-treasure elite count");
                if (map.Sites.Values.Any(site => site.Room == Room.Elite && !site.IsX &&
                    site.Children.Any(postTreasureElites.Contains)))
                    throw new InvalidOperationException("Consecutive elites on a real route");
                foreach (var row in postTreasureElites.GroupBy(site => site.Cell.Floor))
                {
                    if (row.Count() > 2 || row.Count() == 2 && row.Max(site => site.Cell.Col) - row.Min(site => site.Cell.Col) < 2)
                        throw new InvalidOperationException("Crowded elite floor");
                }
                var sections = postTreasureElites.GroupBy(site => MapGenerator.EliteSection(map, site.Cell.Floor)).ToArray();
                if (sections.Length != 3 || sections.Any(section => section.Count() is < 2 or > 5))
                    throw new InvalidOperationException("Elites concentrated in one section");
            }
            string Signature(Layout value) => string.Join(";", value.Sites.Values.OrderBy(s => s.Cell.Floor).ThenBy(s => s.Cell.Col)
                .Select(s => $"{s.Cell}:{s.Room}:{s.Fixed}:{s.IsX}:{string.Join(',', s.Children.Select(c => c.Cell).OrderBy(c => c.Col))}"));
            if (seed % 25 == 0 && Signature(map) != Signature(MapGenerator.Generate(seed, act, config, compass, spoils, swarming)))
                throw new InvalidOperationException("Map replay differs");
            var results = new Dictionary<Site, HashSet<(int Elite, int Boss, int Combat)>> { [map.Start] = [(0, 0, 0)] };
            var endings = new List<(int Elite, int Boss, int Combat)>();
            foreach (Site site in map.Sites.Values.OrderBy(s => s.Cell.Floor))
            {
                if (site.Room == Room.Exit) endings.AddRange(results[site]);
                if (site.Room == Room.Rest && site.Children.Any(child => child.Room != Room.Boss &&
                    child.Children.Any(next => next.Room == Room.Boss)))
                    throw new InvalidOperationException($"Rest site two floors below a Boss at {site.Cell}");
                foreach (Site next in site.Children)
                {
                    if (site.Room is Room.Rest or Room.Elite && next.Room == site.Room)
                        throw new InvalidOperationException($"Connected double {site.Room} at {site.Cell}");
                    if (!results.ContainsKey(next)) results[next] = [];
                    foreach (var path in results[site])
                        results[next].Add((path.Elite + (site.Room == Room.Elite && !site.IsX ? 1 : 0),
                            path.Boss + (site.Room == Room.Boss ? 1 : 0),
                            path.Combat + (site.Room is Room.Monster or Room.Elite ? 1 : 0)));
                }
                Add(rooms, site.Room);
                if (site.IsX) { Add(xRooms, site.Room); Add(xFloors, site.Cell.Floor); }
            }
            if (act == 3 && !compass && (results[map.FinalBoss].Min(path => path.Elite) != 1 ||
                results[map.FinalBoss].Max(path => path.Elite) < 2))
                throw new InvalidOperationException("Act III must offer a late elite route and one that bypasses it");
            if (swarming && !compass && results[map.FinalBoss].Min(path => path.Elite) != (act == 2 ? 0 : 1))
                throw new InvalidOperationException("Missing route to final boss that bypasses the optional exploration elites");
            if (map.Poison && (act == 3 || map.Sites.Values.Any(s => s.IsX && s.Room == Room.Elite)))
                capSeed ??= seed;
            if (map.Poison && endings.Max(p => p.Elite) != cap)
                throw new InvalidOperationException("Elite witness did not reach cap");
            Add(maxElite, endings.Max(p => p.Elite));
            Add(minElite, endings.Min(p => p.Elite));
            Add(minCombat, endings.Min(p => p.Combat));
            Add(bosses, endings.Max(p => p.Boss));
            Add(longColumns, map.LongColumn);
            junctions += map.Sites.Values.Count(s => s.Room != Room.Boss && s.Children.Count > 1);
            Add(diag, map.Sites.Values.Sum(s => s.Children.Count(c => c.Cell.Col != s.Cell.Col)) / 10 * 10);
        }
        catch (Exception ex)
        {
            if (failed < 5) Console.Error.WriteLine($"FAIL act={act} seed={seed} compass={compass} spoils={spoils} extraAncients={extraAncients}: {ex.Message}");
            failed++;
        }
    }
    failures += failed;
    Console.WriteLine($"Act {act} compass={compass} spoils={spoils} swarming={swarming} extraAncients={extraAncients} seeds={count} failed={failed} cap+X seed={capSeed?.ToString() ?? "-"}");
    Console.WriteLine($"  maxElite {Show(maxElite)} minElite {Show(minElite)} minCombat {Show(minCombat)} maxBoss {Show(bosses)}");
    Console.WriteLine($"  exploration junctions avg={(double)junctions / (count - failed):F2} longColumns {Show(longColumns)} diagonals(10-wide bins) {Show(diag)} X {Show(xRooms)} X floors {Show(xFloors)}");
    Console.WriteLine($"  rooms {Show(rooms)}");

    Room[] expectedIntermissions = act <= 2 ? [Room.Rest, Room.Shop, Room.Monster, Room.Elite] : [];
    int[] expectedIntermissionFloors = act <= 2 ? [26] : [];
    if (!compass && !spoils && !swarming && (capSeed is null || (act == 1 && (longColumns.Count != 3 || !bosses.ContainsKey(3))) ||
        !xRooms.Keys.ToHashSet().SetEquals(expectedIntermissions) ||
        !xFloors.Keys.SequenceEqual(expectedIntermissionFloors)))
    {
        Console.Error.WriteLine($"FAIL act={act}: incomplete variant coverage");
        failures++;
    }
}

void CheckSettings()
{
    var legacy = JsonSerializer.Deserialize<Settings>("""{"ActOneFloors":28,"XWeights":[10,20,30,35,5]}""")!;
    legacy.Validate();
    var edited = legacy with
    {
        EnableMod = false, EnableExpandedMaps = false, EnableExtraAncients = false, EnableNeowTwoPicks = false,
        EnableDynamicHealth = false, EnableBossHealth = false, NormalHealthGrowth = 0, EliteHealthBonus = 200
    };
    var restored = JsonSerializer.Deserialize<Settings>(JsonSerializer.Serialize(edited))!;
    restored.Validate();
    var cases = new (bool Passed, string Description)[]
    {
        (legacy.EnableExpandedMaps && legacy.EnableExtraAncients && legacy.EnableDynamicHealth &&
            legacy.BossBonus(3) == 20 && legacy.MapColumns == 5,
            "legacy settings have the 0.1.4 gameplay defaults"),
        (legacy.EnableMod && !restored.EnableMod, "master switch defaults on for old settings and round-trips when off"),
        (restored.ActOneFloors == 28 && restored.XWeights.SequenceEqual(new[] {10, 20, 30, 35, 5}),
            "legacy advanced fields survive save"),
        (!restored.EnableExpandedMaps && !restored.EnableExtraAncients && !restored.EnableNeowTwoPicks &&
            !restored.EnableDynamicHealth && !restored.EnableBossHealth, "all five switches round-trip"),
        (restored.NormalHealthGrowth == 0 && restored.EliteHealthBonus == 200, "percentage boundaries round-trip"),
        (restored.BossBonus(1) == 0 && (legacy with { ActTwoBossHealthBonus = 47 }).BossBonus(2) == 47,
            "Boss switch and custom act value"),
        (BalanceRules.NormalBonus(1, 5, 0) == 0 && BalanceRules.NormalBonus(1, 5, 17) == 34 &&
            BalanceRules.EliteBonus(1, 3, 20, 11) == 42, "custom growth formulas"),
        (Reject(legacy with { EliteHealthGrowth = -1 }) && Reject(legacy with { NormalHealthGrowth = 201 }),
            "invalid percentages are rejected"),
        (Reject(legacy with { MapColumns = 6 }), "unsupported map width is rejected")
    };
    foreach (var item in cases.Where(item => !item.Passed))
    {
        Console.Error.WriteLine($"FAIL {item.Description}");
        failures++;
    }
    Console.WriteLine($"Settings checks: {cases.Length}, failed={cases.Count(item => !item.Passed)}");

    static bool Reject(Settings settings)
    {
        try { settings.Validate(); }
        catch (InvalidDataException) { return true; }
        return false;
    }
}

void CheckBalance()
{
    var checks = new (string Name, int Actual, int Expected)[]
    {
        ("Act 1 normal 3", BalanceRules.ScaleHealth(100, BalanceRules.NormalBonus(1, 3)), 100),
        ("Act 1 normal 4", BalanceRules.ScaleHealth(100, BalanceRules.NormalBonus(1, 4)), 104),
        ("Act 1 normal 5", BalanceRules.ScaleHealth(100, BalanceRules.NormalBonus(1, 5)), 108),
        ("Act 1 normal 9", BalanceRules.ScaleHealth(100, BalanceRules.NormalBonus(1, 9)), 124),
        ("Act 2 normal 2", BalanceRules.ScaleHealth(100, BalanceRules.NormalBonus(2, 2)), 100),
        ("Act 2 normal 3", BalanceRules.ScaleHealth(100, BalanceRules.NormalBonus(2, 3)), 104),
        ("Act 3 normal 3", BalanceRules.ScaleHealth(100, BalanceRules.NormalBonus(3, 3)), 104),
        ("Act 1 elite gate", BalanceRules.ScaleHealth(100, BalanceRules.EliteBonus(1, 1, isActOneGate: true)), 100),
        ("Act 1 elite 1", BalanceRules.ScaleHealth(100, BalanceRules.EliteBonus(1, 1)), 110),
        ("Act 1 elite 2", BalanceRules.ScaleHealth(100, BalanceRules.EliteBonus(1, 2)), 116),
        ("Act 1 elite 6", BalanceRules.ScaleHealth(100, BalanceRules.EliteBonus(1, 6)), 140),
        ("Act 2 elite 1", BalanceRules.ScaleHealth(100, BalanceRules.EliteBonus(2, 1)), 110),
        ("Act 2 elite 2", BalanceRules.ScaleHealth(100, BalanceRules.EliteBonus(2, 2)), 120),
        ("Act 2 elite 3", BalanceRules.ScaleHealth(100, BalanceRules.EliteBonus(2, 3)), 140),
        ("Act 2 elite 4", BalanceRules.ScaleHealth(100, BalanceRules.EliteBonus(2, 4)), 160),
        ("Act 3 elite 1 resets", BalanceRules.ScaleHealth(100, BalanceRules.EliteBonus(3, 1)), 110),
        ("Act 3 elite 2", BalanceRules.ScaleHealth(100, BalanceRules.EliteBonus(3, 2)), 120),
        ("Act 3 elite 3", BalanceRules.ScaleHealth(100, BalanceRules.EliteBonus(3, 3)), 140),
        ("Act 1 boss", BalanceRules.ScaleHealth(100, settings.BossBonus(1)), 110),
        ("Act 2 boss", BalanceRules.ScaleHealth(100, settings.BossBonus(2)), 115),
        ("Act 3 first boss", BalanceRules.ScaleHealth(100, settings.BossBonus(3)), 120),
        ("Act 3 final boss", BalanceRules.ScaleHealth(100, settings.BossBonus(3, isFinalBoss: true)), 135),
        ("Act 3 custom final boss", (settings with { ActThreeBossHealthBonus = 40 }).BossBonus(3, isFinalBoss: true), 55),
        ("Boss health disabled", (settings with { EnableBossHealth = false }).BossBonus(3, isFinalBoss: true), 0),
        ("91 HP at 4%", BalanceRules.ScaleHealth(91, 4), 95),
        ("Ancient 80/10", 10 + BalanceRules.SecondAncientHeal(80, 10), 31),
        ("Ancient 80/30", 30 + BalanceRules.SecondAncientHeal(80, 30), 45),
        ("Ancient 80/50", 50 + BalanceRules.SecondAncientHeal(80, 50), 59),
        ("Ancient 80/70", 70 + BalanceRules.SecondAncientHeal(80, 70), 73),
        ("Ancient 80/79", 79 + BalanceRules.SecondAncientHeal(80, 79), 80),
        ("Ancient 80/80", BalanceRules.SecondAncientHeal(80, 80), 0),
        ("Ancient skip after entry heal", BalanceRules.SecondAncientSkipHeal(80,
            10 + BalanceRules.SecondAncientHeal(80, 10)), 24),
        ("Ancient skip max HP rounding", BalanceRules.SecondAncientSkipHeal(81, 40), 25),
        ("Ancient skip 80/79", BalanceRules.SecondAncientSkipHeal(80, 79), 1),
        ("Ancient skip 80/80", BalanceRules.SecondAncientSkipHeal(80, 80), 0),
        ("Act 1 no extra curse", BalanceRules.ShouldGrantSecondAncientCurse(1, 123, 4, false) ? 1 : 0, 0),
        ("Act 3 curse after no Act 2 curse", BalanceRules.ShouldGrantSecondAncientCurse(3, 123, 4, false) ? 1 : 0, 1),
        ("Act 3 exempt after receiving or declining Act 2", BalanceRules.ShouldGrantSecondAncientCurse(3, 123, 4, true) ? 1 : 0, 0),
        ("Mid-act Ancient gold covers all 26 amounts", Enumerable.Range(0, 1000)
            .Select(seed => BalanceRules.AncientSkipGold(2, (ulong)seed, 4)).Distinct()
            .Order().SequenceEqual(Enumerable.Range(50, 26)) ? 1 : 0, 1),
        ("Opening Ancient gold covers all 26 amounts", Enumerable.Range(0, 1000)
            .Select(seed => BalanceRules.AncientSkipGold(2, (ulong)seed, 4, isOpening: true)).Distinct()
            .Order().SequenceEqual(Enumerable.Range(50, 26)) ? 1 : 0, 1),
        ("Act 2 curse rate within 48–52%", Enumerable.Range(0, 10000).Count(seed =>
            BalanceRules.ShouldGrantSecondAncientCurse(2, (ulong)seed, 4, false)) is >= 4800 and <= 5200 ? 1 : 0, 1)
    };
    int failed = 0;
    foreach (var check in checks.Where(c => c.Actual != c.Expected))
    {
        Console.Error.WriteLine($"FAIL {check.Name}: actual={check.Actual}, expected={check.Expected}");
        failed++;
    }
    failures += failed;
    Console.WriteLine($"Balance checks: {checks.Length}, failed={failed}");
}

static void Add<T>(Dictionary<T, int> counts, T key) where T : notnull =>
    counts[key] = counts.GetValueOrDefault(key) + 1;
static string Show<T>(Dictionary<T, int> counts) where T : notnull =>
    string.Join(' ', counts.OrderBy(p => p.Key).Select(p => $"{p.Key}={p.Value}"));



