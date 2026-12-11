using HarmonyLib;
using MegaCrit.Sts2.Core.Commands;
using MegaCrit.Sts2.Core.Entities.Players;
using MegaCrit.Sts2.Core.Entities.Relics;
using MegaCrit.Sts2.Core.Localization;
using MegaCrit.Sts2.Core.Localization.DynamicVars;
using MegaCrit.Sts2.Core.Models;
using MegaCrit.Sts2.Core.Models.RelicPools;
using MegaCrit.Sts2.Core.Saves.Runs;

namespace SpireRecharted;

public sealed class SpireRechartedAncientBlessing : RelicModel
{
    public override RelicRarity Rarity => RelicRarity.Ancient;
    public override bool IsAllowedInShops => false;
    public override bool HasUponPickupEffect => true;
    public override string PackedIconPath => "res://images/atlases/ui_atlas.sprites/top_bar/top_bar_gold.tres";
    protected override string PackedIconOutlinePath => PackedIconPath;
    protected override string BigIconPath => PackedIconPath;

    [SavedProperty]
    public ModelId? BlessingSource { get; private set; }

    [SavedProperty]
    public int BlessingGold
    {
        get => DynamicVars[nameof(BlessingGold)].IntValue;
        private set => DynamicVars[nameof(BlessingGold)].BaseValue = value;
    }

    [SavedProperty]
    public int BlessingHeal
    {
        get => DynamicVars[nameof(BlessingHeal)].IntValue;
        private set => DynamicVars[nameof(BlessingHeal)].BaseValue = value;
    }

    [SavedProperty]
    public int BlessingMaxHp
    {
        get => DynamicVars[nameof(BlessingMaxHp)].IntValue;
        private set => DynamicVars[nameof(BlessingMaxHp)].BaseValue = value;
    }

    protected override IEnumerable<DynamicVar> CanonicalVars =>
    [
        new DynamicVar(nameof(BlessingGold), 0),
        new DynamicVar(nameof(BlessingHeal), 0),
        new DynamicVar(nameof(BlessingMaxHp), 0)
    ];

    public override LocString Title
    {
        get
        {
            if (BlessingSource is not { } source || ModelDb.GetByIdOrNull<AncientEventModel>(source) is not { } ancient)
                return base.Title;

            var title = new LocString("relics", Id.Entry + ".namedTitle");
            title.Add("Ancient", ancient.Title);
            return title;
        }
    }

    internal static SpireRechartedAncientBlessing Create(AncientEventModel ancient, int heal, int gold, int maxHp)
    {
        var blessing = (SpireRechartedAncientBlessing)ModelDb.Relic<SpireRechartedAncientBlessing>().ToMutable();
        blessing.BlessingSource = ancient.Id;
        blessing.BlessingHeal = heal;
        blessing.BlessingGold = gold;
        blessing.BlessingMaxHp = maxHp;
        return blessing;
    }

    internal async Task Grant(Player player)
    {
        var creature = player.Creature;
        int oldHp = creature.CurrentHp;
        if (BlessingHeal > 0)
            await CreatureCmd.Heal(creature, BlessingHeal, playAnim: false);
        // GainMaxHp also raises current HP. Track the separate healing reward before that step.
        BlessingHeal = creature.CurrentHp - oldHp;

        int oldMaxHp = creature.MaxHp;
        await CreatureCmd.GainMaxHp(creature, BlessingMaxHp);
        BlessingMaxHp = creature.MaxHp - oldMaxHp;

        int oldGold = player.Gold;
        await PlayerCmd.GainGold(BlessingGold, player);
        BlessingGold = player.Gold - oldGold;

        await RelicCmd.Obtain(this, player);
    }

    [HarmonyPatch(typeof(EventRelicPool), "GenerateAllRelics")]
    private static class RegisterInEventPool
    {
        private static void Postfix(ref IEnumerable<RelicModel> __result) =>
            __result = __result.Append(ModelDb.Relic<SpireRechartedAncientBlessing>());
    }

    [HarmonyPatch(typeof(LocManager), nameof(LocManager.GetTable))]
    private static class Localization
    {
        private static void Postfix(LocManager __instance, string name, LocTable __result)
        {
            if (name != "relics") return;
            string entry = ModelDb.GetId(typeof(SpireRechartedAncientBlessing)).Entry;
            if (__result.IsLocalKey(entry + ".title")) return;
            var (title, namedTitle, description, flavor) = __instance.Language switch
            {
                "zhs" => ("先古的祝福", "{Ancient}的祝福", "获得时回复了 {BlessingHeal} 点生命，获得了 {BlessingGold} 金币和 {BlessingMaxHp} 点最大生命。", "先古留给你的馈赠。"),
                "zht" => ("先古的祝福", "{Ancient}的祝福", "獲得時回復了 {BlessingHeal} 點生命，獲得了 {BlessingGold} 金幣和 {BlessingMaxHp} 點最大生命。", "先古留給你的饋贈。"),
                _ => ("Ancient's Blessing", "Blessing of {Ancient}", "On pickup, recovered {BlessingHeal} HP and gained {BlessingGold} Gold and {BlessingMaxHp} Max HP.", "A gift from an Ancient.")
            };
            __result.MergeWith(new Dictionary<string, string>
            {
                [entry + ".title"] = title,
                [entry + ".namedTitle"] = namedTitle,
                [entry + ".description"] = description,
                [entry + ".flavor"] = flavor
            });
        }
    }
}
