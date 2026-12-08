using System.Reflection;
using System.Runtime.CompilerServices;
using Godot;
using HarmonyLib;
using MegaCrit.Sts2.Core.Logging;
using MegaCrit.Sts2.Core.Map;
using MegaCrit.Sts2.Core.Nodes.Screens.Map;
using MegaCrit.Sts2.Core.Rooms;
using MegaCrit.Sts2.Core.Runs;
using MegaCrit.Sts2.Core.Saves.Managers;

namespace SpireRecharted;

internal static class RewindCompatibility
{
    private sealed record OverlayFields(FieldInfo Instance, FieldInfo PreviewPoint, FieldInfo DesiredScrollY,
        MethodInfo CanPan, Func<float> PanSpeed);

    private sealed class Pan(float y) { internal float Y = y; }

    private static OverlayFields? overlayFields;
    private static readonly ConditionalWeakTable<NMapScreen, Pan> pans = new();

    internal static void PatchAutoPan(Harmony harmony)
    {
        var overlay = AccessTools.TypeByName("Rewind.Scripts.MapCheckpointOverlay");
        if (overlay is null) return;
        if (AccessTools.DeclaredField(overlay, "_instance") is not { IsStatic: true } instance ||
            AccessTools.DeclaredField(overlay, "_previewPoint") is not { } preview || preview.FieldType != typeof(NMapPoint) ||
            AccessTools.DeclaredField(overlay, "_desiredMapScrollY") is not { } desired || desired.FieldType != typeof(float?) ||
            AccessTools.DeclaredMethod(overlay, "CanUseExpandedHistoryAutoPan", Type.EmptyTypes) is not { } canPan ||
            AccessTools.PropertyGetter(overlay, "AutoPanSpeed") is not { IsStatic: true } speed)
            return;

        try
        {
            overlayFields = new(instance, preview, desired, canPan, AccessTools.MethodDelegate<Func<float>>(speed));
            var update = AccessTools.DeclaredMethod(typeof(NMapScreen), "UpdateScrollPosition");
            harmony.Patch(update, prefix: new HarmonyMethod(
                AccessTools.DeclaredMethod(typeof(RewindCompatibility), nameof(ApplyExpandedPanTarget))));
        }
        catch (Exception error)
        {
            overlayFields = null;
            Log.Warn($"[SpireRecharted] Could not adapt Rewind map auto-pan: {error.GetBaseException().Message}");
        }
    }

    private static void ApplyExpandedPanTarget(NMapScreen __instance, double __0, bool ____isDragging,
        Tween? ____actAnimTween, IRunState ____runState, Dictionary<MapCoord, NMapPoint> ____mapPointDictionary,
        ref Vector2 ____targetDragPos)
    {
        if (overlayFields is not { } fields || !__instance.IsOpen ||
            !MapViewport.TryGet(__instance, out var viewport) || fields.Instance.GetValue(null) is not GodotObject overlay ||
            !GodotObject.IsInstanceValid(overlay))
        {
            pans.Remove(__instance);
            return;
        }

        var preview = fields.PreviewPoint.GetValue(overlay) as NMapPoint;
        pans.TryGetValue(__instance, out var pan);
        if (preview is null && pan is null) return;
        if (____isDragging || ____actAnimTween?.IsRunning() == true || fields.CanPan.Invoke(overlay, null) is not true)
        {
            pans.Remove(__instance);
            return;
        }

        NMapPoint? point = preview;
        if (point is null && ____runState.CurrentMapCoord is { } coord)
            ____mapPointDictionary.TryGetValue(coord, out point);
        if (!GodotObject.IsInstanceValid(point) ||
            !____mapPointDictionary.TryGetValue(point!.Point.coord, out var active) || active != point)
        {
            pans.Remove(__instance);
            return;
        }

        // Use the drawn node on either Steam branch, and keep the animation independent of Rewind's vanilla clamp.
        float target = viewport!.GetCenteredScroll(__instance, point);
        pan ??= pans.GetValue(__instance, _ => new Pan(viewport.Container.Position.Y));
        pan.Y = Mathf.Lerp(pan.Y, target, Mathf.Clamp((float)__0 * fields.PanSpeed(), 0f, 1f));
        if (Math.Abs(target - pan.Y) < 0.5f) pan.Y = target;
        ____targetDragPos.Y = pan.Y;
        if (preview is null && pan.Y == target)
        {
            fields.DesiredScrollY.SetValue(overlay, null);
            pans.Remove(__instance);
        }
    }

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
