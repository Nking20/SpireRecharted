using System.Numerics;
using System.Text.Json.Serialization;

namespace SpireRecharted;

internal enum Room { Ancient, Monster, Elite, Rest, Shop, Treasure, Unknown, Boss, Exit }

internal static class BalanceRules
{
    public const float ExtraBossRareChance = 0.20f;
    public const float CombatRareGrowthMultiplier = 0.70f;
    public const float UnknownMonsterOddsMultiplier = 0.80f;
    public const float UnknownTreasureOddsMultiplier = 0.75f;

    public static int SecondAncientHeal(int maxHp, int currentHp) =>
        (int)Math.Ceiling((maxHp - currentHp) * 0.30m);

    public static int SecondAncientSkipHeal(int maxHp, int currentHp) =>
        Math.Min(maxHp - currentHp, (int)Math.Ceiling(maxHp * 0.30m));

    public static bool ShouldGrantSecondAncientCurse(int act, ulong runSeed, ulong playerId, bool exemptInActThree) =>
        act switch
        {
            2 => new MapRandom(runSeed ^ 0x5EC0ADACUL ^ playerId).Chance(50),
            3 => !exemptInActThree,
            _ => false
        };

    public static int AncientSkipGold(int act, ulong runSeed, ulong playerId, bool isOpening = false) =>
        75 + new MapRandom(runSeed ^ 0x5EC60DUL ^ ((ulong)act << 48) ^ playerId ^
            (isOpening ? 0xA11C0EUL : 0UL)).Next(46);

    public static int HealthBonus(Settings settings, int normalWins, int eliteWins, int bossWins) =>
        settings.EnableDynamicHealth
            ? settings.NormalHealthGain * normalWins + settings.EliteHealthGain * eliteWins + settings.BossHealthGain * bossWins
            : 0;
    public static int BossHealthBonus(int previousBossWinsInAct) => 5 * previousBossWinsInAct;

    public static int ScaleHealth(int baseHp, int bonusPercent, int bossBonusPercent = 0) =>
        (int)Math.Min(999999999m, Math.Ceiling(baseHp * (100m + bonusPercent) * (100m + bossBonusPercent) / 10000m));
}

internal sealed record Settings
{
    internal const int MaxPercent = 200;
    internal const int MinShopFloorGap = 2;
    internal const int MaxShopFloorGap = 4;
    public bool EnableMod { get; init; } = true;
    public bool EnableExpandedMaps { get; init; } = true;
    public bool EnableExtraAncients { get; init; } = true;
    public bool RandomizeOpeningAncients { get; init; }
    public bool EnableDynamicHealth { get; init; } = true;
    public int NormalHealthGain { get; init; } = 1;
    public int EliteHealthGain { get; init; } = 2;
    public int BossHealthGain { get; init; } = 5;
    public int ActOneFloors { get; init; } = 27;
    public int ShopFloorGap { get; init; } = 3;
    public int[] PoisonPercent { get; init; } = [1, 1, 1];
    public int[] ActOneLongColumnWeights { get; init; } = [1, 1, 1];
    public int ActOneMidBossPercent { get; init; } = 33;
    public int ThirdBossPercent { get; init; } = 20;
    public int ExtraRoutesPerSection { get; init; } = 4;
    public int DiagonalPercent { get; init; } = 55;
    public int[][] RoomWeights { get; init; } = [[50, 20, 12, 5, 9], [49, 21, 12, 5, 9], [38, 34, 11, 5, 8]];
    public int[] XWeights { get; init; } = DefaultXWeights();
    public bool EnableCompass { get; init; } = true;
    public bool EnableSpoils { get; init; } = true;
    public bool EnableNeowTwoPicks { get; init; } = true;
    public bool LogMaps { get; init; }
    public bool LogCheckpoints { get; init; }
    public int SeedRollFunctionKey { get; init; } = 6;
    public int EffectiveSoloPlayers { get; init; } = 1;
    public int EffectiveDuoPlayers { get; init; } = 2;
    public int EffectiveTrioPlayers { get; init; } = 3;
    public int EffectiveQuartetPlayers { get; init; } = 4;
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public EffectiveParty? LockedEffectiveParty { get; init; }

    internal Settings LockForNewParty(int actual) => this with
    {
        LockedEffectiveParty = actual is >= 1 and <= 4 ? new EffectiveParty(actual, actual switch
        {
            1 => EffectiveSoloPlayers,
            2 => EffectiveDuoPlayers,
            3 => EffectiveTrioPlayers,
            _ => EffectiveQuartetPlayers
        }) : null
    };

    private static int[] DefaultXWeights() => [20, 30, 20, 20, 10];

    internal int[] BossIntermissionWeights() =>
        XWeights.AsSpan().SequenceEqual([25, 25, 25, 20, 5]) ? DefaultXWeights() : XWeights;

    internal static bool IsValidPercent(int value) => value is >= 0 and <= MaxPercent;

    public void Validate()
    {
        if (EffectiveSoloPlayers is < 1 or > 8 || EffectiveDuoPlayers is < 1 or > 8 ||
            EffectiveTrioPlayers is < 1 or > 8 || EffectiveQuartetPlayers is < 1 or > 8 ||
            LockedEffectiveParty is { } party && (party.Actual is < 1 or > 4 || party.Effective is < 1 or > 8))
            throw new InvalidDataException("Effective player counts must be between 1 and 8 for a party of 1 to 4.");
        static bool Weights(int[]? values, int size) =>
            values is not null && values.Length == size && values.All(x => x is >= 0 and <= 10000) && values.Sum() > 0;
        int[] percentages = [NormalHealthGain, EliteHealthGain, BossHealthGain];
        if (percentages.Any(value => !IsValidPercent(value)) ||
            ActOneFloors is < 17 or > 36 ||
            ShopFloorGap is < MinShopFloorGap or > MaxShopFloorGap ||
            ExtraRoutesPerSection is < 0 or > 20 ||
            ActOneMidBossPercent is < 0 or > 100 || ThirdBossPercent is < 0 or > 100 || DiagonalPercent is < 0 or > 100 ||
            !Weights(ActOneLongColumnWeights, 3) || !Weights(XWeights, 5) ||
            PoisonPercent is null || PoisonPercent.Length != 3 || PoisonPercent.Any(x => x is < 0 or > 100) ||
            RoomWeights is null || RoomWeights.Length != 3 || RoomWeights.Any(row => !Weights(row, 5)))
            throw new InvalidDataException("Invalid SpireRecharted settings.");
    }
}

// SplitMix64 gives a stable stream across .NET versions, independent of the game's RNG counters.
internal sealed class MapRandom(ulong seed)
{
    private ulong state = seed;
    public int Next(int bound)
    {
        if (bound <= 0) throw new ArgumentOutOfRangeException(nameof(bound));
        unchecked
        {
            ulong value = (state += 0x9E3779B97F4A7C15UL);
            value = (value ^ (value >> 30)) * 0xBF58476D1CE4E5B9UL;
            value = (value ^ (value >> 27)) * 0x94D049BB133111EBUL;
            return (int)((value ^ (value >> 31)) % (ulong)bound);
        }
    }
    public bool Chance(int percent) => Next(100) < percent;
    public int Weighted(int[] weights)
    {
        int pick = Next(weights.Sum());
        for (int i = 0; i < weights.Length; i++)
        {
            pick -= weights[i];
            if (pick < 0) return i;
        }
        throw new InvalidOperationException("Invalid weights");
    }
}

internal readonly record struct Cell(int Floor, int Col);
internal sealed class Site(Cell cell)
{
    public Cell Cell { get; } = cell;
    public Room Room { get; set; }
    public bool Fixed { get; set; }
    public bool IsX { get; set; }
    public bool IsActOneGate { get; set; }
    public List<Site> Children { get; } = [];
}

internal sealed class Layout(int act, int floors, int longColumn, bool compass, bool spoils)
{
    public int Act { get; } = act;
    public int Floors { get; } = floors;
    public int Columns => MapGenerator.ColumnCount;
    public int LongColumn { get; } = longColumn;
    public bool Compass { get; } = compass;
    public bool Spoils { get; } = spoils && !compass;
    public bool Poison { get; set; }
    public bool SwarmingElites { get; init; }
    public bool RareLongCombat { get; init; }
    public bool ExtraAncients { get; init; } = true;
    public Site Start => Sites[new Cell(1, Columns / 2)];
    public Site FinalBoss => Sites[new Cell(Floors, LongColumn)];
    public Dictionary<Cell, Site> Sites { get; } = [];

    public Site At(Cell cell)
    {
        if (!Sites.TryGetValue(cell, out Site? site))
            Sites.Add(cell, site = new Site(cell));
        return site;
    }

    public Site Place(Cell cell, Room room)
    {
        Site site = At(cell);
        site.Room = room;
        site.Fixed = true;
        return site;
    }

    public bool CanAddPath(IReadOnlyList<Cell> path)
    {
        for (int i = 1; i < path.Count; i++)
        {
            Cell a = path[i - 1], b = path[i];
            if (b.Floor != a.Floor + 1 || Math.Abs(b.Col - a.Col) > 1 ||
                a.Col < 0 || a.Col >= Columns || b.Col < 0 || b.Col >= Columns)
                return false;
            if (a.Col != b.Col &&
                Sites.TryGetValue(new Cell(a.Floor, b.Col), out Site? reverse) &&
                reverse.Children.Any(c => c.Cell == new Cell(b.Floor, a.Col)))
                return false;
        }

        return true;
    }

    public bool TryPath(IReadOnlyList<Cell> path)
    {
        if (!CanAddPath(path)) return false;
        for (int i = 1; i < path.Count; i++)
        {
            Site parent = At(path[i - 1]);
            Site child = At(path[i]);
            if (!parent.Children.Contains(child)) parent.Children.Add(child);
        }
        return true;
    }

    public bool CrossesExistingEdge(Cell from, Cell to)
    {
        for (int col = 0; col < Columns; col++)
        {
            if (!Sites.TryGetValue(new Cell(from.Floor, col), out Site? source)) continue;
            if (source.Children.Any(child => (col - from.Col) * (child.Cell.Col - to.Col) < 0))
                return true;
        }
        return false;
    }
}

internal static class MapGenerator
{
    internal const int ColumnCount = 7;
    internal const int VanillaEliteFloor = 7;
    internal const int FirstEarlyEliteFloor = 4;
    internal const int LastEarlyEliteFloor = 6;
    internal const int ActTwoEarlyEliteLastFloor = 9;
    internal const int ActOneOpeningFights = 3;
    internal const int ActOneGateFloor = 10;
    internal const int ActOneLatestGateFloor = 13;
    internal const int ActThreeGateFloor = 8;
    internal const int ActOneTreasureFloor = 8;
    internal const int MinShopsPerAct = 4;
    internal const int MaxShopsPerAct = 5;
    private const int RareLongCombatPercent = 1;
    private const int RareCombatStreakLimit = 6;
    private const int EarlyCombatStreakLimit = 3;
    private const int LateCombatStreakLimit = 2;
    internal static int SwarmingEliteNodes(int act) => act == 3 ? 6 : 10;
    internal static int PoisonEliteLimit(int act) => act == 1 ? 6 : 4;
    internal static int OpeningEliteEnd(int act) => act == 2 ? ExtraAncientFloor(act) - 1 : ActThreeGateFloor;
    internal static int TreasureFloor(int act) => act == 1 ? ActOneTreasureFloor : act == 2 ? 10 : 11;
    internal static int ExtraAncientFloor(int act) => act is 2 or 3 ? 12 : -1;
    internal static Room ExtraAncientRoom(bool enabled) => enabled ? Room.Ancient : Room.Monster;
    internal static int MinimumEliteColumnDistance(Layout map)
    {
        // The extra Act I Boss adds a funnel and a rest floor within exploration.
        return map.Act == 1 && map.Sites.Values.Count(site => site.Room == Room.Boss) == 3 ? 3 : 4;
    }
    internal static bool IsPostTreasureElite(Layout map, Site site) =>
        site.Room == Room.Elite && !site.IsX && !site.IsActOneGate && site.Cell.Floor >= FirstOptionalEliteFloor(map);
    private static int FirstOptionalEliteFloor(Layout map) => map.Act switch
    {
        1 => map.Sites.Values.Where(site => site.IsActOneGate).Max(site => site.Cell.Floor) + 1,
        2 => ExtraAncientFloor(map.Act) + 1,
        _ => TreasureFloor(map.Act) + 1
    };
    private static int ExplorationEnd(Layout map) => map.Floors - (map.Act == 2 ? 4 : 3);
    private static int ElitePlacementEnd(Layout map) => ExplorationEnd(map) - (map.Act == 1 ? 1 : 0);
    internal static int EliteSection(Layout map, int floor)
    {
        int start = FirstOptionalEliteFloor(map);
        int depth = ElitePlacementEnd(map) - start + 1;
        // Act III's final exploration floor is a funnel. Give its section three floors
        // on the wider grid so two elites can still be separated before that funnel.
        return map.Act == 3
            ? 3 * (floor - start + 1) / (depth + 1)
            : 3 * (floor - start) / depth;
    }
    internal static readonly Room[] CompassRooms =
    [
        Room.Ancient, Room.Monster, Room.Unknown, Room.Monster, Room.Rest,
        Room.Unknown, Room.Shop, Room.Elite, Room.Unknown, Room.Treasure,
        Room.Rest, Room.Ancient, Room.Monster, Room.Unknown, Room.Rest,
        Room.Elite, Room.Treasure, Room.Unknown, Room.Shop, Room.Monster,
        Room.Unknown, Room.Rest, Room.Boss, Room.Rest, Room.Boss
    ];
    private static readonly Room[] ActThreeCompassRooms =
    [
        Room.Ancient, Room.Monster, Room.Unknown, Room.Monster, Room.Unknown,
        Room.Shop, Room.Rest, Room.Elite, Room.Unknown, Room.Unknown,
        Room.Treasure, Room.Ancient, Room.Rest, Room.Elite, Room.Unknown,
        Room.Monster, Room.Shop, Room.Rest, Room.Elite, Room.Unknown,
        Room.Rest, Room.Boss, Room.Boss
    ];
    internal static IReadOnlyList<Room> CompassSequence(int act) => act == 3 ? ActThreeCompassRooms : CompassRooms;
    private static readonly Room[] special = [Room.Rest, Room.Shop, Room.Rest, Room.Monster, Room.Elite];

    public static Layout Generate(ulong seed, int act, Settings settings, bool compass = false, bool spoils = false, bool swarmingElites = false)
    {
        if (act is < 1 or > 3) throw new ArgumentOutOfRangeException(nameof(act));
        var random = new MapRandom(seed ^ ((ulong)act << 59));
        bool poison = random.Chance(settings.PoisonPercent[act - 1]);
        bool rareLongCombat = new MapRandom(seed ^ 0xC0AB471UL ^ ((ulong)act << 59)).Chance(RareLongCombatPercent);
        bool thirdBoss = act == 1 && random.Chance(settings.ActOneMidBossPercent) ||
            act == 2 && !compass && new MapRandom(seed ^ 0xAC720B055UL).Chance(settings.ThirdBossPercent);
        int center = ColumnCount / 2;
        int longest = act == 1 && settings.ActOneLongColumnWeights.Length == 3
            ? center * random.Weighted(settings.ActOneLongColumnWeights) : center;
        string? reason = null;
        Layout? bestFallback = null;
        int bestEliteCount = -1;
        int bestCoverage = -1;
        int attempts = (swarmingElites && settings.ExtraRoutesPerSection > 0) ||
            act == 1 && (poison || settings.ActOneFloors < 20) ? 160 : 48;
        for (int attempt = 0; attempt < attempts; attempt++)
        {
            Layout map = Build(act, longest, settings, random, compass && act is 2 or 3, spoils, poison,
                thirdBoss, swarmingElites, rareLongCombat);
            reason = MapValidator.Error(map);
            if (reason is not null) continue;
            if (map.Poison)
            {
                int elitesOnSpine = map.Sites.Values.Count(site => site.Room == Room.Elite && !site.IsX &&
                    !site.IsActOneGate && (act == 1 || site.Cell.Floor > OpeningEliteEnd(act))) + 1;
                if (elitesOnSpine == PoisonEliteLimit(act)) return map;
                if (elitesOnSpine > bestEliteCount)
                {
                    bestFallback = map;
                    bestEliteCount = elitesOnSpine;
                }
                continue;
            }
            if (!map.SwarmingElites || settings.ExtraRoutesPerSection == 0) return map;
            var elites = map.Sites.Values.Where(site => IsPostTreasureElite(map, site)).ToArray();
            int eliteCount = elites.Length;
            int coverage = elites.GroupBy(site => EliteSection(map, site.Cell.Floor))
                .Count(section => section.Count() >= 2);
            bool hasBypass = HasLowElitePath(map);
            if (eliteCount == SwarmingEliteNodes(act) && coverage == 3 && hasBypass) return map;
            if (hasBypass) coverage++;
            if (eliteCount < bestEliteCount || eliteCount == bestEliteCount && coverage <= bestCoverage) continue;
            bestFallback = map;
            bestEliteCount = eliteCount;
            bestCoverage = coverage;
        }
        if (bestFallback is not null) return bestFallback;
        throw new InvalidOperationException($"Act {act}, seed {seed}, poison {poison}, column {longest}: {reason}");
    }

    private static bool HasLowElitePath(Layout map)
    {
        var reachable = new HashSet<Site> { map.Start };
        foreach (Site site in map.Sites.Values.OrderBy(site => site.Cell.Floor))
        {
            if (!reachable.Contains(site)) continue;
            foreach (Site child in site.Children)
                if (child.Room != Room.Elite || child.IsX || child.IsActOneGate ||
                    map.Act == 3 && child.Cell.Floor <= OpeningEliteEnd(map.Act))
                    reachable.Add(child);
        }
        return reachable.Contains(map.FinalBoss);
    }

    private static Layout Build(int act, int longCol, Settings s, MapRandom rng, bool compass, bool spoils,
        bool poison, bool thirdBoss, bool swarmingElites, bool rareLongCombat)
    {
        IReadOnlyList<Room> compassRooms = CompassSequence(act);
        int n = compass ? compassRooms.Count : act switch { 1 => s.ActOneFloors, 2 => 27, _ => 23 };
        var map = new Layout(act, n, longCol, compass, spoils)
        {
            Poison = poison && !compass && !swarmingElites,
            SwarmingElites = swarmingElites && !compass,
            RareLongCombat = rareLongCombat && !compass,
            ExtraAncients = s.EnableExtraAncients
        };
        Cell At(int floor, int col) => new(floor, col);
        void Link(params Cell[] points)
        {
            if (!map.TryPath(points)) throw new InvalidOperationException("Conflicting fixed edges");
        }
        const int columns = ColumnCount;
        int center = columns / 2;
        int rightEdge = columns - 1;
        if (compass)
        {
            for (int i = 0; i < n; i++)
                map.Place(At(i + 1, center), i + 1 == ExtraAncientFloor(act) ? ExtraAncientRoom(map.ExtraAncients) : compassRooms[i]);
            map.Place(At(n + 1, center), Room.Exit);
            Link(Enumerable.Range(1, n + 1).Select(f => At(f, center)).ToArray());
            return map;
        }

        var spine = new List<Cell> { At(1, center) };
        var lowPath = new List<Cell>();
        var anchors = new List<Cell> { At(1, center) };
        map.Place(anchors[0], Room.Ancient);
        Cell actOneGate = default;
        Cell afterActOneChest = default;
        if (act == 1)
        {
            int mainGateLimit = Math.Min(ActOneLatestGateFloor - 1, n - 7);
            int gateFloor = ActOneGateFloor + rng.Next(mainGateLimit - ActOneGateFloor + 1);
            int gateColumn = center - 1 + rng.Next(3);
            if (thirdBoss)
            {
                int reach = n - 4 - gateFloor;
                gateColumn = Math.Clamp(gateColumn, longCol - reach, longCol + reach);
            }
            actOneGate = At(gateFloor, gateColumn);
            afterActOneChest = At(ActOneTreasureFloor + 1, gateColumn);
            anchors.Add(afterActOneChest);
            anchors.Add(actOneGate);
            map.Place(actOneGate, Room.Elite).IsActOneGate = true;
        }
        if (act >= 2)
        {
            Cell[] earlyRoute = act == 2 ? BuildActTwoOpening(map, s, rng) : BuildActThreeOpening(map, s, rng);
            spine.AddRange(earlyRoute.Skip(1));
            lowPath.AddRange(earlyRoute.Skip(1));
            anchors.Clear();
            if (act == 3) anchors.Add(earlyRoute[^1]);
        }
        if (act >= 2)
        {
            Cell ancient = At(ExtraAncientFloor(act), center);
            anchors.Add(ancient);
            map.Place(ancient, ExtraAncientRoom(map.ExtraAncients));
        }

        if (thirdBoss)
        {
            int earliest = Math.Min(14, n - 6);
            if (act == 1) earliest = Math.Max(earliest, actOneGate.Floor + 2);
            // Leave room to split the final approach after the early Boss's onward junction.
            int last = Math.Max(earliest, Math.Min(ExplorationEnd(map) - 2, n - (map.SwarmingElites ? 7 : 6)));
            int first = earliest + rng.Next(last - earliest + 1);
            int col = longCol == 0 ? 1 : longCol == rightEdge ? rightEdge - 1 :
                center + (rng.Chance(50) ? -1 : 1);
            if (act == 1)
            {
                // Leave enough steps to reach the optional Boss from the elite and its onward path from the Boss.
                int fromGate = first - actOneGate.Floor;
                int toApproach = n - 4 - first;
                int gateCol = actOneGate.Col;
                int left = Math.Max(0, Math.Max(gateCol - fromGate, longCol - toApproach));
                int right = Math.Min(rightEdge, Math.Min(gateCol + fromGate, longCol + toApproach));
                col = Math.Clamp(col, left, right);
            }
            int away = col < center ? 1 : -1;
            if (longCol == center) away = -away;
            if (col + away < 0 || col + away > rightEdge) away = -away;
            Cell boss = At(first, col);
            Cell exit = At(first + 1, col + away);
            int onwardColumn = act == 1 && first + 2 == ExplorationEnd(map) ? longCol : col;
            Cell onward = At(first + 1, onwardColumn);
            anchors.Add(boss);
            anchors.Add(onward);
            map.Place(boss, Room.Boss);
            map.Place(exit, Room.Exit);
            Link(boss, exit);
        }

        int explorationEnd = ExplorationEnd(map);
        Cell approach = At(explorationEnd, longCol);
        anchors.Add(approach);

        anchors.Sort((a, b) => a.Floor.CompareTo(b.Floor));
        for (int i = 1; i < anchors.Count; i++)
        {
            Cell a = anchors[i - 1], b = anchors[i];
            Cell[] baseline = Bridge(map, a, b, s.DiagonalPercent, rng);
            Link(baseline);
            spine.AddRange(baseline.Skip(1));
            // Use a separate reachable path to reserve the low-combat route in this section.
            Cell[] witness = baseline;
            for (int branch = 0; branch < s.ExtraRoutesPerSection; branch++)
            {
                Cell[] path = Bridge(map, a, b, s.DiagonalPercent, rng);
                if (map.TryPath(path) && branch == 0) witness = path;
            }
            lowPath.AddRange(witness.Skip(1));
            AddCoverageRoute(map, a, b, s, rng);
            if (b.Floor - a.Floor >= 4)
            {
                AddCoverageRoute(map, a, b, s, rng, 0);
                AddCoverageRoute(map, a, b, s, rng, rightEdge);
            }
            AddLocalBranches(map, baseline, s, rng);
        }

        Cell firstBoss = At(n - (act == 3 ? 1 : 2), longCol);
        Cell beforeFinal = At(n - 1, longCol);
        map.Place(firstBoss, Room.Boss);
        if (act <= 2)
            map.Place(beforeFinal, special[rng.Weighted(s.BossIntermissionWeights())]).IsX = true;

        if (act == 1)
        {
            Cell shortExit = At(n - 1, longCol == rightEdge ? rightEdge - 1 : longCol + 1);
            map.Place(shortExit, Room.Exit);
            Link(approach, firstBoss, beforeFinal);
            Link(firstBoss, shortExit);
            if (thirdBoss && anchors[^2].Floor == explorationEnd - 1)
            {
                // A compressed Act I still needs separate approaches after its mid-act boss.
                Cell middleBoss = anchors[^3];
                Cell sideRoom = At(explorationEnd - 1, middleBoss.Col);
                if (!map.Sites.ContainsKey(sideRoom))
                    Link(middleBoss, sideRoom, At(explorationEnd, sideRoom.Col), firstBoss);
            }
            for (int col = Math.Max(0, longCol - 1); col <= Math.Min(rightEdge, longCol + 1); col++)
                if (!map.Sites.ContainsKey(At(explorationEnd, col)))
                    AddSideApproach(map, At(explorationEnd, col), firstBoss, anchors[^2], spine[^2]);
        }
        else
        {
            Cell rest = At(firstBoss.Floor - 1, longCol);
            map.Place(rest, Room.Rest);
            Link(approach, rest, firstBoss);
            if (act == 2)
            {
                Link(firstBoss, beforeFinal);
                int shortCol = center + (rng.Chance(50) ? -1 : 1);
                map.Place(At(n - 3, shortCol), Room.Rest);
                map.Place(At(n - 2, shortCol), Room.Boss);
                map.Place(At(n - 1, shortCol), Room.Exit);
                Link(At(n - 3, shortCol), At(n - 2, shortCol), At(n - 1, shortCol));
                AddSideApproach(map, At(explorationEnd, shortCol), At(n - 3, shortCol), anchors[^2], spine[^2]);
            }
        }
        map.Place(At(n, longCol), Room.Boss);
        map.Place(At(n + 1, longCol), Room.Exit);
        Link(beforeFinal, At(n, longCol), At(n + 1, longCol));

        foreach (Site site in map.Sites.Values.Where(site => !site.Fixed && site.Children.Any(child => child.Room == Room.Boss)))
            map.Place(site.Cell, Room.Rest);

        if (act == 1)
        {
            int gateCount = n < 20 || s.ExtraRoutesPerSection == 0 ? 2 : 2 + rng.Next(3);
            SpreadActOneElites(map, actOneGate, lowPath, spine, gateCount, s.DiagonalPercent, rng);

            // The first step after Neow is always a fight. Give unknown rooms extra weight for the next two steps.
            int[] openingWeights = [s.RoomWeights[0][0] + 1, 2 * (s.RoomWeights[0][1] + 1)];
            foreach (Site site in map.Sites.Values.Where(p => p.Cell.Floor is >= 2 and <= ActOneOpeningFights + 1))
                map.Place(site.Cell, site.Cell.Floor == 2 ||
                    rng.Weighted(openingWeights) == 0 ? Room.Monster : Room.Unknown);
        }

        foreach (Site site in map.Sites.Values.Where(p => p.Cell.Floor == TreasureFloor(act)))
            map.Place(site.Cell, Room.Treasure);

        var low = lowPath.ToHashSet();
        if (map.SwarmingElites)
        {
            PlaceSwarmingElites(map, low, rng);
        }
        else
        {
            int desired = map.Poison ? PoisonEliteLimit(act) : act == 1 ? 3 : 2;
            int firstEliteFloor = act switch
            {
                1 or 2 => FirstOptionalEliteFloor(map),
                _ => OpeningEliteEnd(act) + 1
            };
            if (s.ExtraRoutesPerSection == 0)
            {
                AddRequiredEliteBypasses(map, spine, lowPath, firstEliteFloor, desired - 1, rng);
                low = lowPath.ToHashSet();
            }
            var candidates = spine.Where(c => c.Floor >= firstEliteFloor && !map.At(c).Fixed && !low.Contains(c)).ToList();
            if (act == 1 && n < 20 && candidates.Count < desired - 1)
                candidates.AddRange(map.Sites.Values.Where(site => site.Cell.Floor >= firstEliteFloor &&
                    !site.Fixed && !low.Contains(site.Cell) && !spine.Contains(site.Cell)).Select(site => site.Cell));
            void ExcludeEliteNeighbors(Site elite) => candidates.RemoveAll(cell =>
            {
                Site candidate = map.Sites[cell];
                return elite.Children.Contains(candidate) || candidate.Children.Contains(elite);
            });
            foreach (Site elite in map.Sites.Values.Where(site => site.Room == Room.Elite))
                ExcludeEliteNeighbors(elite);
            for (int i = 1; i < desired && candidates.Count > 0; i++)
            {
                var eligible = i == 1
                    ? candidates.Where(c => c.Floor > n / 2).ToList()
                    : candidates;
                if (eligible.Count == 0) break;
                Cell elite = eligible[rng.Next(eligible.Count)];
                Site placed = map.Place(elite, Room.Elite);
                candidates.Remove(elite);
                ExcludeEliteNeighbors(placed);
            }
        }

        if (act <= 2) ExtendOuterCampfires(map);
        if (s.ExtraRoutesPerSection > 0) VaryOpening(map, rng);

        foreach (Site site in map.Sites.Values.Where(site => site.Cell.Floor == 2))
            map.Place(site.Cell, Room.Monster);
        PlaceExplorationRooms(map, s.RoomWeights[act - 1], s.ShopFloorGap, low, rng);
        return map;
    }

    private static void VaryOpening(Layout map, MapRandom rng)
    {
        Site[] nextRow = map.Sites.Values.Where(site => site.Cell.Floor == 3).OrderBy(site => site.Cell.Col).ToArray();
        int fullWidth = (1 << map.Columns) - 1;
        int[] neighbors = nextRow.Select(site =>
        {
            int column = 1 << site.Cell.Col;
            return (column | column >> 1 | column << 1) & fullWidth;
        }).ToArray();
        int available = neighbors.Aggregate(0, (mask, neighborMask) => mask | neighborMask);
        int wanted = 2 + rng.Next(map.Columns - 1);
        var choices = Enumerable.Range(1, fullWidth).Where(mask => (mask & available) == mask &&
            neighbors.All(neighborMask => (mask & neighborMask) != 0))
            .GroupBy(mask => Math.Abs(BitOperations.PopCount((uint)mask) - wanted)).MinBy(group => group.Key)!.ToArray();
        int chosen = choices[rng.Next(choices.Length)];

        // Cover every room on the following floor, keeping the rest of the map's links intact.
        foreach (Site old in map.Start.Children) map.Sites.Remove(old.Cell);
        map.Start.Children.Clear();
        var opening = Enumerable.Range(0, map.Columns).Where(col => (chosen & (1 << col)) != 0)
            .Select(col => map.Place(new Cell(2, col), Room.Monster)).ToArray();
        map.Start.Children.AddRange(opening);
        foreach (Site next in nextRow)
            opening.MinBy(room => Math.Abs(room.Cell.Col - next.Cell.Col))!.Children.Add(next);
        foreach (Site room in opening.Where(room => room.Children.Count == 0))
            room.Children.Add(nextRow.MinBy(next => Math.Abs(next.Cell.Col - room.Cell.Col))!);
    }

    private static void ExtendOuterCampfires(Layout map)
    {
        var bosses = map.Sites.Values.Where(site => site.Room == Room.Boss && site.Cell.Floor <= map.Floors - 2)
            .OrderBy(site => site.Cell.Floor).ThenBy(site => site.Cell.Col).ToArray();
        foreach (Site boss in bosses)
        {
            var fires = map.Sites.Values.Where(site => site.Room == Room.Rest && site.Children.Contains(boss)).ToHashSet();
            var sources = map.Sites.Values.Where(site => site.Room != Room.Rest && site.Children.Any(fires.Contains)).ToArray();
            if (sources.Length == 0) continue;

            foreach (int direction in new[] { -1, 1 })
            {
                int outermost = fires.Max(fire => fire.Cell.Col * direction);
                if (sources.OrderByDescending(site => site.Cell.Col * direction).Any(source => TryExtend(source)))
                    continue;

                // The two Act II finales start with narrower approaches. Branch a floor earlier if needed.
                if (map.Act == 2 && boss.Cell.Floor == map.Floors - 2)
                {
                    var feeders = map.Sites.Values.Where(site => site.Children.Any(sources.Contains))
                        .OrderByDescending(site => site.Cell.Col * direction).ToArray();
                    foreach (Site feeder in feeders)
                    {
                        int col = Math.Clamp(feeder.Cell.Col + direction, 0, map.Columns - 1);
                        var turn = new Cell(feeder.Cell.Floor + 1, col);
                        if (!map.Sites.ContainsKey(turn) && TryExtend(feeder, turn)) break;
                    }
                }

                bool TryExtend(Site source, Cell? turn = null)
                {
                    Cell previous = turn ?? source.Cell;
                    int col = Math.Clamp(previous.Col + direction, 0, map.Columns - 1);
                    var fire = new Cell(boss.Cell.Floor - 1, col);
                    int distance = Math.Abs(col - boss.Cell.Col);
                    if (col * direction <= outermost || map.Sites.ContainsKey(fire) || distance <= 1 || distance > map.Columns / 2 ||
                        map.CrossesExistingEdge(fire, boss.Cell) || map.CrossesExistingEdge(previous, fire) ||
                        turn is { } corner && map.CrossesExistingEdge(source.Cell, corner)) return false;
                    if (!map.TryPath(turn is { } middle ? [source.Cell, middle, fire] : [source.Cell, fire])) return false;

                    // Ordinary rooms still use adjacent columns. Only the final edge may fan in from farther out.
                    map.Place(fire, Room.Rest).Children.Add(boss);
                    return true;
                }
            }
        }
    }

    private static void AddSideApproach(Layout map, Cell side, Cell destination, Cell lastAnchor, Cell mainPrevious)
    {
        int firstJoin = Math.Max(lastAnchor.Floor, side.Floor - 3);
        // Reuse a reachable room, then keep the new path separate until its destination.
        var entries = map.Sites.Values.Where(site => site.Room != Room.Exit && site.Cell.Floor >= firstJoin &&
            site.Cell.Floor < side.Floor && (site.Cell != mainPrevious || site.Cell == lastAnchor) &&
            Math.Abs(site.Cell.Col - side.Col) <= side.Floor - site.Cell.Floor)
            .OrderBy(site => site.Cell.Floor).ThenBy(site => Math.Abs(site.Cell.Col - side.Col))
            .Select(site => site.Cell).ToArray();
        foreach (Cell entry in entries)
        {
            var path = new Cell[side.Floor - entry.Floor + 2];
            path[0] = entry;
            path[^2] = side;
            path[^1] = destination;
            if (Connect(1)) return;

            bool Connect(int index)
            {
                if (index == path.Length - 2) return map.TryPath(path);
                int floor = entry.Floor + index;
                int previous = path[index - 1].Col;
                int remaining = side.Floor - floor;
                int left = Math.Max(0, Math.Max(previous - 1, side.Col - remaining));
                int right = Math.Min(map.Columns - 1, Math.Min(previous + 1, side.Col + remaining));
                foreach (int col in Enumerable.Range(left, right - left + 1).OrderBy(col => Math.Abs(col - side.Col)))
                {
                    path[index] = new Cell(floor, col);
                    if (!map.Sites.ContainsKey(path[index]) && Connect(index + 1)) return true;
                }
                return false;
            }
        }
    }

    private static void AddRequiredEliteBypasses(Layout map, List<Cell> spine, List<Cell> lowPath,
        int firstEliteFloor, int count, MapRandom rng)
    {
        // A zero branch budget still needs a late elite and a route that can avoid it.
        var sites = Enumerable.Range(1, spine.Count - 2)
            .Where(i => spine[i].Floor >= firstEliteFloor && !map.Sites[spine[i]].Fixed)
            .OrderByDescending(i => spine[i].Floor > map.Floors / 2)
            .ThenBy(_ => rng.Next(int.MaxValue)).ToArray();
        var low = lowPath.ToHashSet();
        foreach (int i in sites)
        {
            Cell slot = spine[i], before = spine[i - 1], after = spine[i + 1];
            if (!low.Contains(slot) || !low.Contains(before) || !low.Contains(after) ||
                map.Sites[before].Room == Room.Elite || map.Sites[after].Room == Room.Elite)
                continue;
            int left = Math.Max(0, Math.Max(before.Col, after.Col) - 1);
            int right = Math.Min(map.Columns - 1, Math.Min(before.Col, after.Col) + 1);
            foreach (int column in Enumerable.Range(left, right - left + 1))
            {
                Cell bypass = new(slot.Floor, column);
                if (bypass == slot || map.Sites.TryGetValue(bypass, out var existing) && existing.Fixed ||
                    !map.TryPath([before, bypass, after])) continue;
                lowPath[lowPath.IndexOf(slot)] = bypass;
                low.Remove(slot);
                low.Add(bypass);
                if (--count == 0) return;
                break;
            }
        }
    }

    private static void SpreadActOneElites(Layout map, Cell gate, List<Cell> lowPath, List<Cell> spine,
        int gateCount, int diagonal, MapRandom rng)
    {
        Cell reservedChest = lowPath.Single(cell => cell.Floor == ActOneTreasureFloor);
        Cell spineChest = spine.Single(cell => cell.Floor == ActOneTreasureFloor);
        int nextBoss = map.Sites.Values.Where(site => site.Room == Room.Boss).Min(site => site.Cell.Floor);
        int added = 1;
        var columns = Enumerable.Range(0, map.Columns)
            .OrderBy(col => !map.Sites.ContainsKey(new Cell(ActOneTreasureFloor, col)))
            .ThenByDescending(col => Math.Abs(col - gate.Col)).ToArray();
        foreach (int column in columns)
        {
            Cell chest = new(ActOneTreasureFloor, column);
            if (chest == reservedChest || map.Poison && chest == spineChest) continue;
            Site? originalEntrance = map.Sites.TryGetValue(chest, out var chestSite) ? chestSite.Children.Single() : null;
            Cell[]? entry = originalEntrance is null ? FindChestEntry(chest) : [chest];
            if (entry is null) continue;
            int latestGate = map.Sites.Values.Where(site => site.IsActOneGate).Max(site => site.Cell.Floor);

            int[] floors = rng.Chance(55) ? [gate.Floor + 1, gate.Floor, gate.Floor - 1] : [gate.Floor, gate.Floor - 1, gate.Floor + 1];
            var candidates = from floor in floors
                where floor is >= ActOneGateFloor and <= ActOneLatestGateFloor && floor + 1 < nextBoss
                from col in Enumerable.Range(0, map.Columns).OrderBy(col => Math.Abs(col - chest.Col))
                where Math.Abs(col - chest.Col) <= floor - chest.Floor
                select new Cell(floor, col);
            foreach (Cell elite in candidates)
            {
                Cell[] before = Bridge(map, chest, elite, diagonal, rng);
                // Until its Elite, this route has no shared rooms where the player could change lanes.
                if (before.Skip(1).Any(map.Sites.ContainsKey)) continue;
                var destinations = map.Sites.Values.Where(site => site.Cell.Floor > Math.Max(elite.Floor, latestGate) &&
                    site.Cell.Floor <= Math.Max(elite.Floor, latestGate) + 3 && site.Cell.Floor < nextBoss &&
                    Math.Abs(site.Cell.Col - elite.Col) <= site.Cell.Floor - elite.Floor)
                    .OrderByDescending(site => site.Cell.Floor).ThenBy(site => Math.Abs(site.Cell.Col - elite.Col)).ToArray();
                bool connected = false;
                foreach (Site destination in destinations)
                {
                    Cell[] continuation = Bridge(map, elite, destination.Cell, diagonal, rng);
                    if (continuation.Skip(1).Any(cell => cell.Floor <= latestGate && map.Sites.ContainsKey(cell)) ||
                        !map.TryPath([.. entry, .. before.Skip(1), .. continuation.Skip(1)])) continue;

                    foreach (Cell cell in before.Skip(1).SkipLast(1)) map.Place(cell, Room.Unknown);
                    map.Place(elite, Room.Elite).IsActOneGate = true;
                    if (originalEntrance is not null) chestSite!.Children.Remove(originalEntrance);
                    if (++added == gateCount) return;
                    connected = true;
                    break;
                }
                if (connected) break;
            }
        }

        Cell[]? FindChestEntry(Cell chest)
        {
            var sources = map.Sites.Keys.Where(cell => cell.Floor >= chest.Floor - 3 && cell.Floor < chest.Floor &&
                Math.Abs(cell.Col - chest.Col) <= chest.Floor - cell.Floor)
                .OrderByDescending(cell => cell.Floor).ThenBy(cell => Math.Abs(cell.Col - chest.Col));
            foreach (Cell source in sources)
            {
                Cell[] path = Bridge(map, source, chest, diagonal, rng);
                if (path.Skip(1).All(cell => !map.Sites.ContainsKey(cell)) && map.CanAddPath(path))
                    return path;
            }
            return null;
        }
    }

    private static Cell[] BuildActTwoOpening(Layout map, Settings settings, MapRandom rng)
    {
        int center = map.Columns / 2;
        int count = settings.ExtraRoutesPerSection == 0 ? 3 : Math.Max(3, 2 + rng.Next(map.Spoils ? 2 : 3));
        int innerEdge = map.Spoils ? 1 : 2;
        int[] innerColumns = Enumerable.Range(center - innerEdge + 1, 2 * innerEdge - 1)
            .OrderBy(_ => rng.Next(int.MaxValue)).Take(count - 2).Order().ToArray();
        int[] columns = [center - innerEdge, .. innerColumns, center + innerEdge];
        int eliteCount = 1 + rng.Next(2);
        int[] lanes = ShuffledRange(0, count, rng);
        int firstElite = FirstEarlyEliteFloor + rng.Next(LastEarlyEliteFloor - FirstEarlyEliteFloor + 1);
        int secondElite = ShuffledRange(FirstEarlyEliteFloor, ActTwoEarlyEliteLastFloor - FirstEarlyEliteFloor + 1, rng)
            .First(floor => floor != firstElite);
        int chestFloor = TreasureFloor(2);
        Cell ancient = new(ExtraAncientFloor(2), center);
        var routes = new List<(Cell[] Path, int? EliteFloor)>();
        for (int lane = 0; lane < columns.Length; lane++)
        {
            int column = columns[lane];
            int outward = lane == 0 ? -1 : lane == columns.Length - 1 ? 1 : 0;
            int outer = Math.Clamp(column + outward, 0, map.Columns - 1);
            int innerNeighbor = columns[lane - outward];
            int inwardSteps = Math.Clamp(Math.Abs(outer - innerNeighbor) - 1, 0, 2);
            int turnFloor = outward == 0 ? FirstEarlyEliteFloor : FirstEarlyEliteFloor + 1 + rng.Next(3);
            var path = new Cell[ancient.Floor];
            ApproachOpeningLane(path, center, outer, rng);
            for (int floor = FirstEarlyEliteFloor + 1; floor < ActTwoEarlyEliteLastFloor; floor++)
            {
                int steps = Math.Clamp(floor - turnFloor + 1, 0, inwardSteps);
                path[floor - 1] = new Cell(floor, outer - outward * steps);
            }
            path[ActTwoEarlyEliteLastFloor - 1] = new Cell(ActTwoEarlyEliteLastFloor, column);
            path[chestFloor - 1] = new Cell(chestFloor, map.Spoils ? center : column);
            path[chestFloor] = new Cell(chestFloor + 1, Math.Clamp(column, center - 1, center + 1));
            path[^1] = ancient;
            if (!map.TryPath(path)) throw new InvalidOperationException("Conflicting Act II opening lanes");
            int rank = Array.IndexOf(lanes, lane);
            int? eliteFloor = rank == 0 ? firstElite : rank == 1 && eliteCount == 2 ? secondElite : null;
            if (eliteFloor is int floorWithElite)
            {
                map.Place(path[floorWithElite - 1], Room.Elite);
                if (floorWithElite <= LastEarlyEliteFloor) map.Place(path[floorWithElite], Room.Unknown);
                else if (floorWithElite > VanillaEliteFloor) map.Place(path[VanillaEliteFloor - 1], Room.Unknown);
            }
            routes.Add((path, eliteFloor));
        }

        if (map.Spoils)
        {
            map.TryPath([new Cell(chestFloor, center), new Cell(chestFloor + 1, center), ancient]);
            map.Place(new Cell(chestFloor + 1, center - 1), Room.Unknown);
            map.Place(new Cell(chestFloor + 1, center + 1), Room.Rest);
        }

        AddOpeningApproaches(map, settings, rng, routes.Select(route => route.Path));
        AddActTwoLaneBranches(map, routes, rng);
        return routes[lanes[eliteCount]].Path;
    }

    private static void AddActTwoLaneBranches(Layout map, List<(Cell[] Path, int? EliteFloor)> routes, MapRandom rng)
    {
        var links = new List<(Cell From, Cell To)>();
        for (int lane = 1; lane < routes.Count; lane++)
        {
            var left = routes[lane - 1];
            var right = routes[lane];
            for (int floor = FirstEarlyEliteFloor; floor <= TreasureFloor(2); floor++)
            {
                // Allow switching onto a cleared or elite-free lane. Once there, a
                // player who already fought cannot be sent into another opening elite.
                bool leftPending = left.EliteFloor > floor;
                bool rightPending = right.EliteFloor > floor;
                if (!rightPending || leftPending) AddCandidate(left.Path[floor - 1], right.Path[floor]);
                if (!leftPending || rightPending) AddCandidate(right.Path[floor - 1], left.Path[floor]);
            }
        }

        int added = 0;
        foreach (var (from, to) in links.Distinct().OrderBy(_ => rng.Next(int.MaxValue)))
        {
            if (map.TryPath([from, to]) && ++added == 3) break;
        }

        void AddCandidate(Cell from, Cell to)
        {
            if (Math.Abs(from.Col - to.Col) <= 1 && !map.Sites[from].Children.Contains(map.Sites[to]))
                links.Add((from, to));
        }
    }

    private static Cell[] BuildActThreeOpening(Layout map, Settings settings, MapRandom rng)
    {
        int center = map.Columns / 2;
        int[] columns = ShuffledRange(center - 1, 3, rng);
        int count = 2 + rng.Next(2);
        int[] earlyFloors = ShuffledRange(FirstEarlyEliteFloor, LastEarlyEliteFloor - FirstEarlyEliteFloor + 1, rng);
        Cell junction = new(ActThreeGateFloor + 1, center);
        var routes = new List<Cell[]>();
        for (int lane = 0; lane < count; lane++)
        {
            int column = columns[lane];
            int direction = Math.Sign(column - center);
            var path = new Cell[junction.Floor];
            ApproachOpeningLane(path, center, column + direction * (center - 1), rng);
            for (int floor = FirstEarlyEliteFloor + 1; floor <= ActThreeGateFloor; floor++)
            {
                int outward = Math.Min(center - 1, ActThreeGateFloor - floor);
                path[floor - 1] = new Cell(floor, column + direction * outward);
            }
            path[^1] = junction;
            if (!map.TryPath(path)) throw new InvalidOperationException("Conflicting Act III opening lanes");
            int eliteFloor = lane == 0 ? ActThreeGateFloor : earlyFloors[lane - 1];
            map.Place(path[eliteFloor - 1], Room.Elite);
            if (lane == 0) map.Place(path[eliteFloor - 2], Room.Rest);
            else map.Place(path[eliteFloor], Room.Unknown);
            routes.Add(path);
        }

        AddOpeningApproaches(map, settings, rng, routes);
        return routes[0];
    }

    private static int[] ShuffledRange(int start, int count, MapRandom rng) =>
        Enumerable.Range(start, count).OrderBy(_ => rng.Next(int.MaxValue)).ToArray();

    private static void ApproachOpeningLane(Cell[] path, int center, int column, MapRandom rng)
    {
        int[] diagonalFloors = ShuffledRange(2, FirstEarlyEliteFloor - 1, rng).Take(Math.Abs(column - center)).ToArray();
        int current = center;
        path[0] = new Cell(1, center);
        for (int floor = 2; floor <= FirstEarlyEliteFloor; floor++)
        {
            if (diagonalFloors.Contains(floor)) current += Math.Sign(column - center);
            path[floor - 1] = new Cell(floor, current);
        }
    }

    private static void AddOpeningApproaches(Layout map, Settings settings, MapRandom rng, IEnumerable<Cell[]> routes)
    {
        // These detours end before the first possible opening elite.
        foreach (Cell[] path in routes)
        {
            Cell[] start = path[..FirstEarlyEliteFloor];
            AddCoverageRoute(map, start[0], start[^1], settings, rng);
            AddLocalBranches(map, start, settings, rng);
        }
    }

    private static void PlaceExplorationRooms(Layout map, int[] weights, int shopFloorGap, HashSet<Cell> lowPath, MapRandom rng)
    {
        var ordered = map.Sites.Values.OrderBy(site => site.Cell.Floor).ThenBy(site => site.Cell.Col).ToArray();
        var open = ordered.Where(site => !site.Fixed).OrderBy(_ => rng.Next(int.MaxValue)).ToArray();
        var parents = ordered.SelectMany(site => site.Children.Select(child => (Child: child, Parent: site)))
            .ToLookup(pair => pair.Child, pair => pair.Parent);
        foreach (Site site in open) site.Room = Room.Monster;
        PlaceShops(map, open, shopFloorGap, rng);

        int total = Math.Max(1, weights[0] + weights[1] + weights[2] + weights[3]);
        int Budget(int weight) => (open.Length * weight + total / 2) / total;
        bool RepeatsSibling(Site site, Room room) =>
            parents[site].Any(parent => parent.Children.Any(sibling => sibling != site && sibling.Room == room));

        foreach (Site rest in open.Where(site => site.Room == Room.Monster && site.Cell.Floor >= 4 &&
            !parents[site].Any(parent => parent.Room == Room.Rest) && !RepeatsSibling(site, Room.Rest) &&
            !site.Children.Any(child => child.Room == Room.Rest || child.Children.Any(next => next.Room == Room.Boss)))
            .Take(Budget(weights[2])))
            rest.Room = Room.Rest;

        // Reserve space for fixed fights before deciding whether an ordinary room can stay a fight.
        int firstElite = ordered.First(site => site.Room == Room.Elite).Cell.Floor;
        var fixedAfter = new Dictionary<Site, int>();
        foreach (Site site in ordered.Reverse())
            fixedAfter[site] = site.Children.Where(child => child.Fixed && child.Room is Room.Monster or Room.Elite)
                .Select(child => 1 + fixedAfter[child]).DefaultIfEmpty().Max();

        var streaks = new Dictionary<Site, int>();
        int placedUnknowns = 0;
        foreach (Site site in ordered)
        {
            if (site.Room is not (Room.Monster or Room.Elite)) continue;
            int streak = streaks.GetValueOrDefault(site) + 1;
            int locked = fixedAfter[site];
            int limit = map.RareLongCombat ? RareCombatStreakLimit : site.Cell.Floor + locked >= firstElite
                ? LateCombatStreakLimit : EarlyCombatStreakLimit;
            bool repeatsMonster = !map.RareLongCombat && site.Cell.Floor >= firstElite &&
                (parents[site].Any(parent => parent.Room == Room.Monster) ||
                 site.Children.Any(child => child.Fixed && child.Room == Room.Monster));
            bool onLowRoute = lowPath.Contains(site.Cell);
            bool escape = map.Act == 2 && site.Cell.Floor < ExtraAncientFloor(2);
            if (!site.Fixed && (streak + locked > limit || repeatsMonster ||
                onLowRoute && (escape || site.Cell.Floor % 3 != 2)))
            {
                site.Room = Room.Unknown;
                placedUnknowns++;
                continue;
            }
            foreach (Site child in site.Children)
                if (streak > streaks.GetValueOrDefault(child)) streaks[child] = streak;
        }

        foreach (Site unknown in open.Where(site => site.Room == Room.Monster && !RepeatsSibling(site, Room.Unknown))
            .Take(Math.Max(0, Budget(weights[1]) - placedUnknowns)))
            unknown.Room = Room.Unknown;
    }

    private static void PlaceShops(Layout map, Site[] open, int gap, MapRandom rng)
    {
        // Count the intermission shop if the fixed Boss route already has one.
        int[] fixedFloors = map.Sites.Values.Where(site => site.Room == Room.Shop).Select(site => site.Cell.Floor).ToArray();
        int wanted = MinShopsPerAct + rng.Next(MaxShopsPerAct - MinShopsPerAct + 1) - fixedFloors.Length;
        var (candidates, latestFloors) = Reserve(gap);
        while (latestFloors.Count + fixedFloors.Length < MinShopsPerAct && gap > Settings.MinShopFloorGap)
        {
            // Keep the requested spacing whenever it can fit at least four shops.
            gap--;
            (candidates, latestFloors) = Reserve(gap);
        }

        (Site[] Candidates, Stack<int> LatestFloors) Reserve(int spacing)
        {
            var available = open.Where(site => site.Cell.Floor >= 4 &&
                fixedFloors.All(floor => Math.Abs(site.Cell.Floor - floor) >= spacing)).ToArray();
            // Choose the latest valid floors first to reserve enough space for all shops.
            var floors = new Stack<int>();
            int latest = map.Floors + spacing;
            foreach (int floor in available.Select(site => site.Cell.Floor).Distinct().OrderDescending())
            {
                if (floors.Count >= wanted) break;
                if (latest - floor < spacing) continue;
                floors.Push(floor);
                latest = floor;
            }
            return (available, floors);
        }

        int count = latestFloors.Count;
        int earliest = 4;
        for (int i = 0; i < count; i++)
        {
            int target = 4 + (ExplorationEnd(map) - 4) * (2 * i + 1) / (2 * count) + rng.Next(3) - 1;
            int upper = latestFloors.Pop();
            Site shop = candidates.Where(site => site.Cell.Floor >= earliest && site.Cell.Floor <= upper)
                .MinBy(site => Math.Abs(site.Cell.Floor - target))!;
            shop.Room = Room.Shop;
            earliest = shop.Cell.Floor + gap;
        }
    }

    private static void PlaceSwarmingElites(Layout map, HashSet<Cell> lowPath, MapRandom rng)
    {
        int firstFloor = FirstOptionalEliteFloor(map);
        int lastFloor = ElitePlacementEnd(map);
        int floorCount = lastFloor - firstFloor + 1;
        int minimumDistance = MinimumEliteColumnDistance(map);
        static int ColumnBit(Site site) => 1 << site.Cell.Col;
        static int ChildrenMask(Site site) => site.Children.Aggregate(0, (mask, child) => mask | ColumnBit(child));

        var rows = map.Sites.Values.ToLookup(site => site.Cell.Floor);
        int eliteLimit = SwarmingEliteNodes(map.Act);
        int[] sectionTargets = map.Act == 3 ? [2, 2, 2] : [3, 4, 3];
        var placements = new Dictionary<(int Blocked, int Count, int SectionCount), (int Score, BigInteger Nodes)>
        {
            [(0, 0, 0)] = (0, 0)
        };
        for (int index = 0; index < floorCount; index++)
        {
            int floor = firstFloor + index;
            int section = EliteSection(map, floor);
            bool endOfSection = floor == lastFloor || section != EliteSection(map, floor + 1);
            int blockedByFixed = rows[floor - 1].Where(parent => parent.Fixed && parent.Room == Room.Elite)
                .Aggregate(0, (mask, parent) => mask | ChildrenMask(parent));
            var candidates = rows[floor].Where(site => !site.Fixed && (blockedByFixed & ColumnBit(site)) == 0)
                .OrderBy(site => site.Cell.Col).ToArray();
            int available = candidates.Aggregate(0, (mask, site) => mask | ColumnBit(site));
            var priorities = candidates.Select(site => (Site: site,
                Score: rng.Next(16) - (lowPath.Contains(site.Cell) ? 160 : 0))).ToArray();
            int[] branchMasks = rows[floor - 1].Where(parent => parent.Children.Count > 1)
                .Select(ChildrenMask).ToArray();

            var nextPlacements = new Dictionary<(int Blocked, int Count, int SectionCount), (int Score, BigInteger Nodes)>();
            for (int mask = 0; mask < (1 << map.Columns); mask++)
            {
                int count = BitOperations.PopCount((uint)mask);
                if ((mask & available) != mask || count > 2 ||
                    count == 2 && BitOperations.Log2((uint)mask) - BitOperations.TrailingZeroCount((uint)mask) < minimumDistance)
                    continue;

                int blocksNext = 0;
                int score = count == 0 ? 0 : 20 - 12 * (count - 1);
                foreach (var (site, priority) in priorities)
                {
                    if ((mask & ColumnBit(site)) == 0) continue;
                    blocksNext |= ChildrenMask(site);
                    score += priority;
                }
                foreach (int branch in branchMasks)
                {
                    int eliteChildren = mask & branch;
                    if (eliteChildren != 0)
                        score += eliteChildren == branch ? -24 : 8;
                }
                BigInteger nodes = (BigInteger)mask << (map.Columns * index);

                foreach (var (previous, placement) in placements)
                {
                    int total = previous.Count + count;
                    if ((previous.Blocked & mask) != 0 || total > eliteLimit) continue;
                    int sectionCount = previous.SectionCount + count;
                    if (sectionCount > 5) continue;
                    int difference = sectionCount - sectionTargets[section];
                    int sectionPenalty = 32 * difference * difference + (sectionCount < 2 ? 192 : 0);
                    int value = placement.Score + score - (endOfSection ? sectionPenalty : 0);
                    var key = (blocksNext, total, endOfSection ? 0 : sectionCount);
                    if (!nextPlacements.TryGetValue(key, out var best) || value > best.Score)
                        nextPlacements[key] = (value, placement.Nodes | nodes);
                }
            }
            placements = nextPlacements;
        }

        var selection = placements.MaxBy(entry => (entry.Key.Count, entry.Value.Score)).Value.Nodes;
        foreach (Site site in map.Sites.Values)
        {
            int index = site.Cell.Floor - firstFloor;
            if (index >= 0 && index < floorCount && ((selection >> (map.Columns * index)) & ColumnBit(site)) != 0)
                map.Place(site.Cell, Room.Elite);
        }
    }

    private static void AddCoverageRoute(Layout map, Cell from, Cell to, Settings settings, MapRandom rng,
        int? edgeColumn = null)
    {
        if (settings.ExtraRoutesPerSection == 0 || to.Floor - from.Floor < 3) return;
        var occupied = map.Sites.Keys.Where(c => c.Floor > from.Floor && c.Floor < to.Floor)
            .ToLookup(c => c.Floor, c => c.Col);
        Cell[]? best = null;
        int bestScore = 0;
        for (int attempt = 0; attempt < settings.ExtraRoutesPerSection * 4; attempt++)
        {
            Cell[] route;
            if (edgeColumn is int edge)
            {
                int floor = from.Floor + 1 + rng.Next(to.Floor - from.Floor - 1);
                int fromDistance = floor - from.Floor;
                int toDistance = to.Floor - floor;
                int left = Math.Max(0, Math.Max(from.Col - fromDistance, to.Col - toDistance));
                int right = Math.Min(map.Columns - 1, Math.Min(from.Col + fromDistance, to.Col + toDistance));
                var midpoint = new Cell(floor, Math.Clamp(edge, left, right));
                route = Bridge(map, from, midpoint, settings.DiagonalPercent, rng)
                    .Concat(Bridge(map, midpoint, to, settings.DiagonalPercent, rng).Skip(1)).ToArray();
            }
            else
            {
                route = Bridge(map, from, to, settings.DiagonalPercent, rng);
            }
            int score = 0;
            foreach (Cell cell in route.Skip(1).SkipLast(1))
            {
                var columns = occupied[cell.Floor];
                if (columns.Contains(cell.Col)) continue;
                int width = columns.Max() - columns.Min();
                int distance = columns.Min(col => Math.Abs(col - cell.Col));
                score += 1 + (width < map.Columns - 2 ? 2 * distance : 0);
            }
            if (score <= bestScore || !map.CanAddPath(route)) continue;
            best = route;
            bestScore = score;
        }
        if (best is not null) map.TryPath(best);
    }

    private static void AddLocalBranches(Layout map, Cell[] baseline, Settings settings, MapRandom rng)
    {
        if (settings.ExtraRoutesPerSection == 0) return;
        // Long bridges can diverge once and stay separate for most of a section.
        // Short detours put a choice back on those stretches without bypassing any anchor.
        for (int start = 0; start < baseline.Length - 2; start++)
        {
            Site junction = map.At(baseline[start]);
            if (junction.Children.Count > 1) continue;
            int end = Math.Min(baseline.Length - 1, start + 2 + rng.Next(3));
            for (int attempt = 0; attempt < settings.ExtraRoutesPerSection * 3; attempt++)
            {
                Cell[] detour = Bridge(map, baseline[start], baseline[end], settings.DiagonalPercent, rng);
                if (detour[1] == baseline[start + 1] || !map.TryPath(detour)) continue;
                start++;
                break;
            }
        }
    }

    private static Cell[] Bridge(Layout map, Cell a, Cell b, int diagonal, MapRandom rng)
    {
        var route = new Cell[b.Floor - a.Floor + 1];
        route[0] = a;
        for (int i = 1; i < route.Length; i++)
        {
            Cell previous = route[i - 1];
            int floor = previous.Floor + 1;
            var choices = new List<int>();
            for (int col = Math.Max(0, previous.Col - 1); col <= Math.Min(map.Columns - 1, previous.Col + 1); col++)
                if (Math.Abs(b.Col - col) <= b.Floor - floor)
                    choices.Add(col);
            if (choices.Count == 0) throw new InvalidOperationException($"No bridge from {a} to {b}");
            var diagonalChoices = choices.Where(col => col != previous.Col).ToArray();
            int next = choices.Contains(previous.Col)
                ? diagonalChoices.Length > 0 && rng.Chance(diagonal)
                    ? diagonalChoices[rng.Next(diagonalChoices.Length)] : previous.Col
                : choices[rng.Next(choices.Count)];
            route[i] = new Cell(floor, next);
        }
        return route;
    }
}

internal readonly record struct Route(int Elite, int Boss, int Combat, int EarlyElite, int Gates);
internal static class MapValidator
{
    public static string? Error(Layout map)
    {
        int act = map.Act;
        if (map.SwarmingElites)
        {
            var elites = map.Sites.Values.Where(site => MapGenerator.IsPostTreasureElite(map, site)).ToHashSet();
            if (elites.Count > MapGenerator.SwarmingEliteNodes(act) ||
                elites.GroupBy(site => site.Cell.Floor).Any(row => row.Count() > 2 ||
                    row.Count() == 2 && row.Max(site => site.Cell.Col) - row.Min(site => site.Cell.Col) <
                        MapGenerator.MinimumEliteColumnDistance(map)) ||
                map.Sites.Values.Any(site => site.Room == Room.Elite && !site.IsX && site.Children.Any(elites.Contains)))
                return "Clustered post-treasure elites";
        }
        int cap = map.SwarmingElites ? MapGenerator.SwarmingEliteNodes(act) + 1 : MapGenerator.PoisonEliteLimit(act);
        int required = map.Spoils ? 4 : 0;
        required |= act == 1 ? 1 : 2;
        int openingCountEnd = act == 2 ? MapGenerator.OpeningEliteEnd(act) : MapGenerator.LastEarlyEliteFloor;
        if (!map.Compass && act >= 2 && map.Sites.Values.Count(site => site.Room == Room.Elite &&
            site.Cell.Floor >= MapGenerator.FirstEarlyEliteFloor && site.Cell.Floor <= openingCountEnd) is < 1 or > 2)
            return $"Expected one or two elite nodes by floor {openingCountEnd}";
        int openingEliteEnd = act >= 2 ? MapGenerator.OpeningEliteEnd(act) : 0;
        var terminals = new List<(Site Site, Route Route)>();
        var states = new Dictionary<Site, HashSet<Route>> { [map.Start] = [default] };
        foreach (Site site in map.Sites.Values.OrderBy(p => p.Cell.Floor))
        {
            Cell cell = site.Cell;
            if (!states.TryGetValue(site, out var incoming)) return $"Unreachable site {cell}";
            if (act == 2 && !map.Compass && cell.Floor == MapGenerator.ExtraAncientFloor(act) &&
                !incoming.Any(route => route.Combat == 1 && route.EarlyElite == 0))
                return "Act II must offer a route to the second Ancient with only the opening normal fight";
            if (act == 3 && site.IsX) return $"Intermission between Act III bosses at {cell}";
            if (site.Room is Room.Rest or Room.Elite && site.Children.Any(child => child.Room == site.Room))
                return $"Consecutive {site.Room} rooms at {cell}";
            if (site.Room == Room.Rest && site.Children.Any(child => child.Room != Room.Boss &&
                child.Children.Any(next => next.Room == Room.Boss)))
                return $"Rest site two rooms before a Boss at {cell}";
            if (site.Room is not (Room.Rest or Room.Boss) && site.Children.Any(child => child.Room == Room.Boss) &&
                (!site.IsX || map.Sites.Values.Any(parent => parent.Room != Room.Boss && parent.Children.Contains(site))))
                return $"Boss entrance without a rest site at {cell}";
            if (!map.Compass && (site.Room == Room.Treasure) != (cell.Floor == MapGenerator.TreasureFloor(act)))
                return $"Unexpected treasure floor at {cell}";
            if (!map.Compass && site.Room == Room.Elite &&
                cell.Floor < (act == 1 ? MapGenerator.VanillaEliteFloor : MapGenerator.FirstEarlyEliteFloor))
                return $"Elite too early at {cell}";
            if (cell.Col < 0 || cell.Col >= map.Columns) return $"Invalid column {cell}";
            if ((site.Children.Count == 0) != (site.Room == Room.Exit)) return $"Dead end or nonterminal exit {cell}";
            foreach (Site child in site.Children)
            {
                Cell b = child.Cell;
                int distance = Math.Abs(b.Col - cell.Col);
                bool openingEdge = !map.Compass && cell.Floor == 1 && child.Room == Room.Monster;
                bool outerCampfire = distance > 1 && !map.Compass && act <= 2 && site.Room == Room.Rest &&
                    child.Room == Room.Boss && b.Floor <= map.Floors - 2 && distance <= map.Columns / 2;
                if (b.Floor != cell.Floor + 1 || distance > 1 && !openingEdge && !outerCampfire)
                    return $"Invalid edge {cell}->{b}";
                if (outerCampfire && map.CrossesExistingEdge(cell, b) ||
                    distance == 1 && map.Sites.TryGetValue(new Cell(cell.Floor, b.Col), out Site? reverse) &&
                    reverse.Children.Any(c => c.Cell == new Cell(b.Floor, cell.Col))) return $"Crossing at {cell}->{b}";
                if (!states.ContainsKey(child)) states[child] = [];
            }
            foreach (Route previous in incoming)
            {
                bool elite = site.Room == Room.Elite && !site.IsX;
                int gates = previous.Gates;
                if (site.IsActOneGate && (gates & 1) != 0) return $"Two mandatory Act I elites on one route at {cell}";
                if (site.IsActOneGate) gates |= 1;
                if (cell.Floor == MapGenerator.ExtraAncientFloor(act) &&
                    site.Room == MapGenerator.ExtraAncientRoom(map.ExtraAncients)) gates |= 2;
                if (cell.Floor == 10 && site.Room == Room.Treasure) gates |= 4;
                var route = new Route(previous.Elite + (elite ? 1 : 0), previous.Boss + (site.Room == Room.Boss ? 1 : 0),
                    previous.Combat + (site.Room is Room.Monster or Room.Elite ? 1 : 0),
                    previous.EarlyElite + (elite && cell.Floor <= openingEliteEnd ? 1 : 0), gates);
                if (site.Room == Room.Exit) terminals.Add((site, route));
                foreach (Site child in site.Children) states[child].Add(route);
            }
        }
        if (terminals.Count == 0 || terminals.Max(x => x.Site.Cell.Floor) != map.Floors + 1)
            return "Incorrect maximum floor";
        if (act == 1 && map.Sites.Values.Count(site => site.Cell.Floor == map.Floors - 3 &&
            site.Room == Room.Rest && site.Children.Any(child => child.Room == Room.Boss)) < 2)
            return "Act I boss approaches must have separate rest sites";
        if (act == 3 && map.Sites.Values.Where(site => site.Children.Contains(map.FinalBoss)).Any(site => site.Room != Room.Boss))
            return "Act III bosses must connect directly";
        bool IsActTwoMidExit(Site site) => site.Cell.Floor < map.Floors - 1;
        bool actTwoHasMidBoss = act == 2 && terminals.Any(ending => IsActTwoMidExit(ending.Site));
        foreach (var (site, route) in terminals)
        {
            if ((route.Gates & required) != required || route.Elite > cap) return $"Gate or elite cap {site.Cell}: {route}";
            if (act == 1 && (route.Elite < 1 || route.Boss is < 1 or > 3)) return $"Act 1 route {site.Cell}: {route}";
            if (!map.Compass && (act == 2 && route.EarlyElite > 1 || act == 3 && route.EarlyElite != 1))
                return $"Invalid number of opening elites for Act {act}: {route}";
            if (act == 2)
            {
                int expected = IsActTwoMidExit(site) ? 1 :
                    (site.Cell.Floor == map.Floors + 1 ? 2 : 1) + (actTwoHasMidBoss ? 1 : 0);
                if (route.Boss != expected) return $"Act 2 route {site.Cell}: {route}";
            }
            if (act == 3 && route.Boss != 2) return $"Act 3 route {site.Cell}: {route}";
            if (map.Sites.Values.Where(p => p.Children.Contains(site)).Any(p => p.Room != Room.Boss))
                return $"Exit without preceding boss {site.Cell}";
        }
        if (map.Start.Children.Any(site => site.Room != Room.Monster || !site.Fixed))
            return "The first room after the starting Ancient must be a fixed normal fight";
        if (act == 1)
        {
            Site[] chests = map.Sites.Values.Where(p => p.Cell.Floor == MapGenerator.ActOneTreasureFloor).ToArray();
            var gates = map.Sites.Values.Where(site => site.IsActOneGate).ToArray();
            if (chests.Length < 2 || chests.Any(p => p.Room != Room.Treasure || p.Children.Count != 1))
                return $"Invalid Act I treasure routes ({string.Join(", ", chests.Select(p => $"{p.Cell.Col}: {p.Children.Count} onward"))})";
            if (gates.Length is < 2 or > 4 || gates.Any(site => site.Room != Room.Elite ||
                    site.Cell.Floor is < MapGenerator.ActOneGateFloor or > MapGenerator.ActOneLatestGateFloor))
                return "Invalid Act I opening elite routes";
            if (map.Sites.Values.Any(p => p.Cell.Floor is >= 3 and <= MapGenerator.ActOneOpeningFights + 1 &&
                p.Room is not (Room.Monster or Room.Unknown))) return "Early rooms must be fights or unknowns";
        }
        if (!map.Compass && !map.Sites.Values.Any(p => p.Room == Room.Elite && !p.IsX && !p.IsActOneGate &&
            p.Cell.Floor > Math.Max(map.Floors / 2, MapGenerator.ActOneGateFloor)))
            return "Missing late exploration elite";
        if (act == 1 && !map.SwarmingElites && !terminals.Any(x => x.Route.Elite == 1 && x.Route.Combat <= map.Floors / 2))
            return "No low-combat one-elite path";
        if (act == 2 && !map.Compass && (!terminals.Any(x => x.Site.Cell.Floor == map.Floors - 1) ||
            !terminals.Any(x => x.Site.Cell.Floor == map.Floors + 1) ||
            !map.SwarmingElites && !terminals.Any(x => x.Route.Elite == 0)))
            return "Missing Act II boss variant or no-elite route";
        if (act == 3 && !map.Sites.Values.Any(site => site.Cell.Floor == MapGenerator.ActThreeGateFloor - 1 &&
            site.Room == Room.Rest && site.Children.Any(child => child.Room == Room.Elite &&
                child.Cell.Floor == MapGenerator.ActThreeGateFloor)))
            return "Missing Act III campfire before the floor 8 elite";
        if (map.Compass)
        {
            IReadOnlyList<Room> sequence = MapGenerator.CompassSequence(act);
            if (map.Sites.Count != sequence.Count + 1 || map.Sites.Values.Any(site =>
                site.Cell.Col != map.Columns / 2 || !site.Fixed || site.Children.Count != (site.Room == Room.Exit ? 0 : 1)) ||
                !sequence.Select((room, index) => index + 1 == MapGenerator.ExtraAncientFloor(act)
                    ? MapGenerator.ExtraAncientRoom(map.ExtraAncients) : room).SequenceEqual(
                    map.Sites.Values.OrderBy(p => p.Cell.Floor).Take(sequence.Count).Select(p => p.Room)))
                return "Compass sequence mismatch";
        }
        return null;
    }

}








