using System.Reflection;
using System.Reflection.Emit;
using Godot;
using HarmonyLib;
using MegaCrit.Sts2.Core.Combat;
using MegaCrit.Sts2.Core.Commands;
using MegaCrit.Sts2.Core.Entities.Creatures;
using MegaCrit.Sts2.Core.Models;
using MegaCrit.Sts2.Core.Models.Monsters;
using MegaCrit.Sts2.Core.Models.Events;
using MegaCrit.Sts2.Core.Models.Powers;
using MegaCrit.Sts2.Core.Localization;
using MegaCrit.Sts2.Core.Nodes.CommonUi;
using MegaCrit.Sts2.Core.Runs;
#if !STS2_PUBLIC_BETA
using MegaCrit.Sts2.Core.Models.Singleton;
#endif

namespace SpireRecharted;

internal static class EffectivePlayers
{
    internal static EffectiveParty? For(IRunState run)
    {
        Settings settings = Configuration.ForRun(run);
        return settings.EnableMod && SteamBranchCompatibility.SupportsMode(run.GameMode) &&
            settings.LockedEffectiveParty is { Active: true } party ? party : null;
    }

    internal static ulong RoomSeed(IRunState run, ulong domain) =>
        run.Rng.Seed ^ domain ^ ((ulong)run.CurrentActIndex << 56) ^ ((ulong)run.TotalFloor << 24) ^
        (uint)(run.CurrentMapPointHistoryEntry?.Rooms.Count ?? 0);
}

[HarmonyPatch]
internal static class EffectiveEnemyAmounts
{
    private static MethodBase AsyncMethod(Type type, string name) =>
        AccessTools.AsyncMoveNext(AccessTools.DeclaredMethod(type, name));

    private static IEnumerable<MethodBase> TargetMethods()
    {
        yield return AccessTools.DeclaredMethod(typeof(CombatState), nameof(CombatState.CreateCreature));
        yield return AccessTools.DeclaredMethod(typeof(MultiplayerScalingModel), nameof(MultiplayerScalingModel.ModifyBlockMultiplicative));
        yield return AccessTools.AsyncMoveNext(AccessTools.GetDeclaredMethods(typeof(PowerCmd)).Single(method =>
            method.Name == nameof(PowerCmd.Apply) && method.GetParameters().ElementAtOrDefault(1)?.ParameterType == typeof(PowerModel)));
        foreach (Type power in new[] { typeof(PowerModel), typeof(ArtifactPower), typeof(BufferPower), typeof(PlatingPower),
            typeof(SkittishPower), typeof(SlipperyPower) })
            yield return AccessTools.GetDeclaredMethods(power).Single(method => !method.IsStatic &&
                method.Name == nameof(PowerModel.GetScaledAmountForMultiplayer));
        yield return AccessTools.DeclaredMethod(typeof(PlatingPower), nameof(PlatingPower.AfterApplied));
        yield return AsyncMethod(typeof(TestSubject), "Revive");
        yield return AsyncMethod(typeof(DecimillipedeSegment), nameof(DecimillipedeSegment.AfterAddedToRoom));
        yield return AsyncMethod(typeof(ToughEgg), "Hatch");
        yield return AsyncMethod(typeof(KnowledgeDemon), "PonderMove");
        yield return AsyncMethod(typeof(WaterfallGiant), "SiphonMove");
        yield return AccessTools.DeclaredMethod(typeof(BattlewornDummy), "GenerateInitialOptions");
#if STS2_PUBLIC_BETA
        yield return AccessTools.PropertyGetter(typeof(MegaCrit.Sts2.Core.Models.Dread.Dominions.KaiserCrabDominion), "Description");
        yield return AccessTools.PropertyGetter(typeof(MegaCrit.Sts2.Core.Models.Dread.Dominions.KaiserCrabDominion), "ExtraHoverTips");
#endif
    }

    private static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions, MethodBase original)
    {
        var code = instructions.ToList();
        Type? stateMachineOwner = original.DeclaringType?.DeclaringType;
        bool eventPreview = original.DeclaringType == typeof(BattlewornDummy);
        if (eventPreview || stateMachineOwner == typeof(DecimillipedeSegment) || stateMachineOwner == typeof(ToughEgg) ||
            stateMachineOwner == typeof(TestSubject))
        {
            var scale = AccessTools.DeclaredMethod(typeof(Creature), nameof(Creature.ScaleHpForMultiplayer));
            var calls = code.Where(instruction => instruction.Calls(scale)).ToArray();
            int expected = eventPreview ? 3 : stateMachineOwner == typeof(DecimillipedeSegment) ? 2 : 1;
            if (calls.Length != expected)
                throw new InvalidOperationException($"Unexpected enemy phase scaling in {original.DeclaringType}.");
            foreach (var call in calls)
                call.operand = AccessTools.DeclaredMethod(typeof(EffectiveEnemyAmounts), nameof(ScalePhaseHp));
            return code;
        }
        // Only replace the size of a player collection at an audited enemy-difficulty call site.
        // Attacks that enumerate that collection and all unrelated code still see the actual roster.
        int replaced = 0;
        for (int i = 0; i < code.Count - 1; i++)
        {
            if (code[i].operand is not MethodInfo { Name: "get_Players" } players ||
                code[i + 1].operand is not MethodInfo { Name: "get_Count" }) continue;
            Type owner = players.DeclaringType!;
            string method = typeof(ICombatState).IsAssignableFrom(owner) ? nameof(CombatCount) :
                typeof(IRunState).IsAssignableFrom(owner) ? nameof(RunCount) :
                typeof(IPlayerCollection).IsAssignableFrom(owner) ? nameof(CollectionCount) : "";
            if (method.Length == 0) continue;
            code[i].opcode = OpCodes.Call;
            code[i].operand = AccessTools.DeclaredMethod(typeof(EffectiveEnemyAmounts), method);
            code[i + 1].opcode = OpCodes.Nop;
            code[i + 1].operand = null;
            replaced++;
        }
        if (replaced != 1) throw new InvalidOperationException($"Expected one enemy scaling count in {original}, found {replaced}.");
        return code;
    }

    private static int CombatCount(ICombatState combat) => EffectivePlayers.For(combat.RunState)?.Effective ?? combat.Players.Count;
    private static int RunCount(IRunState run) => EffectivePlayers.For(run)?.Effective ?? run.Players.Count;
    private static int CollectionCount(IPlayerCollection players) => players switch
    {
        IRunState run => RunCount(run),
        ICombatState combat => CombatCount(combat),
        _ => players.Players.Count
    };
    private static decimal ScalePhaseHp(decimal hp, EncounterModel? encounter, int actual, int actIndex) =>
        Creature.ScaleHpForMultiplayer(hp, encounter,
            RunManager.Instance.DebugOnlyGetState() is { } run ? EffectivePlayers.For(run)?.Effective ?? actual : actual,
            actIndex);
}

[HarmonyPatch(typeof(NTopBar), nameof(NTopBar.Initialize))]
internal static class EffectivePartyDisplay
{
    private static void Postfix(NTopBar __instance, IRunState runState)
    {
        var party = EffectivePlayers.For(runState);
        string? language = LocManager.Instance?.Language;
        string? tooltip = party is null ? null : language switch
        {
            "zhs" => $"实际玩家 {party.Actual} · 等效人数 {party.Effective}",
            "zht" => $"實際玩家 {party.Actual} · 等效人數 {party.Effective}",
            _ => $"Players {party.Actual} · Effective player count {party.Effective}"
        };
#if STS2_PUBLIC_BETA
        const string name = "SpireRechartedEffectiveParty";
        var container = __instance.LeftContainer;
        if (container is null) return;
        var label = container.GetNodeOrNull<Godot.Label>(name);
        if (party is null)
        {
            label?.Hide();
            return;
        }
        if (label is null)
        {
            label = new Godot.Label { Name = name, MouseFilter = Control.MouseFilterEnum.Pass };
            label.AddThemeFontSizeOverride("font_size", 19);
            container.AddChild(label);
        }
        label.Text = language switch
        {
            "zhs" => $"等效 {party.Effective}",
            "zht" => $"等效 {party.Effective}",
            _ => $"Eff. {party.Effective}"
        };
        label.TooltipText = tooltip;
        if (language is "zhs" or "zht" && !label.HasThemeFontOverride("font"))
            label.AddThemeFontOverride("font", new SystemFont { FontNames = ["Microsoft YaHei", "Microsoft JhengHei", "Segoe UI"] });
        label.Show();
#else
        if (tooltip is not null && __instance.FloorIcon is { } floor) floor.TooltipText = tooltip;
#endif
    }
}
