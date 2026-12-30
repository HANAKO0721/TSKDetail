namespace TSKDetail.Core;

public static class ClientSkillSelection
{
    public static (SkillSnapshot? Ex1, SkillSnapshot? Ex2) SelectCurrentExSkills(ActorSnapshot actor)
    {
        int ex1Replacement = 0;
        int ex2Replacement = 0;
        if (actor.Awakening?.IsAwakened == true)
        {
            var gauge = actor.Unit.SpecificGauge;
            if (gauge is null)
                return (null, null);

            // GetSkill(false) applies Type 1 replacements in the client's configuration order.
            foreach (SpecificEffectDefinition effect in gauge.Effects)
            {
                if (effect.Type != 1)
                    continue;
                if (effect.Value1 > 0)
                    ex1Replacement = effect.Value1;
                if (effect.Value2 > 0)
                    ex2Replacement = effect.Value2;
            }
        }

        return (Resolve(0, ex1Replacement), Resolve(1, ex2Replacement));

        SkillSnapshot? Resolve(int index, int replacementId)
        {
            if (index >= actor.Unit.Skills.Count)
                return null;
            if (replacementId == 0)
                return actor.Unit.Skills[index];
            return actor.Unit.SpecificSkills.FirstOrDefault(skill => skill.Id == replacementId);
        }
    }

    internal static bool TryGetUseCountAtExecution(IReadOnlyList<int> recordedCounts, int slotMask, int executionSlot, out int count)
    {
        count = 0;
        if (slotMask != 0 && recordedCounts.Count == 0)
            return false;
        for (int index = 0; index < recordedCounts.Count; index++)
        {
            if ((slotMask & (1 << index)) == 0)
                continue;
            count += recordedCounts[index];
            // SetSkillCoolTime records the current cast before its effects execute.
            if (index == executionSlot)
                count++;
        }
        return true;
    }

    internal static bool TryGetPreviousOrMaskedUseCount(IReadOnlyList<int> recordedCounts, int slotMask, int executionSlot, out int count)
    {
        if (slotMask != 0)
            return TryGetUseCountAtExecution(recordedCounts, slotMask, executionSlot, out count);

        // The native current-slot fallback subtracts the use just recorded for this cast.
        count = 0;
        if (executionSlot >= recordedCounts.Count)
            return false;
        count = recordedCounts[executionSlot];
        return true;
    }

    private static readonly int[] PriceFields = { 3, 1001 };

    // Eligibility is checked before the normal. Re-evaluate variable costs at the actual debit.
    internal static int? Cost(BattleSnapshot battle, ActorSnapshot actor, SkillSnapshot skill, int? rushAtCast = null)
    {
        int divisor = battle.Calculation.CorrectionDivisor;
        if (skill.Cost < 0 || divisor <= 0) return null;
        if (skill.Cost == 9999) return 100;
        if (!ClientFieldEffects.TryGetApplicableFields(battle, actor, true, PriceFields, out var fields, out _))
            return null;
        int amount = skill.Cost;
        int? floor = null;
        bool sister = actor.ActiveEffects.Any(e => e.Type == 30039);
        foreach (var effect in skill.Effects)
        {
            if (effect.Type is 356 or 359 or 733 or 749 or 761) break;
            if (effect.Type is not (724 or 731 or 741 or 743 or 748 or 754)) continue;
            int[] v = effect.Values;
            if (v.Length < 2) return null;
            int discount;
            switch (effect.Type)
            {
                case 724 when v.Length >= 4:
                    int uses = 0;
                    foreach (var member in battle.Players)
                    {
                        bool? eligible = v[2] switch
                        {
                            1 => ClientAttributeFormula.MatchesActorAttribute(member, v[3], false),
                            2 => member.Unit.Camp == v[3] || (member.StarPowerMask & 2) != 0 ||
                                member.RaceState?.AdditionalRace == v[3],
                            3 => ClientFieldEffects.MatchesAttackKind(member, v[3]),
                            4 => (member.StarPowerMask & 8) != 0 ? true : member.Unit.Affiliations?.Contains(v[3]),
                            _ => null
                        };
                        if (eligible == null || eligible == true && member.SkillUseCounts.Count == 0) return null;
                        if (eligible == true) uses += member.SkillUseCounts.Sum();
                    }
                    discount = uses * v[0];
                    break;
                case 731:
                    if (battle.PlayerTeam.MaxStun <= 0) return null;
                    discount = (battle.PlayerTeam.MaxStun - battle.PlayerTeam.Stun) * v[0];
                    break;
                case 741 when v.Length >= 5 && v[4] is 0 or 1:
                    var team = battle.PlayerTeam;
                    if (team.MaxHp <= 0) return null;
                    float max = team.MaxHp;
                    bool full = team.Hp == (int)(max + max * ClientDamageFormula.BattleRate(team.OverHealRate, divisor));
                    discount = v[4] == 0 || full ? v[0] * battle.Players.Count(m =>
                        ClientFieldEffects.MatchesAttackKind(m, v[2])) : 0;
                    break;
                case 743:
                    int rush = rushAtCast ?? battle.PlayerTeam.Rush;
                    bool? active = effect.Apply switch
                    {
                        -1 or 0 => true,
                        48 when effect.ApplyValues.Length > 0 => rush >= effect.ApplyValues[0],
                        86 when effect.ApplyValues.Length > 0 => actor.Reincarnation?.Level >= effect.ApplyValues[0],
                        92 when effect.ApplyValues.Length > 0 => actor.ExplosionLevel >= effect.ApplyValues[0],
                        97 when effect.ApplyValues.Length > 0 => actor.Craving?.Level >= effect.ApplyValues[0],
                        99 when effect.ApplyValues.Length > 0 => actor.HolyBell is { } bell ? bell.Enabled && bell.Level >= effect.ApplyValues[0] : null,
                        1000 or 1001 or 1002 => ClientSkillContext.Applies(battle, actor, effect),
                        _ => null
                    };
                    if (active is null) return null;
                    discount = active.Value ? v[0] * rush : 0;
                    break;
                case 748:
                    discount = battle.Enemies.Count(m => m.StunWt > 0) * v[0];
                    break;
                case 754 when v.Length >= 5:
                    int? count = v[4] switch
                    {
                        1 => actor.Awakening?.Uses,
                        2 when actor.SkillUseCounts.Count > 0 => actor.SkillUseCounts[0],
                        _ => null
                    };
                    if (!count.HasValue) return null;
                    discount = count.Value * v[0];
                    if (v[2] > 0) discount = Math.Min(discount, v[2]);
                    break;
                default:
                    return null;
            }
            amount = Math.Max(v[1], amount - discount);
            // Native special costs return here unless a cost field or Sister discount is present.
            if (!sister && fields.Count == 0) return amount;
            floor = Math.Min(floor ?? v[1], v[1]);
        }

        int fieldRate = ClientFieldEffects.Sum(fields, 3) - ClientFieldEffects.Sum(fields, 1001, 1);
        int fieldCost = (int)(amount + amount * ClientDamageFormula.BattleRate(fieldRate, divisor));
        return CalculateAdjustedEx(fieldCost, actor.ActiveEffects, divisor, floor);
    }

    internal static int Spend(SkillSnapshot skill, int price, int available) => skill.Cost == 9999 ? available : price;

    // GetSkillCost writes the refund to the live resonance list. Never call it to preview a branch.
    internal static int ResonanceRefund(TeamSnapshot team, ActorSnapshot actor, int spent, int divisor)
    {
        int total = 0;
        if (team.Resonance != null)
            foreach (var entry in team.Resonance)
                if (actor.Unit.Attribute == entry.Key || (actor.StarPowerMask & 1) != 0)
                    total += (int)(spent * ClientDamageFormula.BattleRate(entry.Value[0], divisor));
        return total;
    }

    internal static int? FixedGrant(SkillEffectDefinition effect, IReadOnlyList<ActorSnapshot> team, int baseAttack)
    {
        var v = effect.Values;
        switch (effect.Type)
        {
            case 30062 when v.Length >= 5:
                return Math.Min(v[2], v[4] + (v[1] == 0 ? 0 : baseAttack / v[1] * v[0]));
            case 30064 when v.Length >= 3:
                return v[0] * team.Count(m => ClientFieldEffects.MatchesAttackKind(m, v[2]));
            case 30065 when v.Length >= 3:
                int count = 0;
                foreach (var member in team)
                {
                    bool? matches = ClientActionPrediction.MatchesAttributeMask(member, v[1]) |
                        ((member.StarPowerMask & 2) != 0 && v[2] != 0 ? true : ClientFieldEffects.MatchesRace(v[2], member));
                    if (matches is null) return null;
                    if (matches.Value) count++;
                }
                return count * v[0];
            default:
                return null;
        }
    }

    private static int CalculateAdjustedEx(int baseCost, IEnumerable<EffectSnapshot> activeEffects, int battleRateFraction, int? minimumCost)
    {
        int reductionRate = 0;
        int fixedReduction = 0;
        int? increaseRate = null;
        foreach (EffectSnapshot effect in activeEffects)
        {
            if (minimumCost.HasValue && effect.Type is not (30039 or 431)) continue;
            switch (effect.Type)
            {
                case 330 or 30039:
                    reductionRate += effect.Values[0];
                    break;
                case 351 or 353:
                    reductionRate += effect.SkillEffectValue;
                    break;
                case 338:
                    fixedReduction += effect.Values[0];
                    break;
                case 350 or 352 or 30028 or 30050 or 30062 or 30064 or 30065:
                    fixedReduction += effect.SkillEffectValue;
                    break;
                case 431:
                    increaseRate ??= effect.Values[0];
                    break;
            }
        }

        int percentageReduction = (int)(baseCost * (float)((double)reductionRate / battleRateFraction));
        int surcharge = (int)(baseCost * (float)((double)increaseRate.GetValueOrDefault() / battleRateFraction));
        int reduced = baseCost - percentageReduction - fixedReduction;
        if (minimumCost.HasValue)
            reduced = Math.Max(reduced, minimumCost.Value);
        return Math.Max(0, reduced + surcharge);
    }
}
