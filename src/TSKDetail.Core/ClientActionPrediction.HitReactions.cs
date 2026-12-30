namespace TSKDetail.Core;

/// <summary>Actual team HP loss from the EX packets and their reflection.</summary>
public readonly struct ClientExHitOutcomePrediction
{
    public ClientDamagePrediction TargetHpLoss { get; }
    public ClientDamagePrediction AttackerHpLoss { get; }

    internal ClientExHitOutcomePrediction(ClientDamagePrediction targetHpLoss, ClientDamagePrediction attackerHpLoss)
    {
        TargetHpLoss = targetHpLoss;
        AttackerHpLoss = attackerHpLoss;
    }
}

public sealed partial class ClientActionPrediction
{

    private static bool CrossesReflectionThreshold(ActorSnapshot target, int stun, int decrease, int divisor)
        => decrease > 0 && target.Unit.EnemySkills.Any(skill => skill.Trigger is { Type: 6, Values.Length: > 0 } trigger
            && stun > trigger.Values[0] && stun - decrease <= trigger.Values[0] && IsKnownExHitReaction(skill, divisor));

    private static bool IsReaction(EffectSnapshot effect) => effect.Type is 306 or 307 or 916;

    private static bool IsFrostbiteAbility(SkillSnapshot skill) =>
        skill.Trigger is { Type: 21, Values.Length: > 0 } t && t.Values[0] == 508
        && skill.Effects.Any(e => e.Type is 306 or 909);

    private static IReadOnlyList<EffectSnapshot> AfterFrostbite(ActorSnapshot target)
    {
        // Only the registrations owned by the affected enemy ability expire. In particular 307
        // has a separate stun-gauge condition, even when both grants were present on one Note.
        return target.ActiveEffects.Where(a => a.Type is not (306 or 909) || a.Trigger != 21 ||
            a.TriggerValues.ElementAtOrDefault(0) != 508).ToArray();
    }

    private static EffectSnapshot? ReflectionAtStun(ActorSnapshot enemy, int before, int after, int divisor)
    {
        foreach (var ability in enemy.Unit.EnemySkills)
        {
            if (ability.Trigger is not { Type: 6, Values.Length: > 0 } trigger ||
                before <= trigger.Values[0] || after > trigger.Values[0] || !IsKnownExHitReaction(ability, divisor)) continue;
            var effect = ability.Effects[0];
            return ProjectEffect(effect, enemy, 0);
        }
        return null;
    }

    // GetSkillCorrectionDamage returns the recorded packet and a separate 306 heal. ExecuteWholeMulti
    // discards that out value. Reflection is rounded and capped per effect on each individual roll.
    private static (ClientDamagePrediction Damage, ClientDamagePrediction Hp, ClientDamagePrediction Returned)
        ReactionPacket(ClientDamageInput input, ClientDamageCorrections? corrections, IReadOnlyList<EffectSnapshot> effects, bool heal, long shield)
    {
        var absorb = heal ? ClientHitOutcome.StrongestEffect(effects, 306) : null;
        int divisor = input.BattleRateFraction;
        double probability = Math.Clamp(input.CriticalRate, 0, divisor) / (double)divisor;
        var plain = Branch(false);
        var critical = Branch(true);
        return (Both(plain.Queue, critical.Queue), Both(plain.Loss, critical.Loss), Both(plain.Returned, critical.Returned));

        ClientDamagePrediction Both(ClientDamageBranch a, ClientDamageBranch b) =>
            new(a, b, a.Mean * (1 - probability) + b.Mean * probability);

        (ClientDamageBranch Queue, ClientDamageBranch Loss, ClientDamageBranch Returned) Branch(bool crit)
        {
            long lo = long.MaxValue, hi = 0, minLoss = long.MaxValue, maxLoss = 0, minReturn = long.MaxValue, maxReturn = 0;
            double sum = 0, totalLoss = 0, totalReturn = 0;
            foreach (var (packet, weight) in EnumerateDamageRolls(input, corrections, crit))
            {
                long loss = absorb == null ? packet : packet - ClientHitOutcome.Scale(packet, absorb.Values[0], divisor);
                long returned = ClientHitOutcome.TotalReflection(effects, packet, divisor, shield);
                lo = Math.Min(lo, packet);
                hi = Math.Max(hi, packet);
                minLoss = Math.Min(minLoss, loss);
                maxLoss = Math.Max(maxLoss, loss);
                minReturn = Math.Min(minReturn, returned);
                maxReturn = Math.Max(maxReturn, returned);
                sum += packet * weight;
                totalLoss += loss * weight;
                totalReturn += returned * weight;
            }
            return (new(lo, hi, lo == hi ? lo : sum), new(minLoss, maxLoss, minLoss == maxLoss ? minLoss : totalLoss),
                new(minReturn, maxReturn, minReturn == maxReturn ? minReturn : totalReturn));
        }
    }

    private static Dictionary<float, double> OverhealAfterReflection(TeamSnapshot team, SkillEffectDefinition skill,
        IReadOnlyDictionary<long, double> hits, ActorSnapshot target, int divisor, long shield)
    {
        var result = new Dictionary<float, double>();
        var state = team.Fork();
        foreach (var (value, weight) in hits)
        {
            state.Hp = team.Hp - ClientHitOutcome.TotalReflection(target.ActiveEffects, value, divisor, shield);
            ClientResourceDamageFormula.TryGetAttackParameters(skill, state, divisor, out var series, out _);
            result[series.Multiplier] = result.GetValueOrDefault(series.Multiplier) + weight;
        }
        return result;
    }

    // Both forms of the 717 switch are present in the skill array. Only one
    // damage definition is dispatched in the current form.
    internal static bool IsFormCondition(SkillEffectDefinition effect, int divisor) =>
        effect.Apply is 35 or 36 && effect.ApplyRate >= divisor && effect.ApplyValues.Length == 3
        && (effect.ApplyValues[0], effect.ApplyValues[1], effect.ApplyValues[2]) == (717, 0, 0);

    internal static IEnumerable<SkillEffectDefinition> CurrentDamageEffects(ActorSnapshot actor, SkillSnapshot skill, int divisor)
    {
        bool wing = actor.ActiveEffects.Any(e => e.Type == 717);
        foreach (var effect in ClientSisterTriggers.EffectsBeforeCounter(skill))
        {
            if (effect.Type is < 100 or >= 200) continue;
            if (IsFormCondition(effect, divisor) && (effect.Apply == 35) != wing) continue;
            yield return effect;
        }
    }

    private static bool HasSingleReactionHit(ActorSnapshot actor, SkillSnapshot skill, int divisor) =>
        CurrentDamageEffects(actor, skill, divisor).ToArray() is { Length: 1 } hits &&
        hits[0] is { Type: 100 or 101 or 108 or 123, Target: 2 or 4 or 21 or 27 or 28 or 45 } or { Type: 111, Target: 4 };

    private static bool IsKnownExHitReaction(SkillSnapshot skill, int divisor)
    {
        if (skill.Effects.Count == 0)
            return false;
        return skill.Trigger switch
        {
            // Trigger 8 runs on the enemy caster's ordinary attack. Reflection enters team damage directly.
            { Type: 8 } => skill.Effects.All(effect => effect is { Type: 507, Target: 2, Apply: 1 }),
            // Enemy movement weight is not read by 101 or 108.
            { Type: 11 } => skill.Effects.All(effect => effect is { Type: 303, Target: 1 }),
            { Type: 6, Values.Length: > 0 } trigger when trigger.Rate >= divisor
                => skill.Effects.All(effect => effect is { Type: 307, Target: 1, Apply: <= 0, TimeType: 0, Values.Length: >= 2 }),
            { Type: 21, Values.Length: > 0 } trigger when trigger.Values[0] == 508
                => skill.Effects.All(effect => effect is { Type: 306 or 909, Target: 1, TimeType: 0 }),
            _ => false
        };
    }
}
