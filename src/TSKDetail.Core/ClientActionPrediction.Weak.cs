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
            && skill.Effects.Any(effect => effect.Type is 100 or 101 or 102 or 108 or 110 or 111 or 112 or 116 or 119 or 120 or 121 or 122))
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
        internal readonly bool Boosted;

        internal WeakRoll(long damage, double weight, bool boosted) =>
            (Damage, Weight, Boosted) = (damage, weight, boosted);
    }

    // A critical grant applies before the triggering packet. Keep that event
    // correlated with both the amount debited and the remaining gauge.
    private static WeakRoll[] WeakRolls(ClientDamageInput hit, ClientDamageCorrections? corrections,
        bool? critical, int? boostedAttack, bool active)
    {
        if (boostedAttack == null)
            return EnumerateDamageRolls(hit, corrections, critical).Select(r => new WeakRoll(r.Key, r.Value, false)).ToArray();
        var boosted = new ClientDamageInput(boostedAttack.Value, hit.CriticalRate, hit.BattleRateFraction,
            hit.AttributeMultiplier, hit.CriticalMultiplier, hit.ActionMultiplier, hit.RushMultiplier, hit.DownMultiplier);
        if (active)
            return EnumerateDamageRolls(boosted, corrections, critical).Select(r => new WeakRoll(r.Key, r.Value, true)).ToArray();
        double p = critical.HasValue ? (critical.Value ? 1 : 0) :
            Math.Clamp(hit.CriticalRate, 0, hit.BattleRateFraction) / (double)hit.BattleRateFraction;
        var result = new List<WeakRoll>();
        if (p < 1)
            foreach (var roll in EnumerateDamageRolls(hit, corrections, false))
                result.Add(new WeakRoll(roll.Key, roll.Value * (1 - p), false));
        if (p > 0)
            foreach (var roll in EnumerateDamageRolls(boosted, corrections, true))
                result.Add(new WeakRoll(roll.Key, roll.Value * p, true));
        return result.ToArray();
    }

    private static bool TryPredictWeakSeries(BattleSnapshot battle, ActorSnapshot normalActor, ActorSnapshot caster,
        WeakGaugeSnapshot gauge, IReadOnlyList<SeriesTarget> targets, WeakRoll[]? normalRolls,
        int hitCount, int initialRush, int rushStep, int? brandLevel, bool aggregate,
        string breakIssue, bool changesOnBreak, ClientRushSisterActivation? activation, int? criticalAttack,
        Dictionary<int, ClientDamagePrediction> results,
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
        long hpRoomAfterBreak = gauge.MinimumHpAfterBreak is > 0
            ? battle.EnemyTeam.Hp - gauge.MinimumHpAfterBreak.Value : long.MaxValue;
        var initial = new Dictionary<(long Gauge, long HpRoom, bool Boosted), double>();
        if (!gauge.IsWarning)
        {
            long room = battle.EnemyTeam.Hp - battle.EnemyTeam.WeakHpState!.MinimumHp;
            if (normalRolls is null)
                initial[(0, room, false)] = 1;
            else
                foreach (var roll in normalRolls)
                    AddProbability(initial, (0L, Math.Max(0, room - roll.Damage), roll.Boosted), roll.Weight);
        }
        else if (normalRolls is null)
            initial[(gauge.Value, 0, false)] = 1;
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
                AddProbability(initial, (projected.Remaining, projected.Broke ? hpRoomAfterBreak : 0, roll.Boosted), roll.Weight);
            }
        }

        // With action-count rules the normal has the same debit on every roll.
        // If it left Weak up, all EX packets are blocked. The single closing
        // event uses the number of recipients, never the number of hit groups.
        if (gauge.IsWarning && gauge.Decreases.All(r => r.Type is >= 16 and <= 18))
        {
            long left = initial.Keys.First().Gauge;
            if (left > 0)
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
                if (activation is { } boost && segment >= boost.AfterSegment)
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
        (ClientDamageBranch[] Branches, double Breaks, string EndIssue)? nonCritical = Forecast(false);
        var critical = nonCritical.HasValue ? Forecast(true) : null;
        if (nonCritical is not { } non || critical is not { } crit)
        {
            issue = failure;
            return false;
        }
        int criticalRate = targets[0].Hit.CriticalRate;
        var mixed = criticalRate <= 0 ? nonCritical : criticalRate >= divisor ? critical : Forecast(null);
        if (mixed is not { } actual)
        {
            issue = failure;
            return false;
        }

        for (int index = 0; index < targetCount; index++)
            results.Add(targets[index].Lane, Result(index));
        total = Result(totalIndex);
        weak = new ClientWeakSkillPrediction(gauge.Maximum, Result(reductionIndex), Result(remainingIndex),
            Math.Clamp(actual.Breaks, 0d, 1d), actual.EndIssue);
        return true;

        ClientDamagePrediction Result(int index)
            => new(non.Branches[index], crit.Branches[index], actual.Branches[index].Mean);

        (ClientDamageBranch[] Branches, double Breaks, string EndIssue)? Forecast(bool? criticalOnly)
        {
            bool bounds = criticalOnly.HasValue;
            int metrics = targetCount + 2;
            var before = Distributions(false);
            // While only an HP floor is active the gauge cannot change. If
            // every roll reaches the floor on the same packet, all the damage
            // on that lane equals the room minus the earlier OTHER lanes.
            if (!gauge.IsWarning && criticalAttack == null && FixedCrossing() is { } clipped)
                return (clipped, 0, "");
            ClientDamageBranch[]? FixedCrossing()
            {
                var lanes = new ClientDamageBranch[metrics + 1];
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
                        if (targetCount > 1)
                        {
                            // Only the next lane can receive the unspent remainder.
                            // Compute its expectation without enumerating any prefix
                            // which has already exhausted the shared HP budget.
                            double leftover = MeanRemainder(i, throughMin);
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
                    }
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
                    for (int i = 0; i <= last; i++)
                    {
                        var packet = before[i];
                        var next = new Dictionary<long, double>();
                        foreach (var (available, chance) in slack)
                            foreach (var roll in packet.Plain)
                            {
                                long left = available - (roll.Damage - packet.MinDamage);
                                if (left > 0) AddProbability(next, left, chance * roll.Weight);
                            }
                        slack = next;
                    }
                    return slack.Sum(s => s.Key * s.Value);
                }
            }

            var states = new Dictionary<(long Gauge, long HpRoom, bool Boosted), ForecastPath>();
            var origin = new ForecastPath(metrics, bounds);
            foreach (var entry in initial)
                AddState(states, entry.Key, origin, entry.Value, -1, 0, 0);

            var after = changesOnBreak ? Distributions(true) : before;
            var maximumRemaining = new long[packetCount + 1];
            for (int packet = packetCount - 1; packet >= 0; packet--)
                maximumRemaining[packet] = maximumRemaining[packet + 1] + after[packet].MaxDamage;

            (WeakRoll[] Plain, WeakRoll[] Boosted, long MinDamage, long MaxDamage)[] Distributions(bool broken)
            {
                var set = new (WeakRoll[], WeakRoll[], long, long)[packetCount];
                for (int index = 0; index < set.Length; index++)
                {
                    var packet = packets[index];
                    int segment = index / targetCount;
                    var correction = broken ? packet.After : packet.Before;
                    int? boost = activation is { } rush && segment >= rush.AfterSegment
                        ? rush.AttackAfterCriticalSister : criticalAttack;
                    bool? crit = criticalOnly;
                    if (!bounds && boost.HasValue && battle.SimulatedFirstCritical is int first && packet.Hit.CriticalRate < divisor)
                        crit = first < 1 || segment + 1 < first ? false : segment + 1 == first ? true : null;
                    var plain = WeakRolls(packet.Hit, correction, crit, boost, false);
                    var buffed = boost == null ? plain : WeakRolls(packet.Hit, correction, crit, boost, true);
                    set[index] = (plain, buffed, Math.Min(plain.Min(r => r.Damage), buffed.Min(r => r.Damage)),
                        Math.Max(plain.Max(r => r.Damage), buffed.Max(r => r.Damage)));
                }
                return set;
            }

            var expected = new double[metrics + 1];
            double breaks = 0;
            string endIssue = "";
            // 43F4CF..43F50B passes the whole skill amount and target count, then
            // exits. A break here can affect the next action, never this submission.
            Dictionary<(long Gauge, long HpRoom, bool Boosted), ForecastPath>? held = null;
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
                foreach (var group in states.Where(p => p.Key.Gauge > 0).GroupBy(p => p.Key.Boosted).ToArray())
                {
                    var decreases = new Dictionary<long, double>();
                    if (low.Reduction == high.Reduction) decreases[low.Reduction] = 1;
                    else
                    {
                        var totals = new Dictionary<(long Sum, bool Boosted), double> { [(0, group.Key)] = 1 };
                        foreach (var packet in before)
                        {
                            var combined = new Dictionary<(long Sum, bool Boosted), double>();
                            foreach (var (state, weight) in totals)
                                foreach (var roll in state.Boosted ? packet.Boosted : packet.Plain)
                                    AddProbability(combined, (state.Sum + roll.Damage, roll.Boosted), weight * roll.Weight);
                            totals = combined;
                        }
                        foreach (var (state, weight) in totals)
                        {
                            if (!Deduct(state.Sum, out var delta)) return null;
                            AddProbability(decreases, delta.Reduction, weight);
                        }
                    }
                    foreach (var (state, prefix) in group)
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
                            expected[reductionIndex] += probability * reduction;
                            AddState(held, (remaining, 0, false), prefix, probability, -1, 0, reduction);
                        }
                    }
                }
            }
            for (int packet = 0; packet < packetCount && states.Count > 0; packet++)
            {
                int lane = packet % targetCount;
                var next = new Dictionary<(long Gauge, long HpRoom, bool Boosted), ForecastPath>();
                var deltas = new Dictionary<long, long>();
                if (states.Keys.Any(state => state.Gauge > 0))
                {
                    foreach (long damage in before[packet].Plain.Concat(before[packet].Boosted).Select(r => r.Damage).Distinct())
                    {
                        if (!ClientWeakGauge.TryProjectEvent(gauge, caster, long.MaxValue, WeakGaugeAction.SkillDamage,
                                damage, 1, divisor, out var delta, out failure))
                            return null;
                        deltas.Add(damage, delta.Reduction);
                    }
                }
                foreach (var entry in states)
                {
                    var state = entry.Key;
                    ForecastPath prefix = entry.Value;
                    if (state is { Gauge: 0, HpRoom: 0 })
                    {
                        AddState(next, state, prefix, prefix.Weight, -1, 0, 0);
                        continue;
                    }

                    // 1403473 computes the hit, 1403675 checks Weak, then 140388B submits
                    // the same packet. Only later packets observe newly forced stun.
                    var distributions = state.Gauge > 0 ? before[packet] : after[packet];
                    foreach (var roll in state.Boosted ? distributions.Boosted : distributions.Plain)
                    {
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
                        {
                            room -= damage;
                            if (room > maximumRemaining[packet + 1])
                                room = long.MaxValue;
                        }
                        expected[lane] += probability * damage;
                        expected[reductionIndex] += probability * reduction;
                        AddState(next, (remaining, room, roll.Boosted), prefix, probability, lane, damage, reduction);
                    }
                }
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
                expected[reductionIndex] += prefix.Weight * ending.Reduction;
                expected[remainingIndex] += prefix.Weight * ending.Remaining;
                minimumGauge = Math.Min(minimumGauge, ending.Remaining);
                maximumGauge = Math.Max(maximumGauge, ending.Remaining);
                final.Merge(prefix, prefix.Weight, -1, 0, totalIndex, reductionIndex, ending.Reduction);
            }

            expected[totalIndex] = expected.Take(targetCount).Sum();
            var branches = new ClientDamageBranch[metrics + 1];
            for (int index = 0; index < metrics; index++)
                branches[index] = new ClientDamageBranch(final.Minimum?[index] ?? 0, final.Maximum?[index] ?? 0, expected[index]);
            branches[remainingIndex] = new ClientDamageBranch(minimumGauge, maximumGauge, expected[remainingIndex]);
            return (branches, breaks, endIssue);

            void AddState(Dictionary<(long Gauge, long HpRoom, bool Boosted), ForecastPath> destination, (long Gauge, long HpRoom, bool Boosted) state,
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
}
