using System.Reflection;
using System.Reflection.Emit;
using System.Runtime.CompilerServices;
using HarmonyLib;
using MegaCrit.Sts2.Core.Commands;
using MegaCrit.Sts2.Core.Entities.Ascension;
using MegaCrit.Sts2.Core.Entities.Players;
using MegaCrit.Sts2.Core.Helpers;
using MegaCrit.Sts2.Core.Models;
using MegaCrit.Sts2.Core.Multiplayer.Game;
using MegaCrit.Sts2.Core.Odds;
using MegaCrit.Sts2.Core.Random;
using MegaCrit.Sts2.Core.Rewards;
using MegaCrit.Sts2.Core.Rooms;
using MegaCrit.Sts2.Core.Runs;

namespace SpireRecharted;

[HarmonyPatch]
internal static class EffectivePlayerRewards
{
    private const ulong Cards = 0x5EEDCA4DUL;
    private const ulong Relics = 0x5EED4E11CUL;
    private const ulong Potions = 0x5EED9071UL;
    private static readonly ConditionalWeakTable<GoldReward, EffectiveParty> scaledGold = new();
    private static readonly ConditionalWeakTable<CardCreationOptions, Rng> extraCardRng = new();
    private static readonly Action<GoldReward, int> setGold = AccessTools.MethodDelegate<Action<GoldReward, int>>(
        AccessTools.PropertySetter(typeof(GoldReward), nameof(GoldReward.Amount)));
    private static readonly MethodInfo rollPotions = AccessTools.DeclaredMethod(typeof(RewardsSet), "RollForPotionAndAddTo");
    private static readonly Action<RewardsSet, ICollection<Reward>, Player, RoomType> rollNative =
        AccessTools.MethodDelegate<Action<RewardsSet, ICollection<Reward>, Player, RoomType>>(rollPotions);

    [HarmonyPostfix]
    [HarmonyPatch(typeof(RewardsSet), "GenerateRewardsFor")]
    private static void AddBaseRewards(Player player, AbstractRoom room, List<Reward> __result)
    {
        ScaleCombat(player, room, __result, fixedTutorial: false);
    }

    [HarmonyPostfix]
    [HarmonyPatch(typeof(RewardsSet), "TryGenerateTutorialRewards")]
    private static void AddTutorialRewards(RewardsSet __instance, Player player, AbstractRoom room, bool __result)
    {
        if (__result) ScaleCombat(player, room, __instance.Rewards, fixedTutorial: true);
    }

    private static void ScaleCombat(Player player, AbstractRoom room, List<Reward> rewards, bool fixedTutorial)
    {
        IRunState run = player.RunState;
        if (room is not CombatRoom combat || EffectivePlayers.For(run) is not { } party || party.Effective <= party.Actual) return;
        int slot = run.GetPlayerSlotIndex(player);
        if (slot < 0 || slot >= party.Actual) return;
        ulong cardSeed = EffectivePlayers.RoomSeed(run, Cards);
        ulong relicSeed = EffectivePlayers.RoomSeed(run, Relics);
        // The roster and room history travel with the native save. Only earlier rooms consume turns.
        RewardRotation rotation = party.Effective % party.Actual == 0 ? default : ReadRotation(run, combat);
        foreach (GoldReward gold in rewards.OfType<GoldReward>())
            scaledGold.GetValue(gold, _ => party);
        if (rewards.Any(r => r is CardReward))
        {
            int previous = room.RoomType == RoomType.Boss ? rotation.BossCards : rotation.CombatCards;
            int count = EffectivePlayerRules.Shares(party, previous)[slot];
            for (int i = 1; i < count; i++)
            {
                var rng = new Rng(cardSeed ^ player.NetId ^ ((ulong)i << 40));
                var options = CardCreationOptions.ForRoom(player, room.RoomType)
                    .WithFlags(CardCreationFlags.IsFromCombat).WithRngOverride(rng);
                extraCardRng.Add(options, rng);
                rewards.Add(new CardReward(options, 3, player));
            }
        }
        if (rewards.Any(r => r is RelicReward))
        {
            int count = EffectivePlayerRules.Shares(party, rotation.EliteRelics)[slot];
            for (int i = 1; i < count; i++)
                rewards.Add(new RelicReward(player).SetRng(new Rng(relicSeed ^ player.NetId ^ ((ulong)i << 40))));
        }
        if (fixedTutorial && rewards.Any(r => r is PotionReward))
            for (int i = 1; i < party.Effective; i++)
                rewards.Add(ExtraPotion(run, player, i));
    }

    private static RewardRotation ReadRotation(IRunState run, CombatRoom current)
    {
        RewardRotation rotation = default;
        var history = run.MapPointHistory;
        var currentPoint = run.CurrentMapPointHistoryEntry;
        for (int act = 0; act < history.Count && act <= run.CurrentActIndex; act++)
        foreach (var point in history[act])
        for (int i = 0; i < point.Rooms.Count; i++)
        {
            var room = point.Rooms[i];
            if (ReferenceEquals(point, currentPoint) && i == point.Rooms.Count - 1 &&
                room.RoomType == current.RoomType && (room.ModelId is null || room.ModelId == current.ModelId))
                return rotation;

            RewardedEncounter? encounter = room.RoomType switch
            {
                RoomType.Monster => RewardedEncounter.Ordinary,
                RoomType.Elite => RewardedEncounter.Elite,
                RoomType.Boss when act < run.Acts.Count - 1 => RewardedEncounter.Boss,
                _ => null
            };
            if (encounter is { } rewarded && (room.ModelId is null ||
                ModelDb.GetByIdOrNull<EncounterModel>(room.ModelId)?.ShouldGiveRewards != false))
                rotation = rotation.After(rewarded);
        }
        return rotation;
    }

    internal static Rng? ExtraCardRng(CardCreationOptions options) =>
        extraCardRng.TryGetValue(options, out var rng) ? rng : null;

    [HarmonyPostfix]
    [HarmonyPatch(typeof(GoldReward), nameof(GoldReward.Populate))]
    private static void Gold(GoldReward __instance)
    {
        if (scaledGold.TryGetValue(__instance, out var party))
            setGold(__instance, EffectivePlayerRules.Gold(__instance.Amount, party));
    }

    [HarmonyTranspiler]
    [HarmonyPatch(typeof(RewardsSet), "GenerateRewardsFor")]
    private static IEnumerable<CodeInstruction> RoutePotionCalls(IEnumerable<CodeInstruction> instructions)
    {
        var code = instructions.ToList();
        var calls = code.Where(instruction => instruction.Calls(rollPotions)).ToArray();
        if (calls.Length != 3) throw new InvalidOperationException("Unexpected combat potion reward sources.");
        foreach (var call in calls)
        {
            call.opcode = OpCodes.Call;
            call.operand = AccessTools.DeclaredMethod(typeof(EffectivePlayerRewards), nameof(RollPotions));
        }
        return code;
    }

    private static void RollPotions(RewardsSet set, ICollection<Reward> rewards, Player player, RoomType roomType)
    {
        IRunState run = player.RunState;
        if (EffectivePlayers.For(run) is not { } party)
        {
            rollNative(set, rewards, player, roomType);
            return;
        }
        var odds = player.PlayerOdds.PotionReward;
        // Both target assemblies add half the elite bonus to the actual threshold.
        float probability = odds.CurrentValue + (roomType == RoomType.Elite ? PotionRewardOdds.eliteBonus * 0.5f : 0);
        var trace = new PotionRollTrace();
        PotionRollTrace? previous = activeRoll;
        bool rolled;
        activeRoll = trace;
        try { rolled = odds.Roll(player, roomType); }
        finally { activeRoll = previous; }
        bool forced = !trace.Value.HasValue && rolled;
        double sample = trace.Value ?? new Rng(EffectivePlayers.RoomSeed(run, Potions) ^ player.NetId).NextFloat();
        int count = EffectivePlayerRules.PotionCount(party, probability, sample, forced);
        if (count > 0) rewards.Add(new PotionReward(player));
        for (int i = 1; i < count; i++) rewards.Add(ExtraPotion(run, player, i));
    }

    private static Reward ExtraPotion(IRunState run, Player player, int index) =>
        new PotionReward(player).SetRng(new Rng(EffectivePlayers.RoomSeed(run, Potions) ^ player.NetId ^ ((ulong)index << 40)));

    private sealed class PotionRollTrace { internal float? Value; }
    [ThreadStatic] private static PotionRollTrace? activeRoll;

    [HarmonyTranspiler]
    [HarmonyPatch(typeof(PotionRewardOdds), nameof(PotionRewardOdds.Roll))]
    private static IEnumerable<CodeInstruction> CapturePotionRoll(IEnumerable<CodeInstruction> instructions)
    {
        var code = instructions.ToList();
        var roll = AccessTools.DeclaredMethod(typeof(Rng), nameof(Rng.NextFloat), [typeof(float)]);
        var call = code.Single(instruction => instruction.Calls(roll));
        call.opcode = OpCodes.Call;
        call.operand = AccessTools.DeclaredMethod(typeof(EffectivePlayerRewards), nameof(RecordRoll));
        return code;
    }

    private static float RecordRoll(Rng rng, float max)
    {
        float roll = rng.NextFloat(max);
        if (activeRoll is { } trace) trace.Value = roll;
        return roll;
    }

    [HarmonyPatch]
    private static class ChestGold
    {
        private const ulong SeedDomain = 0x5EEDC4E57UL;

        private static MethodBase TargetMethod() =>
            AccessTools.AsyncMoveNext(AccessTools.DeclaredMethod(typeof(OneOffSynchronizer), "DoTreasureRoomRewards"));

        private static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions)
        {
            var code = instructions.ToList();
            var gain = AccessTools.DeclaredMethod(typeof(PlayerCmd), nameof(PlayerCmd.GainGold));
            int callIndex = code.FindIndex(instruction => instruction.Calls(gain));
            var gold = code.Take(callIndex).Last(instruction => instruction.opcode == OpCodes.Ldfld &&
                instruction.operand is FieldInfo field && field.Name.StartsWith("<gold>", StringComparison.Ordinal)).operand;
            var load = new CodeInstruction(OpCodes.Ldarg_0);
            load.labels.AddRange(code[callIndex].labels);
            code[callIndex].labels.Clear();
            code[callIndex].operand = AccessTools.DeclaredMethod(typeof(ChestGold), nameof(Gain));
            code.InsertRange(callIndex, [load, new CodeInstruction(OpCodes.Ldflda, gold)]);
            return code;
        }

#if STS2_PUBLIC_BETA
        private static Task Gain(decimal amount, Player player, bool wasStolenBack, ref decimal gold)
#else
        private static Task Gain(decimal amount, Player player, bool wasStolenBack, ref double gold)
#endif
        {
            IRunState run = player.RunState;
            if (EffectivePlayers.For(run) is { } party)
            {
                ulong seed = EffectivePlayers.RoomSeed(run, SeedDomain) ^ ((ulong)(run.CurrentMapCoord?.col ?? 0) << 40);
                int[] shares = EffectivePlayerRules.ChestGold(party,
                    AscensionHelper.HasAscension(AscensionLevel.Poverty), new MapRandom(seed));
                int share = shares[run.GetPlayerSlotIndex(player)];
                gold = share;
                amount = share;
            }
            return PlayerCmd.GainGold(amount, player, wasStolenBack);
        }
    }
}
