using TSKDetail.Core;

namespace TSKDetail.Desktop;

internal sealed record PanelValues(int BaseAttack, int Attack, int Critical, float CriticalMultiplier, int? CtMinimum, int? CtMaximum, int? ExGain, int? Weight);
internal sealed record WeakGaugeForecast(long Value, long Maximum, ClientDamagePrediction Reduction,
    ClientDamagePrediction Remaining, double BreakProbability);

internal readonly record struct HitCounterForecast(ClientHitCounterProjection Reaction, double Chance);
internal readonly record struct CounterForecast(IReadOnlyList<HitCounterForecast> Hits,
    ClientBarrierCounterProjection? Barrier, double BarrierChance, string? Issue);

internal sealed record NormalHitPrediction(ClientDamagePrediction TargetHpDamage, ClientDamagePrediction TargetRecordedDamage,
    double ExpectedTargetHpHealing, double ExpectedAttackerHpDamage, bool BlockedByBarrier,
    bool BlockedByWeakGauge, WeakGaugeForecast? WeakGauge, string WeakGaugeIssue, CounterForecast Counter);

internal sealed record NormalDamageView(ClientDamagePrediction Incoming, NormalHitPrediction? Outcome, string OutcomeIssue)
{
    internal ClientDamagePrediction DisplayedDamage(bool score)
        => Outcome is null ? Incoming : score ? Outcome.TargetRecordedDamage : Outcome.TargetHpDamage;
}

internal static class BattlePresentation
{
    internal static PanelValues? Panel(BattleSnapshot battle, ActorSnapshot actor, out string issue, int additionalAttackEffectRate = 0)
    {
        if (!ClientAttackStats.TryRead(battle, actor, true, out var stats, out issue)) return null;
        bool hasUnlistedEffect = actor.ActiveEffects.Any(effect => !EffectCatalog.Names.ContainsKey(effect.Type));
        int fraction = battle.Calculation.CorrectionDivisor;
        int attack = stats.Attack(actor, EffectCatalog.Names, additionalAttackEffectRate);
        int critical = stats.Critical(actor, EffectCatalog.Names);
        float criticalMultiplier = ClientStatFormula.CalculateCriticalMultiplier(actor, EffectCatalog.Names, 0, battle.PlayerTeam.Rush, fraction);
        int? arrivals = battle.Command.ArrivalLanes is { } lanes && lanes.Contains(actor.Lane) ? lanes.Count : null;
        var ct = ClientStatFormula.CalculateActionCtRange(actor, fraction, stats.CtAdjustment, stats.CtLimit,
            actor.IsNoteTutorial, battle.PlayerTeam, arrivals);
        int? exGain = ClientAdditionalStats.CalculateEffectiveExGain(actor, fraction);
        int? weight = actor.ObservedPanel?.Weight ?? ClientAdditionalStats.CalculateWeight(actor, fraction, battle.PlayerTeam.RaceMembers, out _);
        if (hasUnlistedEffect) issue = "含未收录效果（面板按已知效果计算）";
        return new PanelValues(stats.BaseAttack, attack, critical, criticalMultiplier, ct?.Minimum, ct?.Maximum, exGain, weight);
    }

    internal static NormalDamageView? Normal(BattleSnapshot battle, ActorSnapshot actor, ActorSnapshot target, PanelValues? panel, out string issue)
    {
        issue = "";
        if (battle.IsTutorialPlay) { issue = "教学战斗使用独立伤害规则"; return null; }
        if (BattleRuleChange.Issue(battle, actor, target, null, false) is { } changed) { issue = changed; return null; }
        if (panel is null) { issue = "当前有效面板尚未完整取得"; return null; }
        if (!ClientDamageCorrections.TryPrepare(battle, actor, target, 1, true, EffectCatalog.Names, out var corrections,
                out issue, unisonMembers: ClientDamageCorrections.CommandMembers(battle, actor))) return null;
        if (!ClientSisterTriggers.TryProjectNormalCriticalBuffs(battle, panel.Critical, out var criticalBuffs, out _, out issue))
            return null;
        if (actor.ActiveEffects.Any(effect => effect.Type == 502)) { issue = "恐慌状态的行动尚待核对"; return null; }
        int? compatibility = ClientAttributeFormula.ResolveCompatibility(battle, actor, target, true);
        if (!compatibility.HasValue) { issue = "当前目标的属性相性尚未取得"; return null; }
        int currentRush = battle.PlayerTeam.Rush;
        if (!ClientAttributeFormula.TryCalculateAttributeMultiplier(battle, actor, true, compatibility.Value, currentRush,
                out float attribute, out issue))
            return null;
        int fraction = battle.Calculation.CorrectionDivisor;
        float rush = ClientAttributeFormula.CalculateRushMultiplier(battle.Calculation, actor, currentRush, currentRush);
        var input = new ClientDamageInput(panel.Attack, panel.Critical, fraction, attribute, panel.CriticalMultiplier, 1f, rush, corrections.DownMultiplier);
        int attackOnCritical = panel.Attack;
        if (criticalBuffs.Count > 0)
        {
            int rate = criticalBuffs.Sum(effect => effect.SkillEffectValue);
            PanelValues? atCriticalHit = Panel(battle, actor, out issue, rate);
            if (atCriticalHit is null) return null;
            attackOnCritical = atCriticalHit.Attack;
        }
        return PredictNormalHit(battle, actor, target, input, attackOnCritical, corrections);
    }

    private static NormalDamageView PredictNormalHit(BattleSnapshot battle, ActorSnapshot actor, ActorSnapshot target,
        ClientDamageInput input, int attackOnCritical, ClientDamageCorrections corrections)
    {
        const int lastRoll = ClientDamageFormula.MaxFluctuationRoll;
        const int rollCount = lastRoll + 1;
        string outcomeIssue = "", weakGaugeIssue = "";
        var criticalInput = new ClientDamageInput(attackOnCritical, input.CriticalRate, input.BattleRateFraction,
            input.AttributeMultiplier, input.CriticalMultiplier, input.ActionMultiplier, input.RushMultiplier, input.DownMultiplier);
        var nonCritical = PredictBranch(input, false);
        var critical = PredictBranch(criticalInput, true);
        double criticalProbability = Math.Clamp(input.CriticalRate, 0, input.BattleRateFraction) / (double)input.BattleRateFraction;
        var incoming = Combine(nonCritical.Incoming, critical.Incoming);
        WeakGaugeForecast? weakGauge = null;
        if (battle.EnemyTeam.WeakGauge is { } gauge && nonCritical.WeakReduction is { } weakNonCritical
            && critical.WeakReduction is { } weakCritical)
        {
            weakGauge = new WeakGaugeForecast(gauge.Value, gauge.Maximum, Combine(weakNonCritical, weakCritical),
                Combine(Remaining(gauge.Value, weakNonCritical), Remaining(gauge.Value, weakCritical)),
                Expected(nonCritical.BreakChance, critical.BreakChance));
        }
        var hitCounters = nonCritical.Counter.Hits.Concat(critical.Counter.Hits)
            .GroupBy(hit => hit.Reaction.MarkerType).OrderBy(group => group.Key)
            .Select(group => new HitCounterForecast(group.First().Reaction,
                Expected(nonCritical.Counter.Hits.FirstOrDefault(hit => hit.Reaction.MarkerType == group.Key).Chance,
                    critical.Counter.Hits.FirstOrDefault(hit => hit.Reaction.MarkerType == group.Key).Chance))).ToArray();
        var counter = new CounterForecast(hitCounters,
            nonCritical.Counter.Barrier ?? critical.Counter.Barrier,
            Expected(nonCritical.Counter.BarrierChance, critical.Counter.BarrierChance),
            (criticalProbability < 1 ? nonCritical.Counter.Issue : null) ??
            (criticalProbability > 0 ? critical.Counter.Issue : null));
        NormalHitPrediction? hit = outcomeIssue.Length == 0
            ? new NormalHitPrediction(Combine(nonCritical.HpDamage, critical.HpDamage),
                Combine(nonCritical.RecordedDamage, critical.RecordedDamage),
                Expected(nonCritical.Healing, critical.Healing), Expected(nonCritical.Reflection, critical.Reflection),
                nonCritical.Barrier || critical.Barrier, nonCritical.WeakBlocked || critical.WeakBlocked, weakGauge, weakGaugeIssue, counter)
            : null;
        return new NormalDamageView(incoming, hit, outcomeIssue);

        (ClientDamageBranch Incoming, ClientDamageBranch HpDamage, ClientDamageBranch RecordedDamage,
            double Healing, double Reflection, bool Barrier, bool WeakBlocked,
            ClientDamageBranch? WeakReduction, double BreakChance, CounterForecast Counter) PredictBranch(ClientDamageInput branchInput, bool isCritical)
        {
            long minIncoming = long.MaxValue, maxIncoming = long.MinValue;
            long minHpDamage = long.MaxValue, maxHpDamage = long.MinValue;
            long minRecorded = long.MaxValue, maxRecorded = long.MinValue;
            double incomingSum = 0, hpDamageSum = 0, recordedSum = 0, healingSum = 0, reflectionSum = 0;
            long minWeak = long.MaxValue, maxWeak = long.MinValue;
            double weakSum = 0;
            int weakRolls = 0, breaks = 0, barrierCounterRolls = 0;
            var hitCounters = new List<(ClientHitCounterProjection Reaction, int Rolls)>();
            ClientBarrierCounterProjection? barrierCounter = null;
            string? counterIssue = null;
            bool blockedByBarrier = false, blockedByWeakGauge = false;
            long? lastDamage = null;
            ClientHitOutcome outcome = default;
            for (int roll = 0; roll <= lastRoll; roll++)
            {
                long incomingDamage = corrections.Apply(ClientDamageFormula.CalculateRawHit(branchInput, roll, isCritical), isCritical);
                minIncoming = Math.Min(minIncoming, incomingDamage);
                maxIncoming = Math.Max(maxIncoming, incomingDamage);
                incomingSum += incomingDamage;

                if (outcomeIssue.Length != 0) continue;
                if (incomingDamage != lastDamage)
                {
                    if (!ClientHitOutcome.TryResolveNormalHit(battle, actor, target, incomingDamage, true, out outcome, out outcomeIssue))
                        continue;
                    lastDamage = incomingDamage;
                }
                minHpDamage = Math.Min(minHpDamage, outcome.TargetHpDamage);
                maxHpDamage = Math.Max(maxHpDamage, outcome.TargetHpDamage);
                hpDamageSum += outcome.TargetHpDamage;
                minRecorded = Math.Min(minRecorded, outcome.TargetRecordedDamage);
                maxRecorded = Math.Max(maxRecorded, outcome.TargetRecordedDamage);
                recordedSum += outcome.TargetRecordedDamage;
                healingSum += outcome.TargetHpHealing;
                reflectionSum += outcome.AttackerHpDamage;
                blockedByBarrier |= outcome.BlockedByTargetBarrier;
                blockedByWeakGauge |= outcome.BlockedByTargetWeakGauge;
                foreach (ClientHitCounterProjection hitReaction in outcome.TargetCounters)
                {
                    int index = hitCounters.FindIndex(hit => hit.Reaction.MarkerType == hitReaction.MarkerType);
                    if (index < 0) hitCounters.Add((hitReaction, 1));
                    else hitCounters[index] = (hitReaction, hitCounters[index].Rolls + 1);
                }
                if (outcome.TargetBarrierCounter is { } barrierReaction)
                {
                    barrierCounter = barrierReaction;
                    barrierCounterRolls++;
                }
                if (outcome.CounterIssue.Length != 0) counterIssue = outcome.CounterIssue;
                if (outcome.WeakGaugeIssue.Length != 0) weakGaugeIssue = outcome.WeakGaugeIssue;
                if (outcome.TargetWeakGauge is { } weak)
                {
                    minWeak = Math.Min(minWeak, weak.Reduction);
                    maxWeak = Math.Max(maxWeak, weak.Reduction);
                    weakSum += weak.Reduction;
                    weakRolls++;
                    if (weak.Broke) breaks++;
                }
            }
            return (new ClientDamageBranch(minIncoming, maxIncoming, incomingSum / rollCount),
                new ClientDamageBranch(minHpDamage, maxHpDamage, hpDamageSum / rollCount),
                new ClientDamageBranch(minRecorded, maxRecorded, recordedSum / rollCount),
                healingSum / rollCount, reflectionSum / rollCount, blockedByBarrier, blockedByWeakGauge,
                weakRolls == rollCount ? new ClientDamageBranch(minWeak, maxWeak, weakSum / rollCount) : null,
                breaks / (double)rollCount, new CounterForecast(hitCounters.Select(hit => new HitCounterForecast(hit.Reaction, hit.Rolls / (double)rollCount)).ToArray(),
                    barrierCounter, barrierCounterRolls / (double)rollCount, counterIssue));
        }

        static ClientDamageBranch Remaining(long initial, ClientDamageBranch reduction)
            => new(initial - reduction.Maximum, initial - reduction.Minimum, initial - reduction.Mean);

        ClientDamagePrediction Combine(ClientDamageBranch nonCriticalBranch, ClientDamageBranch criticalBranch)
            => new(nonCriticalBranch, criticalBranch, Expected(nonCriticalBranch.Mean, criticalBranch.Mean));

        double Expected(double nonCriticalMean, double criticalMean)
            => nonCriticalMean * (1d - criticalProbability) + criticalMean * criticalProbability;
    }
}

