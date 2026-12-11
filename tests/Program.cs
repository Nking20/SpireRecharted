using SpireRecharted;
using System.Text.Json;

var settings = new Settings();
settings.Validate();
int failures = 0;
if (args.Contains("--effective-players")) return EffectivePlayerTests.Run() == 0 ? 0 : 1;
CheckBossApproaches();
if (args.Contains("--boss-approaches")) return 0;
CheckZeroExtraRoutes();
if (args.Contains("--zero-extra-routes")) return 0;
CheckEarlyEliteRoutes();
if (args.Contains("--early-elites")) return 0;
CheckActThreeFinales();
if (args.Contains("--act-three-finale")) return 0;
CheckBalance();
CheckSettings();
CheckActTwoMidBoss();
if (args.Contains("--act-two-health")) return failures == 0 ? 0 : 1;
failures += EffectivePlayerTests.Run();
CheckBossIntermission();
CheckShopGapSetting();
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
CheckActOneFloorLimits();
CheckShortPoisonMap();
Run(3, 1000, true, false);
Run(3, 1000, true, false, swarming: true);
Run(3, 1000, true, false, extraAncients: false);
return failures == 0 ? 0 : 1;

static string Signature(Layout value) => string.Join(";", value.Sites.Values.OrderBy(s => s.Cell.Floor).ThenBy(s => s.Cell.Col)
    .Select(s => $"{s.Cell}:{s.Room}:{s.Fixed}:{s.IsX}:{s.IsActOneGate}:{string.Join(',', s.Children.Select(c => c.Cell).OrderBy(c => c.Col))}"));

void CheckBossApproaches()
{
    int checkedMaps = 0;
    var wideApproaches = new HashSet<(int Act, bool MidAct)>();
    bool twoWideFlanks = false;
    foreach (int act in new[] { 1, 2 })
    foreach (int columnIndex in act == 1 ? new[] { 0, 1, 2 } : new[] { 1 })
    foreach (int floors in act == 1 ? new[] { 17, 27 } : new[] { 27 })
    foreach (int extraRoutes in new[] { 0, 4 })
    foreach (int midBossChance in new[] { 0, 100 })
    for (ulong seed = 1; seed <= 12; seed++)
    {
        int[] weights = [0, 0, 0];
        weights[columnIndex] = 1;
        var config = settings with { ActOneFloors = floors, ActOneLongColumnWeights = weights,
            ExtraRoutesPerSection = extraRoutes, ActOneMidBossPercent = midBossChance, ThirdBossPercent = midBossChance };
        Layout map;
        try
        {
            map = MapGenerator.Generate(seed, act, config, spoils: act == 2 && seed % 3 == 0, swarmingElites: seed % 2 == 0);
        }
        catch (InvalidOperationException error)
        {
            throw new InvalidOperationException($"Boss approaches, Act {act}, seed {seed}, floors {floors}, detours {extraRoutes}, mid boss {midBossChance}", error);
        }
        Site[] bosses = map.Sites.Values.Where(site => site.Cell.Floor == floors - 2 && site.Room == Room.Boss).ToArray();
        Site[] campfires = map.Sites.Values.Where(site => site.Room == Room.Rest && site.Children.Any(bosses.Contains)).ToArray();
        Site[] approaches = map.Sites.Values.Where(site => site.Children.Any(campfires.Contains)).ToArray();
        bool separate = campfires.Length >= 2 && approaches.Length >= 2 &&
            (act == 1 ? bosses.Length == 1 : bosses.Length == 2 && approaches.All(approach =>
                approach.Children.Where(campfires.Contains).SelectMany(fire => fire.Children).Distinct().Count() == 1));
        if (!separate || map.Floors != floors || map.FinalBoss.Room != Room.Boss)
            throw new InvalidOperationException($"Act {act} boss approaches merged; seed {seed}, " +
                $"end column choice {columnIndex}, floors {floors}, detours {extraRoutes}, mid boss {midBossChance}");

        foreach (Site boss in map.Sites.Values.Where(site => site.Room == Room.Boss))
        {
            var outerFires = map.Sites.Values.Where(fire => fire.Room == Room.Rest && fire.Children.Contains(boss) &&
                Math.Abs(fire.Cell.Col - boss.Cell.Col) > 1).ToArray();
            if (outerFires.Length == 0) continue;
            wideApproaches.Add((act, boss.Cell.Floor < floors - 2));
            if (outerFires.Any(fire => fire.Cell.Col < boss.Cell.Col) &&
                outerFires.Any(fire => fire.Cell.Col > boss.Cell.Col)) twoWideFlanks = true;
        }
        checkedMaps++;
    }
    if (wideApproaches.Count != 4 || !twoWideFlanks)
        throw new InvalidOperationException($"Wide campfire coverage: {string.Join(", ", wideApproaches)}, both flanks: {twoWideFlanks}");
    Console.WriteLine($"Separate boss approaches: {checkedMaps} maps, wide campfires verified on both flanks");
}

void CheckZeroExtraRoutes()
{
    int checkedMaps = 0;
    foreach (int act in new[] { 1, 2, 3 })
    foreach (int floors in act == 1 ? new[] { 17, 27, 36 } : new[] { 27 })
    foreach (int poison in new[] { 0, 100 })
    foreach (bool swarming in new[] { false, true })
    {
        var config = settings with
        {
            ExtraRoutesPerSection = 0, ActOneFloors = floors, PoisonPercent = [poison, poison, poison]
        };
        config.Validate();
        for (ulong seed = 1; seed <= 48; seed++)
        {
            try
            {
                Layout map = MapGenerator.Generate(seed, act, config, spoils: act == 2 && seed % 2 == 0,
                    swarmingElites: swarming);
                if (MapValidator.Error(map) is { } error) throw new InvalidOperationException(error);
                CheckExplorationRooms(map);
                checkedMaps++;
            }
            catch (InvalidOperationException error)
            {
                throw new InvalidOperationException(
                    $"Zero extra routes: act {act}, {floors} floors, poison {poison}, swarming {swarming}, seed {seed}", error);
            }
        }
    }
    Console.WriteLine($"Zero extra routes: {checkedMaps} valid maps with required gates and shop spacing");
}

void CheckEarlyEliteRoutes()
{
    var firstActCounts = new Dictionary<int, int>();
    var firstActOpeningCounts = new Dictionary<int, int>();
    var firstActGateFloors = new HashSet<int>();
    var earlyEliteCounts = new[] { new Dictionary<int, int>(), new Dictionary<int, int>() };
    var earlyEliteFloors = new[] { new HashSet<int>(), new HashSet<int>() };
    int firstActMixedFloors = 0;
    int regularLaneBranches = 0;
    int spoilsLaneBranches = 0;
    for (ulong seed = 1; seed <= 120; seed++)
    {
        Layout first = MapGenerator.Generate(seed, 1, settings, swarmingElites: seed % 2 == 0);
        Site[] gates = first.Sites.Values.Where(site => site.IsActOneGate).ToArray();
        if (gates.Length is < 2 or > 4 || first.Sites.Values.Any(site => site.Room == Room.Elite && site.Cell.Floor < 10) ||
            gates.Any(site => site.Cell.Floor is < 10 or > 13))
            throw new InvalidOperationException($"Act I first elite outside floors 10–13 for seed {seed}");
        firstActGateFloors.UnionWith(gates.Select(site => site.Cell.Floor));
        if (gates.Select(site => site.Cell.Floor).Distinct().Count() > 1) firstActMixedFloors++;
        var avoidingGate = new HashSet<Site> { first.Start };
        foreach (Site site in first.Sites.Values.OrderBy(site => site.Cell.Floor))
            if (avoidingGate.Contains(site))
                foreach (Site child in site.Children.Where(child => !child.IsActOneGate))
                    avoidingGate.Add(child);
        if (avoidingGate.Any(site => site.Cell.Floor > MapGenerator.ActOneLatestGateFloor))
            throw new InvalidOperationException($"Act I route bypassed every mandatory elite for seed {seed}");
        Add(firstActCounts, gates.Length);
        Add(firstActOpeningCounts, first.Start.Children.Count);
        CheckExplorationRooms(first);

        Layout second = MapGenerator.Generate(seed, 2, settings, spoils: seed % 3 == 0, swarmingElites: seed % 2 == 0);
        Layout third = MapGenerator.Generate(seed, 3, settings, swarmingElites: seed % 2 == 0);
        foreach (Layout map in new[] { second, third })
        {
            int index = map.Act - 2;
            int end = map.Act == 2 ? 11 : 8;
            var early = map.Sites.Values.Where(site => site.Room == Room.Elite &&
                site.Cell.Floor >= 4 && site.Cell.Floor <= (map.Act == 2 ? end : 6)).ToArray();
            if (early.Length is < 1 or > 2)
                throw new InvalidOperationException($"Act {map.Act} opening elite count for seed {seed}: {early.Length}");
            Add(earlyEliteCounts[index], early.Length);
            earlyEliteFloors[index].UnionWith(early.Select(site => site.Cell.Floor));

            var routes = new Dictionary<Site, HashSet<int>> { [map.Start] = [0] };
            foreach (Site site in map.Sites.Values.Where(site => site.Cell.Floor <= end).OrderBy(site => site.Cell.Floor))
            {
                int[] counts = routes[site].Select(count => count + (site.Room == Room.Elite ? 1 : 0)).ToArray();
                if (counts.Any(count => count > 1 || map.Act == 3 && site.Cell.Floor == end && count != 1))
                    throw new InvalidOperationException($"Act {map.Act} route has an invalid opening elite count for seed {seed}, at {site.Cell}");
                foreach (Site child in site.Children)
                {
                    if (!routes.TryGetValue(child, out var incoming)) routes[child] = incoming = [];
                    incoming.UnionWith(counts);
                }
            }
        }
        var escaping = new HashSet<Site> { second.Start };
        foreach (Site site in second.Sites.Values.Where(site => site.Cell.Floor < 12).OrderBy(site => site.Cell.Floor))
            if (escaping.Contains(site))
                foreach (Site child in site.Children.Where(child => child.Cell.Floor == 2 ||
                    child.Room is not (Room.Monster or Room.Elite)))
                    escaping.Add(child);
        if (!escaping.Any(site => site.Cell.Floor == 12 && site.Room == Room.Ancient))
            throw new InvalidOperationException($"Act II has no route to the Ancient without battles after floor 2, seed {seed}");

        var band = second.Sites.Values.Where(site => site.Cell.Floor is >= MapGenerator.LastEarlyEliteFloor
            and <= MapGenerator.ActTwoEarlyEliteLastFloor).ToArray();
        var rows = band.GroupBy(site => site.Cell.Floor).ToArray();
        int maxLanes = second.Spoils ? 3 : 4;
        if (rows.Length != 4 || rows.Any(row => row.Count() < 3 || row.Count() > maxLanes) ||
            rows.Any(row => row.Max(site => site.Cell.Col) - row.Min(site => site.Cell.Col) < 2))
            throw new InvalidOperationException($"Act II parallel middle narrowed for seed {seed}");
        if (second.Sites.Values.Any(site => site.Cell.Floor is >= 4 and < 9 && site.Children.Count > 1))
        {
            if (second.Spoils) spoilsLaneBranches++;
            else regularLaneBranches++;
        }
        if (second.Spoils)
        {
            Site chest = second.Sites.Values.Single(site => site.Room == Room.Treasure && site.Cell.Floor == 10);
            if (chest.Children.Count != 3 || chest.Children.Select(child => child.Room).Distinct().Count() < 2 ||
                chest.Children.SelectMany(child => child.Children).Distinct().Single().Room != Room.Ancient)
                throw new InvalidOperationException($"Act II Spoils treasure did not fan out toward its Ancient for seed {seed}");
        }
        CheckExplorationRooms(second);
    }
    if (firstActCounts.Count != 3 || firstActMixedFloors == 0 || firstActGateFloors.Count != 4 ||
        !firstActOpeningCounts.Keys.Any(count => count < 3) || !firstActOpeningCounts.Keys.Any(count => count > 3))
        throw new InvalidOperationException($"Missing opening or gate variants: Act I openings {Show(firstActOpeningCounts)}, " +
            $"gates {Show(firstActCounts)}, mixed floors {firstActMixedFloors}");
    if (earlyEliteCounts.Any(counts => counts.Count != 2) || earlyEliteFloors[0].Count != 6 || earlyEliteFloors[1].Count != 3)
        throw new InvalidOperationException("Missing opening elite placement variants");
    if (regularLaneBranches == 0 || spoilsLaneBranches == 0)
        throw new InvalidOperationException("Missing Act II lane branches before the treasure");
    Console.WriteLine($"Seven columns: Act I openings {Show(firstActOpeningCounts)}, gates {Show(firstActCounts)}, " +
        $"mixed floors {firstActMixedFloors}/120; early elites Act II {Show(earlyEliteCounts[0])}, Act III {Show(earlyEliteCounts[1])}");
    Console.WriteLine($"Act II lane branches before the treasure: regular {regularLaneBranches}/80, Spoils {spoilsLaneBranches}/40");
}

void CheckActThreeFinales()
{
    foreach (bool compass in new[] { false, true })
    foreach (bool swarming in new[] { false, true })
    foreach (ulong seed in Enumerable.Range(1, 32).Select(value => (ulong)value))
    {
        Layout map = MapGenerator.Generate(seed, 3, settings, compass, swarmingElites: swarming);
        var fire = map.Sites[new Cell(21, map.Columns / 2)];
        var first = fire.Children.Single();
        if (map.Floors != 23 || fire.Room != Room.Rest || first.Room != Room.Boss ||
            map.Sites.Values.Count(site => site.Room == Room.Boss) != 2 ||
            first.Children.Single() != map.FinalBoss || map.FinalBoss.Children.Single().Room != Room.Exit)
            throw new InvalidOperationException($"Incorrect Act III finale for seed {seed}, compass {compass}");
        if (!compass) CheckExplorationRooms(map, settings.ShopFloorGap);
    }
    Console.WriteLine("Act III: the campfire leads directly to two Bosses, with and without Compass and Swarming Elites");
}

void CheckActTwoMidBoss()
{
    foreach (bool swarming in new[] { false, true })
    foreach (bool spoils in new[] { false, true })
    foreach (ulong seed in Enumerable.Range(1, 40).Select(value => (ulong)value))
    {
        var forced = settings with { ThirdBossPercent = 100 };
        Layout map = MapGenerator.Generate(seed, 2, forced, spoils: spoils, swarmingElites: swarming);
        Site exit = map.Sites.Values.Single(site => site.Room == Room.Exit && site.Cell.Floor < map.Floors - 1);
        Site mid = map.Sites.Values.Single(site => site.Children.Contains(exit));
        if (map.Floors != 27 || mid.Room != Room.Boss || mid.Children.Count != 2 ||
            map.Sites.Values.Count(site => site.Room == Room.Boss) != 4 ||
            !map.Sites.Values.Where(site => site.Children.Contains(mid)).All(site => site.Room == Room.Rest))
            throw new InvalidOperationException($"Invalid Act II Boss routes for seed {seed}");
        CheckExplorationRooms(map);
        Layout compass = MapGenerator.Generate(seed, 2, forced, compass: true);
        if (compass.Sites.Values.Count(site => site.Room == Room.Boss) != 2)
            throw new InvalidOperationException("The Compass always has two Bosses");
    }
    Console.WriteLine("Act II: verified the early portal, three-Boss route, shops, Spoils and unchanged Compass");
}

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
    var config = settings with { ActOneFloors = 17, PoisonPercent = [100, 0, 0], ActOneMidBossPercent = 100 };
    Layout map = MapGenerator.Generate(1, 1, config);
    CheckExplorationRooms(map);
    if (!map.Poison || map.Floors != 17 || MapValidator.Error(map) is not null)
    {
        failures++;
        Console.Error.WriteLine("FAIL Act I short poison map");
    }
}

void CheckActOneFloorLimits()
{
    foreach (bool swarming in new[] { false, true })
    foreach (int floors in new[] { 17, 36 })
    {
        var config = settings with { ActOneFloors = floors, ActOneMidBossPercent = 100 };
        for (ulong seed = 0; seed < 12; seed++)
        {
            Layout map = MapGenerator.Generate(seed, 1, config, swarmingElites: swarming);
            CheckExplorationRooms(map);
            if (map.Columns != 7 || map.Floors != floors || MapValidator.Error(map) is not null)
                throw new InvalidOperationException($"Invalid Act I map at {floors} floors for seed {seed}, swarming {swarming}");
        }
    }
}

void Run(int act, int count, bool compass, bool spoils, bool swarming = false, bool extraAncients = true)
{
    var config = settings with { EnableExtraAncients = extraAncients };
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
    int longCombatMaps = 0;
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
            if (map.Columns != 7 || map.Compass != compass || compass && map.Sites.Keys.Any(cell => cell.Col != 3))
                throw new InvalidOperationException("Invalid map width or compass column");
            if (map.Floors != (act == 3 ? 23 : compass ? 25 : 27))
                throw new InvalidOperationException("Unexpected floor count");
            if (!compass && CheckExplorationRooms(map) >= 4) longCombatMaps++;
            if (act == 1 && map.Start.Children.Any(child => child.Room != Room.Monster))
                throw new InvalidOperationException("Neow branches must all begin with a normal fight");
            if (act > 1 && (map.Start.Room != Room.Ancient ||
                map.Sites[new Cell(12, map.Columns / 2)].Room != (extraAncients ? Room.Ancient : Room.Monster)))
                throw new InvalidOperationException("Extra Ancient setting changed the starting Ancient or left an invalid room");
            if (act == 3 && !map.Sites.Values.Any(site => site.Room == Room.Treasure && site.Cell.Floor == 11))
                throw new InvalidOperationException("Act III treasure should be available on floor 11 before the second Ancient");
            if (act == 3 && !map.Sites.Values.Any(site => site.Cell.Floor == 7 && site.Room == Room.Rest &&
                site.Children.Any(child => child.Cell.Floor == 8 && child.Room == Room.Elite)))
                throw new InvalidOperationException("Act III should have a campfire leading to the floor 8 elite");
            var optionalElites = map.Sites.Values.Where(site => site.Room == Room.Elite && !site.IsX &&
                !site.IsActOneGate && (act != 3 || site.Cell.Floor > MapGenerator.ActThreeGateFloor)).ToArray();
            if (compass && act == 2 && (!optionalElites.Select(site => site.Cell.Floor).Order().SequenceEqual(new[] { 8, 16 }) ||
                map.Sites[new Cell(7, map.Columns / 2)].Room != Room.Shop ||
                map.Sites[new Cell(15, map.Columns / 2)].Room != Room.Rest ||
                map.Sites[new Cell(24, map.Columns / 2)].Room != Room.Rest ||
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
                var postTreasureElites = optionalElites.Where(site => MapGenerator.IsPostTreasureElite(map, site)).ToHashSet();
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
    if (!compass) Console.WriteLine($"  maps with four or more connected fights: {longCombatMaps}/{count}");
    if (!compass && count == 10000 && longCombatMaps is < 1 or > 150)
    {
        failures++;
        Console.Error.WriteLine($"FAIL act={act}: rare combat streak frequency {longCombatMaps}/{count}");
    }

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

void CheckShopGapSetting()
{
    foreach (int gap in new[] { 2, 4 })
    foreach (int act in new[] { 1, 2, 3 })
    {
        var config = settings with { ShopFloorGap = gap };
        config.Validate();
        for (ulong seed = 0; seed < 30; seed++)
        {
            try { CheckExplorationRooms(MapGenerator.Generate(seed, act, config), gap); }
            catch (InvalidOperationException error)
            {
                failures++;
                Console.Error.WriteLine($"FAIL shop gap={gap}, act={act}, seed={seed}: {error.Message}");
            }
        }
    }
}

static int CheckExplorationRooms(Layout map, int requestedGap = 3)
{
    int[] shopFloors = map.Sites.Values.Where(site => site.Room == Room.Shop)
        .Select(site => site.Cell.Floor).Order().ToArray();
    int minimumGap = map.Floors < 23 ? 2 : requestedGap;
    int minimumShops = map.Floors < 23 ? 3 : 4;
    if (shopFloors.Length < minimumShops || shopFloors.Length > 5 ||
        shopFloors.Zip(shopFloors.Skip(1), (first, second) => second - first).Any(gap => gap < minimumGap))
        throw new InvalidOperationException($"Expected {minimumShops}–5 shops with a gap of at least {minimumGap}, got {string.Join(", ", shopFloors)}");

    int eliteFloor = map.Sites.Values.Where(site => site.Room == Room.Elite).Min(site => site.Cell.Floor);
    var consecutiveFights = new Dictionary<Site, int>();
    var consecutiveFixedFights = new Dictionary<Site, int>();
    int longest = 0;
    foreach (Site site in map.Sites.Values.OrderBy(site => site.Cell.Floor))
    {
        if (site.Room is not (Room.Monster or Room.Elite)) continue;
        int streak = consecutiveFights.GetValueOrDefault(site) + 1;
        int fixedStreak = site.Fixed ? consecutiveFixedFights.GetValueOrDefault(site) + 1 : 0;
        int limit = map.RareLongCombat ? 6 : site.Cell.Floor < eliteFloor || fixedStreak == 3 ? 3 : 2;
        if (streak > limit) throw new InvalidOperationException($"{streak} consecutive fights at {site.Cell}, limit {limit}");
        longest = Math.Max(longest, streak);
        foreach (Site child in site.Children)
        {
            if (!map.RareLongCombat && child.Cell.Floor >= eliteFloor && site.Room == Room.Monster && child.Room == Room.Monster)
                throw new InvalidOperationException($"Consecutive ordinary fights after the first elite floor at {child.Cell}");
            consecutiveFights[child] = Math.Max(consecutiveFights.GetValueOrDefault(child), streak);
            if (fixedStreak > consecutiveFixedFights.GetValueOrDefault(child)) consecutiveFixedFights[child] = fixedStreak;
        }
    }
    return longest;
}

void CheckSettings()
{
    var legacy = JsonSerializer.Deserialize<Settings>(
        """{"ActOneFloors":28,"MapColumns":5,"XWeights":[10,20,30,35,5],"NormalHealthGrowth":4,"EnableBossHealth":false}""")!;
    legacy.Validate();
    var edited = legacy with
    {
        EnableMod = false, EnableExpandedMaps = false, EnableExtraAncients = false, EnableNeowTwoPicks = false,
        RandomizeOpeningAncients = true,
        EnableDynamicHealth = false, NormalHealthGain = 0, EliteHealthGain = 200, BossHealthGain = 7
    };
    var restored = JsonSerializer.Deserialize<Settings>(JsonSerializer.Serialize(edited))!;
    restored.Validate();
    var cases = new (bool Passed, string Description)[]
    {
        (legacy.EnableExpandedMaps && legacy.EnableExtraAncients && legacy.EnableDynamicHealth &&
            legacy.NormalHealthGain == 1 && legacy.EliteHealthGain == 2 && legacy.BossHealthGain == 5,
            "legacy settings use the new default health gains"),
        (legacy.EnableMod && !restored.EnableMod, "master switch defaults on for old settings and round-trips when off"),
        (!legacy.RandomizeOpeningAncients && legacy.EnableExtraAncients &&
            restored.RandomizeOpeningAncients && !restored.EnableExtraAncients,
            "opening Ancient randomization defaults off and is independent of extra Ancients"),
        (restored.ActOneFloors == 28 && restored.XWeights.SequenceEqual(new[] {10, 20, 30, 35, 5}),
            "legacy advanced fields survive save"),
        (!restored.EnableExpandedMaps && !restored.EnableExtraAncients && !restored.EnableNeowTwoPicks &&
            !restored.EnableDynamicHealth, "gameplay switches round-trip"),
        (restored.NormalHealthGain == 0 && restored.EliteHealthGain == 200 && restored.BossHealthGain == 7,
            "percentage boundaries round-trip"),
        (BalanceRules.HealthBonus(restored, 10, 2, 1) == 0 &&
            BalanceRules.HealthBonus(restored with { EnableDynamicHealth = true }, 10, 2, 1) == 407,
            "shared switch and custom gains"),
        (Reject(legacy with { EliteHealthGain = -1 }) && Reject(legacy with { NormalHealthGain = 201 }),
            "invalid percentages are rejected"),
        (Enumerable.Range(1, 3).All(act => MapGenerator.Generate(1, act, legacy).Columns == 7) &&
            !JsonSerializer.Serialize(legacy).Contains("\"MapColumns\""),
            "a legacy five-column setting is ignored and omitted from new settings")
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
        ("No previous wins", BalanceRules.HealthBonus(settings, 0, 0, 0), 0),
        ("Normal, Elite and Boss gains", BalanceRules.HealthBonus(settings, 1, 1, 1), 8),
        ("Cumulative health", BalanceRules.ScaleHealth(100, BalanceRules.HealthBonus(settings, 5, 2, 3)), 124),
        ("First Boss uses the shared multiplier", BalanceRules.ScaleHealth(100, 20, BalanceRules.BossHealthBonus(0)), 120),
        ("Second Boss has a separate 1.05 multiplier", BalanceRules.ScaleHealth(100, 20, BalanceRules.BossHealthBonus(1)), 126),
        ("Third Boss has a separate 1.10 multiplier", BalanceRules.ScaleHealth(100, 20, BalanceRules.BossHealthBonus(2)), 132),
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
        ("Mid-act Ancient gold covers all 46 amounts", Enumerable.Range(0, 1000)
            .Select(seed => BalanceRules.AncientSkipGold(2, (ulong)seed, 4)).Distinct()
            .Order().SequenceEqual(Enumerable.Range(75, 46)) ? 1 : 0, 1),
        ("Opening Ancient gold covers all 46 amounts", Enumerable.Range(0, 1000)
            .Select(seed => BalanceRules.AncientSkipGold(2, (ulong)seed, 4, isOpening: true)).Distinct()
            .Order().SequenceEqual(Enumerable.Range(75, 46)) ? 1 : 0, 1),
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



