using System.Globalization;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Text.Json;
using Godot;
using HarmonyLib;
using MegaCrit.Sts2.Core.Localization;
using MegaCrit.Sts2.Core.Logging;
using MegaCrit.Sts2.Core.Map;
using MegaCrit.Sts2.Core.Multiplayer.Game;
using MegaCrit.Sts2.Core.Runs;
using MegaCrit.Sts2.Core.Saves;

namespace SpireRecharted;

internal static class Configuration
{
    private static readonly JsonSerializerOptions json = new() { WriteIndented = true };
    internal static readonly string PathToSettings =
        Path.Combine(Path.GetDirectoryName(typeof(Plugin).Assembly.Location)!, "settings.json");
    internal static readonly Settings Vanilla = new()
    {
        EnableMod = false, EnableExpandedMaps = false, EnableExtraAncients = false, EnableNeowTwoPicks = false,
        EnableDynamicHealth = false
    };
    private static readonly ConditionalWeakTable<IRunState, Settings> snapshots = new();
    private static readonly ConditionalWeakTable<IRunState, object> savedSnapshots = new();
    private sealed record ActiveRunSnapshot(RunIdentity Identity, GameMode Mode, ulong[] Roster, Settings Settings);
    private static ActiveRunSnapshot? activeSnapshot;
    private static readonly AccessTools.FieldRef<RunManager, long> startTime =
        AccessTools.FieldRefAccess<RunManager, long>("_startTime");

    internal static Settings Current { get; private set; } = new();
    internal static Settings ForRun(IRunState state)
    {
        if (snapshots.TryGetValue(state, out var bound)) return bound;
        if (state is RunState run && RunManager.Instance is { } manager &&
            ReferenceEquals(manager.DebugOnlyGetState(), run) &&
            FindActiveSnapshot(run, startTime(manager)) is { } active)
        {
            BindRun(run, active);
            return active;
        }
        return Current;
    }
    internal static void BindRun(RunState state, Settings settings)
    {
        snapshots.Remove(state);
        snapshots.Add(state, settings);
    }

    internal static void Load()
    {
        try
        {
            string source = PathToSettings;
            if (!File.Exists(source))
            {
                string parent = Path.GetDirectoryName(Path.GetDirectoryName(source)!)!;
                source = Path.Combine(parent, "FiveColumnSpire", "settings.json");
            }
            if (File.Exists(source)) Current = Read(source);
        }
        catch (Exception error)
        {
            Log.Warn($"[SpireRecharted] 配置无效，使用默认值 / Invalid settings: {error.Message}");
        }
    }

    internal static void Save(Settings settings)
    {
        settings.Validate();
        Write(PathToSettings, settings);
        Current = settings;
    }

    private static Settings Read(string path)
    {
        var settings = JsonSerializer.Deserialize<Settings>(File.ReadAllText(path))
            ?? throw new InvalidDataException("Missing settings object");
        settings.Validate();
        return settings;
    }

    private static void Write(string path, Settings settings)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        string temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            File.WriteAllText(temporary, JsonSerializer.Serialize(settings, json));
            File.Move(temporary, path, overwrite: true);
        }
        finally
        {
            if (File.Exists(temporary)) File.Delete(temporary);
        }
    }

    private readonly record struct RunIdentity(int Profile, long Started, ulong Seed, int Players)
    {
        internal string LegacySuffix => FormattableString.Invariant($"-{Profile}-{Started}-{Seed:X16}.json");
        internal string SnapshotName => FormattableString.Invariant($"run-{Profile}-{Started}-{Seed:X16}-{Players}.json");
    }

    private static int Profile => SaveManager.Instance.IsProfileInitialized ? SaveManager.Instance.CurrentProfileId : 0;
    private static string SnapshotDirectory => ProjectSettings.GlobalizePath("user://SpireRecharted/runs");
    private static RunIdentity Identity(IRunState run, long started) =>
        new(Profile, started, run.Rng.Seed, run.Players.Count);

    internal static Settings? FindActiveSnapshot(IRunState run, long started) =>
        activeSnapshot is { } active && active.Identity == Identity(run, started) && active.Mode == run.GameMode &&
        active.Roster.SequenceEqual(run.Players.Select(player => player.NetId)) ? active.Settings : null;

    private static Settings? ReadRunSnapshot(RunIdentity identity, string? platform = null)
    {
        string directory = SnapshotDirectory;
        string canonical = Path.Combine(directory, identity.SnapshotName);
        if (File.Exists(canonical)) return Read(canonical);
        if (!Directory.Exists(directory)) return null;
        // Old snapshots included the transport platform, which is allowed to differ in replay checkpoints.
        string? legacy = platform is null ? null : Path.Combine(directory, platform + identity.LegacySuffix);
        if (legacy is null || !File.Exists(legacy))
        {
            string[] matches = Directory.EnumerateFiles(directory, "*" + identity.LegacySuffix).Take(2).ToArray();
            if (matches.Length != 1) return null;
            legacy = matches[0];
        }

        using var document = JsonDocument.Parse(File.ReadAllText(legacy));
        Settings settings = document.RootElement.Deserialize<Settings>() ?? throw new InvalidDataException("Missing settings object");
        settings.Validate();
        // A pre-effective-count save has no per-party setting; recover only values recorded by a supporting version.
        if (settings.LockedEffectiveParty is null && document.RootElement.TryGetProperty(nameof(Settings.EffectiveSoloPlayers), out _))
            settings = settings.LockForNewParty(identity.Players);
        return settings;
    }

    internal static Settings ForMultiplayerSave(SerializableRun save)
    {
        var identity = new RunIdentity(Profile, save.StartTime, RunRngSet.FromSave(save.SerializableRng).Seed, save.Players.Count);
        if (ReadRunSnapshot(identity, save.PlatformType.ToString()) is { } settings) return settings;

        // Old co-op saves used the game's normal rules; keep them playable as-is.
        var savedMap = save.Acts.ElementAtOrDefault(save.CurrentActIndex)?.SavedMap;
        if (savedMap is not null && ExpandedMap.IsExpanded(new SavedActMap(savedMap)))
            throw new InvalidDataException("Missing Spire Recharted settings for this multiplayer save.");
        return Vanilla;
    }

    [HarmonyPatch(typeof(RunManager), nameof(RunManager.SetUpNewSingleplayer))]
    private static class NewRun
    {
        private static void Prefix(RunState state) => BindRun(state, Current.LockForNewParty(state.Players.Count));
    }

    [HarmonyPatch(typeof(RunManager), "InitializeShared")]
    private static class InitializeRun
    {
        private static void Prefix(RunManager __instance, INetGameService netService, long startTime)
        {
            if (__instance.DebugOnlyGetState() is not { } run) return;
            if (!snapshots.TryGetValue(run, out var bound))
            {
                try
                {
                    bound = FindActiveSnapshot(run, startTime);
                    if (bound is null && run.Players.Count == 1 && netService.Type == NetGameType.Singleplayer)
                        bound = ReadRunSnapshot(Identity(run, startTime));
                    if (bound is not null) BindRun(run, bound);
                }
                catch (Exception error)
                {
                    Log.Warn($"[SpireRecharted] Cannot restore run settings during setup: {error.Message}");
                }
            }
            if (bound is not null)
                activeSnapshot = new(Identity(run, startTime), run.GameMode,
                    run.Players.Select(player => player.NetId).ToArray(), bound);
        }
    }

    [HarmonyPatch(typeof(RunState), nameof(RunState.FromSerializable))]
    private static class LoadRun
    {
        private static void Postfix(SerializableRun save, RunState __result)
        {
            if (FindActiveSnapshot(__result, save.StartTime) is { } active)
            {
                BindRun(__result, active);
                return;
            }
            if (__result.Players.Count != 1) return;
            Settings settings;
            try
            {
                var snapshot = ReadRunSnapshot(Identity(__result, save.StartTime), save.PlatformType.ToString());
                if (snapshot is not null)
                {
                    BindRun(__result, snapshot);
                    return;
                }
            }
            catch (Exception error)
            {
                Log.Warn($"[SpireRecharted] Cannot read run settings: {error.Message}");
            }

            // Legacy saves carry their map, but no configuration snapshot.
            var savedMap = save.Acts.ElementAtOrDefault(save.CurrentActIndex)?.SavedMap;
            settings = savedMap is not null && ExpandedMap.IsExpanded(new SavedActMap(savedMap))
                ? Current with
                {
                    EnableMod = true, EnableExpandedMaps = true, EnableExtraAncients = true,
                    EnableDynamicHealth = true, NormalHealthGain = 1, EliteHealthGain = 2, BossHealthGain = 5,
                    LockedEffectiveParty = null
                }
                : Vanilla;
            BindRun(__result, settings);
        }
    }

    [HarmonyPatch(typeof(RunManager), nameof(RunManager.ToSave))]
    private static class SaveRun
    {
        private static void Postfix(RunManager __instance, SerializableRun __result)
        {
            var state = __instance.DebugOnlyGetState();
            if (state is null || !Plugin.SupportsMode(state) || savedSnapshots.TryGetValue(state, out _)) return;
            if (__instance.NetService.Type == NetGameType.Client) return;
            // A preview or a rebuilding run must never replace the authoritative snapshot with global preferences.
            if (!snapshots.TryGetValue(state, out var bound)) return;
            try
            {
                string path = Path.Combine(SnapshotDirectory, Identity(state, __result.StartTime).SnapshotName);
                if (!File.Exists(path)) Write(path, bound);
                savedSnapshots.Add(state, new object());
            }
            catch (Exception error)
            {
                Log.Warn($"[SpireRecharted] Cannot save run settings: {error.Message}");
            }
        }
    }
}

internal static class ModConfigIntegration
{
    private const string Id = "SpireRecharted";
    private static readonly MenuText Title = new("重绘尖塔", "重繪尖塔", "Spire Recharted");
    private static readonly MenuText NextRun = new("下一局生效。", "下一局生效。", "Applies to the next run.");
    private static readonly MenuText PercentHint = new(
        "请输入 0–200 的整数百分比。下一局生效。", "請輸入 0–200 的整數百分比。下一局生效。",
        "Enter an integer from 0 to 200. Applies to the next run.");
    private static readonly MenuText EffectiveHint = new(
        "输入 1–8 的整数。下一局调整敌人难度和部分奖励，实际人数和多人专属卡池照常。",
        "輸入 1–8 的整數。下一局調整敵人難度和部分獎勵，實際人數和多人專屬卡池照常。",
        "Enter an integer from 1 to 8. Adjusts enemy difficulty and some rewards next run. Party size and multiplayer card pools keep their usual rules.");
    private static Action<string, object>? syncModConfig;

    private readonly record struct MenuText(string Simplified, string Traditional, string English)
    {
        internal string Resolve() => LocManager.Instance?.Language switch
        {
            "zhs" => Simplified,
            "zht" => Traditional,
            _ => English
        };

        // ModConfig accepts both the game's language IDs and the normalized locale names.
        internal Dictionary<string, string> Translations() => new(StringComparer.OrdinalIgnoreCase)
        {
            ["zhs"] = Simplified,
            ["zh-CN"] = Simplified,
            ["zh-Hans"] = Simplified,
            ["zht"] = Traditional,
            ["zh-TW"] = Traditional,
            ["zh-Hant"] = Traditional,
            ["zh"] = Simplified
        };
    }

    internal static void RegisterIfAvailable()
    {
        RegisterRitsuLib();
        var api = AccessTools.TypeByName("ModConfig.ModConfigApi");
        if (api is null) return;
        try
        {
            Type entryType = api.Assembly.GetType("ModConfig.ConfigEntry", throwOnError: true)!;
            Type configType = api.Assembly.GetType("ModConfig.ConfigType", throwOnError: true)!;
            Type arrayType = entryType.MakeArrayType();
            var localizedRegister = api.GetMethod("Register", [typeof(string), typeof(string), typeof(Dictionary<string, string>), arrayType]);
            MethodInfo setValue = api.GetMethod("SetValue", [typeof(string), typeof(string), typeof(object)])!;
            var entries = new List<object>();
            var values = new List<(string Key, object Value)>();
            bool syncing = false;
            var defaults = new Settings();

            object Entry(string key, MenuText label, string type, object value)
            {
                object entry = Activator.CreateInstance(entryType)!;
                Set(entry, "Key", key);
                SetText(entry, "Label", "Labels", label);
                Set(entry, "Type", Enum.Parse(configType, type));
                Set(entry, "DefaultValue", value);
                entries.Add(entry);
                return entry;
            }

            void Set(object entry, string property, object value) => entryType.GetProperty(property)!.SetValue(entry, value);

            void SetText(object entry, string field, string translationsField, MenuText text)
            {
                var translations = entryType.GetProperty(translationsField);
                Set(entry, field, translations is null ? text.Resolve() : text.English);
                translations?.SetValue(entry, text.Translations());
            }

            void Change(string key, object input, Func<object, Settings?> edit, Func<Settings, object> read)
            {
                if (syncing) return;
                try
                {
                    if (edit(input) is { } updated)
                    {
                        Configuration.Save(updated);
                        return;
                    }
                    Log.Warn($"[SpireRecharted] 配置值无效 / Invalid setting: {key}");
                }
                catch (Exception error)
                {
                    Log.Warn($"[SpireRecharted] 配置未保存 / Could not save setting: {error.Message}");
                }
                Callable.From(() => Sync(key, read(Configuration.Current))).CallDeferred();
            }

            void Sync(string key, object value)
            {
                syncing = true;
                try { setValue.Invoke(null, [Id, key, value]); }
                finally { syncing = false; }
            }

            void Toggle(string key, MenuText label, Func<Settings, bool> read, Func<Settings, bool, Settings> edit)
            {
                object entry = Entry(key, label, "Toggle", read(defaults));
                values.Add((key, read(Configuration.Current)));
                SetText(entry, "Description", "Descriptions", NextRun);
                Set(entry, "OnChanged", (Action<object>)(value => Change(key, value,
                    input => input is bool enabled ? edit(Configuration.Current, enabled) : null,
                    settings => read(settings))));
            }

            void Integer(string key, MenuText label, Func<Settings, int> read, Func<Settings, int, Settings> edit,
                int min, int max, MenuText hint)
            {
                string Display(Settings settings) => read(settings).ToString(CultureInfo.InvariantCulture);
                object entry = Entry(key, label, "TextInput", Display(defaults));
                values.Add((key, Display(Configuration.Current)));
                SetText(entry, "Description", "Descriptions", hint);
                Set(entry, "MaxLength", max.ToString(CultureInfo.InvariantCulture).Length);
                Set(entry, "Validator", (Func<object, bool>)(input => ParseInteger(input, min, max, out _)));
                Set(entry, "OnChanged", (Action<object>)(value => Change(key, value,
                    input => ParseInteger(input, min, max, out int number) ? edit(Configuration.Current, number) : null,
                    Display)));
            }

            AddOptions(Toggle, Integer, (key, label) => Entry(key, label, "Header", false));

            Array typedEntries = Array.CreateInstance(entryType, entries.Count);
            for (int i = 0; i < entries.Count; i++) typedEntries.SetValue(entries[i], i);
            if (localizedRegister is not null)
                localizedRegister.Invoke(null, [Id, Title.English, Title.Translations(), typedEntries]);
            else
                api.GetMethod("Register", [typeof(string), typeof(string), arrayType])!
                    .Invoke(null, [Id, Title.Resolve(), typedEntries]);
            foreach (var (key, value) in values) Sync(key, value);
            syncModConfig = Sync;
        }
        catch (Exception error)
        {
            Log.Warn($"[SpireRecharted] ModConfig registration failed: {error.GetBaseException().Message}");
        }
    }

    private static void RegisterRitsuLib()
    {
        var builderType = AccessTools.TypeByName("STS2RitsuLib.Settings.ModSettingsPageBuilder");
        if (builderType is null) return;
        try
        {
            var assembly = builderType.Assembly;
            Type Find(string name) => assembly.GetType("STS2RitsuLib.Settings." + name, throwOnError: true)!;
            var sectionType = Find("ModSettingsSectionBuilder");
            var textType = Find("ModSettingsText");
            var dynamicText = textType.GetMethod("Dynamic", [typeof(Func<string>)]);
            var literal = textType.GetMethod("Literal", [typeof(string)])!;
            object Text(MenuText label) => dynamicText is not null
                ? dynamicText.Invoke(null, [(Func<string>)label.Resolve])!
                : literal.Invoke(null, [label.Resolve()])!;
            var callbackType = Find("ModSettingsCallbackValueBinding`1");
            var scopeType = callbackType.GetConstructors().Single().GetParameters()[2].ParameterType;
            object global = Enum.Parse(scopeType, "Global");
            var toggle = sectionType.GetMethod("AddToggle")!;
            var slider = sectionType.GetMethod("AddIntSlider")!;
            var header = sectionType.GetMethod("AddHeader")!;
            var nextRun = Text(NextRun);

            object Binding<T>(string key, Func<Settings, T> read, Func<Settings, T, Settings> edit,
                Func<T, object> modConfigValue)
            {
                Func<T> get = () => read(Configuration.Current);
                Action<T> set = value =>
                {
                    Configuration.Save(edit(Configuration.Current, value));
                    syncModConfig?.Invoke(key, modConfigValue(value));
                };
                return Activator.CreateInstance(callbackType.MakeGenericType(typeof(T)),
                    Id, key, global, get, set, (Action)(() => { }))!;
            }

            Action<object> configure = section => AddOptions(
                (key, label, read, edit) => toggle.Invoke(section,
                    [key, Text(label), Binding(key, read, edit, value => value), nextRun, null]),
                (key, label, read, edit, min, max, hint) => slider.Invoke(section,
                    [key, Text(label), Binding(key, read, edit, value => value.ToString(CultureInfo.InvariantCulture)),
                     min, max, 1, null, Text(hint)]),
                (key, label) => header.Invoke(section, [key, Text(label), null]));
            object builder = Activator.CreateInstance(builderType, Id, "general")!;
            builderType.GetMethod("WithTitle")!.Invoke(builder, [Text(Title)]);
            builderType.GetMethod("WithModDisplayName")!.Invoke(builder, [Text(Title)]);
            builderType.GetMethod("AddSection")!.Invoke(builder, ["general", configure]);
            object page = builderType.GetMethod("Build")!.Invoke(builder, null)!;
            Find("ModSettingsRegistry").GetMethod("Register", [page.GetType()])!.Invoke(null, [page]);
            Log.Info("[SpireRecharted] Registered settings in the RitsuLib Mods menu.");
        }
        catch (Exception error)
        {
            Log.Warn($"[SpireRecharted] RitsuLib settings registration failed: {error.GetBaseException().Message}");
        }
    }

    private static void AddOptions(
        Action<string, MenuText, Func<Settings, bool>, Func<Settings, bool, Settings>> toggle,
        Action<string, MenuText, Func<Settings, int>, Func<Settings, int, Settings>, int, int, MenuText> integer,
        Action<string, MenuText> header)
    {
        void Percent(string key, MenuText label, Func<Settings, int> read, Func<Settings, int, Settings> edit) =>
            integer(key, label, read, edit, 0, Settings.MaxPercent, PercentHint);
        toggle(nameof(Settings.EnableMod), new("启用重绘尖塔", "啟用重繪尖塔", "Enable Spire Recharted"),
            s => s.EnableMod, (s, v) => s with { EnableMod = v });
        toggle(nameof(Settings.EnableExpandedMaps), new("启用扩展地图", "啟用擴展地圖", "Expanded maps"),
            s => s.EnableExpandedMaps, (s, v) => s with { EnableExpandedMaps = v });
        integer(nameof(Settings.ShopFloorGap), new("商店最小楼层间距", "商店最小樓層間距", "Minimum shop floor gap"),
            s => s.ShopFloorGap, (s, v) => s with { ShopFloorGap = v }, Settings.MinShopFloorGap, Settings.MaxShopFloorGap,
            new("常规扩展图的商店楼层号至少相差几层。空间不足时可缩短间距。下一局生效。",
                "常規擴展圖的商店樓層號至少相差幾層。空間不足時可縮短間距。下一局生效。",
                "Minimum floor-number difference between shops on regular expanded maps. Tight layouts may use a smaller gap. Applies to the next run."));
        toggle(nameof(Settings.EnableExtraAncients), new("额外先古", "額外先古", "Extra Ancients"),
            s => s.EnableExtraAncients, (s, v) => s with { EnableExtraAncients = v });
        toggle(nameof(Settings.RandomizeOpeningAncients), new("随机开幕先古（限本幕）", "隨機開幕先古（限本幕）", "Randomize opening Ancients within each act"),
            s => s.RandomizeOpeningAncients, (s, v) => s with { RandomizeOpeningAncients = v });
        toggle(nameof(Settings.EnableNeowTwoPicks), new("涅奥 5 选 2", "涅奧 5 選 2", "Neow: Pick two of five"),
            s => s.EnableNeowTwoPicks, (s, v) => s with { EnableNeowTwoPicks = v });
        header("DynamicHealthGroup", new("共用生命系数", "共用生命係數", "Shared enemy HP scaling"));
        toggle(nameof(Settings.EnableDynamicHealth), new("启用", "啟用", "Enabled"),
            s => s.EnableDynamicHealth, (s, v) => s with { EnableDynamicHealth = v });
        Percent(nameof(Settings.NormalHealthGain), new("出池普通战每胜增加（%）", "出池普通戰每勝增加（%）", "Per regular fight won (%)"),
            s => s.NormalHealthGain, (s, v) => s with { NormalHealthGain = v });
        Percent(nameof(Settings.EliteHealthGain), new("精英战每胜增加（%）", "精英戰每勝增加（%）", "Per Elite fight won (%)"),
            s => s.EliteHealthGain, (s, v) => s with { EliteHealthGain = v });
        Percent(nameof(Settings.BossHealthGain), new("Boss 战每胜增加（%）", "Boss 戰每勝增加（%）", "Per Boss fight won (%)"),
            s => s.BossHealthGain, (s, v) => s with { BossHealthGain = v });
        header("EffectivePlayersGroup", new("等效玩家人数", "等效玩家人數", "Effective Player Count"));
        integer(nameof(Settings.EffectiveSoloPlayers), new("单人游戏", "單人遊戲", "Solo"),
            s => s.EffectiveSoloPlayers, (s, v) => s with { EffectiveSoloPlayers = v }, 1, 8, EffectiveHint);
        integer(nameof(Settings.EffectiveDuoPlayers), new("双人游戏", "雙人遊戲", "Two players"),
            s => s.EffectiveDuoPlayers, (s, v) => s with { EffectiveDuoPlayers = v }, 1, 8, EffectiveHint);
        integer(nameof(Settings.EffectiveTrioPlayers), new("三人游戏", "三人遊戲", "Three players"),
            s => s.EffectiveTrioPlayers, (s, v) => s with { EffectiveTrioPlayers = v }, 1, 8, EffectiveHint);
        integer(nameof(Settings.EffectiveQuartetPlayers), new("四人游戏", "四人遊戲", "Four players"),
            s => s.EffectiveQuartetPlayers, (s, v) => s with { EffectiveQuartetPlayers = v }, 1, 8, EffectiveHint);
    }

    private static bool ParseInteger(object value, int min, int max, out int number) =>
        int.TryParse(Convert.ToString(value, CultureInfo.InvariantCulture), NumberStyles.None,
            CultureInfo.InvariantCulture, out number) && number >= min && number <= max;
}
