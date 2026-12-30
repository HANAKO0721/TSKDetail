namespace TSKDetail.Core;

public sealed partial class ClientActionPrediction
{
    internal enum RushRule { Always, Never, Critical, Unknown }

    internal static RushRule RushRequirement(BattleSnapshot battle, ActorSnapshot actor, ActorSnapshot defender)
    {
        var result = RushRule.Always;
        foreach (var effect in defender.ActiveEffects)
        {
            switch (effect.Type)
            {
                case 924:
                    if (effect.Values.Length < 5) return RushRule.Unknown;
                    bool? allowed = ClientFieldEffects.MatchesRaceOrMainAttribute(battle, actor, true, effect.Values[0],
                        effect.Values[1], effect.Values[4] != 0);
                    if (allowed == null) return RushRule.Unknown;
                    if (!allowed.Value) return RushRule.Never;
                    break;
                case 930:
                    if (effect.Values.Length == 0) return RushRule.Unknown;
                    if (!Enumerable.Range(1, 3).Any(i => ClientFieldEffects.HasBit(effect.Values[0], i)
                        && ClientFieldEffects.MatchesAttackKind(actor, i))) return RushRule.Never;
                    break;
                case 931:
                    result = RushRule.Critical;
                    break;
            }
        }
        return result;
    }

    private static ClientDamagePrediction? PredictCriticalRush(BattleSnapshot battle, ActorSnapshot actor, ClientDamageInput first,
        int compatibility, int enemyBaseline, int initialRush, int firstRush, int count, int step, int? brand,
        ClientDamageCorrections? corrections, IReadOnlyList<EnemyRushReduction> cuts, double p, out string issue)
    {
        issue = "";
        // A 931 recipient advances only on a critical. Histories with the same number
        // of earlier criticals share the same RUSH and the same next-packet inputs.
        var weights = new double[count + 1];
        weights[0] = 1;
        var plain = default(ClientDamageBranch);
        var critical = default(ClientDamageBranch);
        double average = 0;
        for (int segment = 0; segment < count; segment++)
        {
            for (int hits = segment; hits >= 0; hits--)
            {
                int rush = firstRush + hits * step;
                float attribute = first.AttributeMultiplier;
                if (hits > 0 && compatibility == 1 && actor.ActiveEffects.Any(e => e.Type == 30020)
                    && !ClientAttributeFormula.TryCalculateAttributeMultiplier(battle, actor, true,
                        compatibility, initialRush, actor.MajestyCount + rush - battle.PlayerTeam.Rush,
                        brand, out attribute, out issue)) return null;
                var input = new ClientDamageInput(first.EffectiveAttack, first.CriticalRate, first.BattleRateFraction,
                    attribute, first.CriticalMultiplier, first.ActionMultiplier,
                    ClientAttributeFormula.CalculateRushMultiplier(battle.Calculation, actor, rush, rush), first.DownMultiplier);
                var atHit = ApplyEnemyRushReductions(corrections?.AtPacket(rush, segment), cuts, enemyBaseline,
                    initialRush, rush, step, first.BattleRateFraction);
                var damage = PredictHit(input, atHit);
                if (hits == 0) plain = AddBranches(plain, damage.NonCritical);
                if (hits == segment) critical = AddBranches(critical, damage.Critical);
                average += weights[hits] * damage.Expected;
                weights[hits + 1] += weights[hits] * p;
                weights[hits] *= 1 - p;
            }
        }
        return new(plain, critical, average);
    }

    // D8EB37: the threshold is relative to the registration, with a separate count per owner.
    internal static bool TryRushEnergy(BattleSnapshot battle, int after, bool consume, out int amount, out string issue)
    {
        amount = 0;
        issue = "";
        foreach (var note in battle.Players)
        {
            if (note.IsDead || note.IsDefeated) continue;
            EffectSnapshot[]? updated = null;
            for (int i = 0; i < note.ActiveEffects.Count; i++)
            {
                var grant = note.ActiveEffects[i];
                if (grant.Type != 30058 || grant.Time <= 0) continue;
                if (grant.Values.Length < 2)
                {
                    issue = "RUSH 回能 30058 缺少间隔或返还量";
                    return false;
                }
                int interval = grant.Values[1];
                if (interval <= 0) continue;
                int start = after < grant.RushBaseCount ? 0 : grant.RushBaseCount;
                int times = Math.Min(grant.TimeType == 5 ? grant.Time : 1, (after - start) / interval);
                if (times == 0 && start == grant.RushBaseCount) continue;
                if (grant.Values[0] > 0)
                    amount += times * ApplyExSendReduction(note, grant.Values[0], battle.Calculation.CorrectionDivisor);
                if (!consume) continue;
                updated ??= note.ActiveEffects.ToArray();
                updated[i] = grant.WithRushProgress(start + times * interval,
                    grant.TimeType == 5 ? grant.Time - times : times == 0 ? grant.Time : 0);
            }
            if (updated != null) note.ActiveEffects = updated.Where(e => e.Type != 30058 || e.Time > 0).ToArray();
        }
        if (after <= 0 || battle.FieldEffects?.Any(f => f.Type == 1012) != true) return true;
        foreach (var member in battle.Players)
        {
            if (!ClientFieldEffects.TryGetApplicableFields(battle, member, true, new[] { 1012 }, out var fields, out issue))
                return false;
            foreach (var field in fields)
                if (field.Values[0] > 0 && after % field.Values[0] == 0) amount += field.Values[1];
        }
        return true;
    }

    internal static bool CanBoundDirectExRush(BattleSnapshot battle, SkillEffectDefinition effect) =>
        effect.Type is 100 or 101 or 123 || effect is { Type: 102, Target: 2 } || battle.BattleMode == 1 && effect is
            { Type: 112, Target: 4, Apply: 0, ApplyRate: 0, TimeType: 0, Time: -1, Values.Length: >= 4 }
            or { Type: 108, Target: 2, Apply: 0, ApplyRate: 0, TimeType: 0, Time: 0 or -1, Values.Length: >= 3 }
            or { Type: 120, Target: 4 or 45, Apply: 0, ApplyRate: 0, TimeType: 0, Time: -1, Values.Length: >= 5 };

    internal static (int Minimum, int Maximum, double BonusProbability)? ReadNormalRushRange(BattleSnapshot battle,
        ActorSnapshot actor, ActorSnapshot defender, bool? critical, bool usePlan = true)
    {
        var rule = RushRequirement(battle, actor, defender);
        if (rule == RushRule.Unknown || rule == RushRule.Critical && !critical.HasValue) return null;
        if (rule == RushRule.Never || rule == RushRule.Critical && critical == false)
            return (battle.PlayerTeam.Rush, battle.PlayerTeam.Rush, 0d);
        int fraction = battle.Calculation.CorrectionDivisor;
        if (fraction <= 0 || actor.ActiveEffects.Any(effect => effect.Type is 375 or 30008 or 3006 && effect.Values.Length == 0))
            return null;

        int fixedRush = actor.ActiveEffects.FirstOrDefault(effect => effect.Type == 30008)?.Values[0] ?? 0;
        int normalRushStep = actor.ActiveEffects.FirstOrDefault(effect => effect.Type == 375)?.Values[0] ?? 1;
        int bonusThreshold = actor.ActiveEffects.Where(effect => effect.Type == 3006).Sum(effect => effect.Values[0]);
        double bonusProbability = Math.Clamp(bonusThreshold, 0, fraction) / (double)fraction;
        if (usePlan && battle.SimulatedRushBonus is bool granted && bonusProbability is > 0 and < 1)
            bonusProbability = granted ? 1d : 0d;
        int minimum = battle.PlayerTeam.Rush + normalRushStep + fixedRush + (bonusProbability == 1 ? 1 : 0);
        int maximum = minimum + (bonusProbability is > 0 and < 1 ? 1 : 0);
        return (minimum, maximum, bonusProbability);
    }
}
