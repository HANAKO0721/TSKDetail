using static TSKDetail.Core.ClientDamageFormula;

namespace TSKDetail.Core;

public static class ClientResourceDamageFormula
{
    /// <summary>Returns the EX parameters from the attacking team state at multiplier calculation.</summary>
    public static bool TryGetAttackParameters(SkillEffectDefinition effect, TeamSnapshot attackingTeamAtMultiplier,
        int battleRateFraction, out ClientSkillHitSeries series, out int stunDamage)
    {
        series = default;
        stunDamage = 0;
        if (effect.Type is not (108 or 113 or 114 or 121) || effect.Values.Length < 3 || battleRateFraction <= 0)
            return false;

        float multiplier = BattleRate(effect.Values[0], battleRateFraction);
        if (effect.Type == 108)
        {
            if (attackingTeamAtMultiplier.MaxHp <= 0) return false;
            float hpRatio = (float)attackingTeamAtMultiplier.Hp / (float)attackingTeamAtMultiplier.MaxHp;
            if (hpRatio > 1f)
            {
                float bonus = (hpRatio - 1f) * effect.Values[1];
                bonus *= 0.01f;
                multiplier += bonus;
            }
        }
        else if (effect.Type == 121)
        {
            if (attackingTeamAtMultiplier.MaxHp <= 0 || effect.Values.Length < 4) return false;
            float hpBonus = (float)attackingTeamAtMultiplier.MaxHp / BattleRate(effect.Values[1], battleRateFraction);
            float cap = BattleRate(effect.Values[3], battleRateFraction);
            multiplier += Math.Min(cap, hpBonus);
        }

        series = new ClientSkillHitSeries(effect.Type == 114 ? Math.Max(0, effect.Values[1]) : 1, multiplier);
        stunDamage = effect.Values[2];
        return true;
    }

    /// <summary>Returns the overheal debit request and the extra damage per packet for 113 and 114.</summary>
    /// <param name="slipDamage">Null means the client skips the SetSlipDamage call.</param>
    public static bool TryGetOverHealDebit(SkillEffectDefinition effect, TeamSnapshot attackingTeamAfterNumericDamage,
        int battleRateFraction, out long? slipDamage, out long additionalDamage)
    {
        slipDamage = null;
        additionalDamage = 0;
        if (effect.Type is not (113 or 114) || effect.Values.Length < 4 || battleRateFraction <= 0
            || attackingTeamAfterNumericDamage.MaxHp <= 0)
            return false;

        long excessHp = attackingTeamAfterNumericDamage.Hp - attackingTeamAfterNumericDamage.MaxHp;
        if (excessHp <= 0) return true;

        float cost = (float)excessHp * BattleRate(effect.Values[3], battleRateFraction);
        long requestedCost = (long)Math.Ceiling(cost);
        slipDamage = requestedCost;
        additionalDamage = (long)Math.Ceiling((double)requestedCost * effect.Values[1]);
        return true;
    }

}