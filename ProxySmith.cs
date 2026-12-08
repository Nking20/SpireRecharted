using System.Reflection;
using System.Reflection.Emit;
using Godot;
using HarmonyLib;
using MegaCrit.Sts2.Core.CardSelection;
using MegaCrit.Sts2.Core.Commands;
using MegaCrit.Sts2.Core.Context;
using MegaCrit.Sts2.Core.Entities.Cards;
using MegaCrit.Sts2.Core.Entities.Players;
using MegaCrit.Sts2.Core.Entities.RestSite;
using MegaCrit.Sts2.Core.GameActions;
using MegaCrit.Sts2.Core.Helpers;
using MegaCrit.Sts2.Core.Hooks;
using MegaCrit.Sts2.Core.Localization;
using MegaCrit.Sts2.Core.Models;
using MegaCrit.Sts2.Core.Multiplayer.Game;
using MegaCrit.Sts2.Core.Nodes;
using MegaCrit.Sts2.Core.Nodes.Combat;
using MegaCrit.Sts2.Core.Nodes.CommonUi;
using MegaCrit.Sts2.Core.Nodes.GodotExtensions;
using MegaCrit.Sts2.Core.Nodes.Multiplayer;
using MegaCrit.Sts2.Core.Nodes.RestSite;
using MegaCrit.Sts2.Core.Nodes.Rooms;
using MegaCrit.Sts2.Core.Nodes.Screens.Capstones;
using MegaCrit.Sts2.Core.Nodes.Screens.CardSelection;
using MegaCrit.Sts2.Core.Nodes.Screens.Overlays;
using MegaCrit.Sts2.Core.Nodes.Vfx;
using MegaCrit.Sts2.Core.Runs;

namespace SpireRecharted;

internal sealed class ProxySmithOption(Player owner, SmithRestSiteOption smith) : RestSiteOption(owner)
{
    internal const string Id = "SPIRE_RECHARTED_PROXY_SMITH";
    internal const string SmithId = "SMITH";
    private CardModel? upgraded;

    public override string OptionId => Id;
    public override IEnumerable<string> AssetPaths => smith.AssetPaths;
    public override bool IsEnabled => Owner.RunState.Players.Any(CanHelp);
    private bool CanHelp(Player player) => player != Owner && player.Deck.UpgradableCardCount > 0;

    public override async Task<bool> OnSelect()
    {
        var choices = RunManager.Instance.PlayerChoiceSynchronizer;
        uint choiceId = choices.ReserveChoiceId(Owner);
        List<int> selection;
        if (LocalContext.IsMe(Owner))
        {
            selection = await ChooseLocally();
            choices.SyncLocalChoice(Owner, choiceId, PlayerChoiceResult.FromIndexes(selection));
        }
        else
        {
            selection = (await choices.WaitForRemoteChoice(Owner, choiceId)).AsIndexes();
        }

        var players = Owner.RunState.Players;
        if (selection.Count != 2 || (uint)selection[0] >= (uint)players.Count) return false;
        Player recipient = players[selection[0]];
        var cards = recipient.Deck.Cards;
        if (recipient == Owner || (uint)selection[1] >= (uint)cards.Count) return false;

        // The recipient's own Smith can run at the same time. The native upgrade is
        // a no-op on a maxed card, and every peer still completes the same confirmed choice.
        upgraded = cards[selection[1]];
        CardCmd.Upgrade(upgraded, CardPreviewStyle.None);
        await Hook.AfterRestSiteSmith(Owner.RunState, Owner);
        return true;
    }

    private async Task<List<int>> ChooseLocally()
    {
        Player[] teammates = Owner.RunState.Players.Where(CanHelp).ToArray();
        Player? recipient = teammates.Length switch
        {
            0 => null,
            1 => teammates[0],
            _ => await PickTeammate(teammates)
        };
        if (recipient is null) return [];

        var candidates = recipient.Deck.Cards.Where(card => card.IsUpgradable).ToArray();
        if (candidates.Length == 0) return [];
        var prefs = new CardSelectorPrefs(CardSelectorPrefs.UpgradeSelectionPrompt, 1)
        {
            Cancelable = true,
            RequireManualConfirmation = true
        };
        var screen = NDeckUpgradeSelectScreen.ShowScreen(candidates, prefs, Owner.RunState);
        var selected = (await screen.CardsSelected()).SingleOrDefault();
        if (selected is null || !selected.IsUpgradable) return [];
        int deckIndex = recipient.Deck.Cards.ToList().IndexOf(selected);
        return deckIndex < 0 ? [] : [Owner.RunState.GetPlayerSlotIndex(recipient), deckIndex];
    }

    private async Task<Player?> PickTeammate(Player[] teammates)
    {
        var room = NRestSiteRoom.Instance;
        var button = room?.GetButtonForOption(this);
        if (room is null || button is null) return null;

        static Player? PlayerAt(Node? node) => node switch
        {
            NRestSiteCharacter character => character.Player,
            NMultiplayerPlayerState state => state.Player,
            _ => null
        };

        bool controller = NControllerManager.Instance?.IsUsingDirectionalNavigation == true;
        if (NTargetManager.Instance is not { } manager) return null;
        room.AnimateDescriptionDown();
        manager.StartTargeting(TargetType.AnyPlayer, button.GlobalPosition + button.Size * 0.5f,
            controller ? TargetMode.Controller : TargetMode.ClickMouseToTarget,
            () => NOverlayStack.Instance?.ScreenCount > 0 || NCapstoneContainer.Instance?.InUse == true,
            node => PlayerAt(node) is { } player && teammates.Contains(player));

        var hitboxes = controller
            ? room.Characters.Where(character => teammates.Contains(character.Player)).Select(character => character.Hitbox).ToArray()
            : [];
        try
        {
            for (int i = 0; i < hitboxes.Length; i++)
            {
                var hitbox = hitboxes[i];
                hitbox.SetFocusMode(Control.FocusModeEnum.All);
                hitbox.FocusNeighborTop = hitbox.FocusNeighborBottom = hitbox.GetPath();
                hitbox.FocusNeighborLeft = hitboxes[(i + hitboxes.Length - 1) % hitboxes.Length].GetPath();
                hitbox.FocusNeighborRight = hitboxes[(i + 1) % hitboxes.Length].GetPath();
            }
            hitboxes.FirstOrDefault()?.TryGrabFocus();

            var target = PlayerAt(await manager.SelectionFinished());
            return target is not null && teammates.Contains(target) ? target : null;
        }
        finally
        {
            foreach (var hitbox in hitboxes)
                if (GodotObject.IsInstanceValid(hitbox)) hitbox.SetFocusMode(Control.FocusModeEnum.None);
            if (GodotObject.IsInstanceValid(room)) room.AnimateDescriptionUp();
        }
    }

    public override async Task DoLocalPostSelectVfx(CancellationToken ct = default)
    {
        if (upgraded is not { } card) return;
        NRun.Instance?.GlobalUi.CardPreviewContainer.AddChildSafely(NCardSmithVfx.Create([card]));
        await Cmd.CustomScaledWait(1f, 2f, ignoreCombatEnd: false, ct);
    }

    public override Task DoRemotePostSelectVfx()
    {
        var character = NRestSiteRoom.Instance?.GetCharacterForPlayer(Owner);
        if (character is not null && NCardSmithVfx.Create() is { } vfx)
        {
            character.AddChildSafely(vfx);
            vfx.Position = Vector2.Zero;
        }
        return Task.CompletedTask;
    }
}

internal static class ProxySmithPatches
{
    [HarmonyPatch(typeof(RestSiteOption), nameof(RestSiteOption.Generate))]
    private static class AddOption
    {
        private static void Postfix(Player player, List<RestSiteOption> __result)
        {
            if (player.RunState.Players.Count < 2 || !Plugin.Supported(player.RunState)) return;
            int index = __result.FindIndex(option => option is SmithRestSiteOption);
            if (index >= 0)
                __result.Insert(index + 1, new ProxySmithOption(player, (SmithRestSiteOption)__result[index]));
        }
    }

    [HarmonyPatch(typeof(RestSiteOption), "IconPath", MethodType.Getter)]
    private static class UseSmithIcon
    {
        private static bool Prefix(RestSiteOption __instance, ref string __result)
        {
            if (__instance is not ProxySmithOption) return true;
            __result = ImageHelper.GetImagePath("ui/rest_site/option_smith.png");
            return false;
        }
    }

    [HarmonyPatch(typeof(LocManager), nameof(LocManager.GetTable))]
    private static class Localize
    {
        private const string Key = "OPTION_" + ProxySmithOption.Id + ".";

        private static void Postfix(LocManager __instance, string name, LocTable __result)
        {
            if (name != "rest_site_ui" || __result.IsLocalKey(Key + "name")) return;
            var (title, description, disabled) = __instance.Language switch
            {
                "zhs" => ("代造", "升级一位队友牌组中的一张牌。", "队友没有可升级的牌。"),
                "zht" => ("代造", "升級一位隊友牌組中的一張牌。", "隊友沒有可升級的牌。"),
                _ => ("Proxy Smith", "Upgrade a card in an ally's deck.", "No ally has an upgradable card.")
            };
            __result.MergeWith(new Dictionary<string, string>
            {
                [Key + "name"] = title,
                [Key + "description"] = description,
                [Key + "descriptionDisabled"] = disabled
            });
        }
    }

    [HarmonyPatch]
    private static class RecordSmithHistory
    {
        private static MethodBase TargetMethod() =>
            AccessTools.AsyncMoveNext(AccessTools.DeclaredMethod(typeof(RestSiteSynchronizer), "ChooseOption"));

        private static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions)
        {
            var code = instructions.ToList();
            var record = AccessTools.Method(typeof(List<string>), nameof(List<string>.Add));
            var recordCall = code.Single(instruction => instruction.Calls(record));
            recordCall.opcode = OpCodes.Call;
            recordCall.operand = AccessTools.DeclaredMethod(typeof(RecordSmithHistory), nameof(RecordChoice));
            return code;
        }

        private static void RecordChoice(List<string> history, string optionId) =>
            history.Add(optionId == ProxySmithOption.Id ? ProxySmithOption.SmithId : optionId);
    }
}
