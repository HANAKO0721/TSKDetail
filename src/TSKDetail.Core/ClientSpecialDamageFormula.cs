using static TSKDetail.Core.ClientDamageFormula;

namespace TSKDetail.Core;

public static class ClientSpecialDamageFormula
{
    /// <summary>Reads the ordinary EX hit and recovery multipliers from a prepared drain effect.</summary>
    public static bool TryGetHpDrainAttackParameters(SkillEffectDefinition effect, int battleRateFraction,
        out ClientSkillHitSeries series, out float recoveryMultiplier, out int stunDamage)
    {
        series = default;
        recoveryMultiplier = 0;
        stunDamage = 0;
        if (effect.Type != 102 || effect.Values.Length < 3 || battleRateFraction <= 0)
            return false;

        series = new ClientSkillHitSeries(1, BattleRate(effect.Values[0], battleRateFraction));
        recoveryMultiplier = BattleRate(effect.Values[1], battleRateFraction);
        stunDamage = effect.Values[2];
        return true;
    }

    /// <summary>Returns the amount sent to Team.SetHeal, or null when the barrier skips that call.</summary>
    public static long? CalculateDrainHealing(long damageAfterSkillCorrection, float recoveryMultiplier,
        bool hasDefendingBarrierAtDrain)
        => hasDefendingBarrierAtDrain ? null : (long)Math.Ceiling((float)damageAfterSkillCorrection * recoveryMultiplier);

    /// <summary>Computes a fixed HP-rate packet from the defending team's state at the effect's execution.</summary>
    public static bool TryCalculateHpRateDamage(SkillEffectDefinition effect, TeamSnapshot targetTeamAtExecution,
        int battleRateFraction, out long rawDamage, out int stunDamage)
    {
        rawDamage = 0;
        if (!TryGetHpRateAttackParameters(effect, battleRateFraction, out float multiplier, out stunDamage))
            return false;

        long targetHp = effect.Type is 103 or 106 ? targetTeamAtExecution.MaxHp : targetTeamAtExecution.Hp;
        rawDamage = CalculateHpRatePacket(targetHp, multiplier);
        return true;
    }

    internal static bool TryGetHpRateAttackParameters(SkillEffectDefinition effect, int battleRateFraction,
        out float multiplier, out int stunDamage)
    {
        multiplier = 0;
        stunDamage = 0;
        if (effect.Type is not (103 or 104 or 105 or 106) || effect.Values.Length < 3 || battleRateFraction <= 0)
            return false;

        multiplier = BattleRate(effect.Values[0], battleRateFraction);
        stunDamage = effect.Values[2];
        return true;
    }

    internal static long CalculateHpRatePacket(long targetTeamHp, float multiplier)
        => (long)Math.Floor((float)targetTeamHp * multiplier);

}
