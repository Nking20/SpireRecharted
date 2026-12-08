using System.Text.Json;
using SpireRecharted;

internal static class EffectivePlayerTests
{
    internal static int Run()
    {
        int failures = 0, checks = 0;
        void Check(bool condition, string scenario)
        {
            checks++;
            if (condition) return;
            Console.Error.WriteLine("FAIL effective players: " + scenario);
            failures++;
        }

        for (int actual = 1; actual <= 4; actual++)
        {
            for (int effective = 1; effective <= 8; effective++)
            {
                var party = new EffectiveParty(actual, effective);
                int total = Math.Max(actual, effective);
                Check(party.Active == (actual != effective), $"{actual}/{effective} native passthrough");
                int floor = total / actual;
                int remainder = total % actual;
                int nextSlot = 0;
                for (int prior = 0; prior < actual * 3; prior++)
                {
                    var expected = Enumerable.Repeat(floor, actual).ToArray();
                    for (int remaining = 0; remaining < remainder; remaining++)
                    {
                        expected[nextSlot]++;
                        nextSlot = (nextSlot + 1) % actual;
                    }
                    int[] shares = EffectivePlayerRules.Shares(party, prior);
                    Check(shares.SequenceEqual(expected) && shares.Sum() == total && shares.All(n => n >= 1),
                        $"{actual}/{effective} contiguous remainder after {prior} rewards");
                }
                Check(EffectivePlayerRules.Gold(43, party) == (int)Math.Round(43m * total / actual, MidpointRounding.AwayFromZero),
                    $"{actual}/{effective} nonnegative gold scaling and rounding");
                double mean = Enumerable.Range(0, 10000).Average(i =>
                    EffectivePlayerRules.PotionCount(party, 0.4, (i + 0.5) / 10000, false));
                Check(Math.Abs(mean - 0.4 * effective / actual) < 0.00011, $"{actual}/{effective} potion expectation");
                Check(EffectivePlayerRules.PotionCount(party, 0, 0.8, true) >= 1,
                    $"{actual}/{effective} forced potion");

                for (ulong seed = 0; seed < 48; seed++)
                foreach (bool poverty in new[] { false, true })
                {
                    var native = new MapRandom(seed);
                    int expectedGold = Enumerable.Range(0, effective).Sum(_ =>
                    {
                        int roll = 42 + native.Next(11);
                        return poverty ? roll * 3 / 4 : roll;
                    });
                    int[] shares = EffectivePlayerRules.ChestGold(party, poverty, new MapRandom(seed));
                    Check(shares.Length == actual && shares.Sum() == expectedGold && shares.Min() >= 0 &&
                        shares.Max() - shares.Min() <= 8 &&
                        shares.SequenceEqual(EffectivePlayerRules.ChestGold(party, poverty, new MapRandom(seed))),
                        $"{actual}/{effective} chest totals, gap, and replay for seed {seed} (poverty {poverty})");
                }
            }
        }

        var duo = new EffectiveParty(2, 3);
        int[] gaps = Enumerable.Range(0, 64).Select(seed =>
        {
            int[] shares = EffectivePlayerRules.ChestGold(duo, false, new MapRandom((ulong)seed));
            return shares[0] - shares[1];
        }).ToArray();
        Check(gaps.Contains(8) && gaps.Contains(-8), "either player can get eight more coins");

        var legacy = JsonSerializer.Deserialize<Settings>("{}")!;
        for (int actual = 1; actual <= 4; actual++)
            Check(legacy.LockForNewParty(actual).LockedEffectiveParty == new EffectiveParty(actual, actual),
                $"legacy defaults for {actual} players");
        Check(legacy.LockedEffectiveParty is null && legacy.LockForNewParty(5).LockedEffectiveParty is null,
            "old saves and unsupported real player counts");
        var configured = (legacy with { EffectiveDuoPlayers = 5 }).LockForNewParty(2);
        var restored = JsonSerializer.Deserialize<Settings>(JsonSerializer.Serialize(configured))!;
        Check(restored.LockedEffectiveParty == new EffectiveParty(2, 5), "snapshot round trip");
        Check((configured with { EffectiveDuoPlayers = 1 }).LockedEffectiveParty == new EffectiveParty(2, 5),
            "changing preferences cannot change a locked run");
        var actOne = default(RewardRotation).After(RewardedEncounter.Ordinary)
            .After(RewardedEncounter.Elite).After(RewardedEncounter.Boss).After(RewardedEncounter.Ordinary);
        var actTwo = actOne.After(RewardedEncounter.Elite).After(RewardedEncounter.Boss);
        Check(actTwo == new RewardRotation(4, 2, 2), "independent reward progress across acts");
        var trio = new EffectiveParty(3, 4);
        Check(EffectivePlayerRules.Shares(trio, actTwo.CombatCards).SequenceEqual(new[] { 1, 2, 1 }) &&
            EffectivePlayerRules.Shares(trio, actTwo.EliteRelics).SequenceEqual(new[] { 1, 1, 2 }) &&
            EffectivePlayerRules.Shares(trio, actOne.BossCards).SequenceEqual(new[] { 1, 2, 1 }),
            "revisiting an earlier checkpoint uses that checkpoint's own room history");
        foreach (var invalid in new[] { legacy with { EffectiveSoloPlayers = 0 }, legacy with { EffectiveQuartetPlayers = 9 },
            legacy with { LockedEffectiveParty = new EffectiveParty(2, 10) } })
        {
            bool rejected = false;
            try { invalid.Validate(); } catch (InvalidDataException) { rejected = true; }
            Check(rejected, "reject out-of-bounds configuration");
        }
        Console.WriteLine($"Effective player checks: {checks}, failed={failures}");
        return failures;
    }
}
