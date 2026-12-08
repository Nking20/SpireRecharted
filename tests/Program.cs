using SpireRecharted;
using System.Text.Json;

var settings = new Settings();
settings.Validate();
int failures = 0;
if (args.Contains("--effective-players")) return EffectivePlayerTests.Run() == 0 ? 0 : 1;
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

static string Signature(Layout value) => string.Join(";", value.Sites.Values.OrderBy(s => s.Cell.Floor).ThenBy(s => s.Cell.Col)
    .Select(s => $"{s.Cell}:{s.Room}:{s.Fixed}:{s.IsX}:{string.Join(',', s.Children.Select(c => c.Cell).OrderBy(c => c.Col))}"));

void CheckZeroExtraRoutes()
{
    int checkedMaps = 0;
    foreach (int columns in new[] { 5, 7 })
    foreach (int act in new[] { 1, 2, 3 })
    foreach (int floors in act == 1 ? new[] { 17, 27, 36 } : new[] { 27 })
    foreach (int poison in new[] { 0, 100 })
    foreach (bool swarming in new[] { false, true })
    {
        var config = settings with
        {
            ExtraRoutesPerSection = 0, MapColumns = columns, ActOneFloors = floors, PoisonPercent = [poison, poison, poison]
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
                    $"Zero extra routes: act {act}, {columns} columns, {floors} floors, poison {poison}, swarming {swarming}, seed {seed}", error);
            }
        }
    }
    Console.WriteLine($"Zero extra routes: {checkedMaps} valid maps with required gates and shop spacing");
}

void CheckEarlyEliteRoutes()
{
    foreach (int columns in new[] { 5, 7 })
    {
        var config = settings with { MapColumns = columns };
        var firstActCounts = new Dictionary<int, int>();
        int staggered = 0;
        for (ulong seed = 1; seed <= 120; seed++)
        {
            Layout first = MapGenerator.Generate(seed, 1, config, swarmingElites: seed % 2 == 0);
            var chests = first.Sites.Values.Where(site => site.Cell.Floor == MapGenerator.ActOneTreasureFloor).ToArray();
            if (chests.Any(chest => chest.Room != Room.Treasure || chest.Children.Single().Room != Room.Elite))
                throw new InvalidOperationException($"A treasure path misses its mandatory elite for seed {seed}");
            Add(firstActCounts, chests.Select(chest => chest.Children.Single()).Distinct().Count());
            CheckExplorationRooms(first);

            Layout second = MapGenerator.Generate(seed, 2, config, spoils: seed % 3 == 0, swarmingElites: seed % 2 == 0);
            Site elite = second.Sites.Values.Single(site => site.Room == Room.Elite &&
                site.Cell.Floor is MapGenerator.VanillaEliteFloor or MapGenerator.ActTwoEarlyEliteLastFloor);
            Site question = second.Sites.Values.Single(site => site.Fixed && site.Room == Room.Unknown &&
                site.Cell.Floor is >= 6 and <= 9);
            if (elite.Cell.Floor != question.Cell.Floor) staggered++;
            var reachable = new HashSet<Site> { second.Start };
            foreach (Site site in second.Sites.Values.OrderBy(site => site.Cell.Floor))
                if (reachable.Contains(site))
                    foreach (Site child in site.Children.Where(child => child != elite))
                        reachable.Add(child);
            if (!reachable.Contains(question) || !reachable.Contains(second.FinalBoss))
                throw new InvalidOperationException($"Act II lost its early elite bypass for seed {seed}");
            CheckExplorationRooms(second);
        }
        if (firstActCounts.Count != 3 || staggered is <= 0 or >= 120)
            throw new InvalidOperationException($"Missing early elite variants: Act I {Show(firstActCounts)}, Act II staggered {staggered}/120");
        Console.WriteLine($"{columns} columns: Act I gate count {Show(firstActCounts)}, Act II staggered {staggered}/120");
    }
}

void CheckActThreeFinales()
{
    foreach (int columns in new[] { 5, 7 })
    foreach (bool compass in new[] { false, true })
    foreach (bool swarming in new[] { false, true })
    foreach (ulong seed in Enumerable.Range(1, 32).Select(value => (ulong)value))
    {
        var config = settings with { MapColumns = columns };
        Layout map = MapGenerator.Generate(seed, 3, config, compass, swarmingElites: swarming);
        var fire = map.Sites[new Cell(21, columns / 2)];
        var first = fire.Children.Single();
        if (map.Floors != 23 || fire.Room != Room.Rest || first.Room != Room.Boss ||
            map.Sites.Values.Count(site => site.Room == Room.Boss) != 2 ||
            first.Children.Single() != map.FinalBoss || map.FinalBoss.Children.Single().Room != Room.Exit)
            throw new InvalidOperationException($"Incorrect Act III finale for seed {seed}, {columns} columns, compass {compass}");
        if (!compass) CheckExplorationRooms(map, config.ShopFloorGap);
    }
    Console.WriteLine("Act III: the campfire leads directly to two Bosses in both widths, with and without Compass and Swarming Elites");
}

void CheckActTwoMidBoss()
{
    foreach (int columns in new[] { 5, 7 })
    foreach (bool swarming in new[] { false, true })
    foreach (bool spoils in new[] { false, true })
    foreach (ulong seed in Enumerable.Range(1, 40).Select(value => (ulong)value))
    {
        var forced = settings with { ThirdBossPercent = 100, MapColumns = columns };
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
    Console.WriteLine("Act II: verified the early portal, three-Boss route, shops, Spoils and unchanged Compass for both widths");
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
    foreach (int columns in new[] { 5, 7 })
    {
        var config = settings with { ActOneFloors = 17, MapColumns = columns, PoisonPercent = [100, 0, 0], ThirdBossPercent = 100 };
        Layout map = MapGenerator.Generate(1, 1, config);
        CheckExplorationRooms(map);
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
                CheckExplorationRooms(map);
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
                CheckExplorationRooms(map);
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
            if (map.Columns != columns || map.Compass != compass || compass && map.Sites.Keys.Any(cell => cell.Col != columns / 2))
                throw new InvalidOperationException("Invalid map width or compass column");
            if (map.Floors != (act == 3 ? 23 : compass ? 25 : 27))
                throw new InvalidOperationException("Unexpected floor count");
            if (!compass && CheckExplorationRooms(map) >= 4) longCombatMaps++;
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
        """{"ActOneFloors":28,"XWeights":[10,20,30,35,5],"NormalHealthGrowth":4,"EnableBossHealth":false}""")!;
    legacy.Validate();
    var edited = legacy with
    {
        EnableMod = false, EnableExpandedMaps = false, EnableExtraAncients = false, EnableNeowTwoPicks = false,
        EnableDynamicHealth = false, NormalHealthGain = 0, EliteHealthGain = 200, BossHealthGain = 7
    };
    var restored = JsonSerializer.Deserialize<Settings>(JsonSerializer.Serialize(edited))!;
    restored.Validate();
    var cases = new (bool Passed, string Description)[]
    {
        (legacy.EnableExpandedMaps && legacy.EnableExtraAncients && legacy.EnableDynamicHealth &&
            legacy.NormalHealthGain == 1 && legacy.EliteHealthGain == 2 && legacy.BossHealthGain == 5 && legacy.MapColumns == 5,
            "legacy settings use the new default health gains"),
        (legacy.EnableMod && !restored.EnableMod, "master switch defaults on for old settings and round-trips when off"),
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



