using static TSKDetail.Core.ClientDamageFormula;

namespace TSKDetail.Core;

public static class ClientVariableDamageFormula
{
    /// <summary>Resolves the configured hit series and nominal stun parameters of a prepared effect.</summary>
    public static bool TryCalculateParameters(SkillEffectDefinition effect, int battleRateFraction, int beforeRushCount,
        int? spentExAtExecution, out ClientSkillHitSeries series, out int stunGaugeDamage, out int forceStunNotes)
    {
        series = default;
        stunGaugeDamage = 0;
        forceStunNotes = 0;
        if (battleRateFraction <= 0)
            return false;

        int[] values = effect.Values;
        switch (effect.Type)
        {
            case 107 when values.Length >= 2: // StunAttack
                series = new ClientSkillHitSeries(1, BattleRate(values[0], battleRateFraction));
                forceStunNotes = values[1];
                return true;

            case 109 when values.Length >= 4: // MultiAttackRushRate
                float rushBonus = BattleRate(values[1], battleRateFraction) * beforeRushCount;
                float multiplier = BattleRate(values[0], battleRateFraction)
                    + Math.Min(rushBonus, BattleRate(values[3], battleRateFraction));
                series = new ClientSkillHitSeries(Math.Max(0, values[2]), multiplier);
                stunGaugeDamage = 1;
                return true;

            case 117 when values.Length >= 4 && values[3] != 0 && spentExAtExecution is int hitsSpend: // MultiAttackExGaugeRate
                int hits = values[1] + hitsSpend / values[3];
                series = new ClientSkillHitSeries(Math.Max(0, hits), BattleRate(values[0], battleRateFraction));
                stunGaugeDamage = values[2];
                return true;

            case 118 when values.Length >= 4 && spentExAtExecution is int rateSpend: // MultiAttackExGauge
                int rate = values[0] + rateSpend * values[3];
                series = new ClientSkillHitSeries(Math.Max(0, values[1]), BattleRate(rate, battleRateFraction));
                stunGaugeDamage = values[2];
                return true;

            case 120 when values.Length >= 5: // AttackEffectTimeDownHitCount
                series = new ClientSkillHitSeries(1, BattleRate(values[0], battleRateFraction));
                stunGaugeDamage = values[2];
                return true;

            default:
                return false;
        }
    }

    internal static bool TryCalculateCountParameters(SkillEffectDefinition effect, int battleRateFraction,
        ActorSnapshot attacker, int executionSlot, out ClientSkillHitSeries series)
    {
        series = default;
        int[] values = effect.Values;
        int count;
        if (effect.Type == 119 && values.Length >= 5)
        {
            if (!ClientSkillSelection.TryGetUseCountAtExecution(attacker.SkillUseCounts, values[4], executionSlot, out count))
                return false;
            count--;
        }
        else if (effect.Type == 122 && values.Length >= 4)
        {
            count = attacker.Awakening?.Uses - 1 ?? 0;
        }
        else
        {
            return false;
        }

        int rate = Math.Min(values[0] + values[1] * Math.Max(0, count), values[3]);
        series = new ClientSkillHitSeries(1, BattleRate(rate, battleRateFraction));
        return true;
    }

}
