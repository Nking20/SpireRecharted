using System.Reflection;
using System.Reflection.Emit;
using System.Runtime.CompilerServices;
using Godot;
using HarmonyLib;
using MegaCrit.sts2.Core.Nodes.TopBar;
using MegaCrit.Sts2.Core.Assets;
using MegaCrit.Sts2.Core.Helpers;
using MegaCrit.Sts2.Core.HoverTips;
using MegaCrit.Sts2.Core.Nodes;
using MegaCrit.Sts2.Core.Nodes.Audio;
using MegaCrit.Sts2.Core.Nodes.CommonUi;
using MegaCrit.Sts2.Core.Nodes.HoverTips;
using MegaCrit.Sts2.Core.Bindings.MegaSpine;
using MegaCrit.Sts2.Core.Combat;
using MegaCrit.Sts2.Core.Commands;
using MegaCrit.Sts2.Core.Entities.Ascension;
using MegaCrit.Sts2.Core.Entities.Cards;
using MegaCrit.Sts2.Core.Entities.Creatures;
using MegaCrit.Sts2.Core.Entities.Players;
using MegaCrit.Sts2.Core.Events;
using MegaCrit.Sts2.Core.Extensions;
using MegaCrit.Sts2.Core.Factories;
using MegaCrit.Sts2.Core.GameActions;
using MegaCrit.Sts2.Core.Hooks;
using MegaCrit.Sts2.Core.Localization;
using MegaCrit.Sts2.Core.Localization.DynamicVars;
using MegaCrit.Sts2.Core.Logging;
using MegaCrit.Sts2.Core.Map;
using MegaCrit.Sts2.Core.Modding;
using MegaCrit.Sts2.Core.Models;
using MegaCrit.Sts2.Core.Models.Cards;
#if STS2_PUBLIC_BETA
using MegaCrit.Sts2.Core.Models.Dread;
#endif
using MegaCrit.Sts2.Core.Models.Events;
using MegaCrit.Sts2.Core.Models.Monsters;
using MegaCrit.Sts2.Core.Models.Relics;
using MegaCrit.Sts2.Core.Multiplayer.Game;
using MegaCrit.Sts2.Core.Nodes.Screens.Map;
using MegaCrit.Sts2.Core.Nodes.Screens.RunHistoryScreen;
using MegaCrit.Sts2.Core.Nodes.Vfx;
using MegaCrit.Sts2.Core.Odds;
using MegaCrit.Sts2.Core.Rewards;
using MegaCrit.Sts2.Core.Random;
using MegaCrit.Sts2.Core.Rooms;
using MegaCrit.Sts2.Core.Runs;
using MegaCrit.Sts2.Core.Runs.History;

namespace SpireRecharted;

[ModInitializer(nameof(Initialize))]
public static class Plugin
{
    public static void Initialize()
    {
        if (!SteamBranchCompatibility.MatchesCurrentGame)
        {
            Log.Warn($"[SpireRecharted] Wrong Steam branch. This package targets {SteamBranchCompatibility.Branch}.");
            return;
        }
        Configuration.Load();
        const string id = "SpireRecharted.v0143";
        var harmony = new Harmony(id);
        try
        {
            harmony.PatchAll(typeof(Plugin).Assembly);
        }
        catch
        {
            harmony.UnpatchAll(id);
            throw;
        }
        Callable.From(() => MidActFurCoatPatch.PatchPreview(harmony)).CallDeferred();
        Callable.From(() => RewindCompatibility.PatchAutoPan(harmony)).CallDeferred();
        Callable.From(ModConfigIntegration.RegisterIfAvailable).CallDeferred();
        Log.Info($"[SpireRecharted] 0.1.81 ({SteamBranchCompatibility.Branch}) loaded.");
    }

    internal static bool Supported(IRunState state) =>
        SupportsMode(state) && Configuration.ForRun(state).EnableMod;

    internal static bool SupportsMode(IRunState state) =>
        ((RunManager.Instance.IsSingleplayerOrFakeMultiplayer && state.Players.Count == 1) ||
         RunManager.Instance.NetService?.Type is NetGameType.Host or NetGameType.Client) &&
        state.Acts.Count == 3 && state.CurrentActIndex is >= 0 and < 3 &&
        SteamBranchCompatibility.SupportsMode(state.GameMode);
}

[HarmonyPatch(typeof(NActHistoryEntry), nameof(NActHistoryEntry._Ready))]
internal static class RunHistoryLayoutPatch
{
    private const int Columns = 16;

    private static void Postfix(NActHistoryEntry __instance)
    {
        if (!Configuration.Current.EnableMod || __instance.Entries.Count <= Columns) return;

        var rooms = new GridContainer { Columns = Columns };
        rooms.AddThemeConstantOverride("h_separation", __instance.GetThemeConstant("separation"));
        rooms.AddThemeConstantOverride("v_separation", 6);
        __instance.AddChild(rooms);
        foreach (NMapPointHistoryEntry entry in __instance.Entries)
            entry.Reparent(rooms, keepGlobalTransform: false);
    }
}

internal sealed class ExpandedMap : ActMap
{
    internal const int LegacyActThreeTreasureRow = 11;
    private const int LegacyActThreeAncientRow = 6;
    public override MapPoint BossMapPoint { get; }
    public override MapPoint StartingMapPoint { get; }
    protected override MapPoint?[,] Grid { get; }

    public ExpandedMap(Layout layout, MapPointType startType)
    {
        Grid = new MapPoint?[layout.Columns, layout.Floors + 1];
        var nodes = new Dictionary<Site, MapPoint>();
        foreach (Site site in layout.Sites.Values)
        {
            var node = new MapPoint(site.Cell.Col, site.Cell.Floor - 1)
            {
                CanBeModified = !site.Fixed,
                PointType = site.Room switch
                {
                    Room.Ancient => MapPointType.Ancient,
                    Room.Monster => MapPointType.Monster,
                    Room.Elite => MapPointType.Elite,
                    Room.Rest => MapPointType.RestSite,
                    Room.Shop => MapPointType.Shop,
                    Room.Treasure => MapPointType.Treasure,
                    Room.Unknown => MapPointType.Unknown,
                    Room.Boss => MapPointType.Boss,
                    Room.Exit => MapPointType.Unassigned,
                    _ => throw new ArgumentOutOfRangeException()
                }
            };
            nodes.Add(site, node);
            if (site != layout.Start && site != layout.FinalBoss)
                Grid[node.coord.col, node.coord.row] = node;
        }

        StartingMapPoint = nodes[layout.Start];
        StartingMapPoint.PointType = startType;
        BossMapPoint = nodes[layout.FinalBoss];
        foreach (var (site, node) in nodes)
            foreach (Site child in site.Children)
                node.AddChildPoint(nodes[child]);
        foreach (MapPoint child in StartingMapPoint.Children)
            startMapPoints.Add(child);
    }

    // The old width is still recognized for maps already stored in a save.
    internal static bool IsExpanded(ActMap? map) =>
        map is not null && (map.GetColumnCount() is 5 or MapGenerator.ColumnCount) && map.BossMapPoint.Children.Any(IsExit);
    internal static bool IsExit(MapPoint point) =>
        point.PointType == MapPointType.Unassigned && point.Children.Count == 0 &&
        point.parents.Count > 0 && point.parents.All(parent =>
            parent.PointType == MapPointType.Boss && point.coord.row == parent.coord.row + 1);
    internal static bool IsWeakX(IRunState state) =>
        state.CurrentMapCoord is { } coord && IsWeakX(state, coord);

    internal static bool IsBossIntermission(ActMap map, MapPoint point) =>
        point.Children.Contains(map.BossMapPoint) && point.parents.Any(parent => parent.PointType == MapPointType.Boss);

    internal static bool IsWeakX(IRunState state, MapCoord coord)
    {
        ActMap map = state.Map;
        if (!IsExpanded(map) || map.GetPoint(coord) is not { PointType: MapPointType.Monster } point)
            return false;
        if (IsBossIntermission(map, point)) return true;

        // A legacy layout put the X room before the campfire and two directly connected bosses.
        MapPoint final = map.BossMapPoint;
        return state.CurrentActIndex is 1 or 2 && final.coord.row == (state.CurrentActIndex == 1 ? 26 : 23) &&
            coord.col == final.coord.col && coord.row == final.coord.row - 3 &&
            point.Children.Any(rest => rest.PointType == MapPointType.RestSite && rest.Children.Any(boss =>
                boss.PointType == MapPointType.Boss && boss.Children.Contains(final)));
    }

    internal static bool HasLegacyActThreeLandmarks(ActMap map, int actIndex) =>
        actIndex == 2 && map.GetPointsInRow(LegacyActThreeTreasureRow).Any(point => point.PointType == MapPointType.Treasure);

    internal static int SecondAncientRow(ActMap map, int actIndex) =>
        HasLegacyActThreeLandmarks(map, actIndex) ? LegacyActThreeAncientRow : MapGenerator.ExtraAncientFloor(actIndex + 1) - 1;

    internal static bool IsSecondAncient(IRunState state) =>
        state.CurrentActIndex is 1 or 2 && IsExpanded(state.Map) &&
        state.CurrentMapPoint is { PointType: MapPointType.Ancient } point && point != state.Map.StartingMapPoint &&
        point.coord.row == SecondAncientRow(state.Map, state.CurrentActIndex);
}

[HarmonyPatch(typeof(Hook), nameof(Hook.ModifyGeneratedMap))]
internal static class MapGenerationPatch
{
    [HarmonyPriority(Priority.Last)]
    private static void Postfix(IRunState runState, ActMap map, int actIndex, ref ActMap __result)
    {
        if (runState is not RunState state || !Plugin.Supported(state))
            return;
        Settings settings = Configuration.ForRun(state);
        if (!settings.EnableExpandedMaps) return;

        bool compass = actIndex is 1 or 2 && settings.EnableCompass &&
            runState.Players.SelectMany(p => p.Relics).OfType<GoldenCompass>().Any(r => r.GoldenPathAct == actIndex);
        if (state.VisitedMapCoords.Count != 0 &&
            (state.VisitedMapCoords.Count != 1 || actIndex != 1 && !compass ||
             state.VisitedMapCoords[0] != runState.Map.StartingMapPoint.coord ||
             !ExpandedMap.IsExpanded(runState.Map)))
        {
            if (ExpandedMap.IsExpanded(runState.Map)) __result = runState.Map;
            return;
        }

        bool spoils = actIndex == 1 && settings.EnableSpoils &&
            runState.Players.SelectMany(p => p.Deck.Cards).OfType<SpoilsMap>().Any(c => c.SpoilsActIndex == actIndex);
        try
        {
            Layout layout = MapGenerator.Generate(runState.Rng.Seed, actIndex + 1, settings, compass, spoils,
                RunManager.Instance.HasAscension(AscensionLevel.SwarmingElites));
            __result = new ExpandedMap(layout, map.StartingMapPoint.PointType);
            if (settings.LogMaps)
                Log.Info($"[SpireRecharted] act={actIndex + 1}, seed={runState.Rng.Seed}, compass={compass}, spoils={spoils}, poison={layout.Poison}");
        }
        catch (InvalidOperationException ex)
        {
            if (ExpandedMap.IsExpanded(runState.Map) && state.VisitedMapCoords.Count > 0)
                __result = runState.Map;
            Log.Warn($"[SpireRecharted] 地图生成回退 / map fallback: {ex.Message}");
        }
    }
}

[HarmonyPatch(typeof(Hook), nameof(Hook.ModifyGeneratedMapLate))]
internal static class RestoreFixedNodesPatch
{
    private static void Prefix(IRunState runState, ActMap map, int actIndex)
    {
        // The game's JSON omits false CanBeModified, then deserializes a missing field as true.
        // The generated topology already carries every landmark needed to restore the locks.
        if (map is not SavedActMap || !ExpandedMap.IsExpanded(map)) return;
        var visited = SteamBranchCompatibility.VisitedMapCoords(runState);
        bool openingPending = actIndex is 1 or 2 && visited is not null && !visited.Any(coord =>
            coord.row > map.StartingMapPoint.coord.row);
        foreach (MapPoint point in map.StartingMapPoint.Children)
        {
            if (openingPending) point.PointType = MapPointType.Monster;
            if (point.PointType == MapPointType.Monster) point.CanBeModified = false;
        }
        if (actIndex == 2)
        {
            foreach (MapPoint point in map.BossMapPoint.parents)
                if (point.PointType == MapPointType.RestSite &&
                    point.parents.Any(parent => parent.PointType == MapPointType.Boss) &&
                    visited?.Contains(point.coord) == false)
                    point.PointType = MapPointType.Monster;
        }
        MapPoint? treasureGate = actIndex == 1 && map.GetPointsInRow(9).Count() == 1
            ? map.GetPointsInRow(9).First() : null;
        int center = map.StartingMapPoint.coord.col;
        // The former three-Boss Compass route can have one shop branching off its center line.
        bool compass = actIndex is 1 or 2 && map.GetAllMapPoints().All(point => point.coord.col == center ||
            actIndex == 2 && point.PointType == MapPointType.Shop &&
            point.parents.Any(parent => parent.PointType == MapPointType.Boss));
        int chestRow = ExpandedMap.HasLegacyActThreeLandmarks(map, actIndex)
            ? ExpandedMap.LegacyActThreeTreasureRow : MapGenerator.TreasureFloor(actIndex + 1) - 1;
        int secondAncientRow = ExpandedMap.SecondAncientRow(map, actIndex);
        bool noExtraAncient = !Configuration.ForRun(runState).EnableExtraAncients;
        var chestPoints = map.GetPointsInRow(chestRow).ToArray();
        bool fixedChestLanes = chestPoints.Length > 0 &&
            chestPoints.All(p => p.PointType == MapPointType.Treasure);
        map.StartingMapPoint.CanBeModified = false;
        map.BossMapPoint.CanBeModified = false;
        foreach (MapPoint point in map.GetAllMapPoints())
        {
            if (compass || ExpandedMap.IsExit(point) ||
                point.PointType is MapPointType.Boss or MapPointType.Ancient or MapPointType.Elite ||
                (point.PointType == MapPointType.RestSite && point.Children.Any(child => child.PointType == MapPointType.Boss)) ||
                (actIndex == 2 && point.coord.row == MapGenerator.ActThreeGateFloor - 2 &&
                    point.PointType == MapPointType.RestSite && point.Children.Any(child => child.PointType == MapPointType.Elite)) ||
                point.coord.row >= map.BossMapPoint.coord.row - 3 ||
                (noExtraAncient && point.coord.row == secondAncientRow && point.coord.col == center) ||
                (fixedChestLanes && point.coord.row == chestRow) ||
                (point == treasureGate && point.PointType == MapPointType.Treasure))
                point.CanBeModified = false;
        }
    }
}

[HarmonyPatch(typeof(SpoilsMap), nameof(SpoilsMap.ModifyGeneratedMapLate))]
internal static class SpoilsQuestPatch
{
    private static void Postfix(SpoilsMap __instance, ActMap map, int actIndex)
    {
        if (!ExpandedMap.IsExpanded(map) || __instance.SpoilsActIndex != actIndex)
            return;
        MapPoint? treasure = map.GetPointsInRow(9).SingleOrDefault(p =>
            p.PointType == MapPointType.Treasure && map.GetPointsInRow(9).Count() == 1);
        AccessTools.PropertySetter(typeof(SpoilsMap), nameof(SpoilsMap.SpoilsCoord))
            .Invoke(__instance, [treasure?.coord]);
    }
}

// The vanilla map hook already ran its late phase on the original map. Rebind the quest before
// AfterMapGenerated places its native marker on the replacement map.
[HarmonyPatch(typeof(Hook), nameof(Hook.AfterMapGenerated))]
internal static class RebindSpoilsPatch
{
    private static void Prefix(IRunState runState, ActMap map, int actIndex)
    {
        if (!ExpandedMap.IsExpanded(map)) return;
        foreach (SpoilsMap card in runState.Players.SelectMany(p => p.Deck.Cards).OfType<SpoilsMap>())
            card.ModifyGeneratedMapLate(runState, map, actIndex);
    }
}

[HarmonyPatch(typeof(GoldenCompass), nameof(GoldenCompass.ModifyGeneratedMap))]
internal static class CompassScopePatch
{
    private static bool Prefix(IRunState runState, ActMap map, int actIndex, ref ActMap __result)
    {
        if (!Plugin.Supported(runState)) return true;
        Settings settings = Configuration.ForRun(runState);
        if (!settings.EnableExpandedMaps || actIndex == 1 && settings.EnableCompass) return true;
        __result = map;
        return false;
    }
}

[HarmonyPatch(typeof(MapTravel), nameof(MapTravel.GetTravelablePointsFrom))]
internal static class TravelRulesPatch
{
    private static void Postfix(IRunState runState, MapPoint currentPoint, ref IEnumerable<MapPoint> __result)
    {
        if (!ExpandedMap.IsExpanded(runState.Map) || ReferenceEquals(__result, currentPoint.Children)) return;
        if (currentPoint.PointType == MapPointType.Boss)
        {
            __result = currentPoint.Children;
            return;
        }

        // Keep the native next-row flight options, and retain direct links to nodes outside the grid.
        // Entering a portal or a room on the far side of a Boss still requires its actual edge.
        IEnumerable<MapPoint> flightOptions = __result.Where(point => !ExpandedMap.IsExit(point) &&
            !point.parents.Any(parent => parent.PointType == MapPointType.Boss));
        const int treasureRow = MapGenerator.ActOneTreasureFloor - 1;
        const int latestGateRow = MapGenerator.ActOneLatestGateFloor - 1;
        if (runState.CurrentActIndex == 0 && currentPoint.coord.row is >= treasureRow and < latestGateRow)
        {
            // Find the first elites reachable from the treasure, including when a
            // saved map has multiple connector floors between the treasure and elites.
            var beforeElite = runState.Map.GetPointsInRow(treasureRow).ToHashSet();
            var gates = new HashSet<MapPoint>();
            for (int row = treasureRow; row < latestGateRow; row++)
                foreach (MapPoint point in runState.Map.GetPointsInRow(row).Where(beforeElite.Contains))
                    foreach (MapPoint child in point.Children)
                        (child.PointType == MapPointType.Elite ? gates : beforeElite).Add(child);
            if (gates.Any(gate => gate.coord.row > currentPoint.coord.row))
            {
                var visited = SteamBranchCompatibility.VisitedMapCoords(runState);
                bool passed = visited?.Any(coord => gates.Any(gate => gate.coord == coord)) == true;
                flightOptions = flightOptions.Where(point => (beforeElite.Contains(point) || gates.Contains(point)) != passed);
            }
        }
        int act = runState.CurrentActIndex + 1;
        int lastEliteRow = MapGenerator.OpeningEliteEnd(act) - 1;
        if (act >= 2 && currentPoint.coord.row >= MapGenerator.FirstEarlyEliteFloor - 2 &&
            currentPoint.coord.row < lastEliteRow)
        {
            const int earlyRow = MapGenerator.FirstEarlyEliteFloor - 1;
            const int legacyActTwoStartRow = 5;
            bool hasEarlyElites = Enumerable.Range(earlyRow, MapGenerator.LastEarlyEliteFloor - earlyRow)
                .SelectMany(runState.Map.GetPointsInRow).Any(point => point.PointType == MapPointType.Elite);
            int startRow = hasEarlyElites ? earlyRow : legacyActTwoStartRow;
            int firstTakeoffRow = hasEarlyElites ? startRow - 1 : startRow;
            if ((hasEarlyElites || act == 2) && currentPoint.coord.row >= firstTakeoffRow &&
                runState.Map.GetPointsInRow(startRow).All(HasEarlyEliteAhead))
            {
                // Flights can swap lanes without bypassing the opening elite or fighting a second one.
                bool visitedElite = SteamBranchCompatibility.VisitedMapCoords(runState)?.Any(coord =>
                    coord.row >= startRow && coord.row <= lastEliteRow &&
                    runState.Map.GetPoint(coord)?.PointType == MapPointType.Elite) == true;
                flightOptions = flightOptions.Where(point => HasEarlyEliteAhead(point) != visitedElite);
            }
        }
        __result = currentPoint.Children.Concat(flightOptions).Distinct();

        bool HasEarlyEliteAhead(MapPoint point) => point.coord.row <= lastEliteRow &&
            (point.PointType == MapPointType.Elite || point.Children.Count > 0 && point.Children.All(HasEarlyEliteAhead));
    }
}

[HarmonyPatch(typeof(RunManager), nameof(RunManager.EnterMapCoord))]
internal static class EnterCoordPatch
{
    private static readonly ConditionalWeakTable<RunState, ExitTransition> transitions = new();
    private sealed class ExitTransition { public bool Running; }

    private static bool Prefix(RunManager __instance, MapCoord coord, ref Task __result)
    {
        RunState? state = __instance.DebugOnlyGetState();
        if (state is null || !ExpandedMap.IsExpanded(state.Map)) return true;
        MapPoint? target = state.Map.GetPoint(coord);
        MapPoint? current = state.CurrentMapPoint;
        if (target is null || (current is null ? target != state.Map.StartingMapPoint :
            !MapTravel.GetTravelablePointsFrom(state, current).Contains(target)))
        {
            __result = Task.CompletedTask;
            return false;
        }
        if (!ExpandedMap.IsExit(target)) return true;
        var transition = transitions.GetOrCreateValue(state);
        __result = transition.Running ? Task.CompletedTask : EnterExit(__instance, transition);
        return false;
    }

    private static async Task EnterExit(RunManager manager, ExitTransition transition)
    {
        transition.Running = true;
        try { await manager.EnterNextAct(); }
        finally
        {
            transition.Running = false;
            if (NMapScreen.Instance is { } screen) screen.IsTraveling = false;
        }
    }
}

[HarmonyPatch]
internal static class PortalTravelFadePatch
{
    private static MethodBase TargetMethod()
    {
        var travel = AccessTools.Method(typeof(NMapScreen), nameof(NMapScreen.TravelToMapCoord));
        return AccessTools.Method(travel.GetCustomAttribute<AsyncStateMachineAttribute>()!.StateMachineType, "MoveNext");
    }

    private static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions, MethodBase original)
    {
        var fadeOut = AccessTools.Method(typeof(RunManager), nameof(RunManager.FadeOut));
        var fadeIn = AccessTools.Method(typeof(RunManager), nameof(RunManager.FadeIn));
        FieldInfo node = original.DeclaringType!.GetFields(BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public)
            .Single(field => field.FieldType == typeof(NMapPoint) && field.Name.StartsWith("<node>", StringComparison.Ordinal));
        var code = instructions.ToList();
        if (code.Count(i => i.Calls(fadeOut)) != 1 || code.Count(i => i.Calls(fadeIn)) != 1)
            throw new InvalidOperationException("Unexpected map travel fade calls.");

        foreach (CodeInstruction instruction in code)
        {
            string? replacement = instruction.Calls(fadeOut) ? nameof(FadeOutForRoom)
                : instruction.Calls(fadeIn) ? nameof(FadeInForRoom) : null;
            if (replacement is null)
            {
                yield return instruction;
                continue;
            }
            yield return new CodeInstruction(OpCodes.Ldarg_0).MoveLabelsFrom(instruction);
            yield return new CodeInstruction(OpCodes.Ldfld, node);
            yield return new CodeInstruction(OpCodes.Call, AccessTools.Method(typeof(PortalTravelFadePatch), replacement));
        }
    }

    // The cross-act flow has its own fade pair. The selected node is kept by the
    // travel state machine even after the next act replaces the current map.
    private static Task FadeOutForRoom(RunManager manager, NMapPoint node) =>
        ExpandedMap.IsExit(node.Point) ? Task.CompletedTask : manager.FadeOut();

    private static Task FadeInForRoom(RunManager manager, bool showTransition, NMapPoint node) =>
        ExpandedMap.IsExit(node.Point) ? Task.CompletedTask : manager.FadeIn(showTransition);
}

internal static class Encounters
{
    internal static EncounterModel Boss(IRunState state, MapPoint point)
    {
        // All paths into the same boss in this graph have the same number of preceding boss rooms.
        int rank = 0;
        MapPoint cursor = point;
        while (cursor.parents.Count > 0)
        {
            cursor = cursor.parents.OrderBy(p => p.coord.col).First();
            if (cursor.PointType == MapPointType.Boss) rank++;
        }

        EncounterModel first = state.Act.BossEncounter;
        if (point == state.Map.BossMapPoint) return first;
        var list = new List<EncounterModel>();
        if (state.Act.SecondBossEncounter is { } second && second.Id != first.Id)
            list.Add(second);
        var extra = state.Act.AllBossEncounters.Where(e => e.Id != first.Id && list.All(b => b.Id != e.Id))
            .OrderBy(e => e.Id.Entry, StringComparer.Ordinal).ToList();
        var rng = new MapRandom(state.Rng.Seed ^ 0x0B055EEDUL ^ (ulong)state.CurrentActIndex);
        while (extra.Count > 0)
        {
            int index = rng.Next(extra.Count);
            list.Add(extra[index]);
            extra.RemoveAt(index);
        }
        return list.Count == 0 ? first : list[rank % list.Count];
    }

    internal static AncientEventModel[] ActAncientPool(IRunState state, int actIndex) =>
        state.Acts[actIndex].GetUnlockedAncients(state.UnlockState)
            .Where(ancient => ancient is not Neow && ancient.IsAllowed(state))
            .DistinctBy(ancient => ancient.Id)
            .OrderBy(ancient => ancient.Id.Entry, StringComparer.Ordinal)
            .ToArray();

    internal static AncientEventModel SecondAncient(IRunState state, MapPoint point)
    {
        int actIndex = state.CurrentActIndex;
        // The room history is authoritative once this Ancient has been visited.
        if (SteamBranchCompatibility.VisitedMapCoords(state)?.Contains(point.coord) == true &&
            state.GetHistoryEntryFor(new MapLocation(point.coord, actIndex))?.Rooms.FirstOrDefault()?.ModelId is { } visitedId &&
            ModelDb.GetByIdOrNull<AncientEventModel>(visitedId) is { } visitedAncient)
            return visitedAncient;

        AncientEventModel[] pool = ActAncientPool(state, actIndex);
        if (pool.Length == 0) return state.Act.Ancient;
        var candidates = pool.Where(ancient => ancient.Id != state.Act.Ancient.Id).ToArray();
        if (candidates.Length == 0) candidates = pool;
        var random = new MapRandom(state.Rng.Seed ^ 0x0A11C1E17UL ^ (ulong)actIndex);
        return candidates[random.Next(candidates.Length)];
    }
}

[HarmonyPatch(typeof(RunManager), nameof(RunManager.GenerateRooms))]
internal static class OpeningAncientsPatch
{
    private static readonly FieldInfo rooms = AccessTools.Field(typeof(ActModel), "_rooms");

    private static void Postfix(RunManager __instance)
    {
        var state = __instance.DebugOnlyGetState();
        if (state is null || !Plugin.Supported(state) ||
            Configuration.ForRun(state) is not { EnableExpandedMaps: true, RandomizeOpeningAncients: true })
            return;

        ApplyOpeningAncients(state);
    }

    internal static void ApplyOpeningAncients(RunState state)
    {
        var random = new MapRandom(state.Rng.Seed ^ 0xA11C1E17UL);
        for (int i = 1; i < state.Acts.Count; i++)
        {
            AncientEventModel[] pool = Encounters.ActAncientPool(state, i);
            if (pool.Length == 0) continue;
            // Keep the native RoomSet so map icons, room entry and saved acts use the same Ancient.
            var actRooms = (RoomSet)rooms.GetValue(state.Acts[i])!;
            actRooms.Ancient = pool[random.Next(pool.Length)];
        }
    }
}

[HarmonyPatch(typeof(RunManager), "CreateRoom")]
internal static class RoomPatch
{
    private static void Prefix(RunManager __instance, RoomType roomType, MapPointType mapPointType, ref AbstractModel? model)
    {
        RunState? state = __instance.DebugOnlyGetState();
        if (model is not null || state?.CurrentMapPoint is not { } point || !ExpandedMap.IsExpanded(state.Map))
            return;
        if (roomType == RoomType.Boss && point.PointType == MapPointType.Boss)
            model = Encounters.Boss(state, point).ToMutable();
        else if (mapPointType == MapPointType.Ancient && point != state.Map.StartingMapPoint)
            model = Encounters.SecondAncient(state, point);
        else if (roomType == RoomType.Monster && ExpandedMap.IsWeakX(state))
        {
            var encounters = state.Act.AllWeakEncounters.OrderBy(e => e.Id.Entry, StringComparer.Ordinal).ToArray();
            var rng = new MapRandom(state.Rng.Seed ^ 0x0B055AUL ^ (ulong)state.CurrentActIndex);
            model = encounters[rng.Next(encounters.Length)].ToMutable();
        }
    }
}

[HarmonyPatch(typeof(CombatRoom), nameof(CombatRoom.Exit))]
internal static class ExpandedBossMusicPatch
{
    private static bool IsExpandedEarlyBoss(IRunState? state, CombatRoom room) =>
        state is { CurrentActIndex: 0 or 1 } && room.RoomType == RoomType.Boss && ExpandedMap.IsExpanded(state.Map);

    private static void Postfix(CombatRoom __instance, IRunState? runState)
    {
        if (IsExpandedEarlyBoss(runState, __instance) && __instance.Encounter.HasBgm)
            NRunMusicController.Instance?.StopCustomMusic();
    }

    [HarmonyPatch(typeof(NRunMusicController), nameof(NRunMusicController.PlayCustomMusic))]
    private static class MissingBossTheme
    {
        private static bool Prefix(NRunMusicController __instance, string customMusic)
        {
            var state = RunManager.Instance.DebugOnlyGetState();
            if (state?.CurrentRoom is not CombatRoom room || !IsExpandedEarlyBoss(state, room) ||
                !Engine.HasSingleton("FmodServer") ||
                Engine.GetSingleton("FmodServer").Call("check_event_path", customMusic).AsBool())
                return true;

            __instance.StopCustomMusic();
            return false;
        }
    }
}

[HarmonyPatch(typeof(ActModel), nameof(ActModel.MarkRoomVisited))]
internal static class WeakCounterPatch
{
    private static bool Prefix(RoomType roomType)
    {
        RunState? state = RunManager.Instance.DebugOnlyGetState();
        return roomType != RoomType.Monster || state is null || !ExpandedMap.IsExpanded(state.Map) ||
            !ExpandedMap.IsWeakX(state);
    }
}

[HarmonyPatch(typeof(CardReward), nameof(CardReward.Populate))]
internal static class BossIntermissionRewardPatch
{
    private static readonly ConditionalWeakTable<CardReward, object> upgradedFixedRewards = new();
    private static readonly MethodInfo rewardOptions = AccessTools.PropertyGetter(typeof(CardReward), "Options");

    private static bool IsIntermissionCombat(IRunState state) =>
        state.CurrentActIndex is 0 or 1 && ExpandedMap.IsExpanded(state.Map) &&
        state.CurrentRoom is CombatRoom combat && state.CurrentMapPoint is { } point &&
        (point.PointType, combat.RoomType) is (MapPointType.Monster, RoomType.Monster) or (MapPointType.Elite, RoomType.Elite) &&
        ExpandedMap.IsBossIntermission(state.Map, point) &&
        (state.CurrentActIndex != 1 || state.Map.BossMapPoint.coord.row != MapGenerator.CompassRooms.Length - 1);

    private static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions)
    {
        var code = instructions.ToList();
        var factory = AccessTools.Method(typeof(CardFactory), nameof(CardFactory.CreateForReward),
            [typeof(Player), typeof(int), typeof(CardCreationOptions)]);
        code.Single(instruction => instruction.Calls(factory)).operand =
            AccessTools.Method(typeof(BossIntermissionRewardPatch), nameof(CreateRewards));
        return code;
    }

    private static IEnumerable<CardCreationResult> CreateRewards(Player player, int count, CardCreationOptions options)
    {
        if (options.Source != CardCreationSource.Encounter || !IsIntermissionCombat(player.RunState))
            return CardFactory.CreateForReward(player, count, options);

        // Use one set-level upgrade roll in place of individual vanilla upgrade rolls.
        var cards = CardFactory.CreateForReward(player, count, (options with { }).WithFlags(CardCreationFlags.NoUpgradeRoll)).ToArray();
        UpgradeChoices(player, cards.Select(result => result.Card).ToArray(), EffectivePlayerRewards.ExtraCardRng(options));
        return cards;
    }

    private static void Postfix(CardReward __instance, bool ____cardsWereManuallySet, bool ____hasBeenRerolled)
    {
        if (!____cardsWereManuallySet || ____hasBeenRerolled || !IsIntermissionCombat(__instance.Player.RunState) ||
            upgradedFixedRewards.TryGetValue(__instance, out _) ||
            rewardOptions.Invoke(__instance, null) is not CardCreationOptions { Source: CardCreationSource.Encounter })
            return;

        UpgradeChoices(__instance.Player, __instance.Cards.ToArray());
        upgradedFixedRewards.Add(__instance, new object());
    }

    private static void UpgradeChoices(Player player, CardModel[] cards, Rng? rewardRng = null)
    {
        var rng = rewardRng ?? player.PlayerRng.Rewards;
        int target = cards.Length > 2 ? 2 + (rng.NextInt(100) < 25 ? 1 : 0) : cards.Length;
        int remaining = target - cards.Count(card => card.IsUpgraded);
        var available = cards.Where(card => !card.IsUpgraded && card.IsUpgradable).ToList();
        while (remaining > 0 && available.Count > 0)
        {
            int index = rng.NextInt(available.Count);
            CardModel card = available[index];
            available.RemoveAt(index);
            CardCmd.Upgrade(card, CardPreviewStyle.None);
            remaining--;
        }
    }
}

[HarmonyPatch(typeof(ActChangeSynchronizer))]
internal static class BossProceedPatch
{
    private static bool ContinueOnMap(RunState? state) =>
        state?.CurrentRoom?.RoomType == RoomType.Boss && ExpandedMap.IsExpanded(state.Map);

    [HarmonyPrefix]
    [HarmonyPatch(nameof(ActChangeSynchronizer.SetLocalPlayerReady))]
    private static bool Proceed()
    {
        RunManager manager = RunManager.Instance;
        if (!ContinueOnMap(manager.DebugOnlyGetState())) return true;
        NMapScreen.Instance?.SetTravelEnabled(true);
        manager.ProceedFromTerminalRewardsScreen();
        return false;
    }

    [HarmonyPostfix]
    [HarmonyPatch(nameof(ActChangeSynchronizer.IsWaitingForOtherPlayers))]
    private static void WaitForMapVote(ref bool __result)
    {
        // The map vote will wait for the party once everyone leaves their own rewards screen.
        if (ContinueOnMap(RunManager.Instance.DebugOnlyGetState())) __result = false;
    }
}

[HarmonyPatch(typeof(RunManager), "SendPostActionChecksum")]
internal static class ExpandedMapVoteChecksumPatch
{
    private static bool Prefix(RunManager __instance, GameAction action)
    {
        // A vote may arrive while a peer is still finishing the previous fight.
        // Keep map votes out of the combat checksum sequence on both sides.
        return action is not VoteForMapCoordAction ||
            __instance.NetService?.Type is not (NetGameType.Host or NetGameType.Client) ||
            !ExpandedMap.IsExpanded(__instance.DebugOnlyGetState()?.Map);
    }
}

#if STS2_PUBLIC_BETA
[HarmonyPatch(typeof(DreadRunModel), nameof(DreadRunModel.BeforeRoomEntered))]
internal static class ExpandedDreadDominionPatch
{
    private static void Postfix(AbstractRoom room)
    {
        if (RunManager.Instance.DebugOnlyGetState() is not { GameMode: GameMode.Dread } state ||
            !ExpandedMap.IsExpanded(state.Map))
            return;

        if (room.RoomType == RoomType.Boss)
            state.SetDominion(null);
        else if (state.Dominion is null)
            state.SetDominion((state.Act.SecondBossEncounter ?? state.Act.BossEncounter).GetDominion());

        if (room is CombatRoom combat)
            combat.CombatState.SetDominion(state.Dominion);
    }
}
#endif

[HarmonyPatch(typeof(CombatRoom), nameof(CombatRoom.OnCombatEnded))]
internal static class LavaRockBossRewardsPatch
{
    private static readonly ConditionalWeakTable<CombatRoom, object> granted = new();

    private static void Postfix(CombatRoom __instance)
    {
        IRunState state = __instance.CombatState.RunState;
        if (__instance.RoomType != RoomType.Boss || state.CurrentActIndex != 0 ||
            state.CurrentMapPoint?.PointType != MapPointType.Boss || !ExpandedMap.IsExpanded(state.Map) ||
            !Plugin.Supported(state) || granted.TryGetValue(__instance, out _))
            return;

        // The game persists ExtraRewards with the defeated room before showing the rewards screen.
        // HasTriggered prevents the native first-boss hook from adding a second pair.
        granted.Add(__instance, new object());
        foreach (var player in state.Players)
        {
            var relic = player.Relics.OfType<LavaRock>().FirstOrDefault();
            if (relic is null) continue;
            relic.HasTriggered = true;
            relic.Flash();
            for (int i = 0; i < 2; i++)
                __instance.AddExtraReward(player, new RelicReward(player));
        }
    }
}

internal static class BossProgression
{
    internal static bool HasMixedCardRewards(IRunState run) => run.CurrentActIndex is 0 or 1 &&
        run.CurrentRoom is CombatRoom { RoomType: RoomType.Boss } && Plugin.Supported(run) && PreviousWinsInAct(run) > 0;

    internal static int PreviousWinsInAct(IRunState state)
    {
        var history = state.MapPointHistory.ElementAtOrDefault(state.CurrentActIndex);
        if (history is null) return 0;
        var current = state.CurrentMapPointHistoryEntry?.Rooms.LastOrDefault();
        // The reward is rolled after victory has already been written to the current room.
        if (state.CurrentRoom is not CombatRoom { RoomType: RoomType.Boss } combat ||
            current?.ModelId != combat.Encounter.Id || current?.RoomType != RoomType.Boss)
            current = null;
        return history.SelectMany(point => point.Rooms).Count(room => room.RoomType == RoomType.Boss &&
            room.TurnsTaken > 0 && room.MonsterIds.Count > 0 && !ReferenceEquals(room, current));
    }
}

[HarmonyPatch(typeof(UnknownMapPointOdds), nameof(UnknownMapPointOdds.Roll))]
internal static class ExpandedUnknownRoomOddsPatch
{
    private static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions)
    {
        var code = instructions.ToList();
        FieldInfo odds = AccessTools.DeclaredField(typeof(UnknownMapPointOdds), "_nonEventOdds");
        MethodInfo enumerator = AccessTools.Method(typeof(Dictionary<RoomType, float>), nameof(Dictionary<RoomType, float>.GetEnumerator));
        MethodInfo adjust = AccessTools.Method(typeof(ExpandedUnknownRoomOddsPatch), nameof(EffectiveOdds));
        int index = code.FindIndex(1, instruction => instruction.Calls(enumerator));
        while (index > 0 && !code[index - 1].LoadsField(odds))
            index = code.FindIndex(index + 1, instruction => instruction.Calls(enumerator));
        if (index < 0) throw new InvalidOperationException("Could not find the unknown room probability roll.");

        // Change the thresholds used by the roll. The game's stored counters stay in their original units.
        code.Insert(index, new CodeInstruction(OpCodes.Ldarg_2).MoveLabelsFrom(code[index]));
        code.Insert(index + 1, new CodeInstruction(OpCodes.Call, adjust));
        return code;
    }

    private static Dictionary<RoomType, float> EffectiveOdds(Dictionary<RoomType, float> odds, IRunState run)
    {
        if (!ExpandedMap.IsExpanded(run.Map) || !Plugin.Supported(run)) return odds;

        var effective = new Dictionary<RoomType, float>(odds);
        effective[RoomType.Monster] *= BalanceRules.UnknownMonsterOddsMultiplier;
        effective[RoomType.Treasure] *= BalanceRules.UnknownTreasureOddsMultiplier;
        return effective;
    }
}

[HarmonyPatch(typeof(CardRarityOdds), nameof(CardRarityOdds.Roll))]
internal static class CombatCardRarityGrowthPatch
{
    private static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions)
    {
        MethodInfo getter = AccessTools.PropertyGetter(typeof(CardRarityOdds), nameof(CardRarityOdds.RarityGrowth));
        MethodInfo growth = AccessTools.Method(typeof(CombatCardRarityGrowthPatch), nameof(GetGrowth));
        foreach (CodeInstruction instruction in instructions)
        {
            if (!instruction.Calls(getter))
            {
                yield return instruction;
                continue;
            }

            yield return new CodeInstruction(OpCodes.Ldarg_1).MoveLabelsFrom(instruction);
            yield return new CodeInstruction(OpCodes.Call, growth).MoveBlocksFrom(instruction);
        }
    }

    private static float GetGrowth(CardRarityOdds odds, CardRarityOddsType type)
    {
        float growth = odds.RarityGrowth;
        if (type is not (CardRarityOddsType.RegularEncounter or CardRarityOddsType.EliteEncounter) ||
            RunManager.Instance?.DebugOnlyGetState() is not { } run ||
            run.CurrentRoom is not CombatRoom { RoomType: RoomType.Monster or RoomType.Elite } ||
            !ExpandedMap.IsExpanded(run.Map) || !Plugin.Supported(run))
            return growth;

        return growth * BalanceRules.CombatRareGrowthMultiplier;
    }
}

[HarmonyPatch(typeof(CardRarityOdds), "GetBaseOdds")]
internal static class ExtraBossCardOddsPatch
{
    private static bool Prefix(CardRarityOddsType __0, CardRarity __1, ref float __result)
    {
        if (__0 != CardRarityOddsType.BossEncounter ||
            RunManager.Instance?.DebugOnlyGetState() is not { } run || !BossProgression.HasMixedCardRewards(run))
            return true;

        __result = __1 switch
        {
            CardRarity.Uncommon => 1f - BalanceRules.ExtraBossRareChance,
            CardRarity.Rare => BalanceRules.ExtraBossRareChance,
            _ => 0f
        };
        return false;
    }
}

[HarmonyPatch(typeof(CardReward), "IconPath", MethodType.Getter)]
internal static class ExtraBossCardIconPatch
{
    private static readonly Func<CardReward, CardCreationOptions> getOptions =
        AccessTools.MethodDelegate<Func<CardReward, CardCreationOptions>>(AccessTools.PropertyGetter(typeof(CardReward), "Options"));

    private static void Postfix(CardReward __instance, ref string __result)
    {
        if (getOptions(__instance) is { Source: CardCreationSource.Encounter, RarityOdds: CardRarityOddsType.BossEncounter } &&
            BossProgression.HasMixedCardRewards(__instance.Player.RunState))
            __result = ImageHelper.GetImagePath("ui/reward_screen/reward_icon_uncommon.png");
    }
}

[HarmonyPatch]
internal static class SecondAncientHealPatch
{
    private static MethodBase TargetMethod() => AccessTools.AsyncMoveNext(
        AccessTools.Method(typeof(AncientEventModel), "BeforeEventStarted"));

    private static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions)
    {
        var code = instructions.ToList();
        var heal = AccessTools.Method(typeof(CreatureCmd), nameof(CreatureCmd.Heal));
        CodeInstruction call = code.Single(i => i.Calls(heal));
        call.operand = AccessTools.Method(typeof(SecondAncientHealPatch), nameof(Heal));
        return code;
    }

    private static Task Heal(Creature creature, decimal amount, bool playAnim)
    {
        if (creature.Player?.RunState is { CurrentRoom: EventRoom { CanonicalEvent: AncientEventModel and not Neow } } state &&
            ExpandedMap.IsSecondAncient(state))
            amount = BalanceRules.SecondAncientHeal(creature.MaxHp, creature.CurrentHp);
        return CreatureCmd.Heal(creature, amount, playAnim);
    }
}

[HarmonyPatch(typeof(Tezcatara), "OptionPool3", MethodType.Getter)]
internal static class MidActTezcataraRewardsPatch
{
    private static void Postfix(Tezcatara __instance, List<EventOption> __result)
    {
        if (__instance.Owner?.RunState is not { } state || !ExpandedMap.IsExpanded(state.Map)) return;
        bool canOfferCompass = state.CurrentActIndex == 1 ||
            state.CurrentActIndex == 2 && Configuration.ForRun(state).EnableCompass;
        if (!canOfferCompass || ExpandedMap.IsSecondAncient(state))
            __result.RemoveAll(option => option.Relic is GoldenCompass);
    }
}

[HarmonyPatch(typeof(FurCoat), "AddMarkedRooms")]
internal static class MidActFurCoatPatch
{
    private static readonly PropertyInfo savedCols = AccessTools.Property(typeof(FurCoat), "FurCoatCoordCols");
    private static readonly PropertyInfo savedRows = AccessTools.Property(typeof(FurCoat), "FurCoatCoordRows");
    private static readonly PropertyInfo coordsSet = AccessTools.Property(typeof(FurCoat), "FurCoatCoordsSet");

    private static int RoomLimit(int actIndex, bool midAct) => actIndex == 2 && midAct ? 9 : 12;

    private static bool WasPickedAt(MapPointHistoryEntry? history, FurCoat coat) =>
        history?.PlayerStats.Any(stats => stats.PlayerId == coat.Owner.NetId &&
            stats.RelicChoices.Any(relic => relic.wasPicked && relic.choice == coat.Id)) == true;

    [HarmonyPatch(typeof(RelicModel), nameof(RelicModel.DynamicVars), MethodType.Getter)]
    private static class CombatRoomLimit
    {
        private static decimal? originalLimit;

        private static void Postfix(RelicModel __instance, DynamicVarSet __result)
        {
            if (__instance is not FurCoat coat) return;
            DynamicVar combats = __result["Combats"];
            IRunState? run = RunManager.Instance?.DebugOnlyGetState();
            if (run is not null ? !Plugin.Supported(run) : !Configuration.Current.EnableMod)
            {
                if (originalLimit is { } original) combats.BaseValue = original;
                return;
            }

            originalLimit ??= combats.BaseValue;
            if (coat is { IsMutable: true, FurCoatActIndex: >= 0 } && coat.Owner is { } owner)
            {
                bool midAct = coat.FurCoatActIndex == 2 &&
                    owner.RunState.MapPointHistory.ElementAtOrDefault(2)?.Skip(1).Any(entry =>
                        entry.MapPointType == MapPointType.Ancient && WasPickedAt(entry, coat)) == true;
                combats.BaseValue = RoomLimit(coat.FurCoatActIndex, midAct);
                return;
            }

            combats.BaseValue = RoomLimit(run?.CurrentActIndex ?? -1,
                run is { CurrentActIndex: 2 } && ExpandedMap.IsSecondAncient(run));
        }
    }

    internal static void PatchPreview(Harmony harmony)
    {
        var type = AccessTools.TypeByName("RandomVision.Services.FurCoatPreview");
        if (type is null) return;
        var target = AccessTools.DeclaredMethod(type, "CalculateMarkedCoords", [typeof(Player)]);
        if (target?.ReturnType != typeof(List<MapCoord>)) return;
        try
        {
            harmony.Patch(target, prefix: new HarmonyMethod(
                AccessTools.DeclaredMethod(typeof(MidActFurCoatPatch), nameof(Preview))));
        }
        catch (Exception ex)
        {
            Log.Warn($"[SpireRecharted] Could not bind RandomVision's Fur Coat preview: {ex.Message}");
        }
    }

    private static bool Preview(Player __0, ref List<MapCoord> __result)
    {
        IRunState run = __0.RunState;
        if (!ExpandedMap.IsSecondAncient(run)) return true;

        int originRow = ExpandedMap.SecondAncientRow(run.Map, run.CurrentActIndex);
        int count = RoomLimit(run.CurrentActIndex, midAct: true);
        __result = SelectRooms(__0, run.Map, originRow, [], count).Select(point => point.coord).ToList();
        return false;
    }

    private static IEnumerable<MapPoint> SelectRooms(Player owner, ActMap map, int afterRow,
        IReadOnlyCollection<MapPoint> marked, int count)
    {
        if (count <= 0) return [];
        // On load, other players' saved marks may exist before their map quests are restored.
        var reserved = owner.RunState.Players.Where(player => player != owner).SelectMany(player => player.Relics)
            .OfType<FurCoat>().Where(coat => coat.FurCoatActIndex == owner.RunState.CurrentActIndex)
            .SelectMany(coat => coat.GetMarkedCoords() ?? []).ToHashSet();
        var candidates = map.GetAllMapPoints().Where(point => IsEligible(point, afterRow) &&
            !marked.Contains(point) && !reserved.Contains(point.coord) &&
            // RandomVision adds temporary Fur Coat clones with no acquisition act.
            !point.Quests.Any(quest => quest is FurCoat { FurCoatActIndex: >= 0 }))
            .OrderBy(point => point.coord.row).ThenBy(point => point.coord.col).ToList();
        candidates.UnstableShuffle(new Rng(owner, ModelDb.Relic<FurCoat>().Id, 0UL));
        return candidates.Take(count);
    }

    private static bool IsEligible(MapPoint point, int afterRow) =>
        point.coord.row > afterRow && point.PointType is MapPointType.Monster or MapPointType.Elite;

    private static bool Prefix(FurCoat __instance, ActMap map, ref ActMap __result)
    {
        Player owner = __instance.Owner;
        IRunState run = owner.RunState;
        int actIndex = run.CurrentActIndex;
        if (actIndex is not (1 or 2) || __instance.FurCoatActIndex != actIndex || !ExpandedMap.IsExpanded(map))
            return true;

        int originRow = ExpandedMap.SecondAncientRow(map, actIndex);
        if (map.GetPointsInRow(originRow).FirstOrDefault(point => point.PointType == MapPointType.Ancient) is not { } origin)
            return true;

        var history = run.CurrentMapCoord == origin.coord
            ? run.CurrentMapPointHistoryEntry
            : run.GetHistoryEntryFor(new MapLocation(origin.coord, actIndex));
        if (!WasPickedAt(history, __instance)) return true;

        var previous = __instance.GetMarkedCoords();
        var marked = new List<MapPoint>();
        foreach (MapCoord coord in previous ?? [])
        {
            if (!map.HasPoint(coord) || map.GetPoint(coord) is not { } point) continue;
            if (IsEligible(point, originRow))
                marked.Add(point);
            else if (point.Quests.Contains(__instance))
                point.RemoveQuest(__instance);
        }

        int desired = RoomLimit(actIndex, midAct: true);
        if (marked.Count > desired)
        {
            var visited = SteamBranchCompatibility.VisitedMapCoords(run);
            marked = marked.OrderByDescending(point => visited?.Contains(point.coord) == true).ToList();
            foreach (MapPoint extra in marked.Skip(desired))
                if (extra.Quests.Contains(__instance)) extra.RemoveQuest(__instance);
            marked.RemoveRange(desired, marked.Count - desired);
        }

        int retained = marked.Count;
        int currentRow = Math.Max(originRow, run.CurrentMapCoord?.row ?? originRow);
        marked.AddRange(SelectRooms(owner, map, currentRow, marked, desired - retained));
        if (previous is null || retained != previous.Count || marked.Count != retained)
        {
            savedCols.SetValue(__instance, marked.Select(point => (int)point.coord.col).ToArray());
            savedRows.SetValue(__instance, marked.Select(point => point.coord.row).ToArray());
            coordsSet.SetValue(__instance, true);
        }

        foreach (MapPoint point in marked)
            if (!point.Quests.Contains(__instance)) point.AddQuest(__instance);
        __result = map;
        return false;
    }

    [HarmonyPatch]
    private static class PreventCarryover
    {
        private static IEnumerable<MethodBase> TargetMethods()
        {
            yield return AccessTools.Method(typeof(FurCoat), nameof(FurCoat.BeforeCombatStart));
            yield return AccessTools.Method(typeof(FurCoat), nameof(FurCoat.AfterCreatureAddedToCombat));
        }

        private static bool Prefix(FurCoat __instance, ref Task __result)
        {
            // Coordinates can repeat on a different act's map.
            if (__instance.FurCoatActIndex == __instance.Owner.RunState.CurrentActIndex) return true;
            __result = Task.CompletedTask;
            return false;
        }
    }
}

[HarmonyPatch(typeof(AncientEventModel), "GenerateInitialOptionsWrapper")]
internal static class AncientChoicePatch
{
    private const string SkipKey = "SpireRecharted.SECOND_ANCIENT_SKIP";
    private const int SkipMaxHp = 4;
    private static readonly FieldInfo onChosen = AccessTools.Field(typeof(EventOption), "<OnChosen>k__BackingField");
    private static readonly Action<AncientEventModel> finish = AccessTools.MethodDelegate<Action<AncientEventModel>>(
        AccessTools.Method(typeof(AncientEventModel), "Done"));

    private static void Postfix(AncientEventModel __instance, IReadOnlyList<EventOption> __result)
    {
        if (__instance is Neow || __instance.Owner is not { } player || __result is not List<EventOption> options ||
            options.Count == 0 || !Plugin.Supported(player.RunState))
            return;

        IRunState run = player.RunState;
        int act = run.CurrentActIndex + 1;
        if (act is not (2 or 3) || !ExpandedMap.IsExpanded(run.Map)) return;
        bool isOpening = run.CurrentMapPoint == run.Map.StartingMapPoint;
        if (!isOpening && !ExpandedMap.IsSecondAncient(run)) return;

        if (!isOpening) AddCurseToRewards(options, player, run, act);

        Creature creature = player.Creature;
        int heal = BalanceRules.SecondAncientSkipHeal(creature.MaxHp, creature.CurrentHp);
        int gold = BalanceRules.AncientSkipGold(act, run.Rng.Seed, player.NetId, isOpening);
        var blessing = SpireRechartedAncientBlessing.Create(__instance, heal, gold, SkipMaxHp);
        var description = new LocString("events", SkipKey + ".description");
        description.Add("SkipHeal", heal);
        description.Add("SkipGold", gold);
        description.Add("SkipMaxHp", SkipMaxHp);
        description.Add("SkipBlessing", blessing.Title);
        options.Add(new EventOption(__instance, async () =>
        {
            await blessing.Grant(player);
            finish(__instance);
        }, new LocString("events", SkipKey + ".title"), description, SkipKey, []).WithRelic(blessing));
    }

    private static void AddCurseToRewards(List<EventOption> options, Player player, IRunState run, int act)
    {
        var curseId = ModelDb.Card<AscendersBane>().Id;
        bool exemptInActThree = act == 3 && run.MapPointHistory.ElementAtOrDefault(1)?
            .Skip(1).Where(point => point.MapPointType == MapPointType.Ancient)
            .SelectMany(point => point.PlayerStats)
            .Any(stats => stats.PlayerId == player.NetId && (stats.CardsGained.Any(card => card.Id == curseId) ||
                stats.AncientChoices.Any(choice => choice.WasChosen && choice.Title.LocEntryKey == SkipKey + ".title"))) == true;
        bool grantsCurse = BalanceRules.ShouldGrantSecondAncientCurse(act, run.Rng.Seed, player.NetId, exemptInActThree) &&
            run.CurrentMapPointHistoryEntry?.GetEntry(player.NetId).CardsGained.Any(card => card.Id == curseId) != true;

        foreach (EventOption option in options)
        {
            if (!grantsCurse || option.IsLocked || option.IsProceed ||
                onChosen.GetValue(option) is not Func<Task> acceptReward) continue;
            onChosen.SetValue(option, (Func<Task>)(async () =>
            {
                // Record the curse before the original reward can finish the event.
                await CardPileCmd.AddCurseToDeck<AscendersBane>(player);
                await acceptReward();
            }));
        }
    }

    [HarmonyPatch(typeof(LocManager), nameof(LocManager.GetTable))]
    private static class LocalizeSkip
    {
        private static void Postfix(LocManager __instance, string name, LocTable __result)
        {
            if (name != "events" || __result.IsLocalKey(SkipKey + ".title")) return;
            var (title, description) = __instance.Language switch
            {
                "zhs" => ("我不稀罕！", "获得{SkipBlessing}。额外恢复 {SkipHeal} 点生命，获得 {SkipGold} 金币和 {SkipMaxHp} 点最大生命。"),
                "zht" => ("我不稀罕！", "獲得{SkipBlessing}。額外恢復 {SkipHeal} 點生命，獲得 {SkipGold} 金幣和 {SkipMaxHp} 點最大生命。"),
                _ => ("I don't need it!", "Obtain {SkipBlessing}. Recover {SkipHeal} HP and gain {SkipGold} Gold and {SkipMaxHp} Max HP.")
            };
            __result.MergeWith(new Dictionary<string, string>
            {
                [SkipKey + ".title"] = title,
                [SkipKey + ".description"] = description
            });
        }
    }
}

[HarmonyPatch(typeof(Hook), nameof(Hook.BeforeCombatStart))]
internal static class InitialCombatHealthPatch
{
    private sealed class InitialEnemies(Creature[] enemies)
    {
        internal readonly Creature[] Enemies = enemies;
        internal bool Applied;
    }
    private static readonly ConditionalWeakTable<CombatState, InitialEnemies> initial = new();

    [HarmonyPatch(typeof(CombatManager), nameof(CombatManager.SetUpCombat))]
    private static class CaptureInitialEnemies
    {
        private static void Prefix(CombatState state)
        {
            if (Plugin.Supported(state.RunState))
                initial.GetValue(state, combat => new InitialEnemies(combat.Enemies.ToArray()));
        }
    }

    // Vanilla finishes all per-monster setup (including Decimillipede's HP roll) before this hook.
    private static void Prefix(IRunState runState, ICombatState? combatState)
    {
        if (runState is not RunState { CurrentRoom: CombatRoom room } state ||
            combatState != room.CombatState || !initial.TryGetValue(room.CombatState, out var start) ||
            start.Applied) return;
        start.Applied = true;
        var (sharedBonus, bossBonus) = GetBonuses(state, room.Encounter);
        if (sharedBonus == 0 && bossBonus == 0) return;
        foreach (Creature enemy in start.Enemies)
        {
            if (!room.CombatState.Enemies.Contains(enemy) || enemy.IsDead) continue;
            bool atFullHealth = enemy.CurrentHp == enemy.MaxHp;
            enemy.SetMaxHpInternal(BalanceRules.ScaleHealth(enemy.MaxHp, sharedBonus, bossBonus));
            if (atFullHealth) enemy.SetCurrentHpInternal(enemy.MaxHp);
        }
    }

    internal static (int Shared, int Boss) GetBonuses(IRunState state, EncounterModel encounter)
    {
        Settings settings = Configuration.ForRun(state);
        if (!settings.EnableDynamicHealth || encounter is { RoomType: RoomType.Monster, IsWeak: true }) return default;

        // The game records TurnsTaken on victory. The room being entered still has no turn count.
        int normal = 0, elite = 0, boss = 0;
        foreach (var room in state.MapPointHistory.Take(state.CurrentActIndex + 1)
            .SelectMany(act => act).SelectMany(point => point.Rooms))
        {
            if (room.TurnsTaken <= 0 || room.MonsterIds.Count == 0) continue;
            switch (room.RoomType)
            {
                case RoomType.Monster when room.ModelId is not { } id ||
                    ModelDb.GetByIdOrNull<EncounterModel>(id)?.IsWeak != true:
                    normal++;
                    break;
                case RoomType.Elite:
                    elite++;
                    break;
                case RoomType.Boss:
                    boss++;
                    break;
            }
        }
        int bossBonus = encounter.RoomType == RoomType.Boss
            ? BalanceRules.BossHealthBonus(BossProgression.PreviousWinsInAct(state))
            : 0;
        return (BalanceRules.HealthBonus(settings, normal, elite, boss), bossBonus);
    }
}

[HarmonyPatch(typeof(TestSubject), "Revive")]
internal static class BossHealthPatch
{
    private static void Prefix(TestSubject __instance, ref int baseRespawnHp)
    {
        var combat = __instance.CombatState;
        IRunState state = combat.RunState;
        // The native phase passes a fresh fixed base HP and performs its own revive.
        if (__instance.Creature.IsDead && combat.Encounter is { RoomType: RoomType.Boss } encounter && Plugin.Supported(state))
        {
            var (sharedBonus, bossBonus) = InitialCombatHealthPatch.GetBonuses(state, encounter);
            baseRespawnHp = BalanceRules.ScaleHealth(baseRespawnHp, sharedBonus, bossBonus);
        }
    }
}

[HarmonyPatch(typeof(NTopBarBossIcon), nameof(NTopBarBossIcon.RefreshBossIcon))]
internal static class ExpandedTopBarBossIcons
{
    private const string BadgeScene = "res://scenes/ui/top_bar/second_boss_icon.tscn";
    private sealed record BossPreview(EncounterModel Encounter, int[] Floors, bool CanSkip);
    private sealed class Badges
    {
        internal readonly List<TextureRect> Extra = [];
        internal readonly List<(TextureRect Icon, IHoverTip Tip)> Tips = [];
        internal readonly List<IHoverTip> DominionTips = [];
        internal Vector2 OriginalMinimumSize;
        internal bool Active;
        internal bool HasFocus;
        internal int? ShownTip;
    }
    private static readonly ConditionalWeakTable<NTopBarBossIcon, Badges> badges = new();
    private static readonly MethodInfo? alignTipBelow =
        AccessTools.Method(typeof(NHoverTipSet), "SetAlignmentBelow", [typeof(Vector2)]);

    private static Badges CreateBadges(NTopBarBossIcon owner)
    {
        var state = new Badges();
        owner.GuiInput += input =>
        {
            if (state.Active && state.HasFocus && input is InputEventMouseMotion motion)
                ShowTooltip(owner, state, owner.GetGlobalTransform() * motion.Position);
        };
        return state;
    }

    private static bool Prefix(NTopBarBossIcon __instance, IRunState ____runState, TextureRect ____bossIcon,
        TextureRect ____bossIconOutline, TextureRect? ____secondBossIcon)
    {
        if (badges.TryGetValue(__instance, out var existing))
            foreach (TextureRect extra in existing.Extra) extra.Hide();
        if (____runState is null || !ExpandedMap.IsExpanded(____runState.Map) ||
            (____runState.CurrentActIndex > 1 && !SteamBranchCompatibility.IsDread(____runState.GameMode)) ||
            !Plugin.Supported(____runState))
        {
            if (existing is { Active: true })
            {
                existing.Active = false;
                existing.HasFocus = false;
                existing.ShownTip = null;
                NHoverTipSet.Remove(__instance);
                __instance.CustomMinimumSize = existing.OriginalMinimumSize;
                __instance.Visible = ____bossIcon.Visible = ____bossIconOutline.Visible = true;
                __instance.FocusMode = Control.FocusModeEnum.All;
            }
            return true;
        }

        BossPreview[] encounters = UpcomingBosses(____runState);
        ____secondBossIcon?.Hide();
        var vanillaTips = SteamBranchCompatibility.TopBarBossHoverTips(__instance);
        vanillaTips?.Clear();
        var state = existing ?? badges.GetValue(__instance, CreateBadges);
        if (!state.Active) state.OriginalMinimumSize = __instance.CustomMinimumSize;
        state.Active = true;
        state.Tips.Clear();
        state.DominionTips.Clear();
        state.ShownTip = null;
        bool show = encounters.Length != 0 && ____runState.CurrentRoom?.IsVictoryRoom != true;
        __instance.Visible = ____bossIcon.Visible = ____bossIconOutline.Visible = show;
        __instance.FocusMode = show ? Control.FocusModeEnum.All : Control.FocusModeEnum.None;
        if (!show)
        {
            state.HasFocus = false;
            NHoverTipSet.Remove(__instance);
            return false;
        }

        var size = state.OriginalMinimumSize;
        size.X += encounters.Length switch { 2 => 30f, 3 => 89f, _ => 0f };
        __instance.CustomMinimumSize = size;
        SetTexture(encounters[0].Encounter, ____bossIcon, ____bossIconOutline);
        for (int i = 1; i < encounters.Length; i++)
        {
            if (state.Extra.Count < i)
            {
                var extra = GD.Load<PackedScene>(BadgeScene).Instantiate<TextureRect>();
                extra.MouseFilter = Control.MouseFilterEnum.Pass;
                var outline = extra.GetNode<TextureRect>("%Outline");
                outline.MouseFilter = Control.MouseFilterEnum.Pass;
                if (extra.Material is ShaderMaterial ink) extra.Material = (ShaderMaterial)ink.Duplicate();
                if (outline.Material is ShaderMaterial border) outline.Material = (ShaderMaterial)border.Duplicate();
                ____bossIcon.AddChild(extra);
                state.Extra.Add(extra);
            }

            TextureRect icon = state.Extra[i - 1];
            TextureRect iconOutline = icon.GetNode<TextureRect>("%Outline");
            icon.Position = new Vector2(encounters.Length == 2 ? 30f : i * 45f, 22f);
            SetTexture(encounters[i].Encounter, icon, iconOutline);
            Color color = ____runState.CurrentMapPoint?.PointType == MapPointType.Boss
                ? ____runState.Act.MapTraveledColor : ____runState.Act.MapUntraveledColor;
            var tint = new Vector3(color.R, color.G, color.B);
            if (icon.Material is ShaderMaterial inkMaterial) inkMaterial.SetShaderParameter("tint_color", tint);
            if (iconOutline.Material is ShaderMaterial outlineMaterial) outlineMaterial.SetShaderParameter("tint_color", tint);
            icon.Show();
        }
        bool chinese = LocManager.Instance.Language == "zhs";
        for (int i = 0; i < encounters.Length; i++)
        {
            BossPreview boss = encounters[i];
            string floors = string.Join(chinese ? "、" : ", ", boss.Floors);
            string description = chinese
                ? $"本幕第 {floors} 层。\n{(boss.CanSkip ? "可走其他路线绕开。" : "从当前位置出发必经。")}"
                : $"Act floor{(boss.Floors.Length == 1 ? "" : "s")} {floors}.\n{(boss.CanSkip ? "An alternate route can skip this boss." : "Required from your current position.")}";
            var tip = new HoverTip(boss.Encounter.Title, description);
            state.Tips.Add((i == 0 ? ____bossIcon : state.Extra[i - 1], tip));
            vanillaTips?.Add(tip);
        }
#if STS2_PUBLIC_BETA
        if (____runState.GameMode == GameMode.Dread)
        {
            EncounterModel dominionBoss = ____runState.Act.SecondBossEncounter ?? ____runState.Act.BossEncounter;
            if (dominionBoss.GetDominion() is { } dominion)
            {
                var title = new LocString("ascension", "DREAD.title");
                title.Add("BossName", dominionBoss.Title);
                state.DominionTips.Add(new HoverTip(title, dominion.Description));
                state.DominionTips.AddRange(dominion.ExtraHoverTips);
            }
        }
#endif
        vanillaTips?.AddRange(state.DominionTips);
        if (state.HasFocus) ShowTooltipForFocus(__instance, state);
        return false;
    }

    private static void ShowTooltipForFocus(NTopBarBossIcon owner, Badges state) =>
        ShowTooltip(owner, state, NControllerManager.Instance?.IsUsingDirectionalNavigation == true
            ? null : owner.GetGlobalMousePosition());

    private static void ShowTooltip(NTopBarBossIcon owner, Badges state, Vector2? pointer)
    {
        if (state.Tips.Count == 0) return;
        int index = -1;
        if (pointer is { } position)
        {
            float nearest = float.PositiveInfinity;
            for (int i = 0; i < state.Tips.Count; i++)
            {
                Rect2 area = state.Tips[i].Icon.GetGlobalRect();
                if (!area.HasPoint(position)) continue;
                float distance = position.DistanceSquaredTo(area.GetCenter());
                if (distance >= nearest) continue;
                nearest = distance;
                index = i;
            }
        }
        if (state.ShownTip == index) return;
        IEnumerable<IHoverTip> tips = index < 0 ? state.Tips.Select(item => item.Tip) : [state.Tips[index].Tip];
        TextureRect anchor = state.Tips[Math.Max(0, index)].Icon;
        var shown = NHoverTipSet.CreateAndShow(owner, tips.Concat(state.DominionTips));
        if (shown is null) return;
        var below = new Vector2(anchor.GlobalPosition.X, owner.GlobalPosition.Y + owner.Size.Y + 20f);
        if (alignTipBelow is not null) alignTipBelow.Invoke(shown, [below]);
        else shown.GlobalPosition = below;
        state.ShownTip = index;
    }

    [HarmonyPatch(typeof(NTopBarBossIcon), "OnFocus")]
    private static class ShowBossTip
    {
        private static bool Prefix(NTopBarBossIcon __instance)
        {
            if (!badges.TryGetValue(__instance, out var state) || !state.Active) return true;
            state.HasFocus = true;
            ShowTooltipForFocus(__instance, state);
            return false;
        }
    }

    [HarmonyPatch(typeof(NTopBarBossIcon), "OnUnfocus")]
    private static class ClearBossTip
    {
        private static void Postfix(NTopBarBossIcon __instance)
        {
            if (!badges.TryGetValue(__instance, out var state)) return;
            state.HasFocus = false;
            state.ShownTip = null;
        }
    }

    private static void SetTexture(EncounterModel encounter, TextureRect icon, TextureRect outline)
    {
        string? iconPath = ImageHelper.GetRoomIconPath(MapPointType.Boss, RoomType.Boss, encounter.Id);
        string? outlinePath = ImageHelper.GetRoomIconOutlinePath(MapPointType.Boss, RoomType.Boss, encounter.Id);
        icon.Texture = iconPath is null ? null : PreloadManager.Cache.GetTexture2D(iconPath);
        outline.Texture = outlinePath is null ? null : PreloadManager.Cache.GetTexture2D(outlinePath);
    }

    private static BossPreview[] UpcomingBosses(IRunState state)
    {
        MapPoint start = state.CurrentMapPoint ?? state.Map.StartingMapPoint;
        var visited = new HashSet<MapPoint>();
        var pending = new Stack<MapPoint>();
        pending.Push(start);
        while (pending.TryPop(out var point))
            if (visited.Add(point))
                foreach (MapPoint child in point.Children) pending.Push(child);

        return visited.Where(point => point != state.CurrentMapPoint && point.PointType == MapPointType.Boss)
            .OrderBy(point => point.coord.row).ThenBy(point => point.coord.col)
            .Select(point => (Point: point, Encounter: Encounters.Boss(state, point)))
            .GroupBy(item => item.Encounter.Id).Take(3)
            .Select(group => new BossPreview(group.First().Encounter,
                group.Select(item => item.Point.coord.row + 1).Distinct().ToArray(),
                CanReachExitWithout(start, group.Select(item => item.Point).ToHashSet())))
            .ToArray();
    }

    private static bool CanReachExitWithout(MapPoint start, HashSet<MapPoint> blocked)
    {
        var pending = new Stack<MapPoint>();
        pending.Push(start);
        // The set starts with the avoided rooms and also tracks nodes already searched.
        while (pending.TryPop(out var point))
        {
            if (!blocked.Add(point)) continue;
            if (ExpandedMap.IsExit(point)) return true;
            foreach (MapPoint child in point.Children) pending.Push(child);
        }
        return false;
    }

    [HarmonyPatch(typeof(NTopBarBossIcon), "OnRoomEntered")]
    private static class RoomChanged
    {
        private static void Postfix(NTopBarBossIcon __instance, IRunState ____runState)
        {
            if (____runState.CurrentActIndex > 1 || !ExpandedMap.IsExpanded(____runState.Map) ||
                !Plugin.Supported(____runState)) return;
            __instance.RefreshBossIcon();
            SteamBranchCompatibility.UpdateTopBarNavigation(NRun.Instance?.GlobalUi.TopBar);
        }
    }

    [HarmonyPatch(typeof(NMapScreen), nameof(NMapScreen.SetMap))]
    private static class MapChanged
    {
        private static void Postfix(ActMap map)
        {
            var icon = NRun.Instance?.GlobalUi.TopBar.BossIcon;
            if (icon is not null && (ExpandedMap.IsExpanded(map) || badges.TryGetValue(icon, out _)))
                icon.RefreshBossIcon();
        }
    }
}

[HarmonyPatch(typeof(NNormalMapPoint), "UpdateIcon")]
internal static class SpecialIconsPatch
{
    private static ImageTexture? portalTexture;

    private static ImageTexture PortalTexture()
    {
        if (portalTexture is not null) return portalTexture;
        using var image = new Image();
        const string svg = """
            <svg xmlns="http://www.w3.org/2000/svg" width="56" height="56" viewBox="0 0 56 56">
              <path d="M10 28C10 12 33 7 43 20C54 36 30 49 20 37C13 29 22 19 30 22C39 25 34 34 28 31"
                    fill="none" stroke="#744aa1" stroke-width="5.5" stroke-linecap="round"/>
              <path d="M16 40C23 47 38 44 43 35" fill="none" stroke="#ae79dc" stroke-width="3" stroke-linecap="round"/>
            </svg>
            """;
        if (image.LoadSvgFromString(svg) != Error.Ok)
            throw new InvalidOperationException("Failed to load portal icon");
        return portalTexture = ImageTexture.CreateFromImage(image);
    }

    private static bool Prefix(NNormalMapPoint __instance, IRunState ____runState, TextureRect ____icon, TextureRect ____outline)
    {
        if (!ExpandedMap.IsExpanded(____runState.Map)) return true;
        MapPoint point = __instance.Point;
        if (point.PointType == MapPointType.Ancient)
        {
            AncientEventModel ancient = Encounters.SecondAncient(____runState, point);
            ____icon.ExpandMode = ____outline.ExpandMode = TextureRect.ExpandModeEnum.IgnoreSize;
            ____icon.StretchMode = ____outline.StretchMode = TextureRect.StretchModeEnum.KeepAspectCentered;
            ____icon.Texture = ancient.MapIcon;
            ____outline.Texture = ancient.MapIconOutline;
            __instance.TooltipText = ancient.Title.GetFormattedText();
            return false;
        }

        // A native boss node replaces this placeholder before the paths are drawn.
        if (point.PointType == MapPointType.Boss) return false;
        if (!ExpandedMap.IsExit(point)) return true;

        ____icon.Texture = null;
        ____outline.Visible = false;
        if (____icon.GetNodeOrNull<TextureRect>("FiveColumnIcon") is not null) return false;

        string tooltip = ____runState.CurrentActIndex == 2 ? "通关 / Finish run" : "单向传送门 / One-way portal";
        var portal = new TextureRect
        {
            Name = "FiveColumnIcon", Texture = PortalTexture(),
            ExpandMode = TextureRect.ExpandModeEnum.IgnoreSize,
            StretchMode = TextureRect.StretchModeEnum.KeepAspectCentered,
            MouseFilter = Control.MouseFilterEnum.Ignore
        };
        ____icon.AddChild(portal);
        portal.SetAnchorsAndOffsetsPreset(Control.LayoutPreset.FullRect);
        portal.PivotOffset = portal.Size * 0.5f;
        portal.Resized += () => portal.PivotOffset = portal.Size * 0.5f;
        portal.CreateTween().SetLoops().TweenProperty(portal, "rotation", Mathf.Tau, 4.5).From(0f);
        __instance.TooltipText = tooltip;
        return false;
    }
}

[HarmonyPatch(typeof(NMapScreen), "DrawPaths")]
internal static class AlignNodesPatch
{
    internal const float BossNudge = 12f;
    internal const float AncientScale = 0.90f;
    private const float MidActAncientScale = 1.85f;
    private const float OpeningY = 670f;
    private const float RowSpacingMultiplier = 0.83f;
    private const float ConsecutiveBossSpacingMultiplier = 1.30f;
    private static void Prefix(NMapScreen __instance, ref NMapPoint mapPointNode, MapPoint mapPoint,
        ActMap ____map, IRunState ____runState, Control ____points, Control ____mapContainer, NMapBg ____mapBgContainer,
        Dictionary<MapCoord, NMapPoint> ____mapPointDictionary)
    {
        if (!ExpandedMap.IsExpanded(____map) || mapPoint != ____map.GetAllMapPoints().First()) return;

        // All nodes have been attached, and the game has yet to draw any edges.
        foreach (MapPoint point in ____map.GetAllMapPoints().Where(p => p.PointType == MapPointType.Boss))
        {
            NMapPoint placeholder = ____mapPointDictionary[point.coord];
            var encounter = Encounters.Boss(____runState, point);
            var boss = SteamBranchCompatibility.CreateBossMapPoint(point, __instance, encounter, ____runState);
            ____points.AddChild(boss);
            boss.TooltipText = encounter.Title.GetFormattedText();
            ____mapPointDictionary[point.coord] = boss;
            ____points.RemoveChild(placeholder);
            placeholder.QueueFree();
        }

        // Use the game's spacing as a baseline, then leave more room for the landmark art and paths.
        bool earlyAct = ____runState.CurrentActIndex < 2;
        float spacing = 2325f * (earlyAct ? 1.40f : 1.30f) * RowSpacingMultiplier /
            ____runState.Act.GetNumberOfRooms(isMultiplayer: false);
        if (____runState.Act.HasSecondBoss) spacing *= 0.9f;
        var consecutiveBossRows = ____map.GetAllMapPoints().Where(parent => parent.PointType == MapPointType.Boss)
            .SelectMany(parent => parent.Children.Where(child => child.PointType == MapPointType.Boss &&
                child.coord.row == parent.coord.row + 1)).Select(child => child.coord.row).ToHashSet();
        var rowOffsets = new float[____map.GetRowCount()];
        for (int row = 1; row < rowOffsets.Length; row++)
            rowOffsets[row] = rowOffsets[row - 1] +
                spacing * (consecutiveBossRows.Contains(row) ? ConsecutiveBossSpacingMultiplier : 1f);
        // Ordinary room scenes paint their icon at the center of a small control, while
        // the game's path API takes that control's origin. Use the same inset for large art.
        Vector2 pointInset = ____mapPointDictionary.Values.OfType<NNormalMapPoint>().First().Size * 0.5f;
        var rowBounds = ____mapPointDictionary.Keys.GroupBy(c => c.row).ToDictionary(
            row => row.Key, row => (Left: row.Min(c => c.col), Right: row.Max(c => c.col)));
        int rightEdge = ____map.GetColumnCount() - 1;
        int centerColumn = rightEdge / 2;
        float step = (earlyAct ? 232f : 210f) * 4f / rightEdge;
        var bossWidths = new Dictionary<NBossMapPoint, float>();
        foreach (var (coord, node) in ____mapPointDictionary)
        {
            // Position is relative to the parent and already includes the Control anchor.
            var anchor = node.Position - new Vector2(node.GetOffset(Side.Left), node.GetOffset(Side.Top));
            var (left, right) = rowBounds[coord.row];
            // Translate each row as a unit, retaining a small visual bias toward its original column.
            // Keep the opening and its first branches aligned with the original column centres.
            float midpoint = coord.row <= 1 ? centerColumn : (left + right) * 0.5f;
            float columnOffset = (midpoint - centerColumn) * 0.15f;
            float x = -pointInset.X + step * (coord.col - midpoint + columnOffset);
            var center = anchor + new Vector2(x, OpeningY - rowOffsets[coord.row]);
            if (node is NBossMapPoint or NAncientMapPoint)
            {
                node.PivotOffset = node.Size * 0.5f;
                float scale = node is NBossMapPoint ? Math.Min(0.64f, spacing / 280f) : AncientScale;
                node.Scale = new Vector2(scale, scale);
            }
            else if (node.Point.PointType == MapPointType.Ancient)
            {
                // Mid-act Ancients are drawn by the normal room scene.
                node.PivotOffset = node.Size * 0.5f;
                node.Scale = Vector2.One * MidActAncientScale;
            }
            node.Position = node is NNormalMapPoint ? center : center + pointInset - node.Size * 0.5f;
            if (node is NBossMapPoint boss)
            {
                boss.Position += Vector2.Right * BossNudge;
                bossWidths.Add(boss, CenterBossVisual(boss));
            }
        }
        foreach (var row in bossWidths.Keys.GroupBy(boss => boss.Point.coord.row))
        {
            var pair = row.OrderBy(boss => boss.Point.coord.col).ToArray();
            if (pair.Length != 2) continue;
            var left = pair[0];
            var right = pair[1];
            float distance = right.Position.X + right.Size.X * 0.5f - left.Position.X - left.Size.X * 0.5f;
            float minimum = Math.Max(248f, (bossWidths[left] + bossWidths[right]) * 0.5f + 32f);
            Vector2 offset = Vector2.Right * (Math.Max(0f, minimum - distance) * 0.5f);
            left.Position -= offset;
            right.Position += offset;
        }
        MapPoint exit = ____map.BossMapPoint.Children.Single(ExpandedMap.IsExit);
        NMapPoint portal = ____mapPointDictionary[exit.coord];
        MapViewport.Set(__instance, ____mapContainer, portal, rowOffsets, pointInset);
        MapPaperPatch.ExtendTo(____mapBgContainer, portal);
        mapPointNode = ____mapPointDictionary[mapPoint.coord];
    }

    private static void Postfix(MapPoint mapPoint, ActMap ____map,
        Dictionary<MapCoord, NMapPoint> ____mapPointDictionary,
        Dictionary<(MapCoord, MapCoord), IReadOnlyList<TextureRect>> ____paths)
    {
        if (!ExpandedMap.IsExpanded(____map) || mapPoint != ____map.StartingMapPoint) return;
        NMapPoint start = ____mapPointDictionary[mapPoint.coord];
        float centerX = (start.GetGlobalTransform() * (start.Size * 0.5f)).X;
        foreach (MapPoint child in mapPoint.Children)
        {
            if (child.coord.col != mapPoint.coord.col ||
                !____paths.TryGetValue((mapPoint.coord, child.coord), out var dots)) continue;
            foreach (TextureRect dot in dots)
            {
                Vector2 center = dot.GetGlobalTransform() * (dot.Size * 0.5f);
                dot.Position += InParentSpace(dot, new Vector2(centerX - center.X, 0f));
            }
        }
    }

    private static float CenterBossVisual(NBossMapPoint boss)
    {
        Vector2 target = boss.GetGlobalTransform() * (boss.Size * 0.5f);
        Node2D spine = boss.GetNode<Node2D>("%SpineSprite");
        if (spine.Visible)
        {
            Rect2? bounds = new MegaSprite(spine).GetSkeleton()?.GetBounds();
            if (bounds is { } art && art.HasArea())
            {
                Vector2 center = spine.GetGlobalTransform() * art.GetCenter();
                spine.Position += InParentSpace(spine, target - center);
                return GetWidthInMap(boss, spine, art.Size.X);
            }
            return boss.Size.X * boss.Scale.X;
        }

        var image = boss.GetNode<TextureRect>("%PlaceholderImage");
        var outline = boss.GetNode<TextureRect>("%PlaceholderOutline");
        var inkBounds = new Rect2(Vector2.Zero, image.Size);
        using Image? pixels = image.Texture?.GetImage();
        if (pixels is not null && (!pixels.IsCompressed() || pixels.Decompress() == Error.Ok))
        {
            Rect2I ink = pixels.GetUsedRect();
            if (ink.HasArea())
            {
                Vector2 pixelToControl = image.Size / (Vector2)pixels.GetSize();
                inkBounds = new Rect2((Vector2)ink.Position * pixelToControl, (Vector2)ink.Size * pixelToControl);
            }
        }
        Vector2 delta = target - image.GetGlobalTransform() * inkBounds.GetCenter();
        image.Position += InParentSpace(image, delta);
        outline.Position += InParentSpace(outline, delta);
        return GetWidthInMap(boss, image, inkBounds.Size.X);
    }

    private static float GetWidthInMap(NBossMapPoint boss, CanvasItem art, float width)
    {
        Transform2D transform = art.GetGlobalTransform();
        return Math.Abs(InParentSpace(boss, transform * new Vector2(width, 0f) - transform.Origin).X);
    }

    private static Vector2 InParentSpace(CanvasItem item, Vector2 delta)
    {
        Transform2D inverse = item.GetParent<CanvasItem>().GetGlobalTransform().AffineInverse();
        return inverse * delta - inverse.Origin;
    }
}

[HarmonyPatch(typeof(NMapCircleVfx), nameof(NMapCircleVfx._Ready))]
internal static class AncientVisitedCirclePatch
{
    private static void Postfix(IRunState ____runState, MapCoord ____mapCoord, TextureRect ____image)
    {
        ActMap map = ____runState.Map;
        if (!ExpandedMap.IsExpanded(map) || ____mapCoord == map.StartingMapPoint.coord ||
            map.GetPoint(____mapCoord)?.PointType != MapPointType.Ancient) return;

        // Scale the artwork independently of the room icon and the circle's entrance tween.
        ____image.PivotOffset = ____image.Size * 0.5f;
        ____image.Scale *= 0.65f;
    }
}

[HarmonyPatch(typeof(NAncientMapPoint), nameof(NAncientMapPoint._Process))]
internal static class AncientMapPulseScalePatch
{
    private static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions)
    {
        var one = AccessTools.PropertyGetter(typeof(Vector2), nameof(Vector2.One));
        var baseScale = AccessTools.DeclaredMethod(typeof(AncientMapPulseScalePatch), nameof(GetBaseScale));
        foreach (CodeInstruction instruction in instructions)
        {
            if (instruction.Calls(one)) instruction.operand = baseScale;
            yield return instruction;
        }
    }

    private static Vector2 GetBaseScale() => ExpandedMap.IsExpanded(RunManager.Instance?.DebugOnlyGetState()?.Map)
        ? Vector2.One * AlignNodesPatch.AncientScale : Vector2.One;
}

internal sealed record MapViewport(float[] RowOffsets, Vector2 PointInset, Control Container, NMapPoint Portal)
{
    private static readonly ConditionalWeakTable<NMapScreen, MapViewport> views = new();

    internal static bool TryGet(NMapScreen screen, out MapViewport? viewport) => views.TryGetValue(screen, out viewport);
    internal static void Clear(NMapScreen screen) => views.Remove(screen);

    internal static void Set(NMapScreen screen, Control container, NMapPoint top, float[] rowOffsets, Vector2 pointInset)
    {
        views.Remove(screen);
        views.Add(screen, new MapViewport(rowOffsets, pointInset, container, top));
    }

    internal float GetUpperScroll(NMapScreen screen)
    {
        Transform2D screenSpace = screen.GetGlobalTransformWithCanvas().AffineInverse();
        Transform2D portalSpace = screenSpace * Portal.GetGlobalTransformWithCanvas();
        float portalCenter = (portalSpace * (Portal.Size * 0.5f)).Y;
        float margin = 158f;
        if (NRun.Instance?.GlobalUi.RelicInventory is { } inventory && inventory.IsVisibleInTree())
        {
            // The original flow container reports its wrapped height after layout, in its parent's space.
            var inventoryParent = screenSpace * inventory.GetParent<CanvasItem>().GetGlobalTransformWithCanvas();
            float relicBottom = (inventoryParent * inventory.GetBottomOfInventory()).Y;
            float portalHalfHeight = Math.Abs(portalCenter - portalSpace.Origin.Y);
            margin = Math.Max(margin, relicBottom + portalHalfHeight + 16f);
        }
        return Math.Max(Container.Position.Y + (margin - portalCenter) / YPerScrollUnit(screenSpace), -600f);
    }

    internal float GetCenteredScroll(NMapScreen screen, NMapPoint point)
    {
        Transform2D screenSpace = screen.GetGlobalTransformWithCanvas().AffineInverse();
        Transform2D pointSpace = screenSpace * point.GetGlobalTransformWithCanvas();
        float pointY = (pointSpace * (point.Size * 0.5f)).Y;
        float target = Container.Position.Y + (screen.Size.Y * 0.5f - pointY) / YPerScrollUnit(screenSpace);
        return Math.Clamp(target, -600f, GetUpperScroll(screen));
    }

    private float YPerScrollUnit(Transform2D screenSpace)
    {
        Transform2D parent = screenSpace * Container.GetParent<Control>().GetGlobalTransformWithCanvas();
        return (parent * Vector2.Down - parent.Origin).Y;
    }
}

[HarmonyPatch(typeof(NMapScreen), "GetLineEndpoint")]
internal static class LargeNodeEndpointPatch
{
    private static void Postfix(NMapScreen __instance, NMapPoint point, ActMap ____map, ref Vector2 __result)
    {
        if (ExpandedMap.IsExpanded(____map) && (point is NBossMapPoint or NAncientMapPoint) &&
            MapViewport.TryGet(__instance, out var viewport))
        {
            __result -= viewport!.PointInset;
            if (point is NBossMapPoint) __result.X -= AlignNodesPatch.BossNudge;
        }
    }
}

[HarmonyPatch(typeof(NMapBg), SteamBranchCompatibility.ResizeMapBackgroundMethod)]
internal static class MapPaperPatch
{
    private const float PortalTopMargin = 240f;
    private sealed record Paper(Vector2 Scale, Vector2 Pivot, NMapPoint Portal);

    private static readonly ConditionalWeakTable<NMapBg, Paper> papers = new();
    private static readonly MethodInfo resize = AccessTools.Method(typeof(NMapBg), SteamBranchCompatibility.ResizeMapBackgroundMethod);

    internal static void ExtendTo(NMapBg background, NMapPoint portal)
    {
        papers.Add(background, new Paper(background.Scale, background.PivotOffset, portal));
        resize.Invoke(background, null);
    }

    [HarmonyPatch(typeof(NMapBg), nameof(NMapBg._Ready))]
    private static class RefreshAfterLayout
    {
        private static void Postfix(NMapBg __instance) => __instance.Resized += () =>
        {
            // Opening the map assigns the current act's paper textures and can change the container height.
            if (papers.TryGetValue(__instance, out _)) resize.Invoke(__instance, null);
        };
    }

    internal static void Reset(NMapBg background, NMapDrawings drawings)
    {
        if (!papers.TryGetValue(background, out var paper)) return;
        papers.Remove(background);
        MapDrawingSurfacePatch.SetPadding(drawings, 0);
        background.Scale = paper.Scale;
        background.PivotOffset = paper.Pivot;
        resize.Invoke(background, null);
    }

    private static void Postfix(NMapBg __instance, NMapDrawings ____drawings)
    {
        if (!papers.TryGetValue(__instance, out var paper)) return;
        var parentSpace = __instance.GetParent<Control>().GetGlobalTransform().AffineInverse();
        float portalY = (parentSpace * (paper.Portal.GetGlobalTransform() * (paper.Portal.Size * 0.5f))).Y;
        float extraHeight = Math.Max(0f, __instance.Position.Y - portalY + PortalTopMargin);
        float height = __instance.Size.Y;
        if (height <= 0f) return;

        // Scale the original paper as one surface, anchored at its lower edge.
        __instance.PivotOffset = new Vector2(paper.Pivot.X, height);
        __instance.Scale = new Vector2(paper.Scale.X, paper.Scale.Y + extraHeight / height);
        ____drawings.RepositionBasedOnBackground(__instance);
        var drawingsSpace = ____drawings.GetGlobalTransform().AffineInverse();
        float top = (drawingsSpace * __instance.GetGlobalTransform().Origin).Y;
        MapDrawingSurfacePatch.SetPadding(____drawings, Math.Max(0, (int)Math.Ceiling(-top / 2f)));
    }
}

[HarmonyPatch(typeof(NMapDrawings), "GetDrawingStateForPlayer")]
internal static class MapDrawingSurfacePatch
{
    private sealed class Padding { public int Pixels; }
    private sealed class Surface(SubViewport viewport, TextureRect texture)
    {
        public readonly Vector2I Size = viewport.Size;
        public readonly Transform2D Canvas = viewport.CanvasTransform;
        public readonly Vector2 TextureSize = texture.Size;
        public readonly Vector2 TexturePosition = texture.Position;
        public readonly TextureRect.ExpandModeEnum ExpandMode = texture.ExpandMode;
        public readonly TextureRect.StretchModeEnum StretchMode = texture.StretchMode;
        public int Padding;
    }

    private static readonly ConditionalWeakTable<NMapDrawings, Padding> padding = new();
    private static readonly ConditionalWeakTable<SubViewport, Surface> surfaces = new();

    internal static void SetPadding(NMapDrawings drawings, int pixels)
    {
        if (drawings is null) return;
        padding.GetOrCreateValue(drawings).Pixels = pixels;
        Apply(drawings, pixels);
    }

    private static void Postfix(NMapDrawings __instance)
    {
        if (padding.TryGetValue(__instance, out var value) && value.Pixels > 0)
            Apply(__instance, value.Pixels);
    }

    private static void Apply(NMapDrawings drawings, int pixels)
    {
        foreach (Control layer in drawings.GetChildren().OfType<Control>())
        {
            var viewport = layer.GetNodeOrNull<SubViewport>("DrawViewport");
            var texture = layer.GetNodeOrNull<TextureRect>("DrawViewportTextureRect");
            if (viewport is null || texture is null) continue;
            var surface = surfaces.GetValue(viewport, _ => new Surface(viewport, texture));
            if (surface.Padding == pixels) continue;

            // The game stores strokes at half resolution. Move only the rendering origin so
            // existing points, eraser strokes and normalized save data use their original coordinates.
            surface.Padding = pixels;
            var canvas = surface.Canvas;
            canvas.Origin += Vector2.Down * pixels;
            viewport.Size = surface.Size + new Vector2I(0, pixels);
            viewport.CanvasTransform = canvas;
            texture.ExpandMode = pixels == 0 ? surface.ExpandMode : TextureRect.ExpandModeEnum.IgnoreSize;
            texture.StretchMode = pixels == 0 ? surface.StretchMode : TextureRect.StretchModeEnum.Scale;
            texture.Position = surface.TexturePosition - Vector2.Down * (pixels * 2f);
            texture.Size = surface.TextureSize + Vector2.Down * (pixels * 2f);
        }
    }
}

[HarmonyPatch(typeof(NMapScreen), nameof(NMapScreen.SetMap))]
internal static class ClearMapViewportPatch
{
    private static void Prefix(NMapScreen __instance, NMapBg ____mapBgContainer)
    {
        MapViewport.Clear(__instance);
        MapPaperPatch.Reset(____mapBgContainer, __instance.Drawings);
    }
}

[HarmonyPatch(typeof(NMapMarker), nameof(NMapMarker.SetMapPoint))]
internal static class LargeNodeMarkerPatch
{
    private static void Prefix(NMapMarker __instance, NMapPoint node, ref Vector2 ____posOffset, out Vector2 __state)
    {
        __state = ____posOffset;
        if ((node is not NBossMapPoint && node.Point.PointType != MapPointType.Ancient) ||
            !ExpandedMap.IsExpanded(RunManager.Instance.DebugOnlyGetState()?.Map)) return;
        float iconHalfHeight = node.Size.X * node.Scale.Y * 0.42f;
        ____posOffset.Y = node.Size.Y * 0.5f - iconHalfHeight - __instance.Size.Y - 3f;
    }

    private static void Postfix(ref Vector2 ____posOffset, Vector2 __state) => ____posOffset = __state;
}

[HarmonyPatch(typeof(NMapScreen), "UpdateScrollPosition")]
internal static class TopScrollPatch
{
    private static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions)
    {
        MethodInfo upperLimit = AccessTools.Method(typeof(TopScrollPatch), nameof(GetUpperLimit));
        foreach (CodeInstruction instruction in instructions)
        {
            if (instruction.opcode == OpCodes.Ldc_R4 && instruction.operand is 1800f)
            {
                yield return new CodeInstruction(OpCodes.Ldarg_0).MoveLabelsFrom(instruction);
                yield return new CodeInstruction(OpCodes.Call, upperLimit);
            }
            else yield return instruction;
        }
    }

    private static float GetUpperLimit(NMapScreen screen) =>
        MapViewport.TryGet(screen, out var viewport) ? viewport!.GetUpperScroll(screen) : 1800f;
}

[HarmonyPatch(typeof(NMapScreen), nameof(NMapScreen.Open))]
internal static class RecenterMapPatch
{
    private static void Prefix(NMapScreen __instance, out bool __state) => __state = __instance.IsOpen;

    private static void Postfix(NMapScreen __instance, bool __state, ActMap ____map, IRunState ____runState,
        Control ____mapContainer, ref Vector2 ____targetDragPos)
    {
        if (__state || !ExpandedMap.IsExpanded(____map) || ____runState.CurrentMapCoord is not { row: > 0 } coord ||
            !MapViewport.TryGet(__instance, out var viewport)) return;
        float upper = viewport!.GetUpperScroll(__instance);
        float y = coord == ____map.BossMapPoint.coord ? upper : Math.Min(-600f + viewport.RowOffsets[coord.row], upper);
        ____targetDragPos = ____mapContainer.Position = new Vector2(0f, y);
    }
}

[HarmonyPatch(typeof(NMapScreen), "RecalculateTravelability")]
internal static class TopExitTravelPatch
{
    private static void Postfix(ActMap ____map, IRunState ____runState, Dictionary<MapCoord, NMapPoint> ____mapPointDictionary)
    {
        if (!ExpandedMap.IsExpanded(____map) || ____runState.CurrentMapPoint is not { } current ||
            current != ____map.BossMapPoint) return;
        ____mapPointDictionary[current.coord].State = MapPointState.Traveled;
        foreach (MapPoint child in current.Children)
            ____mapPointDictionary[child.coord].State = MapPointState.Travelable;
    }
}

[HarmonyPatch(typeof(Neow), "GenerateInitialOptions")]
internal static class NeowChoicePatch
{
    private sealed class Picking
    {
        public bool FirstPickInProgress;
        public bool FirstPickMade;
        public Task? FirstChoiceTask;
    }
    private static readonly ConditionalWeakTable<Neow, Picking> picking = new();
    private static readonly FieldInfo callback = AccessTools.Field(typeof(EventOption), "<OnChosen>k__BackingField");
    private static readonly MethodInfo setState = AccessTools.Method(typeof(EventModel), "SetEventState");

    private static bool Enabled(Neow neow) => neow.Owner is { } owner && EnabledForRun(owner.RunState);

    private static int PositiveCount(Neow neow) => Enabled(neow) ? 4 : 2;

    private static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions)
    {
        var code = instructions.ToList();
        int index = code.FindIndex(i => i.operand is MethodInfo m && m.DeclaringType == typeof(Enumerable) && m.Name == nameof(Enumerable.Take));
        if (index < 1 || code[index - 1].opcode != OpCodes.Ldc_I4_2)
            throw new InvalidOperationException("Neow candidate count moved");
        code[index - 1].opcode = OpCodes.Ldarg_0;
        code.Insert(index, new CodeInstruction(OpCodes.Call, AccessTools.Method(typeof(NeowChoicePatch), nameof(PositiveCount))));
        return code;
    }

    private static void Postfix(Neow __instance, IReadOnlyList<EventOption> __result)
    {
        if (!Enabled(__instance) || __result.Count != 5) return;
        Picking state = picking.GetOrCreateValue(__instance);
        foreach (EventOption option in __result)
        {
            var original = (Func<Task>)callback.GetValue(option)!;
            callback.SetValue(option, (Func<Task>)(async () =>
            {
                if (state.FirstPickMade) { await original(); return; }
                state.FirstPickInProgress = true;
                try { await original(); }
                finally { state.FirstPickInProgress = false; }
                state.FirstPickMade = true;
                EventOption[] remaining = __result.Where(candidate => candidate != option &&
                    candidate.Relic?.IsAllowedAtNeow(__instance.Owner!) != false).ToArray();
                setState.Invoke(__instance, [__instance.InitialDescription, remaining]);
            }));
        }
    }

    internal static bool AllowFinish(EventModel model) =>
        model is not Neow neow || !picking.TryGetValue(neow, out Picking? state) || !state.FirstPickInProgress;

    [HarmonyPatch(typeof(EventSynchronizer), "ChooseOptionForEvent")]
    private static class OrderNetworkChoices
    {
        private static readonly MethodInfo choose = AccessTools.Method(typeof(EventSynchronizer), "ChooseOptionForEvent");

        private static bool Prefix(EventSynchronizer __instance, Player player, int optionIndex,
            List<Task> ____pendingOptionTasks, out Picking? __state)
        {
            __state = null;
            if (player.RunState.Players.Count == 1 || __instance.GetEventForPlayer(player) is not Neow neow ||
                !picking.TryGetValue(neow, out Picking? state))
                return true;
            if (state.FirstChoiceTask is null)
            {
                __state = state;
                return true;
            }
            if (state.FirstChoiceTask.IsCompleted) return true;

            // The second index refers to the reduced list shown after the first reward resolves.
            ____pendingOptionTasks.Add(TaskHelper.RunSafely(AfterFirstChoice(__instance, player, neow,
                optionIndex, state, state.FirstChoiceTask, ____pendingOptionTasks)));
            return false;
        }

        private static void Postfix(Picking? __state, List<Task> ____pendingOptionTasks)
        {
            if (__state is not null) __state.FirstChoiceTask = ____pendingOptionTasks[^1];
        }

        private static async Task AfterFirstChoice(EventSynchronizer synchronizer, Player player, Neow neow,
            int optionIndex, Picking state, Task firstChoice, List<Task> pendingTasks)
        {
            await firstChoice;
            if (RunManager.Instance.EventSynchronizer != synchronizer || synchronizer.GetEventForPlayer(player) != neow ||
                neow.IsFinished || !state.FirstPickMade)
                return;

            int previousCount = pendingTasks.Count;
            choose.Invoke(synchronizer, [player, optionIndex]);
            if (pendingTasks.Count > previousCount) await pendingTasks[^1];
        }
    }

    [HarmonyPatch(typeof(RewardsSetSynchronizer), "CompleteRewardsSetIfNecessary")]
    private static class CompleteBufferedRewards
    {
        private static readonly FieldInfo rewards = AccessTools.Field(
            AccessTools.Inner(typeof(RewardsSetSynchronizer), "RewardsSetState"), "set");

        private static bool Prefix(RewardsSetSynchronizer __instance, object setState)
        {
            if (RunManager.Instance.DebugOnlyGetState() is not
                { CurrentRoom: EventRoom { CanonicalEvent: Neow }, Players.Count: > 1 } run ||
                !EnabledForRun(run))
                return true;

            // Applying a buffered selection can complete the set before BeginRewardsSet's final check.
            return !__instance.IsRewardsSetCompleted((RewardsSet)rewards.GetValue(setState)!);
        }
    }

    private static bool EnabledForRun(IRunState run) => Plugin.Supported(run) &&
        Configuration.ForRun(run).EnableNeowTwoPicks && run.Modifiers.Count == 0;
}

[HarmonyPatch(typeof(EventModel), "SetEventFinished")]
internal static class NeowFinishPatch
{
    private static bool Prefix(EventModel __instance) => NeowChoicePatch.AllowFinish(__instance);
}





















