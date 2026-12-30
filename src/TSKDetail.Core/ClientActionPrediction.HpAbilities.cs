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
                double crossedWeight = 0;
                var next = new Dictionary<long, ForecastPath>();
                var expanding = new List<KeyValuePair<long, ForecastPath>>();
                long minRem = long.MaxValue;
                long maxRem = long.MinValue;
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
                    expanding.Add(entry);
                    if (remaining < minRem) minRem = remaining;
                    if (remaining > maxRem) maxRem = remaining;
                }
                if (expanding.Count > 0)
                {
                    var input = packets[packet];
                    var rolls = EnumerateDamageRolls(input.Hit, input.Before, criticalOnly);
                    if ((long)expanding.Count * rolls.Count <= ExactStateTransitionLimit)
                    {
                        foreach (var entry in expanding)
                        {
                            long remaining = entry.Key;
                            ForecastPath prefix = entry.Value;
                            expected[lane] += prefix.Weight * before[packet].Mean;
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
                    }
                    else
                    {
                        var rollList = rolls.ToArray();
                        long minRoll = long.MaxValue;
                        long maxRoll = long.MinValue;
                        for (int r = 0; r < rollList.Length; r++)
                        {
                            long key = rollList[r].Key;
                            if (key < minRoll) minRoll = key;
                            if (key > maxRoll) maxRoll = key;
                        }
                        long maxNext = maxRem - minRoll;
                        long minNext = Math.Max(1L, minRem - maxRoll);
                        PathBucketAccumulator? accumulator = maxNext > 0
                            ? new PathBucketAccumulator(minNext, maxNext, CompressedInteriorBuckets, metrics, bounds) : null;
                        foreach (var entry in expanding)
                        {
                            long remaining = entry.Key;
                            ForecastPath prefix = entry.Value;
                            expected[lane] += prefix.Weight * before[packet].Mean;
                            for (int r = 0; r < rollList.Length; r++)
                            {
                                var roll = rollList[r];
                                long nextHp = remaining - roll.Key;
                                double weight = prefix.Weight * roll.Value;
                                if (nextHp > 0)
                                    accumulator!.Add(nextHp, prefix, weight, lane, roll.Key);
                                else if (bounds)
                                    Finish(prefix, weight, packet + 1, packet + 1, lane, roll.Key);
                                else
                                    crossedWeight += weight;
                            }
                        }
                        accumulator?.FlushTo(next);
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

        internal ForecastPath Split(double fraction)
        {
            double part = Weight * fraction;
            var other = new ForecastPath(Minimum?.Length ?? 0, Minimum != null);
            other.Merge(this, part, -1, 0);
            Weight -= part;
            return other;
        }
        public long[]? Minimum { get; }
        public long[]? Maximum { get; }

        // Until BREAK no HP packet has landed, so only gauge bounds change.
        internal void MergeGauge(ForecastPath prefix, double weight, int index, long low, long high)
        {
            if (Minimum != null)
            {
                long min = prefix.Minimum![index] + low;
                long max = prefix.Maximum![index] + high;
                if (Weight == 0 || min < Minimum[index]) Minimum[index] = min;
                if (Weight == 0 || max > Maximum![index]) Maximum![index] = max;
            }
            Weight += weight;
        }

        public void Merge(ForecastPath prefix, double weight, int lane, long damage,
            int totalIndex = -1, int reductionIndex = -1, long reduction = 0)
        {
            bool first = Weight == 0d;
            Weight += weight;
            long[]? min = Minimum;
            long[]? max = Maximum;
            if (min is null || max is null)
                return;

            long[] pMin = prefix.Minimum!;
            long[] pMax = prefix.Maximum!;
            int total = totalIndex < 0 ? min.Length - 1 : totalIndex;
            if (first)
            {
                for (int index = 0; index < min.Length; index++)
                {
                    min[index] = pMin[index];
                    max[index] = pMax[index];
                }
                if (lane >= 0 && damage != 0)
                {
                    min[lane] += damage;
                    max[lane] += damage;
                    if (total != lane)
                    {
                        min[total] += damage;
                        max[total] += damage;
                    }
                }
                if (reductionIndex >= 0 && reduction != 0)
                {
                    min[reductionIndex] += reduction;
                    max[reductionIndex] += reduction;
                }
                return;
            }

            if (damage == 0)
            {
                for (int index = 0; index < min.Length; index++)
                {
                    long add = index == reductionIndex ? reduction : 0;
                    long candidateMin = pMin[index] + add;
                    long candidateMax = pMax[index] + add;
                    if (candidateMin < min[index]) min[index] = candidateMin;
                    if (candidateMax > max[index]) max[index] = candidateMax;
                }
                return;
            }

            for (int index = 0; index < min.Length; index++)
            {
                long add = (lane >= 0 && (lane == index || index == total) ? damage : 0)
                    + (index == reductionIndex ? reduction : 0);
                long candidateMin = pMin[index] + add;
                long candidateMax = pMax[index] + add;
                if (candidateMin < min[index]) min[index] = candidateMin;
                if (candidateMax > max[index]) max[index] = candidateMax;
            }
        }
    }

    private sealed class PathBucketAccumulator
    {
        private readonly long _min;
        private readonly long _max;
        private readonly int _interiorCount;
        private readonly bool _exact;
        private readonly double _scale;
        private readonly int _metrics;
        private readonly bool _bounds;
        private readonly int _totalIndex;
        private readonly int _reductionIndex;
        private ForecastPath? _minPath;
        private ForecastPath? _maxPath;
        private readonly ForecastPath?[]? _paths;
        private readonly double[]? _offsetSums;

        public PathBucketAccumulator(long min, long max, int maxInteriorBuckets, int metrics, bool bounds,
            int totalIndex = -1, int reductionIndex = -1)
        {
            _min = min;
            _max = max;
            _metrics = metrics;
            _bounds = bounds;
            _totalIndex = totalIndex;
            _reductionIndex = reductionIndex;
            long interiorSpan = max > min ? max - min - 1 : 0;
            if (interiorSpan <= 0 || maxInteriorBuckets <= 0)
            {
                _interiorCount = 0;
                _exact = true;
            }
            else if (interiorSpan <= maxInteriorBuckets)
            {
                _interiorCount = (int)interiorSpan;
                _exact = true;
                _paths = new ForecastPath?[_interiorCount];
            }
            else
            {
                _interiorCount = maxInteriorBuckets;
                _exact = false;
                _scale = maxInteriorBuckets / (double)interiorSpan;
                _paths = new ForecastPath?[_interiorCount];
                _offsetSums = new double[_interiorCount];
            }
        }

        // The rolls are ordered by trigger outcome and reduction. All rolls
        // landing in one bucket can be applied in one step using their total
        // probability and weighted reduction. Do this only before any possible break.
        internal int AddUnbroken(long gauge, ForecastPath prefix, GaugeDelta[] rolls, int start)
        {
            var first = rolls[start];
            long remaining = gauge - first.Reduction;
            if (_exact || remaining <= _min || remaining >= _max)
            {
                Add(remaining, prefix, prefix.Weight * first.Weight, -1, 0, first.Reduction);
                return start + 1;
            }

            int bin = Bin(remaining);
            int end = rolls.Length;
            int next = start + 1;
            while (next < end)
            {
                int mid = (next + end) / 2;
                long value = gauge - rolls[mid].Reduction;
                if (rolls[mid].Boosted == first.Boosted && value > _min && Bin(value) == bin)
                    next = mid + 1;
                else
                    end = mid;
            }

            var prior = start == 0 ? default : rolls[start - 1];
            var last = rolls[next - 1];
            double mass = last.Mass - prior.Mass;
            _offsetSums![bin] += prefix.Weight * ((gauge - _min) * mass - (last.Moment - prior.Moment));
            (_paths![bin] ??= new ForecastPath(_metrics, _bounds)).MergeGauge(prefix,
                prefix.Weight * mass, _reductionIndex, first.Reduction, last.Reduction);
            return next;
        }

        private int Bin(long value) => Math.Min((int)((value - _min - 1) * _scale), _interiorCount - 1);

        public void Add(long value, ForecastPath prefix, double weight, int lane, long damage, long reduction = 0)
        {
            if (weight <= 0d)
                return;
            if (value <= _min)
            {
                (_minPath ??= new ForecastPath(_metrics, _bounds))
                    .Merge(prefix, weight, lane, damage, _totalIndex, _reductionIndex, reduction);
                return;
            }
            if (value >= _max)
            {
                (_maxPath ??= new ForecastPath(_metrics, _bounds))
                    .Merge(prefix, weight, lane, damage, _totalIndex, _reductionIndex, reduction);
                return;
            }
            long offset = value - _min - 1;
            int bin;
            if (_exact)
                bin = (int)offset;
            else
            {
                bin = Bin(value);
                _offsetSums![bin] += (double)(value - _min) * weight;
            }
            (_paths![bin] ??= new ForecastPath(_metrics, _bounds))
                .Merge(prefix, weight, lane, damage, _totalIndex, _reductionIndex, reduction);
        }

        public void FlushTo(Dictionary<long, ForecastPath> destination)
        {
            if (_minPath is not null)
                MergePath(destination, _min, _minPath);
            if (_maxPath is not null)
                MergePath(destination, _max, _maxPath);
            if (_paths is null)
                return;
            for (int bin = 0; bin < _interiorCount; bin++)
            {
                ForecastPath? path = _paths[bin];
                if (path is null || path.Weight <= 0d)
                    continue;
                long key = _exact
                    ? _min + 1 + bin
                    : Math.Clamp(_min + (long)Math.Round(_offsetSums![bin] / path.Weight, MidpointRounding.AwayFromZero), _min + 1, _max - 1);
                MergePath(destination, key, path);
            }
        }

        public void FlushToWeak(Dictionary<(long Gauge, long HpRoom, int Grants), ForecastPath> destination,
            bool isGauge, int grants)
        {
            if (_minPath is not null)
                MergeWeakPath(destination, isGauge ? (_min, 0, grants) : (0, _min, grants), _minPath);
            if (_maxPath is not null)
                MergeWeakPath(destination, isGauge ? (_max, 0, grants) : (0, _max, grants), _maxPath);
            if (_paths is null)
                return;
            for (int bin = 0; bin < _interiorCount; bin++)
            {
                ForecastPath? path = _paths[bin];
                if (path is null || path.Weight <= 0d)
                    continue;
                // Preserve both probability and the first moment. Rounding the remaining
                // HP budget at each packet can leave phantom damage for the finisher.
                double offset = _exact ? 1 + bin : Math.Clamp(_offsetSums![bin] / path.Weight, 1, _max - _min - 1);
                long key = _min + (long)offset;
                double fraction = offset - (long)offset;
                if (fraction > 0)
                    MergeWeakPath(destination, isGauge ? (key + 1, 0, grants) : (0, key + 1, grants), path.Split(fraction));
                MergeWeakPath(destination, isGauge ? (key, 0, grants) : (0, key, grants), path);
            }
        }

        private void MergePath(Dictionary<long, ForecastPath> destination, long key, ForecastPath path)
        {
            if (!destination.TryGetValue(key, out ForecastPath? existing))
                destination.Add(key, path);
            else
                existing.Merge(path, path.Weight, -1, 0, _totalIndex, _reductionIndex, 0);
        }

        private void MergeWeakPath(Dictionary<(long Gauge, long HpRoom, int Grants), ForecastPath> destination,
            (long Gauge, long HpRoom, int Grants) key, ForecastPath path)
        {
            if (!destination.TryGetValue(key, out ForecastPath? existing))
                destination.Add(key, path);
            else
                existing.Merge(path, path.Weight, -1, 0, _totalIndex, _reductionIndex, 0);
        }
    }
}
