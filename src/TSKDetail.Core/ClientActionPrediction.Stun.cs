namespace TSKDetail.Core;

public sealed partial class ClientActionPrediction
{
    private static bool CouldStunWithSkill(SkillEffectDefinition effect, bool teamStunnedBeforeSkill, int stunAfterNormal,
        int stunBonus, int hitCount, int targetCount)
    {
        if (effect.Type == 107 && effect.Values[1] > 0)
            return true;
        if (teamStunnedBeforeSkill)
            return false;

        return stunAfterNormal <= SkillStunLoss(effect, stunBonus, hitCount, targetCount);
    }

    // The base debit belongs to the selected Note once per skill, including area skills.
    // Only a team bonus (383) adds a debit on other damage callbacks.
    private static int SkillStunLoss(SkillEffectDefinition effect, int bonus, int hits, int targets)
    {
        int nominal = effect.Type switch { 107 => 0, 109 => 1, _ => Math.Max(0, effect.Values.ElementAtOrDefault(2)) };
        int checks = targets * (hits == 1 ? 1 : hits + 1);
        return Math.Max(0, nominal + bonus) + Math.Max(0, bonus) * (checks - 1);
    }

    internal static int? ProjectNormalStunWt(ActorSnapshot target, BattleSnapshot battle)
    {
        var calculation = battle.Calculation;
        if (target.StunCount is not int stuns || target.Unit.DownRecoveryTime is not int recoveryTime
            || target.Unit.DownRecoveryType is not int recoveryType || calculation.NormalDownRecoveryOffsets is not { } offsets)
            return null;

        int index = Math.Min(stuns, 2) + 3 * (recoveryType - 1);
        if (index < 0 || index >= offsets.Count) return null;
        int wait = (int)(recoveryTime * offsets[index]);
        foreach (var e in target.ActiveEffects)
            if (e.Type == 1003) wait -= e.Values[0];
        foreach (var e in target.ActiveEffects)
            if (e.Type == 2004) wait -= (int)ClientHitOutcome.Scale(wait, e.Values[0], calculation.CorrectionDivisor);
        if (!ClientFieldEffects.TryGetApplicableFields(battle, target, false, new[] { 1013 }, out var fields, out _))
            return null;
        // SetDamageValue and SetSkillDamageValue both call CheckStun with 0x1F.
        // Only V3 reduces time. V2 belongs to the later displacement.
        int rate = fields.Where(f => (f.Values[0] & 31) != 0).Sum(f => f.Values[2]);
        return rate == 0 ? Math.Max(0, wait)
            : Math.Max(1, wait - (int)ClientHitOutcome.Scale(wait, rate, calculation.CorrectionDivisor));
    }

    private static (int Minimum, int Maximum) GetNormalStunRange(ActorSnapshot attacker, ActorSnapshot defender,
        int correctionDivisor, int stunBonus)
    {
        if (BlocksStun(attacker, defender)) return (0, 0);
        int minimum = 1;
        int maximum = 1;
        if (attacker.Unit.Role == 3 && attacker.DefenceCorrection is { AttackStunGaugeDecreaseRate: > 0 } defence)
        {
            if (defence.AttackStunGaugeDecreaseRate >= correctionDivisor)
                minimum = maximum = defence.AttackStunGaugeDecrease;
            else
            {
                minimum = Math.Min(minimum, defence.AttackStunGaugeDecrease);
                maximum = Math.Max(maximum, defence.AttackStunGaugeDecrease);
            }
        }

        // SetDamageValue applies SupportTarget's Value2 before CheckStun adds the team bonus.
        foreach (EffectSnapshot mark in defender.ActiveEffects.Where(effect => effect.Type == 414))
        {
            minimum *= mark.Values[1];
            maximum *= mark.Values[1];
        }
        return (Math.Max(0, minimum + stunBonus), Math.Max(0, maximum + stunBonus));
    }

    internal static bool BlocksStun(ActorSnapshot attacker, ActorSnapshot defender)
    {
        foreach (var effect in defender.ActiveEffects)
        {
            if (effect.Type != 346) continue;
            int[] v = effect.Values;
            bool? applies = v[1] switch
            {
                1 => ClientAttributeFormula.MatchesActorAttribute(attacker, v[2], false),
                2 => MatchesRace(attacker, v[2]),
                3 => attacker.Unit.AttackKind == v[2],
                _ => true
            };
            if (applies == true) return true;
        }
        return false;
    }

    internal static int? OutgoingStunBonus(BattleSnapshot battle)
    {
        int bonus = GetStunBonus(battle.Players);
        if (battle.FieldEffects?.Any(f => f.Type == 1006 && f.TargetType == 1) != true) return bonus;
        int reduction = 0;
        foreach (var member in battle.Players)
        {
            if (!ClientFieldEffects.TryGetApplicableFields(battle, member, true, new[] { 1006 }, out var fields, out _))
                return null;
            reduction += ClientFieldEffects.Sum(fields, 1006, 1);
        }
        return bonus - Math.Max(0, reduction);
    }

    private static int GetStunBonus(IReadOnlyList<ActorSnapshot> players)
    {
        int stunBonus = 0;
        foreach (ActorSnapshot ally in players)
        {
            EffectSnapshot? bonus = ally.ActiveEffects.FirstOrDefault(effect => effect.Type == 383);
            if (bonus is not null)
                stunBonus = bonus.SkillEffectValue;
        }
        return stunBonus;
    }

    // On the caster, opening effect 1003 shortens her own stun duration.
    // Field type 1003 remains a separate damage correction.
    internal static bool IsOpeningStunReduction(ActorSnapshot actor, EffectSnapshot effect) =>
        effect is { Type: 1003, Target: 1, Trigger: 1, TimeType: 0, Time: > 0 }
        && effect.SourceUnitId == actor.Unit.Id && effect.SourceLane == actor.Lane;
}
