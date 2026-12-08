using HarmonyLib;
using MegaCrit.Sts2.Core.Models;
using MegaCrit.Sts2.Core.Multiplayer.Game;
using MegaCrit.Sts2.Core.Runs;

namespace SpireRecharted;

[HarmonyPatch(typeof(TreasureRoomRelicSynchronizer), nameof(TreasureRoomRelicSynchronizer.BeginRelicPicking))]
internal static class EffectiveTreasure
{
    [HarmonyPostfix]
    private static void SeparateFallbackRelics(List<RelicModel>? ____currentRelics)
    {
        if (____currentRelics is null || RunManager.Instance.DebugOnlyGetState() is not { Players.Count: > 1 } run ||
            !Plugin.Supported(run)) return;
        // The main branch resolves holder animations by model identity.
        var seen = new HashSet<RelicModel>(ReferenceEqualityComparer.Instance);
        for (int index = 0; index < ____currentRelics.Count; index++)
            if (!seen.Add(____currentRelics[index]))
                ____currentRelics[index] = ____currentRelics[index].ToMutable();
    }
}
