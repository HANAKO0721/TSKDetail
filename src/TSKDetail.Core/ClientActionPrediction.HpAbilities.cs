namespace TSKDetail.Core;

public sealed partial class ClientActionPrediction
{
    private readonly struct EnemyHpReduction
    {
        public EnemyHpReduction(long threshold, IReadOnlyDictionary<int, int> rates)
        {
            Threshold = threshold;
            Rates = rates;
        }

        public long Threshold { get; }
        public IReadOnlyDictionary<int, int> Rates { get; }
    }

    private static bool TryGetEnemyHpReduction(SkillSnapshot skill, int divisor, out int amount)
    {
        amount = 0;
        if (skill.Trigger!.Rate < divisor || skill.Effects.Count == 0)
            return false;
        foreach (SkillEffectDefinition effect in skill.Effects)
        {
            if (effect is not { Type: 304, Target: 1, TimeType: 0, Time: > 0 } || effect.Apply > 0 || effect.ApplyRate > 0
                || effect.Values.Length < 4 || effect.Values[3] != 2)
                return false;
            amount += effect.Values[0];
        }
        return true;
    }

    private static ClientDamagePrediction? PredictHpReductionSeries(BattleSnapshot battle, ActorSnapshot caster,
        IReadOnlyList<SeriesTarget> targets, EnemyHpReduction reduction, IReadOnlyDictionary<long, double> normalRolls,
        int hitCount, int initialRush, int rushStep, int? brandLevel,
        Dictionary<int, ClientDamagePrediction> results, out string issue)
    {
        issue = "";
        int targetCount = targets.Count;
        int totalIndex = targetCount;
        int packetCount = hitCount * targetCount;
        var packets = new (ClientDamageInput Hit, ClientDamageCorrections? Before, ClientDamageCorrections? After)[packetCount];
        for (int packet = 0; packet < packetCount; packet++)
        {
            SeriesTarget target = targets[packet % targetCount];
            int rush = initialRush + packet / targetCount * rushStep;
            ClientDamageInput hit = target.Hit;
            if (rush != initialRush)
            {
                float attribute = hit.AttributeMultiplier;
                if (target.Compatibility == 1 && caster.ActiveEffects.Any(effect => effect.Type == 30020)
                    && !ClientAttributeFormula.TryCalculateAttributeMultiplier(battle, caster, true,
                        target.Compatibility, initialRush, caster.MajestyCount + (rush - battle.PlayerTeam.Rush),
                        brandLevel, out attribute, out issue))
                    return null;
                hit = new ClientDamageInput(hit.EffectiveAttack, hit.CriticalRate, hit.BattleRateFraction, attribute,
                    hit.CriticalMultiplier, hit.ActionMultiplier,
                    ClientAttributeFormula.CalculateRushMultiplier(battle.Calculation, caster, rush, rush), hit.DownMultiplier);
            }

            ClientDamageCorrections? before = ApplyEnemyRushReductions(target.Corrections?.AtPacket(rush, packet / targetCount), target.RushCuts,
                target.EnemyRushBaseline, initialRush, rush, rushStep, hit.BattleRateFraction);
            reduction.Rates.TryGetValue(target.Lane, out int cut);
            packets[packet] = (hit, before, ClientDamageCorrections.WithDamageRate(before, -cut, hit.BattleRateFraction));
        }

        ClientDamageBranch[] nonCritical = Forecast(false);
        ClientDamageBranch[] critical = Forecast(true);
        ClientDamageInput first = targets[0].Hit;
        ClientDamageBranch[] mixed = first.CriticalRate <= 0 ? nonCritical
            : first.CriticalRate >= first.BattleRateFraction ? critical : Forecast(null);
        for (int index = 0; index < targetCount; index++)
            results.Add(targets[index].Lane, new ClientDamagePrediction(nonCritical[index], critical[index], mixed[index].Mean));
        return new ClientDamagePrediction(nonCritical[totalIndex], critical[totalIndex], mixed[totalIndex].Mean);

        ClientDamageBranch[] Forecast(bool? criticalOnly)
        {
            bool bounds = criticalOnly.HasValue;
            int metrics = targetCount + 1;
            var before = new ClientDamageBranch[packetCount];
            var rawPrefix = new ClientDamageBranch[packetCount + 1, metrics];
            var cutTail = new ClientDamageBranch[packetCount + 1, metrics];
            for (int packet = 0; packet < packetCount; packet++)
            {
                var input = packets[packet];
                int lane = packet % targetCount;
                ClientDamageBranch raw = SelectBranch(PredictHit(input.Hit, input.Before), criticalOnly);
                before[packet] = raw;
                for (int index = 0; index < metrics; index++)
                    rawPrefix[packet + 1, index] = index == lane || index == totalIndex
                        ? AddBranches(rawPrefix[packet, index], raw) : rawPrefix[packet, index];
            }
            for (int packet = packetCount - 1; packet >= 0; packet--)
            {
                var input = packets[packet];
                int lane = packet % targetCount;
                ClientDamageBranch reduced = SelectBranch(PredictHit(input.Hit, input.After), criticalOnly);
                for (int index = 0; index < metrics; index++)
                    cutTail[packet, index] = index == lane || index == totalIndex
                        ? AddBranches(cutTail[packet + 1, index], reduced) : cutTail[packet + 1, index];
            }

            // Crossing on the final packet leaves no later damage to modify.
            var prefixMin = new long[packetCount];
            var prefixMax = new long[packetCount];
            for (int packet = 0; packet < packetCount; packet++)
            {
                prefixMin[packet] = rawPrefix[packet, totalIndex].Minimum;
                prefixMax[packet] = rawPrefix[packet, totalIndex].Maximum;
            }

            var expected = new double[metrics];
            var minimum = new long[metrics];
            var maximum = new long[metrics];
            bool finished = false;
            var inactive = new Dictionary<long, ForecastPath>();
            var origin = new ForecastPath(metrics, bounds);
            long toThreshold = battle.EnemyTeam.Hp - reduction.Threshold;
            foreach (var normalRoll in normalRolls)
            {
                long remaining = toThreshold - normalRoll.Key;
                if (remaining <= 0)
                    Finish(origin, normalRoll.Value, 0, 0);
                else
                    GetState(inactive, remaining, metrics, bounds).Merge(origin, normalRoll.Value, -1, 0);
            }

            for (int packet = 0; packet < packetCount && inactive.Count != 0; packet++)
            {
                int lane = packet % targetCount;
                Dictionary<long, double>? rolls = null;
                double crossedWeight = 0;
                var next = new Dictionary<long, ForecastPath>();
                foreach (var entry in inactive)
                {
                    long remaining = entry.Key;
                    ForecastPath prefix = entry.Value;
                    int earliest = FindOpeningPacket(prefixMax, packet, remaining);
                    int latest = FindOpeningPacket(prefixMin, packet, remaining);
                    if (earliest == latest)
                    {
                        // The same first cut packet is guaranteed for every roll still to be made.
                        Finish(prefix, prefix.Weight, packet, earliest);
                        continue;
                    }

                    expected[lane] += prefix.Weight * before[packet].Mean;
                    var input = packets[packet];
                    rolls ??= EnumerateDamageRolls(input.Hit, input.Before, criticalOnly);
                    foreach (var roll in rolls)
                    {
                        long nextHp = remaining - roll.Key;
                        double weight = prefix.Weight * roll.Value;
                        if (nextHp > 0)
                            GetState(next, nextHp, metrics, bounds).Merge(prefix, weight, lane, roll.Key);
                        else if (bounds)
                            Finish(prefix, weight, packet + 1, packet + 1, lane, roll.Key);
                        else
                            crossedWeight += weight;
                    }
                }
                if (crossedWeight > 0)
                {
                    // The crossing packet already contributed its mean. Every crossed roll uses the same reduced tail.
                    for (int index = 0; index < targetCount; index++)
                        expected[index] += crossedWeight * cutTail[packet + 1, index].Mean;
                }
                inactive = next;
            }

            expected[totalIndex] = expected.Take(targetCount).Sum();
            return expected.Select((mean, index) => new ClientDamageBranch(minimum[index], maximum[index], mean)).ToArray();

            void Finish(ForecastPath prefix, double weight, int packet, int opening, int newLane = -1, long newDamage = 0)
            {
                for (int index = 0; index < metrics; index++)
                {
                    ClientDamageBranch start = rawPrefix[packet, index];
                    ClientDamageBranch end = rawPrefix[opening, index];
                    ClientDamageBranch tail = cutTail[opening, index];
                    expected[index] += weight * (end.Mean - start.Mean + tail.Mean);
                    if (!bounds)
                        continue;

                    long precedingPacket = newLane >= 0 && (index == newLane || index == totalIndex) ? newDamage : 0;
                    long pathMin = prefix.Minimum![index] + precedingPacket + end.Minimum - start.Minimum + tail.Minimum;
                    long pathMax = prefix.Maximum![index] + precedingPacket + end.Maximum - start.Maximum + tail.Maximum;
                    minimum[index] = finished ? Math.Min(minimum[index], pathMin) : pathMin;
                    maximum[index] = finished ? Math.Max(maximum[index], pathMax) : pathMax;
                }
                finished = true;
            }
        }
    }

    private static ClientDamageBranch SelectBranch(ClientDamagePrediction damage, bool? criticalOnly)
        => criticalOnly switch
        {
            true => damage.Critical,
            false => damage.NonCritical,
            _ => new ClientDamageBranch(Math.Min(damage.NonCritical.Minimum, damage.Critical.Minimum),
                Math.Max(damage.NonCritical.Maximum, damage.Critical.Maximum), damage.Expected)
        };

    private static ForecastPath GetState(Dictionary<long, ForecastPath> states, long remaining, int metrics, bool bounds)
    {
        if (!states.TryGetValue(remaining, out ForecastPath? state))
        {
            state = new ForecastPath(metrics, bounds);
            states.Add(remaining, state);
        }
        return state;
    }

    private sealed class ForecastPath
    {
        public ForecastPath(int metrics, bool bounds)
        {
            if (bounds)
            {
                Minimum = new long[metrics];
                Maximum = new long[metrics];
            }
        }

        public double Weight { get; private set; }
        public long[]? Minimum { get; }
        public long[]? Maximum { get; }

        public void Merge(ForecastPath prefix, double weight, int lane, long damage,
            int totalIndex = -1, int reductionIndex = -1, long reduction = 0)
        {
            bool first = Weight == 0d;
            Weight += weight;
            if (Minimum is null || Maximum is null)
                return;

            for (int index = 0; index < Minimum.Length; index++)
            {
                int total = totalIndex < 0 ? Minimum.Length - 1 : totalIndex;
                bool receives = lane >= 0 && (lane == index || index == total);
                long addition = (receives ? damage : 0) + (index == reductionIndex ? reduction : 0);
                long candidateMin = prefix.Minimum![index] + addition;
                long candidateMax = prefix.Maximum![index] + addition;
                Minimum[index] = first ? candidateMin : Math.Min(Minimum[index], candidateMin);
                Maximum[index] = first ? candidateMax : Math.Max(Maximum[index], candidateMax);
            }
        }
    }
}
