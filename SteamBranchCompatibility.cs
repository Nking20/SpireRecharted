using HarmonyLib;
using MegaCrit.sts2.Core.Nodes.TopBar;
using MegaCrit.Sts2.Core.HoverTips;
using MegaCrit.Sts2.Core.Map;
using MegaCrit.Sts2.Core.Models;
using MegaCrit.Sts2.Core.Nodes.CommonUi;
using MegaCrit.Sts2.Core.Nodes.Screens.Map;
using MegaCrit.Sts2.Core.Runs;
#if !STS2_PUBLIC_BETA
using System.Reflection.Emit;
using System.Runtime.CompilerServices;
#endif

namespace SpireRecharted;

internal static class SteamBranchCompatibility
{
    internal static bool MatchesCurrentGame =>
        AccessTools.Method(typeof(NMapBg), ResizeMapBackgroundMethod) is not null;

#if STS2_PUBLIC_BETA
    internal const string Branch = "public-beta";
    internal const string ResizeMapBackgroundMethod = "OnViewportChange";

    internal static bool SupportsMode(GameMode mode) => mode != GameMode.Blitz;
    internal static bool IsDread(GameMode mode) => mode == GameMode.Dread;
    internal static IReadOnlyList<MapCoord>? VisitedMapCoords(IRunState state) => state.VisitedMapCoords;
    internal static void UpdateTopBarNavigation(NTopBar? topBar) => topBar?.UpdateNavigation();
    private static readonly AccessTools.FieldRef<NTopBarBossIcon, List<IHoverTip>> vanillaBossTips =
        AccessTools.FieldRefAccess<NTopBarBossIcon, List<IHoverTip>>("_hoverTips");
    internal static List<IHoverTip>? TopBarBossHoverTips(NTopBarBossIcon icon) => vanillaBossTips(icon);

    internal static NBossMapPoint CreateBossMapPoint(MapPoint point, NMapScreen screen, EncounterModel encounter, IRunState state) =>
        NBossMapPoint.Create(point, screen, encounter, state);
#else
    internal const string Branch = "main";
    internal const string ResizeMapBackgroundMethod = "OnWindowChange";

    internal static bool SupportsMode(GameMode mode) => true;
    internal static bool IsDread(GameMode mode) => false;
    internal static IReadOnlyList<MapCoord>? VisitedMapCoords(IRunState state) => (state as RunState)?.VisitedMapCoords;
    internal static void UpdateTopBarNavigation(NTopBar? topBar) => topBar?.Call(NTopBar.MethodName.UpdateNavigation);
    internal static List<IHoverTip>? TopBarBossHoverTips(NTopBarBossIcon icon) => null;

    private static readonly ConditionalWeakTable<NBossMapPoint, EncounterModel> encounters = new();

    internal static NBossMapPoint CreateBossMapPoint(MapPoint point, NMapScreen screen, EncounterModel encounter, IRunState state)
    {
        var node = NBossMapPoint.Create(point, screen, state);
        encounters.Add(node, encounter);
        return node;
    }

    [HarmonyPatch(typeof(NBossMapPoint), nameof(NBossMapPoint._Ready))]
    private static class MainBossMapArt
    {
        private static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions)
        {
            var first = AccessTools.PropertyGetter(typeof(ActModel), nameof(ActModel.BossEncounter));
            var second = AccessTools.PropertyGetter(typeof(ActModel), nameof(ActModel.SecondBossEncounter));
            var select = AccessTools.Method(typeof(MainBossMapArt), nameof(SelectEncounter));
            int replacements = 0;
            foreach (var instruction in instructions)
            {
                bool primary = instruction.Calls(first);
                bool secondary = instruction.Calls(second);
                if (primary || secondary)
                {
                    // The original act stays on the stack. Pass the map node to resolve expanded bosses.
                    var loadNode = new CodeInstruction(OpCodes.Ldarg_0);
                    instruction.MoveLabelsTo(loadNode);
                    yield return loadNode;
                    yield return new CodeInstruction(secondary ? OpCodes.Ldc_I4_1 : OpCodes.Ldc_I4_0);
                    instruction.opcode = OpCodes.Call;
                    instruction.operand = select;
                    replacements++;
                }
                yield return instruction;
            }
            if (replacements != 2) throw new InvalidOperationException("Unexpected main-branch boss map point initialization.");
        }

        private static EncounterModel? SelectEncounter(ActModel act, NBossMapPoint node, bool second) =>
            encounters.TryGetValue(node, out var encounter) ? encounter :
            second ? act.SecondBossEncounter : act.BossEncounter;
    }
#endif
}
