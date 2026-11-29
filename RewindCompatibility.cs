using HarmonyLib;
using MegaCrit.Sts2.Core.Logging;
using MegaCrit.Sts2.Core.Rooms;
using MegaCrit.Sts2.Core.Runs;
using MegaCrit.Sts2.Core.Saves.Managers;

namespace SpireRecharted;

internal static class RewindCompatibility
{
    private static void LogCheckpoint(string action, AbstractRoom? room)
    {
        if (!Configuration.Current.LogCheckpoints || RunManager.Instance.DebugOnlyGetState() is not { } state ||
            !Plugin.Supported(state))
            return;
        Log.Info($"[SpireRecharted] Checkpoint {action}: act={state.CurrentActIndex + 1}, localFloor={state.ActFloor}, " +
            $"totalFloor={state.TotalFloor}, coord={state.CurrentMapCoord}, point={state.CurrentMapPoint?.PointType}, " +
            $"room={room?.RoomType}, expanded={ExpandedMap.IsExpanded(state.Map)}, visited={state.VisitedMapCoords.Count}");
    }

    [HarmonyPatch(typeof(RunSaveManager), nameof(RunSaveManager.SaveRun), typeof(AbstractRoom))]
    private static class SaveDiagnostic
    {
        private static void Prefix(AbstractRoom? preFinishedRoom) => LogCheckpoint("save", preFinishedRoom);
    }

    [HarmonyPatch(typeof(RunManager), nameof(RunManager.LoadIntoLatestMapCoord))]
    private static class RestoreDiagnostic
    {
        private static void Prefix(AbstractRoom? preFinishedRoom) => LogCheckpoint("restore", preFinishedRoom);
    }
}
