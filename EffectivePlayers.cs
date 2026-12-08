namespace SpireRecharted;

internal sealed record EffectiveParty(int Actual, int Effective)
{
    internal bool Active => Actual is >= 1 and <= 4 && Effective is >= 1 and <= 8 && Actual != Effective;
}

internal enum RewardedEncounter { Ordinary, Elite, Boss }

internal readonly record struct RewardRotation(int CombatCards, int EliteRelics, int BossCards)
{
    internal RewardRotation After(RewardedEncounter encounter) => encounter switch
    {
        RewardedEncounter.Ordinary => this with { CombatCards = CombatCards + 1 },
        RewardedEncounter.Elite => this with { CombatCards = CombatCards + 1, EliteRelics = EliteRelics + 1 },
        RewardedEncounter.Boss => this with { BossCards = BossCards + 1 },
        _ => throw new ArgumentOutOfRangeException(nameof(encounter))
    };
}

internal static class EffectivePlayerRules
{
    private const int ChestGoldMaxGap = 8;

    internal static int Gold(int baseGold, EffectiveParty party) =>
        party.Effective <= party.Actual ? baseGold :
        (int)Math.Min(int.MaxValue, ((long)baseGold * party.Effective + party.Actual / 2) / party.Actual);

    internal static int[] ChestGold(EffectiveParty party, bool poverty, MapRandom random)
    {
        int total = 0;
        for (int i = 0; i < party.Effective; i++)
        {
            int roll = 42 + random.Next(11);
            total += poverty ? roll * 3 / 4 : roll;
        }
        if (party.Actual == 1) return [total];

        int[] shares = new int[party.Actual];
        // With a gap limit, any valid share lies within this distance of the mean.
        int slack = ChestGoldMaxGap * (party.Actual - 1);
        int minShare = Math.Max(0, (total - slack + party.Actual - 1) / party.Actual);
        int maxShare = (total + slack) / party.Actual;
        for (int attempt = 0; attempt < 128; attempt++)
        {
            int remaining = total;
            for (int slot = 0; slot < shares.Length - 1; slot++)
            {
                shares[slot] = minShare + random.Next(maxShare - minShare + 1);
                remaining -= shares[slot];
            }
            shares[^1] = remaining;
            if (remaining >= minShare && remaining <= maxShare && shares.Max() - shares.Min() <= ChestGoldMaxGap)
                return shares;
        }

        // Keep a fair split even if the random draws repeatedly missed the valid range.
        Array.Fill(shares, total / shares.Length);
        int start = random.Next(shares.Length);
        for (int i = 0; i < total % shares.Length; i++)
            shares[(start + i) % shares.Length]++;
        return shares;
    }

    internal static int[] Shares(EffectiveParty party, int priorRewards)
    {
        int whole = Math.Max(party.Actual, party.Effective);
        int[] counts = Enumerable.Repeat(whole / party.Actual, party.Actual).ToArray();
        int remainder = whole % party.Actual;
        int start = (priorRewards % party.Actual) * remainder % party.Actual;
        for (int i = 0; i < remainder; i++)
            counts[(start + i) % party.Actual]++;
        return counts;
    }

    internal static int PotionCount(EffectiveParty party, double baseChance, double roll, bool forced)
    {
        double expected = Math.Clamp(baseChance, 0, 1) * party.Effective / party.Actual;
        int whole = (int)expected;
        int count = whole + (roll < expected - whole ? 1 : 0);
        return forced ? Math.Max(1, count) : count;
    }
}
