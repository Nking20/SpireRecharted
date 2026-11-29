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
        EnableDynamicHealth = false, EnableBossHealth = false
    };
    private static readonly ConditionalWeakTable<IRunState, Settings> snapshots = new();
    private static readonly ConditionalWeakTable<IRunState, object> savedSnapshots = new();

    internal static Settings Current { get; private set; } = new();
    internal static Settings ForRun(IRunState state) => snapshots.GetValue(state, _ => Current);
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

    private static string SnapshotPath(SerializableRun save, ulong seed)
    {
        int profile = SaveManager.Instance.IsProfileInitialized ? SaveManager.Instance.CurrentProfileId : 0;
        string name = FormattableString.Invariant($"{save.PlatformType}-{profile}-{save.StartTime}-{seed:X16}.json");
        return Path.Combine(ProjectSettings.GlobalizePath("user://SpireRecharted/runs"), name);
    }

    internal static Settings ForMultiplayerSave(SerializableRun save)
    {
        string path = SnapshotPath(save, RunRngSet.FromSave(save.SerializableRng).Seed);
        if (File.Exists(path)) return Read(path);

        // Old co-op saves used the game's normal rules; keep them playable as-is.
        var savedMap = save.Acts.ElementAtOrDefault(save.CurrentActIndex)?.SavedMap;
        if (savedMap is not null && ExpandedMap.IsExpanded(new SavedActMap(savedMap)))
            throw new InvalidDataException("Missing Spire Recharted settings for this multiplayer save.");
        return Vanilla;
    }

    [HarmonyPatch(typeof(RunManager), nameof(RunManager.SetUpNewSingleplayer))]
    private static class NewRun
    {
        private static void Prefix(RunState state) => _ = ForRun(state);
    }

    [HarmonyPatch(typeof(RunState), nameof(RunState.FromSerializable))]
    private static class LoadRun
    {
        private static void Postfix(SerializableRun save, RunState __result)
        {
            if (__result.Players.Count != 1) return;
            Settings settings;
            try
            {
                string path = SnapshotPath(save, __result.Rng.Seed);
                if (File.Exists(path))
                {
                    snapshots.Add(__result, Read(path));
                    savedSnapshots.Add(__result, new object());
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
                    EnableMod = true, EnableExpandedMaps = true, EnableExtraAncients = true, MapColumns = savedMap.GridWidth,
                    EnableDynamicHealth = true, NormalHealthGrowth = 4, EliteHealthBonus = 10, EliteHealthGrowth = 6,
                    EnableBossHealth = true, ActOneBossHealthBonus = 10, ActTwoBossHealthBonus = 15, ActThreeBossHealthBonus = 20
                }
                : Vanilla;
            snapshots.Add(__result, settings);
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
            try
            {
                Write(SnapshotPath(__result, state.Rng.Seed), ForRun(state));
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

            void Percent(string key, MenuText label, Func<Settings, int> read, Func<Settings, int, Settings> edit)
            {
                string Display(Settings settings) => read(settings).ToString(CultureInfo.InvariantCulture);
                object entry = Entry(key, label, "TextInput", Display(defaults));
                values.Add((key, Display(Configuration.Current)));
                SetText(entry, "Description", "Descriptions", PercentHint);
                Set(entry, "MaxLength", 3);
                Set(entry, "Validator", (Func<object, bool>)(input => ParsePercent(input, out _)));
                Set(entry, "OnChanged", (Action<object>)(value => Change(key, value,
                    input => ParsePercent(input, out int percentage) ? edit(Configuration.Current, percentage) : null,
                    Display)));
            }

            AddOptions(Toggle, Percent, (key, label) => Entry(key, label, "Header", false));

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
                (key, label, read, edit) => slider.Invoke(section,
                    [key, Text(label), Binding(key, read, edit, value => value.ToString(CultureInfo.InvariantCulture)),
                     0, Settings.MaxPercent, 1, null, nextRun]),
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
        Action<string, MenuText, Func<Settings, int>, Func<Settings, int, Settings>> percent,
        Action<string, MenuText> header)
    {
        toggle(nameof(Settings.EnableMod), new("启用重绘尖塔", "啟用重繪尖塔", "Enable Spire Recharted"),
            s => s.EnableMod, (s, v) => s with { EnableMod = v });
        toggle(nameof(Settings.EnableExpandedMaps), new("启用扩展地图", "啟用擴展地圖", "Expanded maps"),
            s => s.EnableExpandedMaps, (s, v) => s with { EnableExpandedMaps = v });
        toggle("SevenColumnMaps", new("七列地图（全部三幕）", "七列地圖（全部三幕）", "Seven-column maps (all acts)"),
            s => s.MapColumns == 7, (s, v) => s with { MapColumns = v ? 7 : 5 });
        toggle(nameof(Settings.EnableExtraAncients), new("额外先古", "額外先古", "Extra Ancients"),
            s => s.EnableExtraAncients, (s, v) => s with { EnableExtraAncients = v });
        toggle(nameof(Settings.EnableNeowTwoPicks), new("涅奥 5 选 2", "涅奧 5 選 2", "Neow: Pick two of five"),
            s => s.EnableNeowTwoPicks, (s, v) => s with { EnableNeowTwoPicks = v });
        header("DynamicHealthGroup", new("怪物动态生命值", "怪物動態生命值", "Dynamic monster HP"));
        toggle(nameof(Settings.EnableDynamicHealth), new("启用", "啟用", "Enabled"),
            s => s.EnableDynamicHealth, (s, v) => s with { EnableDynamicHealth = v });
        percent(nameof(Settings.NormalHealthGrowth), new("普通怪每场成长（%）", "普通怪每場成長（%）", "Normal growth per fight (%)"),
            s => s.NormalHealthGrowth, (s, v) => s with { NormalHealthGrowth = v });
        percent(nameof(Settings.EliteHealthBonus), new("每幕首场精英加成（%）", "每幕首場精英加成（%）", "First elite of each act (%)"),
            s => s.EliteHealthBonus, (s, v) => s with { EliteHealthBonus = v });
        percent(nameof(Settings.EliteHealthGrowth), new("第一幕精英每场成长（%）", "第一幕精英每場成長（%）", "Act I elite growth per fight (%)"),
            s => s.EliteHealthGrowth, (s, v) => s with { EliteHealthGrowth = v });
        header("BossHealthGroup", new("首领生命值增强", "首領生命值增強", "Boss HP bonus"));
        toggle(nameof(Settings.EnableBossHealth), new("启用", "啟用", "Enabled"),
            s => s.EnableBossHealth, (s, v) => s with { EnableBossHealth = v });
        percent(nameof(Settings.ActOneBossHealthBonus), new("第一幕（%）", "第一幕（%）", "Act I (%)"),
            s => s.ActOneBossHealthBonus, (s, v) => s with { ActOneBossHealthBonus = v });
        percent(nameof(Settings.ActTwoBossHealthBonus), new("第二幕（%）", "第二幕（%）", "Act II (%)"),
            s => s.ActTwoBossHealthBonus, (s, v) => s with { ActTwoBossHealthBonus = v });
        percent(nameof(Settings.ActThreeBossHealthBonus), new("第三幕基础加成（最终首领另加 15 个百分点）", "第三幕基礎加成（最終首領另加 15 個百分點）", "Act III base bonus (final Boss: +15 points)"),
            s => s.ActThreeBossHealthBonus, (s, v) => s with { ActThreeBossHealthBonus = v });
    }

    private static bool ParsePercent(object value, out int percentage) =>
        int.TryParse(Convert.ToString(value, CultureInfo.InvariantCulture), NumberStyles.None,
            CultureInfo.InvariantCulture, out percentage) && Settings.IsValidPercent(percentage);
}
