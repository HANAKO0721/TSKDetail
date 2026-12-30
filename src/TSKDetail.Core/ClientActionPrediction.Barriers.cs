namespace TSKDetail.Core;

public sealed partial class ClientActionPrediction
{
    private readonly struct BarrierProgress
    {
        public BarrierProgress(int type, Dictionary<long, double> remaining)
        {
            Type = type;
            Remaining = remaining;
        }

        public int Type { get; }
        public Dictionary<long, double> Remaining { get; }
        public bool IsCount => Type is 308 or 395 or 2016;
        public double OpenProbability => Remaining.TryGetValue(0, out double probability) ? probability : 0d;
    }

    private readonly struct SeriesTarget
    {
        public SeriesTarget(int lane, int compatibility, ClientDamageInput hit, ClientDamageCorrections? corrections,
            IReadOnlyList<EnemyRushReduction> rushCuts, int enemyRushBaseline, ClientDamageCorrections? afterBreak = null)
        {
            Lane = lane;
            Compatibility = compatibility;
            Hit = hit;
            Corrections = corrections;
            AfterBreak = afterBreak;
            RushCuts = rushCuts;
            EnemyRushBaseline = enemyRushBaseline;
        }

        public int Lane { get; }
        public int Compatibility { get; }
        public ClientDamageInput Hit { get; }
        public ClientDamageCorrections? Corrections { get; }
        public ClientDamageCorrections? AfterBreak { get; }
        public IReadOnlyList<EnemyRushReduction> RushCuts { get; }
        public int EnemyRushBaseline { get; }
    }

    private static BarrierProgress? AdvanceBarrierAfterNormal(BarrierProgress barrier, ClientDamageInput? hit,
        ClientDamageCorrections? corrections, long? lockedDamage)
    {
        long value = barrier.Remaining.Keys.Single();
        if (barrier.IsCount || lockedDamage.HasValue)
        {
            long next = value - (barrier.IsCount ? 1 : lockedDamage!.Value);
            return next <= 0 ? null : new BarrierProgress(barrier.Type, new Dictionary<long, double> { [next] = 1d });
        }

        var remaining = new Dictionary<long, double>();
        foreach (var roll in EnumerateDamageRolls(hit!.Value, corrections, null))
            AddProbability(remaining, Math.Max(0L, value - roll.Key), roll.Value);
        return remaining.Count == 1 && remaining.ContainsKey(0) ? null : new BarrierProgress(barrier.Type, remaining);
    }

    private static ClientDamagePrediction ApplyAggregateBarrier(ClientDamagePrediction damage, BarrierProgress? barrier)
    {
        // Team.SetSkillDamage stages the packets under the shield. ApplySkillDamage consumes it afterward.
        if (barrier is not { } active)
            return damage;
        double open = active.OpenProbability;
        return open <= 0 ? default : Mix(default, damage, open);
    }

    private static ClientDamagePrediction? PredictShieldedSeries(BattleSnapshot battle, ActorSnapshot attacker,
        IReadOnlyList<SeriesTarget> targets, int selectedLane, BarrierProgress barrier, bool wholeMulti, int hitCount,
        int initialRush, int rushStep, int? brandLevel, Dictionary<int, ClientDamagePrediction> targetDamage, out string issue)
    {
        issue = "";
        if (hitCount == 0)
        {
            foreach (SeriesTarget target in targets)
                targetDamage.Add(target.Lane, default);
            return default(ClientDamagePrediction);
        }

        string attributeIssue = "";
        int packetCount = hitCount * targets.Count;
        var hitDamage = new Dictionary<(int Target, int Rush, int Index), ClientDamagePrediction>();
        ClientDamageInput firstHit = targets[0].Hit;
        int criticalRate = firstHit.CriticalRate;
        ClientDamageBranch[]? nonCritical = Forecast(false);
        ClientDamageBranch[]? critical = nonCritical is null ? null : Forecast(true);
        ClientDamageBranch[]? mixed = criticalRate <= 0 ? nonCritical
            : criticalRate >= firstHit.BattleRateFraction ? critical
            : critical is null ? null : Forecast(null);
        if (nonCritical is null || critical is null || mixed is null)
        {
            issue = attributeIssue;
            return null;
        }

        for (int index = 0; index < targets.Count; index++)
            targetDamage.Add(targets[index].Lane, new ClientDamagePrediction(nonCritical[index], critical[index], mixed[index].Mean));
        return new ClientDamagePrediction(nonCritical[^1], critical[^1], mixed[^1].Mean);

        ClientDamageBranch[]? Forecast(bool? criticalOnly)
        {
            double[] opening = GetShieldOpenPoints(barrier, targets, hitCount, wholeMulti, criticalOnly, initialRush, rushStep);
            var branches = new ClientDamageBranch[targets.Count + 1];
            bool first = true;
            for (int openingPacket = 0; openingPacket <= packetCount; openingPacket++)
            {
                double probability = opening[openingPacket];
                if (probability <= 0d)
                    continue;

                var tail = new ClientDamageBranch[branches.Length];
                int rush = initialRush;
                // WholeMulti runs AddRushCount after a group with no shield. A count shield takes
                // the count-update branch even on its last group. An HP shield can be gone by then.
                if (wholeMulti && !barrier.IsCount && openingPacket > 0 && openingPacket % targets.Count == 0)
                    rush += rushStep;

                for (int packet = openingPacket; packet < packetCount; packet++)
                {
                    int targetIndex = wholeMulti ? packet % targets.Count : packet / hitCount;
                    SeriesTarget target = targets[targetIndex];
                    int segment = wholeMulti ? packet / targets.Count : packet % hitCount;
                    var key = (targetIndex, rush, target.Corrections?.ChangesWithIndex == true ? segment : 0);
                    if (!hitDamage.TryGetValue(key, out ClientDamagePrediction damage))
                    {
                        ClientDamageInput hit = target.Hit;
                        if (rush != initialRush)
                        {
                            float attribute = hit.AttributeMultiplier;
                            if (target.Compatibility == 1 && attacker.ActiveEffects.Any(effect => effect.Type == 30020)
                                && !ClientAttributeFormula.TryCalculateAttributeMultiplier(battle, attacker, true,
                                    target.Compatibility, initialRush, attacker.MajestyCount + (rush - battle.PlayerTeam.Rush),
                                    brandLevel, out attribute, out attributeIssue))
                                return null;
    
                            float rushMultiplier = ClientAttributeFormula.CalculateRushMultiplier(battle.Calculation, attacker, rush, rush);
                            hit = new ClientDamageInput(hit.EffectiveAttack, hit.CriticalRate, hit.BattleRateFraction, attribute,
                                hit.CriticalMultiplier, hit.ActionMultiplier, rushMultiplier, hit.DownMultiplier);
                        }
    
                        ClientDamageCorrections? corrections = ApplyEnemyRushReductions(target.Corrections?.AtPacket(rush, segment), target.RushCuts,
                            target.EnemyRushBaseline, initialRush, rush, rushStep, hit.BattleRateFraction);
                        damage = PredictHit(hit, corrections);
                        hitDamage.Add(key, damage);
                    }
                    ClientDamageBranch branch = criticalOnly switch
                    {
                        false => damage.NonCritical,
                        true => damage.Critical,
                        _ => new ClientDamageBranch(0, 0, damage.Expected)
                    };
                    tail[targetIndex] = AddBranches(tail[targetIndex], branch);
                    tail[^1] = AddBranches(tail[^1], branch);
                    if (wholeMulti ? (packet + 1) % targets.Count == 0 : target.Lane == selectedLane)
                        rush += rushStep;
                }

                for (int index = 0; index < branches.Length; index++)
                {
                    ClientDamageBranch previous = branches[index];
                    ClientDamageBranch current = tail[index];
                    branches[index] = new ClientDamageBranch(
                        first ? current.Minimum : Math.Min(previous.Minimum, current.Minimum),
                        first ? current.Maximum : Math.Max(previous.Maximum, current.Maximum),
                        previous.Mean + current.Mean * probability);
                }
                first = false;
            }
            return branches;
        }
    }

    private static double[] GetShieldOpenPoints(BarrierProgress barrier, IReadOnlyList<SeriesTarget> targets,
        int hitCount, bool wholeMulti, bool? criticalOnly, int initialRush, int rushStep)
    {
        int packetCount = targets.Count * hitCount;
        var opening = new double[packetCount + 1];
        opening[0] = barrier.OpenProbability;
        if (barrier.IsCount)
        {
            // 101 consumes one count per round across all targets. Per-target multi consumes per packet.
            foreach (var state in barrier.Remaining)
                if (state.Key > 0)
                    opening[(int)Math.Min(packetCount, state.Key * (wholeMulti ? targets.Count : 1))] += state.Value;
            return opening;
        }

        var active = barrier.Remaining.Where(state => state.Key > 0).ToDictionary(state => state.Key, state => state.Value);
        // A durability shield keeps RUSH fixed but does not reset the native segment index (928).
        var rolls = new Dictionary<long, double>[packetCount - 1];
        var prefixMin = new long[packetCount];
        var prefixMax = new long[packetCount];
        var cache = new Dictionary<(int Target, int Index), Dictionary<long, double>>();
        for (int packet = 0; packet < rolls.Length; packet++)
        {
            int index = TargetIndex(packet);
            var recipient = targets[index];
            int segment = recipient.Corrections?.ChangesWithIndex == true
                ? wholeMulti ? packet / targets.Count : packet % hitCount : 0;
            if (!cache.TryGetValue((index, segment), out var values))
            {
                var atHit = ApplyEnemyRushReductions(recipient.Corrections?.AtPacket(initialRush, segment),
                    recipient.RushCuts, recipient.EnemyRushBaseline, initialRush, initialRush, rushStep, recipient.Hit.BattleRateFraction);
                values = EnumerateDamageRolls(recipient.Hit, atHit, criticalOnly);
                cache.Add((index, segment), values);
            }
            rolls[packet] = values;
            prefixMin[packet + 1] = prefixMin[packet] + values.Keys.Min();
            prefixMax[packet + 1] = prefixMax[packet] + values.Keys.Max();
        }

        for (int packet = 0; packet < packetCount - 1 && active.Count != 0; packet++)
        {
            var packetRolls = rolls[packet];
            var next = new Dictionary<long, double>();
            if ((long)active.Count * packetRolls.Count <= ExactStateTransitionLimit)
            {
                foreach (var state in active)
                {
                    int firstPossible = FindOpeningPacket(prefixMax, packet, state.Key);
                    int firstCertain = FindOpeningPacket(prefixMin, packet, state.Key);
                    if (firstPossible == firstCertain)
                    {
                        opening[firstPossible] += state.Value;
                        continue;
                    }
                    foreach (var roll in packetRolls)
                    {
                        long remaining = state.Key - roll.Key;
                        double probability = state.Value * roll.Value;
                        if (remaining <= 0)
                            opening[packet + 1] += probability;
                        else
                            AddProbability(next, remaining, probability);
                    }
                }
            }
            else
            {
                var expanding = new List<KeyValuePair<long, double>>(active.Count);
                long minRem = long.MaxValue;
                long maxRem = long.MinValue;
                foreach (var state in active)
                {
                    int firstPossible = FindOpeningPacket(prefixMax, packet, state.Key);
                    int firstCertain = FindOpeningPacket(prefixMin, packet, state.Key);
                    if (firstPossible == firstCertain)
                    {
                        opening[firstPossible] += state.Value;
                        continue;
                    }
                    expanding.Add(state);
                    if (state.Key < minRem) minRem = state.Key;
                    if (state.Key > maxRem) maxRem = state.Key;
                }
                if ((long)expanding.Count * packetRolls.Count <= ExactStateTransitionLimit)
                {
                    foreach (var state in expanding)
                        foreach (var roll in packetRolls)
                        {
                            long remaining = state.Key - roll.Key;
                            double probability = state.Value * roll.Value;
                            if (remaining <= 0)
                                opening[packet + 1] += probability;
                            else
                                AddProbability(next, remaining, probability);
                        }
                }
                else if (expanding.Count > 0)
                {
                    long minRoll = prefixMin[packet + 1] - prefixMin[packet];
                    long maxRoll = prefixMax[packet + 1] - prefixMax[packet];
                    long maxNext = maxRem - minRoll;
                    long minNext = Math.Max(1L, minRem - maxRoll);
                    ValueBucketAccumulator? accumulator = maxNext > 0
                        ? new ValueBucketAccumulator(minNext, maxNext, CompressedInteriorBuckets) : null;
                    var rollList = packetRolls.ToArray();
                    foreach (var state in expanding)
                        for (int r = 0; r < rollList.Length; r++)
                        {
                            var roll = rollList[r];
                            long remaining = state.Key - roll.Key;
                            double probability = state.Value * roll.Value;
                            if (remaining <= 0)
                                opening[packet + 1] += probability;
                            else
                                accumulator!.Add(remaining, probability);
                        }
                    accumulator?.FlushTo(next);
                }
            }
            active = next;
        }
        // Breaking on the last packet and never breaking give the same zero outgoing damage.
        opening[packetCount] += active.Values.Sum();
        return opening;

        int TargetIndex(int packet) => wholeMulti ? packet % targets.Count : packet / hitCount;
    }

    private static int FindOpeningPacket(long[] prefix, int packet, long remaining)
    {
        // A threshold reached on the final packet has no effect on later packets.
        long threshold = prefix[packet] + remaining;
        int lower = packet + 1;
        int upper = prefix.Length;
        while (lower < upper)
        {
            int middle = lower + (upper - lower) / 2;
            if (prefix[middle] < threshold)
                lower = middle + 1;
            else
                upper = middle;
        }
        return lower;
    }

    private static Dictionary<long, double> EnumerateDamageRolls(ClientDamageInput input,
        ClientDamageCorrections? corrections, bool? criticalOnly)
    {
        var hit = new ClientDamageInput(input.EffectiveAttack, input.CriticalRate, input.BattleRateFraction,
            input.AttributeMultiplier, input.CriticalMultiplier, input.ActionMultiplier, input.RushMultiplier,
            corrections?.DownMultiplier ?? input.DownMultiplier);
        double criticalProbability = criticalOnly.HasValue ? (criticalOnly.Value ? 1d : 0d)
            : Math.Clamp(hit.CriticalRate, 0, hit.BattleRateFraction) / (double)hit.BattleRateFraction;
        var damage = new Dictionary<long, double>();
        AddRolls(false, 1d - criticalProbability);
        AddRolls(true, criticalProbability);
        return damage;

        void AddRolls(bool critical, double branchProbability)
        {
            if (branchProbability <= 0d)
                return;
            double weight = branchProbability / (ClientDamageFormula.MaxFluctuationRoll + 1);
            for (int roll = 0; roll <= ClientDamageFormula.MaxFluctuationRoll; roll++)
            {
                long raw = ClientDamageFormula.CalculateRawHit(hit, roll, critical);
                AddProbability(damage, Math.Max(0L, corrections?.Apply(raw, critical) ?? raw), weight);
            }
        }
    }

    private const int ExactStateTransitionLimit = 4096;
    private const int CompressedInteriorBuckets = 1022;

    private static void AddProbability<TKey>(Dictionary<TKey, double> values, TKey key, double probability) where TKey : notnull
        => values[key] = values.TryGetValue(key, out double previous) ? previous + probability : probability;

    private static Dictionary<long, double> CompressDistribution(Dictionary<long, double> values, int maxStates, int maxInteriorBuckets)
    {
        if (values.Count <= maxStates)
            return values;
        long min = long.MaxValue;
        long max = long.MinValue;
        foreach (var entry in values)
            if (entry.Value > 0d)
            {
                if (entry.Key < min) min = entry.Key;
                if (entry.Key > max) max = entry.Key;
            }
        if (min > max)
            return new Dictionary<long, double>();
        var accumulator = new ValueBucketAccumulator(min, max, maxInteriorBuckets);
        foreach (var entry in values)
            accumulator.Add(entry.Key, entry.Value);
        var compressed = new Dictionary<long, double>(Math.Min(values.Count, maxInteriorBuckets + 2));
        accumulator.FlushTo(compressed);
        return compressed;
    }

    private sealed class ValueBucketAccumulator
    {
        private readonly long _min;
        private readonly long _max;
        private readonly int _interiorCount;
        private readonly bool _exact;
        private readonly double _scale;
        private double _minWeight;
        private double _maxWeight;
        private readonly double[]? _weights;
        private readonly double[]? _offsetSums;

        public ValueBucketAccumulator(long min, long max, int maxInteriorBuckets)
        {
            _min = min;
            _max = max;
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
                _weights = new double[_interiorCount];
            }
            else
            {
                _interiorCount = maxInteriorBuckets;
                _exact = false;
                _scale = maxInteriorBuckets / (double)interiorSpan;
                _weights = new double[_interiorCount];
                _offsetSums = new double[_interiorCount];
            }
        }

        public void Add(long value, double weight)
        {
            if (weight <= 0d)
                return;
            if (value <= _min)
            {
                _minWeight += weight;
                return;
            }
            if (value >= _max)
            {
                _maxWeight += weight;
                return;
            }
            long offset = value - _min - 1;
            if (_exact)
            {
                _weights![(int)offset] += weight;
                return;
            }
            int bin = (int)(offset * _scale);
            if (bin >= _interiorCount)
                bin = _interiorCount - 1;
            _weights![bin] += weight;
            _offsetSums![bin] += (double)(value - _min) * weight;
        }

        public void FlushTo(Dictionary<long, double> destination)
        {
            if (_minWeight > 0d)
                AddProbability(destination, _min, _minWeight);
            if (_maxWeight > 0d)
                AddProbability(destination, _max, _maxWeight);
            if (_weights is null)
                return;
            for (int bin = 0; bin < _interiorCount; bin++)
            {
                double weight = _weights[bin];
                if (weight <= 0d)
                    continue;
                long key = _exact
                    ? _min + 1 + bin
                    : Math.Clamp(_min + (long)Math.Round(_offsetSums![bin] / weight, MidpointRounding.AwayFromZero), _min + 1, _max - 1);
                AddProbability(destination, key, weight);
            }
        }

        public void FlushTo(Dictionary<(long Sum, bool Boosted), double> destination, bool boosted)
        {
            if (_minWeight > 0d)
                AddProbability(destination, (_min, boosted), _minWeight);
            if (_maxWeight > 0d)
                AddProbability(destination, (_max, boosted), _maxWeight);
            if (_weights is null)
                return;
            for (int bin = 0; bin < _interiorCount; bin++)
            {
                double weight = _weights[bin];
                if (weight <= 0d)
                    continue;
                long key = _exact
                    ? _min + 1 + bin
                    : Math.Clamp(_min + (long)Math.Round(_offsetSums![bin] / weight, MidpointRounding.AwayFromZero), _min + 1, _max - 1);
                AddProbability(destination, (key, boosted), weight);
            }
        }
    }
}
