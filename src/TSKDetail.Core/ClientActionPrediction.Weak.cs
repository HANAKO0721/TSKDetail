namespace TSKDetail.Core;

public sealed partial class ClientActionPrediction
{
    private static WeakGaugeSnapshot? ReadWeakSeriesGauge(BattleSnapshot battle, SkillSnapshot skill, bool support)
    {
        // 101 calls CheckAction before each direct hit. ApplySkillDamage dispatches
        // one aggregate event and returns without HP damage while warning is active.
        if (battle.BattleMode is not (1 or 2 or 3 or 4)
            || battle.EnemyTeam is not { Barrier: null, WeakHpState: { } hp, WeakGauge: { IsBreaking: false } gauge })
            return null;
        bool warning = hp.DamageBlocked && gauge.IsWarning && gauge.Value > 0;
        bool brokenFloor = !hp.DamageBlocked && !gauge.IsWarning
            && hp.MinimumHp > 0 && hp.MinimumHp <= battle.EnemyTeam.Hp;
        return (warning || brokenFloor) && (support || skill.Effects.Count(effect => effect.Type is >= 100 and < 200) == 1
            && skill.Effects.Any(effect => effect.Type is 100 or 101 or 102 or 108 or 110 or 111 or 112 or 116 or 119 or 120 or 121 or 122 or 123))
            ? gauge : null;
    }

    private static ClientDamagePrediction ClipNormalAtWeakFloor(ClientDamagePrediction normal,
        ClientDamageInput? input, ClientDamageCorrections? corrections, long lockedDamage, long room)
    {
        if (input is not { } hit)
            return FixedDamage(Math.Min(lockedDamage, room));
        if (normal.NonCritical.Maximum <= room && normal.Critical.Maximum <= room)
            return normal;

        ClientDamageBranch ordinary = Clip(false);
        ClientDamageBranch critical = Clip(true);
        double p = Math.Clamp(hit.CriticalRate, 0, hit.BattleRateFraction) / (double)hit.BattleRateFraction;
        return new ClientDamagePrediction(ordinary, critical, ordinary.Mean * (1 - p) + critical.Mean * p);

        ClientDamageBranch Clip(bool isCritical)
        {
            Dictionary<long, double> rolls = EnumerateDamageRolls(hit, corrections, isCritical);
            return new ClientDamageBranch(Math.Min(room, rolls.Keys.Min()), Math.Min(room, rolls.Keys.Max()),
                rolls.Sum(roll => Math.Min(room, roll.Key) * roll.Value));
        }
    }

    // TurnEndBreakCheck clears the warning before ExecuteSpWeakSkill. Trigger 24
    // checks that warning, not the activation of the new Weak skill.
    private static BattleSnapshot? ProjectWeakBreak(BattleSnapshot battle, WeakGaugeSnapshot gauge, out string issue)
    {
        issue = "";
        ActorSnapshot? boss = battle.Enemies.FirstOrDefault(note => note.Lane == gauge.BossLane);
        if (boss == null)
        {
            issue = "Weak 破盾的 Boss 与阶段技能尚未取得";
            return null;
        }
        if (gauge.MinimumHpAfterBreak is not long floor || floor > battle.EnemyTeam.Hp)
        {
            issue = "Weak 破盾后的 HP 地板尚未取得";
            return null;
        }

        ActorSnapshot[]? enemies = null, players = null;
        foreach (var skill in boss.Unit.WeakGaugeSkills)
        {
            if (skill.WeakId != gauge.WeakSkillId) continue;
            foreach (var e in skill.Effects)
            {
                if (battle.RuleChanges?.FirstOrDefault(rule => rule.Affects(e)) is { } changed)
                {
                    issue = $"Weak 破盾技能 {skill.WeakId} 的规则 {changed.Title} 需核对";
                    return null;
                }
                // ExecuteSpWeakSkill uses the boss's team as attackList, with
                // both indices zero. AllyAll (3) and EnemyAll (4) are distinct.
                if (e.Type == 760 || e.Target is 200 or 201) continue;
                bool registration = e is { Type: 402 or 404, Target: 1 or 3 or 4,
                    TimeType: 0, Time: > 0, Values.Length: > 0 };
                if ((!registration && e is not { Type: 405, Target: 1 or 3, Values.Length: >= 2 }) ||
                    !(e.Apply is -1 or 0 || e.Apply == 1 && e.ApplyRate >= battle.Calculation.ProbabilityDivisor))
                {
                    issue = $"Weak 破盾技能 {skill.WeakId} 的效果 {e.Type}（目标 {e.Target}）尚待结算";
                    return null;
                }

                var list = e.Target == 4 ? players ??= battle.Players.ToArray() : enemies ??= battle.Enemies.ToArray();
                for (int i = 0; i < list.Length; i++)
                {
                    var victim = list[i];
                    if (victim.IsDead || victim.IsDefeated ||
                        e.Target == 1 && victim.Lane != (gauge.FirstTeamLane ?? boss.Lane)) continue;
                    if (registration)
                    {
                        var grant = ProjectEffect(e, boss, e.Values[0]);
                        grant.Target = e.Target;
                        list[i] = victim.WithActiveEffects(victim.ActiveEffects.Append(grant).ToArray(), victim.AttributeState);
                        continue;
                    }
                    if (e.Values[1] <= 0 || victim.StunWt > 0 || victim.ActiveEffects.Any(a => a.Type == 939 && !a.Suppressed))
                        continue;
                    if (victim.ActiveEffects.Any(a => a.Type == 901 && !a.Suppressed))
                    {
                        issue = "Weak 破盾眩晕触发的增益解除尚待结算";
                        return null;
                    }
                    var after = victim.WithActiveEffects(victim.ActiveEffects, victim.AttributeState);
                    after.StunWt = e.Values[1];
                    after.StunCount++;
                    after.IsStunned = true;
                    list[i] = after;
                }
            }
        }
        if (enemies == null && players == null) return null;
        var projected = battle.Fork();
        if (enemies != null) projected.Enemies = enemies;
        if (players != null) projected.Players = players;
        return projected;
    }

    private readonly struct WeakRoll
    {
        internal readonly long Damage;
        internal readonly double Weight;
        internal readonly int Grants;
        internal bool Boosted => Grants != 0;

        internal WeakRoll(long damage, double weight, int grants) =>
            (Damage, Weight, Grants) = (damage, weight, grants);
    }

    private readonly struct WeakPacket
    {
        public readonly WeakRoll[] Plain, Boosted;
        private readonly WeakRoll[] both;
        public readonly long MinDamage, MaxDamage;

        public WeakPacket(WeakRoll[] plain, WeakRoll[] boosted, WeakRoll[] doubleGrant)
        {
            Plain = plain;
            Boosted = boosted;
            both = doubleGrant;
            long lo = long.MaxValue, hi = 0;
            void Include(WeakRoll[] values)
            {
                foreach (var roll in values)
                {
                    lo = Math.Min(lo, roll.Damage);
                    hi = Math.Max(hi, roll.Damage);
                }
            }
            Include(plain);
            if (!ReferenceEquals(plain, boosted)) Include(boosted);
            if (!ReferenceEquals(boosted, doubleGrant)) Include(doubleGrant);
            MinDamage = lo;
            MaxDamage = hi;
        }

        public WeakRoll[] this[int grants] => grants switch { 0 => Plain, 1 => Boosted, 2 => both,
            _ => throw new ArgumentOutOfRangeException(nameof(grants)) };
    }

    private static ClientDamageInput WithAttack(ClientDamageInput hit, int atk) =>
        new(atk, hit.CriticalRate, hit.BattleRateFraction, hit.AttributeMultiplier, hit.CriticalMultiplier,
            hit.ActionMultiplier, hit.RushMultiplier, hit.DownMultiplier);

    // A critical grant applies before the triggering packet. Keep that event
    // correlated with both the amount debited and the remaining gauge.
    private static WeakRoll[] WeakRolls(ClientDamageInput hit, ClientDamageCorrections? corrections,
        bool? critical, int? boostedAttack, int grants)
    {
        if (boostedAttack == null)
            return EnumerateDamageRolls(hit, corrections, critical).Select(r => new WeakRoll(r.Key, r.Value, grants)).ToArray();
        var boosted = WithAttack(hit, boostedAttack.Value);
        double p = critical.HasValue ? (critical.Value ? 1 : 0) :
            Math.Clamp(hit.CriticalRate, 0, hit.BattleRateFraction) / (double)hit.BattleRateFraction;
        var result = new List<WeakRoll>();
        if (p < 1)
            foreach (var roll in EnumerateDamageRolls(hit, corrections, false))
                result.Add(new WeakRoll(roll.Key, roll.Value * (1 - p), grants));
        if (p > 0)
            foreach (var roll in EnumerateDamageRolls(boosted, corrections, true))
                result.Add(new WeakRoll(roll.Key, roll.Value * p, grants + 1));
        return result.ToArray();
    }

    private static bool TryPredictWeakSeries(BattleSnapshot battle, ActorSnapshot normalActor, ActorSnapshot caster,
        WeakGaugeSnapshot gauge, IReadOnlyList<SeriesTarget> targets, WeakRoll[]? normalRolls,
        int hitCount, int initialRush, int rushStep, int? brandLevel, bool aggregate,
        string breakIssue, bool changesOnBreak, ClientRushSisterActivation? activation, int? criticalAttack, int? secondCriticalAttack,
        Dictionary<int, ClientDamagePrediction> results, int traceTarget, out ClientDamagePrediction[]? selectedHits,
        out ClientDamagePrediction total, out ClientWeakSkillPrediction? weak, out string issue)
    {
        total = default;
        weak = null;
        issue = "";
        int divisor = battle.Calculation.CorrectionDivisor;
        int targetCount = targets.Count;
        int totalIndex = targetCount;
        int reductionIndex = targetCount + 1;
        int remainingIndex = targetCount + 2;
        int packetCount = hitCount * targetCount;
        // Keep per-hit ranges for the selected recipient only, outside the state vector.
        // A shared floor correlates the packets, so lane totals still come from the full path.
        int hitOffset = remainingIndex + 1;
        int resultCount = hitOffset + (traceTarget >= 0 ? hitCount : 0);
        selectedHits = traceTarget >= 0 ? new ClientDamagePrediction[hitCount] : null;
        long hpRoomAfterBreak = gauge.MinimumHpAfterBreak is > 0
            ? battle.EnemyTeam.Hp - gauge.MinimumHpAfterBreak.Value : long.MaxValue;
        var initial = new Dictionary<(long Gauge, long HpRoom, int Grants), double>();
        if (!gauge.IsWarning)
        {
            long room = battle.EnemyTeam.Hp - battle.EnemyTeam.WeakHpState!.MinimumHp;
            if (normalRolls is null)
                initial[(0, room, 0)] = 1;
            else
                foreach (var roll in normalRolls)
                    AddProbability(initial, (0L, Math.Max(0, room - roll.Damage), roll.Grants), roll.Weight);
        }
        else if (normalRolls is null)
            initial[(gauge.Value, 0, 0)] = 1;
        else
        {
            foreach (var roll in normalRolls)
            {
                if (!ClientWeakGauge.TryProjectNormal(gauge, normalActor, roll.Damage, divisor, out var projected, out issue))
                    return false;
                if (projected.Broke && breakIssue.Length != 0)
                {
                    issue = breakIssue;
                    return false;
                }
                AddProbability(initial, (projected.Remaining, projected.Broke ? hpRoomAfterBreak : 0, roll.Grants), roll.Weight);
            }
        }

        // Only the closing event can spend this gauge when the caster matches
        // no damage rule. Each positive damage rule rounds up, so 1 is enough
        // to determine eligibility independently of the random damage value.
        if (gauge.IsWarning && initial.Keys.First().Gauge is > 0 and var left &&
            initial.Keys.All(k => k.Gauge == left))
        {
            if (!ClientWeakGauge.TryProjectEvent(gauge, caster, left, WeakGaugeAction.SkillDamage,
                    1, aggregate ? targetCount : 1, divisor, out var probe, out issue))
                return false;
            if (probe.Reduction == 0)
            {
                if (!ClientWeakGauge.TryProjectEvent(gauge, caster, left, WeakGaugeAction.AttackAction,
                        0, targetCount, divisor, out var end, out issue))
                    return false;
                total = FixedDamage(0);
                foreach (var target in targets) results.Add(target.Lane, total);
                weak = new ClientWeakSkillPrediction(gauge.Maximum, FixedDamage(end.Reduction),
                    FixedDamage(end.Remaining), end.Broke ? 1 : 0, end.Broke ? breakIssue : "");
                return true;
            }
        }

        var packets = new (ClientDamageInput Hit, ClientDamageCorrections? Before, ClientDamageCorrections? After)[packetCount];
        for (int packet = 0; packet < packetCount; packet++)
        {
            SeriesTarget target = targets[packet % targetCount];
            int segment = packet / targetCount;
            int rush = initialRush + segment * rushStep;
            ClientDamageInput hit = target.Hit;
            if (rush != initialRush)
            {
                float attribute = hit.AttributeMultiplier;
                if (target.Compatibility == 1 && caster.ActiveEffects.Any(effect => effect.Type == 30020)
                    && !ClientAttributeFormula.TryCalculateAttributeMultiplier(battle, caster, true,
                        target.Compatibility, initialRush, caster.MajestyCount + (rush - battle.PlayerTeam.Rush),
                        brandLevel, out attribute, out issue))
                    return false;
                int attack = hit.EffectiveAttack;
                float criticalMultiplier = hit.CriticalMultiplier;
                if (activation?.AtSegment(segment) is { } boost)
                {
                    attack = boost.Attack;
                    criticalMultiplier = boost.CriticalMultiplier;
                }
                hit = new ClientDamageInput(attack, hit.CriticalRate, divisor, attribute, criticalMultiplier,
                    hit.ActionMultiplier, ClientAttributeFormula.CalculateRushMultiplier(battle.Calculation, caster, rush, rush),
                    hit.DownMultiplier);
            }
            packets[packet] = (hit, Correct(target.Corrections), changesOnBreak ? Correct(target.AfterBreak) : null);

            ClientDamageCorrections? Correct(ClientDamageCorrections? correction) =>
                ApplyEnemyRushReductions(correction?.AtPacket(rush, segment), target.RushCuts,
                    target.EnemyRushBaseline, initialRush, rush, rushStep, divisor);
        }

        string failure = "";
        int criticalRate = targets[0].Hit.CriticalRate;
        bool? reachableCrit = criticalRate <= 0 ? false : criticalRate >= divisor ? true : null;
        (long Minimum, long Maximum)? beforeFloor = null;
        (ClientDamageBranch[] Branches, double Breaks, string EndIssue)? nonCritical = Forecast(false);
        var critical = nonCritical.HasValue ? Forecast(true) : null;
        if (nonCritical is not { } non || critical is not { } crit)
        {
            issue = failure;
            return false;
        }
        var mixed = reachableCrit switch { false => nonCritical, true => critical, null => Forecast(null) };
        if (mixed is not { } actual)
        {
            issue = failure;
            return false;
        }

        for (int index = 0; index < targetCount; index++)
            results.Add(targets[index].Lane, Result(index));
        if (selectedHits != null)
            for (int i = 0; i < hitCount; i++) selectedHits[i] = Result(hitOffset + i);
        total = Result(totalIndex);
        weak = new ClientWeakSkillPrediction(gauge.Maximum, Result(reductionIndex), Result(remainingIndex),
            Math.Clamp(actual.Breaks, 0d, 1d), actual.EndIssue, beforeFloor);
        return true;

        ClientDamagePrediction Result(int index)
            => new(non.Branches[index], crit.Branches[index], actual.Branches[index].Mean);

        void StoreHit(ClientDamageBranch[] result, int packet, ClientDamageBranch hit)
        {
            if (packet % targetCount == traceTarget) result[hitOffset + packet / targetCount] = hit;
        }

        (ClientDamageBranch[] Branches, double Breaks, string EndIssue)? Forecast(bool? criticalOnly)
        {
            bool bounds = criticalOnly.HasValue;
            int metrics = targetCount + 2;
            var before = Distributions(false);
            if (!gauge.IsWarning && criticalOnly == reachableCrit)
                beforeFloor = (before.Sum(p => p.MinDamage), before.Sum(p => p.MaxDamage));
            // While only an HP floor is active the gauge cannot change. If
            // every roll reaches the floor on the same packet, all the damage
            // on that lane equals the room minus the earlier OTHER lanes.
            if (!gauge.IsWarning && criticalAttack == null && FixedCrossing() is { } clipped)
                return (clipped, 0, "");
            ClientDamageBranch[]? FixedCrossing()
            {
                var lanes = new ClientDamageBranch[resultCount];
                long low = initial.Keys.Min(s => s.HpRoom);
                long high = initial.Keys.Max(s => s.HpRoom);
                for (int i = 0; i < before.Length; i++)
                {
                    var packet = before[i];
                    int lane = i % targetCount;
                    var prefix = lanes[totalIndex];
                    if (prefix.Maximum + packet.MaxDamage <= low)
                    {
                        var hit = new ClientDamageBranch(packet.MinDamage, packet.MaxDamage,
                            packet.Plain.Sum(r => r.Weight * r.Damage));
                        StoreHit(lanes, i, hit);
                        lanes[lane] = AddBranches(lanes[lane], hit);
                        lanes[totalIndex] = AddBranches(prefix, hit);
                        continue;
                    }
                    double mean = initial.Sum(s => s.Key.HpRoom * s.Value);
                    var own = lanes[lane];
                    long throughMin = prefix.Minimum + packet.MinDamage;
                    if (throughMin < high)
                    {
                        if (i + 1 == before.Length || throughMin + before[i + 1].MinDamage < high) return null;
                        // At most one more packet can receive the unspent HP. Store each
                        // marginal range without summing their incompatible endpoints.
                        double leftover = MeanRemainder(i, throughMin);
                        StoreHit(lanes, i, new(Math.Min(packet.MinDamage, low - prefix.Maximum),
                            Math.Min(packet.MaxDamage, high - prefix.Minimum), mean - prefix.Mean - leftover));
                        StoreHit(lanes, i + 1, new(Math.Max(0, low - prefix.Maximum - packet.MaxDamage),
                            high - throughMin, leftover));
                        if (targetCount == 1)
                        {
                            lanes[lane] = lanes[totalIndex] = new(low, high, mean);
                            break;
                        }
                        var following = lanes[(i + 1) % targetCount];
                        lanes[lane] = new(
                            Math.Min(own.Minimum + packet.MinDamage, low - (prefix.Maximum - own.Maximum)),
                            Math.Min(own.Maximum + packet.MaxDamage, high - (prefix.Minimum - own.Minimum)),
                            own.Mean + mean - prefix.Mean - leftover);
                        lanes[(i + 1) % targetCount] = new(
                            Math.Max(following.Minimum, low - (prefix.Maximum - following.Maximum) - packet.MaxDamage),
                            Math.Max(following.Maximum, high - (prefix.Minimum - following.Minimum) - packet.MinDamage),
                            following.Mean + leftover);
                        lanes[totalIndex] = new(low, high, mean);
                        break;
                    }
                    StoreHit(lanes, i, new(low - prefix.Maximum, high - prefix.Minimum, mean - prefix.Mean));
                    lanes[lane] = new(low - (prefix.Maximum - own.Maximum), high - (prefix.Minimum - own.Minimum),
                        mean - (prefix.Mean - own.Mean));
                    lanes[totalIndex] = new(low, high, mean);
                    break;
                }
                return lanes;

                double MeanRemainder(int last, long minimum)
                {
                    // Measure excess over the minimum damage. The threshold is
                    // the remaining fluctuation window, independent of boss HP.
                    var slack = new Dictionary<long, double>();
                    foreach (var (state, chance) in initial)
                        if (state.HpRoom > minimum) AddProbability(slack, state.HpRoom - minimum, chance);
                    for (int i = 0; i <= last && slack.Count > 0; i++)
                    {
                        var packet = before[i];
                        var plain = packet.Plain;
                        if ((long)slack.Count * plain.Length <= ExactStateTransitionLimit)
                        {
                            var next = new Dictionary<long, double>();
                            foreach (var (available, chance) in slack)
                                for (int r = 0; r < plain.Length; r++)
                                {
                                    long left = available - (plain[r].Damage - packet.MinDamage);
                                    if (left > 0) AddProbability(next, left, chance * plain[r].Weight);
                                }
                            slack = CompressDistribution(next, 2048, CompressedInteriorBuckets);
                        }
                        else
                        {
                            long minAvail = long.MaxValue;
                            long maxAvail = long.MinValue;
                            foreach (var (available, chance) in slack)
                                if (chance > 0d)
                                {
                                    if (available < minAvail) minAvail = available;
                                    if (available > maxAvail) maxAvail = available;
                                }
                            if (minAvail > maxAvail)
                            {
                                slack.Clear();
                                break;
                            }
                            long minDelta = long.MaxValue;
                            long maxDelta = long.MinValue;
                            for (int r = 0; r < plain.Length; r++)
                            {
                                long delta = plain[r].Damage - packet.MinDamage;
                                if (delta < minDelta) minDelta = delta;
                                if (delta > maxDelta) maxDelta = delta;
                            }
                            long maxLeft = maxAvail - minDelta;
                            if (maxLeft <= 0)
                            {
                                slack.Clear();
                                break;
                            }
                            long minLeft = Math.Max(1L, minAvail - maxDelta);
                            var accumulator = new ValueBucketAccumulator(minLeft, maxLeft, CompressedInteriorBuckets);
                            foreach (var (available, chance) in slack)
                                for (int r = 0; r < plain.Length; r++)
                                {
                                    long left = available - (plain[r].Damage - packet.MinDamage);
                                    if (left > 0) accumulator.Add(left, chance * plain[r].Weight);
                                }
                            var next = new Dictionary<long, double>();
                            accumulator.FlushTo(next);
                            slack = next;
                        }
                    }
                    return slack.Sum(s => s.Key * s.Value);
                }
            }

            var after = changesOnBreak ? Distributions(true) : before;
            var maximumRemaining = new long[packetCount + 1];
            for (int packet = packetCount - 1; packet >= 0; packet--)
                maximumRemaining[packet] = maximumRemaining[packet + 1] + after[packet].MaxDamage;

            // If even the lowest and highest rolls break on the same hit,
            // earlier packets only consume gauge. The breaking hit uses the
            // old correction. Later hits see the new stun and damage rates.
            if (bounds && !aggregate && gauge.IsWarning && breakIssue.Length == 0 &&
                initial.Keys.All(k => k.Gauge > 0) && FixedBreak() is { } fixedBreak)
                return (fixedBreak, 1, "");

            ClientDamageBranch[]? FixedBreak()
            {
                var result = new ClientDamageBranch[resultCount];
                double mass = 0;
                foreach (var group in initial.GroupBy(pair => pair.Key.Grants))
                {
                    int grants = group.Key;
                    long low = group.Min(p => p.Key.Gauge), high = group.Max(p => p.Key.Gauge);
                    double weight = group.Sum(p => p.Value);
                    var values = new ClientDamageBranch[resultCount];
                    values[reductionIndex] = new(low, high, group.Sum(p => p.Key.Gauge * p.Value) / weight);
                    bool broken = false;
                    for (int i = 0; i < packetCount; i++)
                    {
                        var distribution = broken ? after[i] : before[i];
                        var rolls = distribution[grants];
                        // A fixed critical branch has one trigger outcome per packet.
                        grants = rolls[0].Grants;
                        long min = rolls.Min(r => r.Damage), max = rolls.Max(r => r.Damage);
                        if (!broken)
                        {
                            if (!ClientWeakGauge.TryProjectEvent(gauge, caster, long.MaxValue, WeakGaugeAction.SkillDamage,
                                    min, 1, divisor, out var lower, out _) ||
                                !ClientWeakGauge.TryProjectEvent(gauge, caster, long.MaxValue, WeakGaugeAction.SkillDamage,
                                    max, 1, divisor, out var upper, out _))
                                return null;
                            if (upper.Reduction < low)
                            {
                                low -= upper.Reduction;
                                high -= lower.Reduction;
                                continue;
                            }
                            if (lower.Reduction < high || hpRoomAfterBreak < max + maximumRemaining[i + 1])
                                return null;
                            broken = true;
                        }
                        int lane = i % targetCount;
                        var damage = new ClientDamageBranch(min, max, rolls.Sum(r => r.Weight * r.Damage));
                        StoreHit(values, i, damage);
                        values[lane] = AddBranches(values[lane], damage);
                        values[totalIndex] = AddBranches(values[totalIndex], damage);
                    }
                    if (!broken) return null;
                    for (int i = 0; i < values.Length; i++)
                        result[i] = mass == 0 ? values[i] : MixDamageBranches(result[i], values[i], weight / (mass + weight));
                    mass += weight;
                }
                return result;
            }

            var states = new Dictionary<(long Gauge, long HpRoom, int Grants), ForecastPath>();
            var origin = new ForecastPath(metrics, bounds);
            foreach (var entry in initial)
                AddState(states, CanonicalWeakState(entry.Key.Gauge, entry.Key.HpRoom, entry.Key.Grants, maximumRemaining[0]),
                    origin, entry.Value, -1, 0, 0);

            WeakPacket[] Distributions(bool broken)
            {
                var set = new WeakPacket[packetCount];
                for (int index = 0; index < set.Length; index++)
                {
                    var packet = packets[index];
                    int segment = index / targetCount;
                    var correction = broken ? packet.After : packet.Before;
                    int? boost = activation?.AtSegment(segment) is { } rush ? rush.AttackAfterCriticalSister : criticalAttack;
                    bool? crit = criticalOnly;
                    if (!bounds && boost.HasValue && battle.SimulatedFirstCritical is int first && first != 0 && packet.Hit.CriticalRate < divisor)
                        crit = first < 1 || segment + 1 < first ? false : segment + 1 == first ? true : null;
                    // Equal packets within one area segment have identical rolls.
                    // Reuse only when all hit inputs AND target corrections match.
                    if (index % targetCount != 0 && packet.Hit.Equals(packets[index - 1].Hit) &&
                        Nullable.Equals(correction, broken ? packets[index - 1].After : packets[index - 1].Before))
                    {
                        set[index] = set[index - 1];
                        continue;
                    }
                    var plain = WeakRolls(packet.Hit, correction, crit, boost, 0);
                    var buffed = boost is int atk ? WeakRolls(WithAttack(packet.Hit, atk), correction, crit, secondCriticalAttack, 1) : plain;
                    var both = secondCriticalAttack is int final ? WeakRolls(WithAttack(packet.Hit, final), correction, crit, null, 2) : buffed;
                    set[index] = new WeakPacket(plain, buffed, both);
                }
                return set;
            }

            var expected = new double[metrics + 1];
            double breaks = 0;
            string endIssue = "";
            // 43F4CF..43F50B passes the whole skill amount and target count, then
            // exits. A break here can affect the next action, never this submission.
            Dictionary<(long Gauge, long HpRoom, int Grants), ForecastPath>? held = null;
            if (aggregate && states.Keys.Any(s => s.Gauge > 0))
            {
                held = new();
                long cap = states.Keys.Max(state => state.Gauge);
                // For aggregate skills the gauge observes one sum. Carries from a first
                // critical are retained across recipients in native execution order.
                bool Deduct(long value, out ClientWeakGaugeProjection amount) =>
                    ClientWeakGauge.TryProjectEvent(gauge, caster, cap, WeakGaugeAction.SkillDamage,
                        value, targetCount, divisor, out amount, out failure);
                if (!Deduct(before.Sum(r => r.MinDamage), out var low) ||
                    !Deduct(before.Sum(r => r.MaxDamage), out var high)) return null;
                foreach (var group in states.Where(p => p.Key.Gauge > 0).GroupBy(p => p.Key.Grants).ToArray())
                {
                    var decreases = new Dictionary<long, double>();
                    if (low.Reduction == high.Reduction) decreases[low.Reduction] = 1;
                    else
                    {
                        var totals = new Dictionary<(long Sum, bool Boosted), double> { [(0, group.Key != 0)] = 1 };
                        foreach (var packet in before)
                        {
                            int maxRollCount = Math.Max(packet.Plain.Length, packet.Boosted.Length);
                            if ((long)totals.Count * maxRollCount <= ExactStateTransitionLimit)
                            {
                                var combined = new Dictionary<(long Sum, bool Boosted), double>();
                                foreach (var (state, weight) in totals)
                                {
                                    var rolls = state.Boosted ? packet.Boosted : packet.Plain;
                                    for (int r = 0; r < rolls.Length; r++)
                                        AddProbability(combined, (state.Sum + rolls[r].Damage, rolls[r].Boosted), weight * rolls[r].Weight);
                                }
                                totals = combined.Count > 2048
                                    ? CompressBoostedTotals(combined, CompressedInteriorBuckets) : combined;
                            }
                            else
                            {
                                long srcMin0 = long.MaxValue, srcMax0 = long.MinValue;
                                long srcMin1 = long.MaxValue, srcMax1 = long.MinValue;
                                foreach (var (state, weight) in totals)
                                {
                                    if (weight <= 0d) continue;
                                    if (state.Boosted)
                                    {
                                        if (state.Sum < srcMin1) srcMin1 = state.Sum;
                                        if (state.Sum > srcMax1) srcMax1 = state.Sum;
                                    }
                                    else
                                    {
                                        if (state.Sum < srcMin0) srcMin0 = state.Sum;
                                        if (state.Sum > srcMax0) srcMax0 = state.Sum;
                                    }
                                }
                                long outMin0 = long.MaxValue, outMax0 = long.MinValue;
                                long outMin1 = long.MaxValue, outMax1 = long.MinValue;
                                if (srcMin0 <= srcMax0)
                                    AccumulateSumBounds(packet.Plain, srcMin0, srcMax0, ref outMin0, ref outMax0, ref outMin1, ref outMax1);
                                if (srcMin1 <= srcMax1)
                                    AccumulateSumBounds(packet.Boosted, srcMin1, srcMax1, ref outMin0, ref outMax0, ref outMin1, ref outMax1);
                                ValueBucketAccumulator? accFalse = outMin0 <= outMax0
                                    ? new ValueBucketAccumulator(outMin0, outMax0, CompressedInteriorBuckets) : null;
                                ValueBucketAccumulator? accTrue = outMin1 <= outMax1
                                    ? new ValueBucketAccumulator(outMin1, outMax1, CompressedInteriorBuckets) : null;
                                foreach (var (state, weight) in totals)
                                {
                                    if (weight <= 0d) continue;
                                    var rolls = state.Boosted ? packet.Boosted : packet.Plain;
                                    for (int r = 0; r < rolls.Length; r++)
                                    {
                                        var roll = rolls[r];
                                        if (roll.Weight <= 0d) continue;
                                        (roll.Boosted ? accTrue! : accFalse!).Add(state.Sum + roll.Damage, weight * roll.Weight);
                                    }
                                }
                                var combined = new Dictionary<(long Sum, bool Boosted), double>();
                                accFalse?.FlushTo(combined, false);
                                accTrue?.FlushTo(combined, true);
                                totals = combined;
                            }
                        }
                        foreach (var (state, weight) in totals)
                        {
                            if (!Deduct(state.Sum, out var delta)) return null;
                            AddProbability(decreases, delta.Reduction, weight);
                        }
                    }
                    var groupEntries = group.ToArray();
                    if ((long)groupEntries.Length * decreases.Count <= ExactStateTransitionLimit)
                    {
                        foreach (var (state, prefix) in groupEntries)
                        {
                            states.Remove(state);
                            foreach (var (value, weight) in decreases)
                            {
                                long reduction = Math.Min(state.Gauge, value);
                                double probability = prefix.Weight * weight;
                                long remaining = state.Gauge - reduction;
                                if (remaining == 0)
                                {
                                    breaks += probability;
                                    endIssue = breakIssue;
                                }
                                AddState(held, (remaining, 0, 0), prefix, probability, -1, 0, reduction);
                            }
                        }
                    }
                    else
                    {
                        long minGauge = long.MaxValue, maxGauge = long.MinValue;
                        foreach (var (state, _) in groupEntries)
                        {
                            states.Remove(state);
                            if (state.Gauge < minGauge) minGauge = state.Gauge;
                            if (state.Gauge > maxGauge) maxGauge = state.Gauge;
                        }
                        var decreaseList = decreases.ToArray();
                        long minDec = long.MaxValue, maxDec = long.MinValue;
                        for (int d = 0; d < decreaseList.Length; d++)
                        {
                            long value = decreaseList[d].Key;
                            if (value < minDec) minDec = value;
                            if (value > maxDec) maxDec = value;
                        }
                        long minRem = Math.Max(0L, minGauge - maxDec);
                        long maxRem = Math.Max(0L, maxGauge - minDec);
                        var heldAccumulator = new PathBucketAccumulator(minRem, maxRem, CompressedInteriorBuckets,
                            metrics, bounds, totalIndex, reductionIndex);
                        foreach (var (state, prefix) in groupEntries)
                            for (int d = 0; d < decreaseList.Length; d++)
                            {
                                long value = decreaseList[d].Key;
                                long reduction = Math.Min(state.Gauge, value);
                                double probability = prefix.Weight * decreaseList[d].Value;
                                long remaining = state.Gauge - reduction;
                                if (remaining == 0)
                                {
                                    breaks += probability;
                                    endIssue = breakIssue;
                                }
                                heldAccumulator.Add(remaining, prefix, probability, -1, 0, reduction);
                            }
                        heldAccumulator.FlushToWeak(held, isGauge: true, grants: 0);
                    }
                }
            }
            const int WeakInteriorBuckets = 254;
            var deltas = new Dictionary<long, long>();
            long maxDelta = 0;
            GaugeDelta[]? plainDeltas = null;
            GaugeDelta[]? boostedDeltas = null;
            var branches = new ClientDamageBranch[resultCount];
            // A shared floor needs a separate remaining-HP distribution after
            // each consumed critical Sister. Preserve probability and HP together.
            int levels = secondCriticalAttack.HasValue ? 3 : 2;
            var sourceRooms = new (long Min, long Max)[levels];
            var rooms = new (long Min, long Max)[levels];
            var roomBuckets = new PathBucketAccumulator?[levels];
            var unbounded = new ForecastPath?[levels];
            for (int packet = 0; packet < packetCount && states.Count > 0; packet++)
            {
                int lane = packet % targetCount;
                bool trace = lane == traceTarget;
                double earlier = expected[lane];
                long least = long.MaxValue, greatest = 0;
                long nextMaxRemaining = maximumRemaining[packet + 1];
                var next = new Dictionary<(long Gauge, long HpRoom, int Grants), ForecastPath>(states.Count);
                bool hasGauge = false;
                foreach (var state in states.Keys)
                    if (state.Gauge > 0)
                    {
                        hasGauge = true;
                        break;
                    }
                if (hasGauge && (packet == 0 || !ReferenceEquals(before[packet].Plain, before[packet - 1].Plain)))
                {
                    deltas.Clear();
                    maxDelta = 0;
                    foreach (long damage in before[packet].Plain.Concat(before[packet].Boosted).Select(r => r.Damage).Distinct())
                    {
                        if (!ClientWeakGauge.TryProjectEvent(gauge, caster, long.MaxValue, WeakGaugeAction.SkillDamage,
                                damage, 1, divisor, out var delta, out failure))
                            return null;
                        deltas.Add(damage, delta.Reduction);
                        if (delta.Reduction > maxDelta)
                            maxDelta = delta.Reduction;
                    }
                    plainDeltas = GroupByDelta(before[packet].Plain, deltas);
                    boostedDeltas = ReferenceEquals(before[packet].Plain, before[packet].Boosted)
                        ? plainDeltas : GroupByDelta(before[packet].Boosted, deltas);
                }

                long estimatedTransitions = 0;
                foreach (var state in states.Keys)
                {
                    if (state is { Gauge: 0, HpRoom: 0 } || state.Gauge > maxDelta) least = 0;
                    if (state is { Gauge: 0, HpRoom: 0 })
                        estimatedTransitions++;
                    else if (state.Gauge > maxDelta)
                        estimatedTransitions += (state.Grants != 0 ? boostedDeltas! : plainDeltas!).Length;
                    else
                    {
                        var distributions = state.Gauge > 0 ? before[packet] : after[packet];
                        estimatedTransitions += distributions[state.Grants].Length;
                    }
                }

                if (estimatedTransitions <= ExactStateTransitionLimit)
                {
                    foreach (var entry in states)
                    {
                        var state = entry.Key;
                        ForecastPath prefix = entry.Value;
                        if (state is { Gauge: 0, HpRoom: 0 })
                        {
                            AddState(next, (0, 0, 0), prefix, prefix.Weight, -1, 0, 0);
                            continue;
                        }
                        if (state.Gauge > maxDelta)
                        {
                            var grouped = state.Grants != 0 ? boostedDeltas! : plainDeltas!;
                            for (int d = 0; d < grouped.Length; d++)
                            {
                                var item = grouped[d];
                                double probability = prefix.Weight * item.Weight;
                                AddState(next, (state.Gauge - item.Reduction, 0, item.Boosted ? 1 : 0), prefix, probability, lane, 0, item.Reduction);
                            }
                            continue;
                        }

                        // 1403473 computes the hit, 1403675 checks Weak, then 140388B submits
                        // the same packet. Only later packets observe newly forced stun.
                        var distributions = state.Gauge > 0 ? before[packet] : after[packet];
                        var rolls = distributions[state.Grants];
                        for (int r = 0; r < rolls.Length; r++)
                        {
                            var roll = rolls[r];
                            double probability = prefix.Weight * roll.Weight;
                            long reduction = state.Gauge > 0 ? Math.Min(state.Gauge, deltas[roll.Damage]) : 0;
                            long remaining = state.Gauge - reduction;
                            bool broke = state.Gauge > 0 && remaining == 0;
                            long room = state.HpRoom;
                            if (broke)
                            {
                                if (breakIssue.Length != 0)
                                {
                                    failure = breakIssue;
                                    return null;
                                }
                                room = hpRoomAfterBreak;
                                breaks += probability;
                            }

                            long damage = remaining > 0 ? 0 : Math.Min(room, roll.Damage);
                            if (room != long.MaxValue)
                                room -= damage;
                            expected[lane] += probability * damage;
                            if (trace && bounds)
                            {
                                least = Math.Min(least, damage);
                                greatest = Math.Max(greatest, damage);
                            }
                            AddState(next, CanonicalWeakState(remaining, room, roll.Grants, nextMaxRemaining),
                                prefix, probability, lane, damage, reduction);
                        }
                    }
                }
                else
                {
                    long srcMinGauge0 = long.MaxValue, srcMaxGauge0 = long.MinValue;
                    long srcMinGauge1 = long.MaxValue, srcMaxGauge1 = long.MinValue;
                    bool hasBreakable0 = false, hasBreakable1 = false;
                    Array.Fill(sourceRooms, (long.MaxValue, long.MinValue));
                    foreach (var entry in states)
                    {
                        if (entry.Value.Weight <= 0d) continue;
                        var state = entry.Key;
                        if (state.Gauge > 0)
                        {
                            if (state.Grants != 0)
                            {
                                if (state.Gauge < srcMinGauge1) srcMinGauge1 = state.Gauge;
                                if (state.Gauge > srcMaxGauge1) srcMaxGauge1 = state.Gauge;
                                if (state.Gauge <= maxDelta) hasBreakable1 = true;
                            }
                            else
                            {
                                if (state.Gauge < srcMinGauge0) srcMinGauge0 = state.Gauge;
                                if (state.Gauge > srcMaxGauge0) srcMaxGauge0 = state.Gauge;
                                if (state.Gauge <= maxDelta) hasBreakable0 = true;
                            }
                        }
                        else if (state.HpRoom > 0 && state.HpRoom < long.MaxValue)
                        {
                            ref var range = ref sourceRooms[state.Grants];
                            range.Min = Math.Min(range.Min, state.HpRoom);
                            range.Max = Math.Max(range.Max, state.HpRoom);
                        }
                    }

                    long gaugeMin0 = long.MaxValue, gaugeMax0 = long.MinValue;
                    long gaugeMin1 = long.MaxValue, gaugeMax1 = long.MinValue;
                    if (hasGauge)
                    {
                        if (srcMinGauge0 <= srcMaxGauge0)
                            AccumulateGaugeBounds(plainDeltas!, srcMinGauge0, srcMaxGauge0, ref gaugeMin0, ref gaugeMax0, ref gaugeMin1, ref gaugeMax1);
                        if (srcMinGauge1 <= srcMaxGauge1)
                            AccumulateGaugeBounds(boostedDeltas!, srcMinGauge1, srcMaxGauge1, ref gaugeMin0, ref gaugeMax0, ref gaugeMin1, ref gaugeMax1);
                    }

                    Array.Fill(rooms, (long.MaxValue, long.MinValue));
                    if (nextMaxRemaining > 1)
                    {
                        for (int level = 0; level < levels; level++)
                        {
                            var src = sourceRooms[level];
                            if (src.Min <= src.Max)
                                AccumulateRoomBounds(after[packet][level], src.Min, src.Max, nextMaxRemaining, rooms);
                        }
                        if (hpRoomAfterBreak < long.MaxValue)
                        {
                            if (hasBreakable0)
                                AccumulateRoomBounds(before[packet].Plain, hpRoomAfterBreak, hpRoomAfterBreak,
                                    nextMaxRemaining, rooms, deltas, srcMinGauge0);
                            if (hasBreakable1)
                                AccumulateRoomBounds(before[packet].Boosted, hpRoomAfterBreak, hpRoomAfterBreak,
                                    nextMaxRemaining, rooms, deltas, srcMinGauge1);
                        }
                    }

                    PathBucketAccumulator? gaugeAcc0 = gaugeMin0 <= gaugeMax0
                        ? new PathBucketAccumulator(gaugeMin0, gaugeMax0, WeakInteriorBuckets, metrics, bounds, totalIndex, reductionIndex) : null;
                    PathBucketAccumulator? gaugeAcc1 = gaugeMin1 <= gaugeMax1
                        ? new PathBucketAccumulator(gaugeMin1, gaugeMax1, WeakInteriorBuckets, metrics, bounds, totalIndex, reductionIndex) : null;
                    for (int level = 0; level < levels; level++)
                    {
                        var range = rooms[level];
                        roomBuckets[level] = range.Min <= range.Max
                            ? new PathBucketAccumulator(range.Min, range.Max, WeakInteriorBuckets, metrics, bounds, totalIndex, reductionIndex)
                            : null;
                        unbounded[level] = null;
                    }
                    ForecastPath? zeroPath = null;

                    foreach (var entry in states)
                    {
                        var state = entry.Key;
                        ForecastPath prefix = entry.Value;
                        if (prefix.Weight <= 0d) continue;
                        if (state is { Gauge: 0, HpRoom: 0 })
                        {
                            (zeroPath ??= new ForecastPath(metrics, bounds)).Merge(prefix, prefix.Weight, -1, 0, totalIndex, reductionIndex, 0);
                            continue;
                        }
                        if (state.Gauge > maxDelta)
                        {
                            var grouped = state.Grants != 0 ? boostedDeltas! : plainDeltas!;
                            for (int d = 0; d < grouped.Length;)
                            {
                                var bucket = grouped[d].Boosted ? gaugeAcc1! : gaugeAcc0!;
                                d = bucket.AddUnbroken(state.Gauge, prefix, grouped, d);
                            }
                            continue;
                        }

                        var distributions = state.Gauge > 0 ? before[packet] : after[packet];
                        var rolls = distributions[state.Grants];
                        for (int r = 0; r < rolls.Length; r++)
                        {
                            var roll = rolls[r];
                            if (roll.Weight <= 0d) continue;
                            double probability = prefix.Weight * roll.Weight;
                            long reduction = state.Gauge > 0 ? Math.Min(state.Gauge, deltas[roll.Damage]) : 0;
                            long remaining = state.Gauge - reduction;
                            bool broke = state.Gauge > 0 && remaining == 0;
                            long room = state.HpRoom;
                            if (broke)
                            {
                                if (breakIssue.Length != 0)
                                {
                                    failure = breakIssue;
                                    return null;
                                }
                                room = hpRoomAfterBreak;
                                breaks += probability;
                            }

                            long damage = remaining > 0 ? 0 : Math.Min(room, roll.Damage);
                            if (room != long.MaxValue)
                                room -= damage;
                            expected[lane] += probability * damage;
                            if (trace && bounds)
                            {
                                least = Math.Min(least, damage);
                                greatest = Math.Max(greatest, damage);
                            }

                            if (remaining > 0)
                                (roll.Boosted ? gaugeAcc1! : gaugeAcc0!).Add(remaining, prefix, probability, lane, 0, reduction);
                            else if (room <= 0 || nextMaxRemaining == 0)
                                (zeroPath ??= new ForecastPath(metrics, bounds)).Merge(prefix, probability, lane, damage, totalIndex, reductionIndex, reduction);
                            else if (room >= nextMaxRemaining)
                                (unbounded[roll.Grants] ??= new ForecastPath(metrics, bounds)).Merge(
                                    prefix, probability, lane, damage, totalIndex, reductionIndex, reduction);
                            else
                                roomBuckets[roll.Grants]!.Add(room, prefix, probability, lane, damage, reduction);
                        }
                    }

                    if (zeroPath is not null)
                        next[(0, 0, 0)] = zeroPath;
                    gaugeAcc0?.FlushToWeak(next, isGauge: true, grants: 0);
                    gaugeAcc1?.FlushToWeak(next, isGauge: true, grants: 1);
                    for (int level = 0; level < levels; level++)
                    {
                        if (unbounded[level] is { } full) next[(0, long.MaxValue, level)] = full;
                        roomBuckets[level]?.FlushToWeak(next, isGauge: false, grants: level);
                    }
                }
                if (trace) branches[hitOffset + packet / targetCount] =
                    new ClientDamageBranch(bounds ? least : 0, greatest, expected[lane] - earlier);
                states = next;
            }

            // SetSkillEffect sends its separate AttackActionCount event after the final packet.
            var final = new ForecastPath(metrics, bounds);
            long minimumGauge = long.MaxValue;
            long maximumGauge = long.MinValue;
            foreach (var entry in held == null ? states : states.Concat(held))
            {
                ForecastPath prefix = entry.Value;
                long remaining = entry.Key.Gauge;
                if (!ClientWeakGauge.TryProjectEvent(gauge, caster, remaining, WeakGaugeAction.AttackAction,
                        0, targetCount, divisor, out var ending, out failure))
                    return null;
                if (ending.Broke)
                {
                    breaks += prefix.Weight;
                    endIssue = breakIssue;
                }
                expected[remainingIndex] += prefix.Weight * ending.Remaining;
                minimumGauge = Math.Min(minimumGauge, ending.Remaining);
                maximumGauge = Math.Max(maximumGauge, ending.Remaining);
                final.Merge(prefix, prefix.Weight, -1, 0, totalIndex, reductionIndex, ending.Reduction);
            }

            // The EX starts after the normal. Account for its full gauge change
            // through the final action event, including partial and certain BREAK.
            expected[reductionIndex] = initial.Sum(entry => entry.Key.Gauge * entry.Value) - expected[remainingIndex];
            expected[totalIndex] = expected.Take(targetCount).Sum();
            for (int index = 0; index < metrics; index++)
                branches[index] = new ClientDamageBranch(final.Minimum?[index] ?? 0, final.Maximum?[index] ?? 0, expected[index]);
            branches[remainingIndex] = new ClientDamageBranch(minimumGauge, maximumGauge, expected[remainingIndex]);
            return (branches, breaks, endIssue);

            void AddState(Dictionary<(long Gauge, long HpRoom, int Grants), ForecastPath> destination, (long Gauge, long HpRoom, int Grants) state,
                ForecastPath prefix, double weight, int lane, long damage, long reduction)
            {
                if (!destination.TryGetValue(state, out ForecastPath? path))
                {
                    path = new ForecastPath(metrics, bounds);
                    destination.Add(state, path);
                }
                path.Merge(prefix, weight, lane, damage, totalIndex, reductionIndex, reduction);
            }
        }
    }

    private static (long Gauge, long HpRoom, int Grants) CanonicalWeakState(
        long remaining, long room, int grants, long maxRemaining)
    {
        if (remaining == 0)
        {
            if (room <= 0 || maxRemaining == 0)
                return (0, 0, 0);
            if (room >= maxRemaining)
                return (0, long.MaxValue, grants);
        }
        return (remaining, room, grants);
    }

    private readonly struct GaugeDelta
    {
        internal readonly long Reduction;
        internal readonly bool Boosted;
        internal readonly double Weight, Mass, Moment;

        internal GaugeDelta(long reduction, bool boosted, double weight, double mass, double moment) =>
            (Reduction, Boosted, Weight, Mass, Moment) = (reduction, boosted, weight, mass, moment);
    }

    private static GaugeDelta[] GroupByDelta(
        WeakRoll[] rolls, Dictionary<long, long> deltas)
    {
        var grouped = new Dictionary<(long Reduction, bool Boosted), double>();
        for (int i = 0; i < rolls.Length; i++)
            AddProbability(grouped, (deltas[rolls[i].Damage], rolls[i].Boosted), rolls[i].Weight);
        var result = new GaugeDelta[grouped.Count];
        int index = 0;
        double mass = 0, moment = 0;
        foreach (var entry in grouped.OrderBy(p => p.Key.Boosted).ThenBy(p => p.Key.Reduction))
        {
            mass += entry.Value;
            moment += entry.Key.Reduction * entry.Value;
            result[index++] = new(entry.Key.Reduction, entry.Key.Boosted, entry.Value, mass, moment);
        }
        return result;
    }

    private static void AccumulateSumBounds(WeakRoll[] rolls, long srcMin, long srcMax,
        ref long outMin0, ref long outMax0, ref long outMin1, ref long outMax1)
    {
        for (int r = 0; r < rolls.Length; r++)
        {
            var roll = rolls[r];
            if (roll.Weight <= 0d) continue;
            long lo = srcMin + roll.Damage;
            long hi = srcMax + roll.Damage;
            if (roll.Boosted)
            {
                if (lo < outMin1) outMin1 = lo;
                if (hi > outMax1) outMax1 = hi;
            }
            else
            {
                if (lo < outMin0) outMin0 = lo;
                if (hi > outMax0) outMax0 = hi;
            }
        }
    }

    private static Dictionary<(long Sum, bool Boosted), double> CompressBoostedTotals(
        Dictionary<(long Sum, bool Boosted), double> totals, int maxInteriorBuckets)
    {
        long min0 = long.MaxValue, max0 = long.MinValue;
        long min1 = long.MaxValue, max1 = long.MinValue;
        foreach (var (state, weight) in totals)
        {
            if (weight <= 0d) continue;
            if (state.Boosted)
            {
                if (state.Sum < min1) min1 = state.Sum;
                if (state.Sum > max1) max1 = state.Sum;
            }
            else
            {
                if (state.Sum < min0) min0 = state.Sum;
                if (state.Sum > max0) max0 = state.Sum;
            }
        }
        ValueBucketAccumulator? accFalse = min0 <= max0 ? new ValueBucketAccumulator(min0, max0, maxInteriorBuckets) : null;
        ValueBucketAccumulator? accTrue = min1 <= max1 ? new ValueBucketAccumulator(min1, max1, maxInteriorBuckets) : null;
        foreach (var (state, weight) in totals)
        {
            if (weight <= 0d) continue;
            (state.Boosted ? accTrue! : accFalse!).Add(state.Sum, weight);
        }
        var compressed = new Dictionary<(long Sum, bool Boosted), double>();
        accFalse?.FlushTo(compressed, false);
        accTrue?.FlushTo(compressed, true);
        return compressed;
    }

    private static void AccumulateGaugeBounds(GaugeDelta[] grouped,
        long srcMinGauge, long srcMaxGauge,
        ref long outMin0, ref long outMax0, ref long outMin1, ref long outMax1)
    {
        long minD0 = long.MaxValue, maxD0 = long.MinValue;
        long minD1 = long.MaxValue, maxD1 = long.MinValue;
        for (int r = 0; r < grouped.Length; r++)
        {
            var item = grouped[r];
            if (item.Weight <= 0d) continue;
            if (item.Boosted)
            {
                if (item.Reduction < minD1) minD1 = item.Reduction;
                if (item.Reduction > maxD1) maxD1 = item.Reduction;
            }
            else
            {
                if (item.Reduction < minD0) minD0 = item.Reduction;
                if (item.Reduction > maxD0) maxD0 = item.Reduction;
            }
        }
        if (minD0 <= maxD0 && srcMaxGauge > minD0)
        {
            long lo = Math.Max(1L, srcMinGauge - maxD0);
            long hi = srcMaxGauge - minD0;
            if (lo < outMin0) outMin0 = lo;
            if (hi > outMax0) outMax0 = hi;
        }
        if (minD1 <= maxD1 && srcMaxGauge > minD1)
        {
            long lo = Math.Max(1L, srcMinGauge - maxD1);
            long hi = srcMaxGauge - minD1;
            if (lo < outMin1) outMin1 = lo;
            if (hi > outMax1) outMax1 = hi;
        }
    }

    private static void AccumulateRoomBounds(WeakRoll[] rolls, long min, long max, long ceiling,
        (long Min, long Max)[] ranges, Dictionary<long, long>? debits = null, long toBreak = 0)
    {
        foreach (var roll in rolls)
        {
            if (roll.Weight <= 0 || debits != null && debits[roll.Damage] < toBreak) continue;
            ref var range = ref ranges[roll.Grants];
            ExpandOpenRange(ref range.Min, ref range.Max, min - roll.Damage, max - roll.Damage, ceiling);
        }
    }

    private static void ExpandOpenRange(ref long min, ref long max, long rawLow, long rawHigh, long ceiling)
    {
        if (rawHigh <= 0 || rawLow >= ceiling)
            return;
        long lo = Math.Max(1L, rawLow);
        long hi = Math.Min(ceiling - 1, rawHigh);
        if (lo < min) min = lo;
        if (hi > max) max = hi;
    }
}
