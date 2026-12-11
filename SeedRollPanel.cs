using System.Diagnostics;
using System.Runtime.CompilerServices;
using Godot;
using HarmonyLib;
using MegaCrit.Sts2.Core.Entities.Ascension;
using MegaCrit.Sts2.Core.Entities.Players;
using MegaCrit.Sts2.Core.Extensions;
using MegaCrit.Sts2.Core.Helpers;
using MegaCrit.Sts2.Core.Localization;
using MegaCrit.Sts2.Core.Logging;
using MegaCrit.Sts2.Core.Map;
using MegaCrit.Sts2.Core.Models;
using MegaCrit.Sts2.Core.Models.Acts;
using MegaCrit.Sts2.Core.Models.Events;
using MegaCrit.Sts2.Core.Models.RelicPools;
using MegaCrit.Sts2.Core.Multiplayer.Game;
using MegaCrit.Sts2.Core.Multiplayer.Game.Lobby;
using MegaCrit.Sts2.Core.Nodes;
using MegaCrit.Sts2.Core.Nodes.Screens.CustomRun;
using MegaCrit.Sts2.Core.Random;
using MegaCrit.Sts2.Core.Runs;
#if !STS2_PUBLIC_BETA
using MegaCrit.Sts2.Core.Saves;
#endif
using MegaCrit.Sts2.Core.Unlocks;

namespace SpireRecharted;

[HarmonyPatch]
internal static class SeedRollHotkey
{
    private static readonly ConditionalWeakTable<NCustomRunScreen, SeedRollPanel> panels = new();
    internal static int FunctionKey => Math.Clamp(Configuration.Current.SeedRollFunctionKey, 1, 12);

    [HarmonyPrefix]
    [HarmonyPatch(typeof(NCustomRunScreen), nameof(NCustomRunScreen._Input))]
    private static bool Input(NCustomRunScreen __instance, InputEvent __0)
    {
        if (!__instance.IsVisibleInTree()) return true;
        bool open = panels.TryGetValue(__instance, out var panel) && panel.Visible;
        if (!open && !Configuration.Current.EnableMod) return true;
        if (__0 is InputEventKey { Pressed: true, Echo: false } key)
        {
            bool hotkey = key.CtrlPressed && key.ShiftPressed && !key.AltPressed && !key.MetaPressed &&
                key.Keycode == (Key)((long)Key.F1 + FunctionKey - 1);
            if (hotkey || (open && key.Keycode == Key.Escape))
            {
                if (open) panel!.Close();
                else if (__instance.Lobby?.NetService.Type == NetGameType.Singleplayer)
                {
                    panel = panels.GetValue(__instance, screen =>
                    {
                        var created = new SeedRollPanel(screen);
                        screen.AddChild(created);
                        created.SetAnchorsAndOffsetsPreset(Control.LayoutPreset.FullRect);
                        return created;
                    });
                    panel.Open();
                }
                else return true;
                __instance.GetViewport().SetInputAsHandled();
                return false;
            }
        }
        return !open;
    }

    [HarmonyPostfix]
    [HarmonyPatch(typeof(NCustomRunScreen), nameof(NCustomRunScreen.OnSubmenuClosed))]
    private static void OnClosed(NCustomRunScreen __instance)
    {
        if (panels.TryGetValue(__instance, out var panel)) panel.Close();
    }
}

internal sealed record SeedRollConditions(HashSet<ModelId>[] Ancients, bool ThreeBosses, bool SingleBossExit,
    bool EarlySupplies, bool Compass);

internal sealed record SeedRollResult(string Seed, AncientEventModel?[] Ancients, int FirstActBosses,
    bool SecondActSingleBossExit, bool EarlySupplies, bool Compass);

internal sealed class SeedRollSearch(StartRunLobby lobby, Settings settings)
{
#if STS2_PUBLIC_BETA
    private const GameMode SupportedMode = GameMode.Standard;
#else
    private const GameMode SupportedMode = GameMode.Custom;
#endif
    private readonly int ascension = lobby.Ascension;
    private readonly ModelId character = lobby.LocalPlayer.character.Id;
    private readonly string actOne = lobby.Act1;
    private readonly ModifierModel[] modifiers = lobby.Modifiers.ToArray();
    private readonly UnlockState unlocks = new([UnlockState.FromSerializable(lobby.LocalPlayer.unlockState)]);

    internal bool IsCurrent(StartRunLobby? current) => ReferenceEquals(lobby, current) && Supported(lobby) &&
        ReferenceEquals(settings, Configuration.Current) && lobby.Ascension == ascension &&
        lobby.LocalPlayer.character.Id == character && lobby.Act1 == actOne && modifiers.SequenceEqual(lobby.Modifiers);

    internal static bool Supported(StartRunLobby? lobby) =>
        lobby is { GameMode: SupportedMode } && lobby.NetService.Type == NetGameType.Singleplayer &&
        lobby.Players.Count == 1 && ModelDb.AllCharacters.Any(model => model.Id == lobby.LocalPlayer.character.Id) &&
        NGame.Instance?.DebugSeedOverride is null;

    internal AncientEventModel[][] AvailableAncients()
    {
        RunState state = NewState("2D8LW5H3TK");
        AncientEventModel[] second = Encounters.ActAncientPool(state, 1);
        AncientEventModel[] third = Encounters.ActAncientPool(state, 2);
        return [Opening(1, second), second, Opening(2, third), third];

        AncientEventModel[] Opening(int actIndex, AncientEventModel[] local) => settings.RandomizeOpeningAncients
            ? local
            : state.Acts[actIndex].GetUnlockedAncients(state.UnlockState).Concat(state.UnlockState.SharedAncients)
                .DistinctBy(ancient => ancient.Id).OrderBy(ancient => ancient.Id.Entry, StringComparer.Ordinal).ToArray();
    }

    private RunState NewState(string seed)
    {
        // Match StartRunLobby's act selection without starting a game or changing the lobby.
        var rng = new Rng(StringHelper.GetDeterministicHashCode(seed), "act_selection");
        var acts = ActModel.GetRandomList(rng, unlocks, isMultiplayer: false).ToArray();
        acts[0] = actOne switch
        {
            "overgrowth" => ModelDb.Act<Overgrowth>(),
            "underdocks" => ModelDb.Act<Underdocks>(),
            _ => acts[0]
        };
        var slot = lobby.LocalPlayer;
        var mutableActs = acts.Select(act => act.ToMutable()).ToArray();
#if STS2_PUBLIC_BETA
        var player = Player.CreateForNewRun(slot.character, UnlockState.FromSerializable(slot.unlockState), slot.id);
        return RunState.CreateForNewRun([player], mutableActs, modifiers, lobby.GameMode, true, ascension, seed);
#else
        var player = Player.CreateForNewRun(slot.character, SaveManager.Instance.GenerateUnlockStateFromProgress(), 1UL);
        return RunState.CreateForNewRun([player], mutableActs, modifiers, lobby.GameMode, ascension, seed);
#endif
    }

    private static void GenerateNativeRooms(RunState state)
    {
        // Match the original custom-run room rolls without touching RunManager's live run.
        var rng = state.Rng.UpFront;
        state.SharedRelicGrabBag.Populate(ModelDb.RelicPool<SharedRelicPool>().GetUnlockedRelics(state.UnlockState), rng);
        foreach (Player player in state.Players)
            player.PopulateRelicGrabBagIfNecessary(rng);

        var shared = state.UnlockState.SharedAncients.ToList().UnstableShuffle(rng);
        foreach (ActModel act in state.Acts.Skip(1))
        {
            var subset = shared.Take(rng.NextInt(shared.Count + 1)).ToList();
            shared = shared.Except(subset).ToList();
            act.SetSharedAncientSubset(subset);
        }
        foreach (ActModel act in state.Acts)
        {
#if STS2_PUBLIC_BETA
            act.GenerateRooms(state);
#else
            act.GenerateRooms(rng, state.UnlockState, isMultiplayer: false);
#endif
        }
    }

    internal SeedRollResult? Evaluate(string seed, SeedRollConditions conditions)
    {
        RunState state = NewState(seed);
        GenerateNativeRooms(state);
        if (settings.RandomizeOpeningAncients)
            OpeningAncientsPatch.ApplyOpeningAncients(state);
        AncientEventModel secondOpening = state.Acts[1].Ancient;
        AncientEventModel thirdOpening = state.Acts[2].Ancient;
        bool compass = settings.EnableCompass && thirdOpening is Tezcatara;
        if (conditions.Compass && !compass) return null;

        AncientEventModel? secondMid = null;
        AncientEventModel? thirdMid = null;
        if (settings.EnableExtraAncients)
        {
            state.CurrentActIndex = 1;
            secondMid = Encounters.SecondAncient(state, new MapPoint(MapGenerator.ColumnCount / 2, MapGenerator.ExtraAncientFloor(2) - 1));
            state.CurrentActIndex = 2;
            thirdMid = Encounters.SecondAncient(state, new MapPoint(MapGenerator.ColumnCount / 2, MapGenerator.ExtraAncientFloor(3) - 1));
        }

        AncientEventModel?[] ancients = [secondOpening, secondMid, thirdOpening, thirdMid];
        for (int i = 0; i < ancients.Length; i++)
            if (conditions.Ancients[i].Count > 0 && (ancients[i] is not { } ancient ||
                !conditions.Ancients[i].Contains(ancient.Id))) return null;

        bool swarming = state.AscensionLevel >= (int)AscensionLevel.SwarmingElites;
        Layout? first = TryMap(state.Rng.Seed, 1, swarming);
        if (first is null) return null;
        int bosses = BossCounts(first).Max();
        if (conditions.ThreeBosses && bosses < 3) return null;
        bool earlySupplies = HasEarlySupplies(first);
        if (conditions.EarlySupplies && !earlySupplies) return null;
        Layout? second = TryMap(state.Rng.Seed, 2, swarming);
        if (second is null) return null;
        bool singleExit = BossCounts(second).Contains(1);
        return conditions.SingleBossExit && !singleExit ? null : new(seed, ancients, bosses, singleExit, earlySupplies, compass);
    }

    private Layout? TryMap(ulong seed, int act, bool swarming)
    {
        try { return MapGenerator.Generate(seed, act, settings, swarmingElites: swarming); }
        catch (InvalidOperationException)
        {
            // MapGenerationPatch would use the game's fallback map for this seed.
            return null;
        }
    }

    private static HashSet<int> BossCounts(Layout map)
    {
        var exits = new HashSet<int>();
        var seen = new HashSet<(Site, int)>();
        var remaining = new Stack<(Site, int)>();
        remaining.Push((map.Start, 0));
        while (remaining.TryPop(out var branch))
        {
            if (!seen.Add(branch)) continue;
            var (node, bosses) = branch;
            if (node.Room == Room.Boss) bosses++;
            if (node.Room == Room.Exit) exits.Add(bosses);
            foreach (Site child in node.Children) remaining.Push((child, bosses));
        }
        return exits;
    }

    private static bool HasEarlySupplies(Layout map)
    {
        var seen = new HashSet<(Site, int)>();
        var remaining = new Stack<(Site, int)>();
        remaining.Push((map.Start, 0));
        while (remaining.TryPop(out var branch))
        {
            var (node, supply) = branch;
            if (node.Cell.Floor > 8 || !seen.Add(branch)) continue;
            if (node.Room == Room.Shop) supply |= 1;
            if (node.Room == Room.Rest) supply |= 2;
            if (supply == 3) return true;
            foreach (Site child in node.Children) remaining.Push((child, supply));
        }
        return false;
    }
}

internal sealed partial class SeedRollPanel : ColorRect
{
    private const int AttemptLimit = 2000;
    private const int ResultLimit = 5;
    private readonly NCustomRunScreen screen;
    private readonly Button[] ancientMenus;
    private readonly HashSet<ModelId>[] selectedAncients = [[], [], [], []];
    private readonly HFlowContainer picker;
    private int? activePicker;
    private readonly CheckButton threeBosses;
    private readonly CheckButton singleBossExit;
    private readonly CheckButton earlySupplies;
    private readonly CheckButton compass;
    private readonly Button hotkey;
    private readonly Button search;
    private readonly Label status;
    private readonly VBoxContainer results;
    private SeedRollSearch? context;
    private AncientEventModel[][] ancientOptions = [[], [], [], []];
    private int generation;
    private bool searching;
    private static bool Chinese => LocManager.Instance?.Language is "zhs" or "zht";
    private static string Text(string chinese, string english) => Chinese ? chinese : english;

    internal SeedRollPanel(NCustomRunScreen screen)
    {
        this.screen = screen;
        Name = "SpireRechartedSeedRoll";
        Color = new Color(0.02f, 0.025f, 0.035f, 0.68f);
        Hide();
        var center = new CenterContainer { MouseFilter = MouseFilterEnum.Ignore };
        AddChild(center);
        center.SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
        var frame = new PanelContainer { CustomMinimumSize = new Vector2(780, 0) };
        var surface = new StyleBoxFlat
        {
            BgColor = new Color(0.075f, 0.105f, 0.14f),
            BorderColor = new Color(0.27f, 0.48f, 0.53f),
            ShadowColor = new Color(0, 0, 0, 0.5f),
            ShadowSize = 14
        };
        surface.SetCornerRadiusAll(12);
        surface.SetBorderWidthAll(2);
        frame.AddThemeStyleboxOverride("panel", surface);
        if (Chinese)
            frame.Theme = new Theme { DefaultFont = new SystemFont { FontNames = ["Microsoft YaHei", "Microsoft JhengHei", "Segoe UI"] }, DefaultFontSize = 17 };
        center.AddChild(frame);
        var margin = new MarginContainer();
        foreach (string edge in new[] { "left", "right", "top", "bottom" }) margin.AddThemeConstantOverride("margin_" + edge, 22);
        frame.AddChild(margin);
        var body = new VBoxContainer();
        body.AddThemeConstantOverride("separation", 9);
        margin.AddChild(body);
        var toolbar = new HBoxContainer();
        body.AddChild(toolbar);
        var title = new Label { Text = Text("重绘尖塔 · 种子筛选", "Spire Recharted · Seed search"), SizeFlagsHorizontal = SizeFlags.ExpandFill };
        title.AddThemeFontSizeOverride("font_size", 25);
        title.AddThemeColorOverride("font_color", new Color(0.97f, 0.89f, 0.72f));
        toolbar.AddChild(title);
        hotkey = new Button { Text = $"Ctrl+Shift+F{SeedRollHotkey.FunctionKey} ▾" };
        hotkey.Pressed += () => TogglePicker(-1);
        toolbar.AddChild(hotkey);
        var close = new Button { Text = Text("关闭", "Close") };
        close.Pressed += Close;
        toolbar.AddChild(close);

        var grid = new GridContainer { Columns = 2 };
        grid.AddThemeConstantOverride("h_separation", 18);
        grid.AddThemeConstantOverride("v_separation", 7);
        body.AddChild(grid);
        ancientMenus = new[] { Text("二幕开幕", "Act II opening"), Text("二幕道中", "Act II extra"),
            Text("三幕开幕", "Act III opening"), Text("三幕道中", "Act III extra") }.Select((label, slot) =>
        {
            var cell = new HBoxContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill };
            grid.AddChild(cell);
            cell.AddChild(new Label { Text = label, CustomMinimumSize = new Vector2(130, 0) });
            var menu = new Button { SizeFlagsHorizontal = SizeFlags.ExpandFill, Text = Text("任意 ▾", "Any ▾") };
            cell.AddChild(menu);
            menu.Pressed += () => TogglePicker(slot);
            return menu;
        }).ToArray();
        // Keep choices in the game viewport. Opening a PopupMenu can trigger background audio ducking.
        picker = new HFlowContainer { Name = "InlineChoices", Visible = false };
        picker.AddThemeConstantOverride("h_separation", 6);
        body.AddChild(picker);

        CheckButton AddCondition(string label)
        {
            var control = new CheckButton { Text = label };
            body.AddChild(control);
            return control;
        }
        threeBosses = AddCondition(Text("第一幕有三 Boss 路线", "Act I has a three-Boss route"));
        singleBossExit = AddCondition(Text("第二幕有单 Boss 出口", "Act II has a one-Boss exit"));
        earlySupplies = AddCondition(Text("第一幕前 8 层，同一路线有商店和火堆", "Act I has a shop and rest site on one route by floor 8"));
        compass = AddCondition(Text("第三幕开幕可出黄金罗盘（须选到奖励）", "Eligible for Golden Compass at Act III opening (reward required)"));
        search = new Button { Text = Text("开始找种子", "Search seeds") };
        search.Pressed += () =>
        {
            if (searching) CancelSearch();
            else _ = RunSearch();
        };
        body.AddChild(search);
        status = new Label { AutowrapMode = TextServer.AutowrapMode.WordSmart };
        status.AddThemeColorOverride("font_color", new Color(0.65f, 0.84f, 0.85f));
        body.AddChild(status);
        var scroll = new ScrollContainer { CustomMinimumSize = new Vector2(0, 240), HorizontalScrollMode = ScrollContainer.ScrollMode.Disabled };
        body.AddChild(scroll);
        results = new VBoxContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill };
        results.AddThemeConstantOverride("separation", 6);
        scroll.AddChild(results);
    }

    internal void Open()
    {
        Show();
        ClosePicker();
        var settings = Configuration.Current;
        context = null;
        if (settings.EnableMod && settings.EnableExpandedMaps && SeedRollSearch.Supported(screen.Lobby))
        {
            try
            {
                context = new(screen.Lobby, settings);
                PopulateAncients(settings, context.AvailableAncients());
                if (ancientOptions[0].Length == 0 || ancientOptions[2].Length == 0)
                    context = null;
                status.Text = context is null
                    ? Text("第二幕或第三幕没有可用的开幕先古。", "Act II or Act III has no eligible opening Ancient.")
                    : Text($"当前角色 · 进阶 {screen.Lobby.Ascension}",
                        $"Current character · Ascension {screen.Lobby.Ascension}");
            }
            catch (Exception error)
            {
                context = null;
                ReportError(error);
            }
        }
        else status.Text = Text("请选定角色和标准模式，并启用扩展地图。", "Select a character and Standard mode with expanded maps enabled.");
        search.Disabled = context is null;
        SetSearching(false);
        ClearResults();
        if (!search.Disabled) search.GrabFocus();
    }

    private void PopulateAncients(Settings settings, AncientEventModel[][] available)
    {
        ancientOptions = available;
        for (int slot = 0; slot < ancientMenus.Length; slot++)
        {
            bool extra = slot % 2 == 1;
            if (extra && !settings.EnableExtraAncients) selectedAncients[slot].Clear();
            else selectedAncients[slot].IntersectWith(available[slot].Select(a => a.Id));
            UpdateAncientButton(slot);
        }
        if (!settings.EnableCompass) compass.ButtonPressed = false;
    }

    private void UpdateAncientButton(int slot)
    {
        int count = selectedAncients[slot].Count;
        ancientMenus[slot].Text = slot % 2 == 1 && !Configuration.Current.EnableExtraAncients
            ? Text("未启用", "Disabled") : count == 0
                ? Text("任意 ▾", "Any ▾") : Text($"已选 {count} 位 ▾", $"{count} selected ▾");
    }

    private void TogglePicker(int slot)
    {
        bool reopen = activePicker != slot;
        ClosePicker();
        if (!reopen) return;
        activePicker = slot;
        if (slot == -1)
        {
            foreach (int key in Enumerable.Range(1, 12))
            {
                var button = new Button { Text = $"F{key}", Disabled = key == SeedRollHotkey.FunctionKey };
                button.Pressed += () => SaveHotkey(key);
                picker.AddChild(button);
            }
        }
        else
        {
            foreach (var ancient in ancientOptions[slot])
            {
                var button = new CheckBox
                {
                    Text = ancient.Title.GetFormattedText(),
                    ButtonPressed = selectedAncients[slot].Contains(ancient.Id)
                };
                button.Toggled += pressed =>
                {
                    if (pressed) selectedAncients[slot].Add(ancient.Id);
                    else selectedAncients[slot].Remove(ancient.Id);
                    UpdateAncientButton(slot);
                };
                picker.AddChild(button);
            }
        }
        var close = new Button { Text = Text("收起", "Done") };
        close.Pressed += ClosePicker;
        picker.AddChild(close);
        picker.Show();
    }

    private void SaveHotkey(int key)
    {
        try
        {
            Configuration.Save(Configuration.Current with { SeedRollFunctionKey = key });
            hotkey.Text = $"Ctrl+Shift+F{key} ▾";
            if (context is not null)
            {
                context = new(screen.Lobby, Configuration.Current);
                ClearResults();
            }
        }
        catch (Exception error) { Log.Warn($"[SpireRecharted] Could not save seed search shortcut: {error.Message}"); }
        ClosePicker();
    }

    private void ClosePicker()
    {
        activePicker = null;
        picker.Hide();
        foreach (Node choice in picker.GetChildren())
        {
            picker.RemoveChild(choice);
            choice.QueueFree();
        }
    }

    private void ClearResults()
    {
        foreach (Node row in results.GetChildren())
        {
            results.RemoveChild(row);
            row.QueueFree();
        }
    }

    private async Task RunSearch()
    {
        if (context is not { } current || !current.IsCurrent(screen.Lobby))
        {
            Open();
            return;
        }
        var conditions = new SeedRollConditions(selectedAncients.Select(ids => ids.ToHashSet()).ToArray(),
            threeBosses.ButtonPressed, singleBossExit.ButtonPressed, earlySupplies.ButtonPressed, compass.ButtonPressed);
        ClearResults();
        SetSearching(true);
        int ticket = ++generation;
        int found = 0, attempts = 0;
        var clock = Stopwatch.StartNew();
        try
        {
            while (attempts < AttemptLimit && found < ResultLimit && current.IsCurrent(screen.Lobby))
            {
                attempts++;
                string seed = SeedHelper.CanonicalizeSeed(SeedHelper.GetRandomSeed());
                if (current.Evaluate(seed, conditions) is { } match)
                {
                    AddMatch(match, current);
                    found++;
                }
                if (clock.ElapsedMilliseconds < 7) continue;
                status.Text = Text($"已检查 {attempts} 个 · 找到 {found} 个", $"Checked {attempts} · found {found}");
                await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
                if (generation != ticket) return;
                clock.Restart();
            }
            if (!current.IsCurrent(screen.Lobby))
                status.Text = Text("开局设置已变化，请重新打开面板。", "Run setup changed. Reopen the panel.");
            else if (found == 0)
                status.Text = Text($"已检查 {attempts} 个，未找到。可以放宽条件或再搜一次。",
                    $"No match in {attempts} seeds. Adjust the filters or search again.");
            else status.Text = Text($"已检查 {attempts} 个 · 找到 {found} 个", $"Checked {attempts} · found {found}");
        }
        catch (Exception error)
        {
            if (generation == ticket) ReportError(error);
        }
        finally
        {
            if (generation == ticket) SetSearching(false);
        }
    }

    private void AddMatch(SeedRollResult match, SeedRollSearch current)
    {
        var row = new HBoxContainer();
        results.AddChild(row);
        string JoinAncients(int start) => string.Join(" / ", match.Ancients.Skip(start).Take(2)
            .Select(ancient => ancient?.Title.GetFormattedText() ?? "—"));
        string summary = Text($"{match.Seed} · 二幕 {JoinAncients(0)} · 三幕 {JoinAncients(2)}\n一幕最多 {match.FirstActBosses} Boss",
            $"{match.Seed} · Act II {JoinAncients(0)} · Act III {JoinAncients(2)}\nAct I up to {match.FirstActBosses} Bosses");
        if (match.SecondActSingleBossExit) summary += Text(" · 二幕有单 Boss 出口", " · Act II one-Boss exit");
        if (match.EarlySupplies) summary += Text(" · 前 8 层同路有商店和火堆", " · early shop and rest");
        if (match.Compass) summary += Text(" · 罗盘需选到奖励", " · Compass reward required");
        row.AddChild(new Label { Text = summary, SizeFlagsHorizontal = SizeFlags.ExpandFill, AutowrapMode = TextServer.AutowrapMode.WordSmart });
        var use = new Button { Text = Text("使用种子", "Use seed") };
        use.Pressed += () =>
        {
            if (!current.IsCurrent(screen.Lobby))
            {
                status.Text = Text("开局设置已变化，请重新搜索。", "Run setup changed. Search again.");
                return;
            }
            screen.Lobby.SetSeed(match.Seed);
            screen.GetNode<LineEdit>("%SeedInput").Text = match.Seed;
            Close();
        };
        row.AddChild(use);
    }

    private void ReportError(Exception error)
    {
        Log.Warn($"[SpireRecharted] Seed search: {error.GetBaseException().Message}");
        status.Text = Text("筛选失败，详情见游戏日志。", "Seed search failed. See the game log.");
    }

    private void SetSearching(bool active)
    {
        searching = active;
        Settings settings = Configuration.Current;
        for (int slot = 0; slot < ancientMenus.Length; slot++)
            ancientMenus[slot].Disabled = active || context is null || (slot % 2 == 1 && !settings.EnableExtraAncients);
        threeBosses.Disabled = singleBossExit.Disabled = earlySupplies.Disabled = hotkey.Disabled = active;
        compass.Disabled = active || !settings.EnableCompass;
        if (active) ClosePicker();
        search.Text = active ? Text("取消搜索", "Cancel search") : Text("开始找种子", "Search seeds");
    }

    private void CancelSearch()
    {
        generation++;
        if (searching) status.Text = Text("已取消搜索。", "Search cancelled.");
        SetSearching(false);
    }

    internal void Close()
    {
        CancelSearch();
        ClosePicker();
        Hide();
    }
}
