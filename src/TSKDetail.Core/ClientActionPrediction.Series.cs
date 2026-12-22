namespace TSKDetail.Core;

public sealed partial class ClientActionPrediction
{
    private static bool TryGetDamageSeries(SkillEffectDefinition effect, int beforeRush, int divisor,
        ActorSnapshot attacker, int executionSlot, TeamSnapshot attackingTeam, int spentEx, out ClientSkillHitSeries series)
    {
        if (effect.Type is 119 or 122)
            return ClientVariableDamageFormula.TryCalculateCountParameters(effect, divisor, attacker, executionSlot, out series);
        if (effect.Type is 107 or 109 or 117 or 118 or 120)
            return ClientVariableDamageFormula.TryCalculateParameters(effect, divisor, beforeRush, spentEx, out series, out _, out _);
        if (effect.Type is 108 or 113 or 114 or 121)
            return ClientResourceDamageFormula.TryGetAttackParameters(effect, attackingTeam, divisor, out series, out _);
        if (effect.Type == 102)
            return ClientSpecialDamageFormula.TryGetHpDrainAttackParameters(effect, divisor, out series, out _, out _);
        if (effect.Type is 103 or 104 or 105 or 106)
        {
            bool resolved = ClientSpecialDamageFormula.TryGetHpRateAttackParameters(effect, divisor, out float multiplier, out _);
            series = resolved ? new ClientSkillHitSeries(1, multiplier) : default;
            return resolved;
        }
        int extraMultiHits = attacker.IsMochi ? attacker.MochiCount : 0;
        return ClientDamageFormula.TryCalculateSkillHitSeries(effect, beforeRush, divisor, extraMultiHits, out series);
    }

    private static ClientDamagePrediction PredictHpRatePacket(
        int damageEffectType, float multiplier, TeamSnapshot defendingTeam, bool enemyHpIsFixed,
        ClientDamageInput? normal, ClientDamageCorrections? normalCorrections, long lockedNormalHpDamage)
    {
        bool usesMaximumHp = damageEffectType is 103 or 106;
        if (usesMaximumHp || enemyHpIsFixed || normal is null)
        {
            long hp = usesMaximumHp ? defendingTeam.MaxHp : defendingTeam.Hp - (enemyHpIsFixed ? 0 : lockedNormalHpDamage);
            return FixedDamage(DamageAtHp(hp));
        }
        ClientDamageInput input = normal.Value;

        // The normal attack has committed its HP damage before this EX effect.
        // The HP-rate callbacks stage each recipient. 13BFF61 applies the whole effect afterward.
        var normalRollInput = new ClientDamageInput(input.EffectiveAttack, input.CriticalRate, input.BattleRateFraction,
            input.AttributeMultiplier, input.CriticalMultiplier, input.ActionMultiplier, input.RushMultiplier,
            normalCorrections?.DownMultiplier ?? input.DownMultiplier);
        double normalCriticalProbability =
            Math.Clamp(input.CriticalRate, 0, input.BattleRateFraction) / (double)input.BattleRateFraction;

        ClientDamageBranch packetBranch;
        if (normalCriticalProbability == 0)
            packetBranch = CalculateAfterNormal(false);
        else if (normalCriticalProbability == 1)
            packetBranch = CalculateAfterNormal(true);
        else
        {
            ClientDamageBranch afterNonCritical = CalculateAfterNormal(false);
            ClientDamageBranch afterCritical = CalculateAfterNormal(true);
            packetBranch = new ClientDamageBranch(
                Math.Min(afterNonCritical.Minimum, afterCritical.Minimum),
                Math.Max(afterNonCritical.Maximum, afterCritical.Maximum),
                afterNonCritical.Mean * (1d - normalCriticalProbability) + afterCritical.Mean * normalCriticalProbability);
        }

        return new ClientDamagePrediction(packetBranch, packetBranch, packetBranch.Mean);

        ClientDamageBranch CalculateAfterNormal(bool normalWasCritical)
        {
            long minimum = long.MaxValue;
            long maximum = long.MinValue;
            double sum = 0;
            for (int roll = 0; roll <= ClientDamageFormula.MaxFluctuationRoll; roll++)
            {
                long rawNormal = ClientDamageFormula.CalculateRawHit(normalRollInput, roll, normalWasCritical);
                long normalDamage = normalCorrections?.Apply(rawNormal, normalWasCritical) ?? rawNormal;
                long packet = DamageAtHp(defendingTeam.Hp - normalDamage);
                minimum = Math.Min(minimum, packet);
                maximum = Math.Max(maximum, packet);
                sum += packet;
            }
            return new ClientDamageBranch(minimum, maximum, sum / (ClientDamageFormula.MaxFluctuationRoll + 1));
        }

        long DamageAtHp(long hp) => ClientSpecialDamageFormula.CalculateHpRatePacket(hp, multiplier);
    }

    private static ClientDamagePrediction FixedDamage(long damage)
    {
        var branch = new ClientDamageBranch(damage, damage, damage);
        return new ClientDamagePrediction(branch, branch, damage);
    }

    private static ActorSnapshot ProjectAttackActor(ActorSnapshot actor, IReadOnlyList<EffectSnapshot> effects,
        TenkeiSnapshot? tenkei, int noteStatus, AttributeSnapshot? attribute = null)
    {
        var projected = actor.WithActiveEffects(effects, attribute ?? actor.AttributeState);
        projected.TenkeiState = tenkei;
        projected.NoteStatus = noteStatus;
        return projected;
    }

    private static ClientDamageInput? BuildHit(
        BattleSnapshot battle,
        ActorSnapshot actor,
        IReadOnlyDictionary<int, string> effectTypeNames,
        ClientAttackStats stats,
        int compatibility,
        int beforeRush,
        int currentRush,
        int? brandLevel,
        float actionMultiplier,
        out string issue,
        int criticalDamageRate = 0,
        int additionalAttackEffectRate = 0,
        int additionalCriticalRate = 0)
    {
        CalculationParameters calculation = battle.Calculation;
        int fraction = calculation.CorrectionDivisor;
        int? majestyCount = actor.MajestyCount + (currentRush - battle.PlayerTeam.Rush);
        if (!ClientAttributeFormula.TryCalculateAttributeMultiplier(battle, actor, true,
            compatibility, beforeRush, majestyCount, brandLevel, out float attribute, out issue))
            return null;

        float rushMultiplier = ClientAttributeFormula.CalculateRushMultiplier(calculation, actor, beforeRush, currentRush);
        int attack = stats.Attack(actor, effectTypeNames, additionalAttackEffectRate);
        int critical = stats.Critical(actor, effectTypeNames, additionalCriticalRate);
        float criticalMultiplier = ClientStatFormula.CalculateCriticalMultiplier(actor, effectTypeNames, criticalDamageRate, beforeRush, fraction);
        return new ClientDamageInput(attack, critical, fraction, attribute, criticalMultiplier, actionMultiplier, rushMultiplier, 1f);
    }

    private static ClientDamageCorrections? ResolveCorrections(
        BattleSnapshot battle, ActorSnapshot actor, ActorSnapshot target, int attackKind,
        IReadOnlyDictionary<int, string> effectTypeNames, out string issue, bool applyDamageFloor = false,
        TeamSnapshot? defendingTeamAtHit = null, int additionalStunRate = 0, int targetCount = 1)
    {
        issue = "";
        if (!applyDamageFloor && target.StunWt == 0 && target.ActiveEffects.Count == 0
            && (defendingTeamAtHit ?? battle.EnemyTeam).HasFlameWorld == false && battle.FieldEffects?.Count == 0)
            return null;
        return ClientDamageCorrections.TryPrepare(battle, actor, target, attackKind, true, effectTypeNames,
            out ClientDamageCorrections corrections, out issue, defendingTeamAtHit, additionalStunRate, targetCount) ? corrections : null;
    }

    private static ClientDamagePrediction PredictHit(ClientDamageInput input, ClientDamageCorrections? corrections,
        ActorSnapshot? blockingAuraTarget = null)
    {
        if (blockingAuraTarget is null)
            return corrections?.PredictHit(input) ?? ClientDamageFormula.PredictUnmodifiedHit(input);

        ClientDamageBranch nonCritical = ApplyBlockingAuras(false);
        ClientDamageBranch critical = ApplyBlockingAuras(true);
        double probability = Math.Clamp(input.CriticalRate, 0, input.BattleRateFraction) / (double)input.BattleRateFraction;
        return new ClientDamagePrediction(nonCritical, critical,
            nonCritical.Mean * (1d - probability) + critical.Mean * probability);

        ClientDamageBranch ApplyBlockingAuras(bool criticalRoll)
        {
            long minimum = long.MaxValue;
            long maximum = 0;
            double mean = 0;
            foreach ((long packet, double weight) in EnumerateDamageRolls(input, corrections, criticalRoll))
            {
                long damage = ClientHitOutcome.ApplyDamageBlockingAuras(blockingAuraTarget, packet);
                minimum = Math.Min(minimum, damage);
                maximum = Math.Max(maximum, damage);
                mean += damage * weight;
            }
            return new ClientDamageBranch(minimum, maximum, mean);
        }
    }

    private static (ClientDamagePrediction Damage, ClientDamagePrediction Reflection, ClientDamagePrediction Hp)? PredictSeries(
        BattleSnapshot battle, ActorSnapshot actor, ClientDamageInput first, int compatibility,
        int enemyRushBaseline, int initialRush, int firstRush, int hitCount, bool gainsRush, int rushStep, int? brandLevel,
        ClientDamageCorrections? corrections, IReadOnlyList<EnemyRushReduction> rushCuts, out string issue,
        (int Attack, double TriggeredProbability)? readyCritical, ActorSnapshot? blockingAuraTarget = null,
        ClientRushSisterActivation? afterRushActivation = null, IReadOnlyList<EffectSnapshot>? reactions = null,
        bool heal = false, IReadOnlyDictionary<float, double>? actionRates = null, bool criticalRush = false,
        int criticalStride = 1, long availableShield = 0, int reflectionsPerGroup = 0, int earlierTargets = 0)
    {
        issue = "";
        if (hitCount == 0)
            return (default, default, default);
        ClientDamagePrediction reflected = default, hp = default;
        bool maySkipRush = false;
        double triggeredProbability = readyCritical?.TriggeredProbability ?? 0d;
        int packet = 0;
        double criticalProbability = Math.Clamp(first.CriticalRate, 0, first.BattleRateFraction) / (double)first.BattleRateFraction;
        double groupMiss = Math.Pow(1 - criticalProbability, criticalStride);
        if (criticalRush && hitCount > 1 && gainsRush)
        {
            if (afterRushActivation != null)
            {
                issue = "暴击限定 RUSH 将改变首次越线的 Sister 时点";
                return null;
            }
            var gated = PredictCriticalRush(battle, actor, first, compatibility, enemyRushBaseline, initialRush, firstRush,
                hitCount, rushStep, brandLevel, corrections, rushCuts, criticalProbability, out issue);
            return gated.HasValue ? (gated.Value, default, gated.Value) : null;
        }
        ClientDamagePrediction firstDamage = PredictPacket(first, firstRush, 0);
        ClientDamagePrediction total = firstDamage;
        if (hitCount == 1 && !afterRushActivation.HasValue)
            return (total, reflected, hp);

        CalculationParameters calculation = battle.Calculation;
        bool hasMajesty = compatibility == 1 && actor.ActiveEffects.Any(effect => effect.Type == 30020);
        for (int index = 1; index < hitCount; index++)
        {
            if (!gainsRush)
            {
                total = AddDamage(total, reactions == null && readyCritical is null && corrections?.ChangesWithIndex != true ? firstDamage : PredictPacket(first, firstRush, index));
                continue;
            }
            // The skill's RUSH-dependent attribute terms keep their initial count.
            // Majesty and OverRush use the count advanced by each completed segment.
            int currentRush = firstRush + index * rushStep;
            float attribute = first.AttributeMultiplier;
            int? majestyCount = actor.MajestyCount + (currentRush - battle.PlayerTeam.Rush);
            if (hasMajesty && !ClientAttributeFormula.TryCalculateAttributeMultiplier(battle, actor, true,
                compatibility, initialRush, majestyCount, brandLevel, out attribute, out issue))
                return null;

            float rushMultiplier = ClientAttributeFormula.CalculateRushMultiplier(calculation, actor, currentRush, currentRush);
            (int attack, float criticalMultiplier) = afterRushActivation is { } boost && index >= boost.AfterSegment
                ? (boost.Attack, boost.CriticalMultiplier) : (first.EffectiveAttack, first.CriticalMultiplier);
            var input = new ClientDamageInput(attack, first.CriticalRate, first.BattleRateFraction,
                attribute, criticalMultiplier, first.ActionMultiplier, rushMultiplier, first.DownMultiplier);
            total = AddDamage(total, PredictPacket(input, currentRush, index,
                afterRushActivation is { } activation && index >= activation.AfterSegment ? activation.AttackAfterCriticalSister : null));
        }
        if (maySkipRush)
        {
            issue = reactions != null ? "部分 EX 伤害包可能不增加 RUSH，后续反伤尚待结算"
                : "部分 EX 伤害包可能不增加 RUSH，Sister 段间触发尚待结算";
            return null;
        }
        return (total, reflected, hp);

        ClientDamagePrediction PredictPacket(ClientDamageInput input, int currentRush, int segment, int? combinedAttack = null)
        {
            ClientDamageCorrections? atHit = ApplyEnemyRushReductions(corrections?.AtPacket(currentRush, segment), rushCuts,
                enemyRushBaseline, initialRush, currentRush, rushStep, input.BattleRateFraction);
            if (reactions != null)
            {
                long shield = availableShield - segment * reflectionsPerGroup;
                var packetValue = ReactionPacket(input, atHit, reactions, heal, shield);
                if (actionRates != null)
                {
                    double mass = 0;
                    foreach (var (action, weight) in actionRates)
                    {
                        var adjusted = new ClientDamageInput(input.EffectiveAttack, input.CriticalRate, input.BattleRateFraction,
                            input.AttributeMultiplier, input.CriticalMultiplier, action, input.RushMultiplier, input.DownMultiplier);
                        var next = ReactionPacket(adjusted, atHit, reactions, heal, shield);
                        mass += weight;
                        double p = weight / mass;
                        packetValue = p == 1 ? next : (Mix(packetValue.Damage, next.Damage, p),
                            Mix(packetValue.Hp, next.Hp, p), Mix(packetValue.Returned, next.Returned, p));
                    }
                }
                if (readyCritical is { } grant)
                {
                    var boostedHit = new ClientDamageInput(combinedAttack ?? grant.Attack, input.CriticalRate, input.BattleRateFraction,
                        input.AttributeMultiplier, input.CriticalMultiplier, input.ActionMultiplier, input.RushMultiplier, input.DownMultiplier);
                    var boostedPacket = ReactionPacket(boostedHit, atHit, reactions, heal, shield);
                    ClientDamagePrediction WithGrant(ClientDamagePrediction plain, ClientDamagePrediction raised, int earlier = 0)
                    {
                        var noCrit = grant.TriggeredProbability == 0 ? plain.NonCritical :
                            MixDamageBranches(plain.NonCritical, raised.NonCritical, grant.TriggeredProbability);
                        double untriggered = (1 - triggeredProbability) * Math.Pow(1 - criticalProbability, earlier);
                        double expected = (1 - criticalProbability) * (untriggered * plain.NonCritical.Mean
                            + (1 - untriggered) * raised.NonCritical.Mean) + criticalProbability * raised.Critical.Mean;
                        if (battle.SimulatedFirstCritical is int firstIndex && criticalProbability < 1)
                            expected = segment + 1 == firstIndex ? raised.Critical.Mean
                                : firstIndex > 0 && segment + 1 > firstIndex ? raised.Expected : plain.NonCritical.Mean;
                        return new(noCrit, raised.Critical, expected);
                    }
                    packetValue = (WithGrant(packetValue.Damage, boostedPacket.Damage), WithGrant(packetValue.Hp, boostedPacket.Hp, earlierTargets),
                        WithGrant(packetValue.Returned, boostedPacket.Returned, earlierTargets));
                    triggeredProbability = 1 - (1 - triggeredProbability) * groupMiss;
                }
                reflected = AddDamage(reflected, packetValue.Returned);
                hp = AddDamage(hp, packetValue.Hp);
                if (segment < hitCount - 1 && packetValue.Damage.Reachable(input.CriticalRate, input.BattleRateFraction).Minimum <= 0)
                    maySkipRush = true;
                return packetValue.Damage;
            }
            ClientDamagePrediction original = PredictHit(input, atHit, blockingAuraTarget);
            if (afterRushActivation.HasValue)
                maySkipRush |= input.CriticalRate < input.BattleRateFraction && original.NonCritical.Minimum <= 0
                    || input.CriticalRate > 0 && original.Critical.Minimum <= 0;
            if (readyCritical is not { } sister)
                return original;
            var boostedInput = new ClientDamageInput(combinedAttack ?? sister.Attack, input.CriticalRate, input.BattleRateFraction,
                input.AttributeMultiplier, input.CriticalMultiplier, input.ActionMultiplier, input.RushMultiplier, input.DownMultiplier);
            ClientDamagePrediction boosted = PredictHit(boostedInput, atHit, blockingAuraTarget);
            if (battle.SimulatedFirstCritical is int first && criticalProbability < 1)
            {
                // A multi-target group is one selectable scenario: all recipients critical
                // on the chosen group, no earlier critical, natural rolls thereafter.
                packet++;
                // NonCritical and Critical remain the two all-roll reference columns.
                double chosen = packet == first ? boosted.Critical.Mean :
                    first > 0 && packet > first ? boosted.Expected : original.NonCritical.Mean;
                return new ClientDamagePrediction(original.NonCritical, boosted.Critical, chosen);
            }
            // Any critical hit is already boosted. A noncritical packet uses the buff only if an earlier packet activated it.
            double expected = (1d - criticalProbability) * (original.NonCritical.Mean * (1d - triggeredProbability)
                + boosted.NonCritical.Mean * triggeredProbability) + boosted.Critical.Mean * criticalProbability;
            triggeredProbability = 1 - (1 - triggeredProbability) * groupMiss;
            ClientDamageBranch nonCritical = sister.TriggeredProbability == 0d ? original.NonCritical
                : MixDamageBranches(original.NonCritical, boosted.NonCritical, sister.TriggeredProbability);
            return new ClientDamagePrediction(nonCritical, boosted.Critical, expected);
        }
    }

    private static ClientDamagePrediction AddDamage(ClientDamagePrediction first, ClientDamagePrediction next)
        => new(AddBranches(first.NonCritical, next.NonCritical), AddBranches(first.Critical, next.Critical),
            first.Expected + next.Expected);

    private static ClientDamageBranch AddBranches(ClientDamageBranch first, ClientDamageBranch next)
        => new(first.Minimum + next.Minimum, first.Maximum + next.Maximum, first.Mean + next.Mean);

    private static long MaximumReachableDamage(ClientDamagePrediction prediction, int critical, int fraction)
    {
        if (critical <= 0)
            return prediction.NonCritical.Maximum;
        if (critical >= fraction)
            return prediction.Critical.Maximum;
        return Math.Max(prediction.NonCritical.Maximum, prediction.Critical.Maximum);
    }

    private static ClientActionPrediction MixSisterPredictions(ClientActionPrediction inactive,
        ClientActionPrediction active, double probability)
    {
        if (!inactive.SkillHasDamageEffect)
            return inactive;

        ClientBeforeExSisterAlternative[] alternatives = Alternatives(inactive, 1 - probability)
            .Concat(Alternatives(active, probability)).ToArray();
        return MixActionPredictions(inactive, active, probability, alternatives);

        static IEnumerable<ClientBeforeExSisterAlternative> Alternatives(ClientActionPrediction branch, double weight)
        {
            if (branch.BeforeExSisterAlternatives.Count == 0)
                return new[] { new ClientBeforeExSisterAlternative(branch.BeforeExSisterName, weight, branch.AttackAtExHit,
                    branch.CriticalMultiplierAtExHit, branch.SkillMultiplierAtHit, branch.SkillHitCount, branch.AttackAfterCriticalSister,
                    branch.RushSisterActivation) };
            return branch.BeforeExSisterAlternatives.Select(option => new ClientBeforeExSisterAlternative(
                option.SisterName, option.Probability * weight, option.AttackAtExHit, option.CriticalMultiplierAtExHit,
                option.SkillMultiplierAtHit, option.SkillHitCount, option.AttackAfterCriticalSister, option.RushSisterActivation));
        }
    }

    private static ClientActionPrediction MixActionPredictions(ClientActionPrediction first,
        ClientActionPrediction second, double probability, IReadOnlyList<ClientBeforeExSisterAlternative>? alternatives = null)
    {
        var targets = new Dictionary<int, ClientDamagePrediction>();
        foreach (int lane in first.SkillTargets.Keys.Union(second.SkillTargets.Keys))
            targets.Add(lane, Mix(first.SkillTargets.GetValueOrDefault(lane), second.SkillTargets.GetValueOrDefault(lane), probability));
        ClientWeakSkillPrediction? weak = first.WeakGauge is { } firstWeak && second.WeakGauge is { } secondWeak
            ? MixWeakPredictions(firstWeak, secondWeak, probability) : null;
        return new ClientActionPrediction(first.Skill, Mix(first.Normal, second.Normal, probability), targets,
            Mix(first.SkillTotal, second.SkillTotal, probability),
            first.AttackAtExHit, first.CriticalMultiplierAtExHit, first.SkillMultiplierAtHit,
            Math.Max(first.SkillHitCount, second.SkillHitCount), first.SkillMultiplierAtBonusRush, first.SkillDamageType,
            first.HasNormalPrediction, first.AttackAfterCriticalSister, weak, first.BeforeExSisterName, alternatives, first.SelfHpDamage)
        {
            FirstSkillRush = first.FirstSkillRush, RushStep = first.RushStep, NeedsCriticalRush = first.NeedsCriticalRush,
            SkillCriticalRate = first.SkillCriticalRate == second.SkillCriticalRate ? first.SkillCriticalRate : null,
            ReflectionHits = first.ReflectionHits, HitOutcomeIssue = first.HitOutcomeIssue.Length > 0 ? first.HitOutcomeIssue : second.HitOutcomeIssue,
            SkillHitOutcome = first.SkillHitOutcome is { } firstOutcome && second.SkillHitOutcome is { } secondOutcome
                ? new ClientExHitOutcomePrediction(Mix(firstOutcome.TargetHpLoss, secondOutcome.TargetHpLoss, probability),
                    Mix(firstOutcome.AttackerHpLoss, secondOutcome.AttackerHpLoss, probability))
                : null
        };
    }

    private static ClientWeakSkillPrediction MixWeakPredictions(ClientWeakSkillPrediction ordinary,
        ClientWeakSkillPrediction alternate, double probability)
        => new(ordinary.Maximum, Mix(ordinary.Reduction, alternate.Reduction, probability),
            Mix(ordinary.Remaining, alternate.Remaining, probability),
            ordinary.BreakProbability * (1 - probability) + alternate.BreakProbability * probability,
            ordinary.BreakEffectIssue.Length == 0 ? alternate.BreakEffectIssue : ordinary.BreakEffectIssue);

    private static ClientDamagePrediction Mix(ClientDamagePrediction ordinary, ClientDamagePrediction bonus, double probability)
        => new(MixDamageBranches(ordinary.NonCritical, bonus.NonCritical, probability),
            MixDamageBranches(ordinary.Critical, bonus.Critical, probability),
            ordinary.Expected + (bonus.Expected - ordinary.Expected) * probability);

    private static ClientDamageBranch MixDamageBranches(ClientDamageBranch first, ClientDamageBranch second, double probability)
        => new(Math.Min(first.Minimum, second.Minimum), Math.Max(first.Maximum, second.Maximum),
            first.Mean + (second.Mean - first.Mean) * probability);
}
