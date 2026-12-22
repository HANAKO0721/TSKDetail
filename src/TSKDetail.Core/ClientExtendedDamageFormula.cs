using static TSKDetail.Core.ClientDamageFormula;

namespace TSKDetail.Core;

public readonly struct ClientExtendedDamageParameters
{
    internal ClientExtendedDamageParameters(float? multiplier, long? fixedBaseDamage,
        int criticalDamageRateAddition, bool appliesFixedDamageCorrections, bool ignoresBarrier)
    {
        Multiplier = multiplier;
        FixedBaseDamage = fixedBaseDamage;
        CriticalDamageRateAddition = criticalDamageRateAddition;
        AppliesFixedDamageCorrections = appliesFixedDamageCorrections;
        IgnoresBarrier = ignoresBarrier;
    }

    public float? Multiplier { get; }
    public long? FixedBaseDamage { get; }
    public int CriticalDamageRateAddition { get; }
    public bool AppliesFixedDamageCorrections { get; }
    public bool IgnoresBarrier { get; }
}

public static class ClientExtendedDamageFormula
{
    /// <summary>Resolves native hit parameters from the prepared effect and its execution state.</summary>
    public static bool TryCalculateParameters(SkillEffectDefinition effect, int battleRateFraction,
        IReadOnlyList<EffectSnapshot>? targetEffectsAtExecution, int? spentExAtExecution,
        int? targetNoteCountAtExecution, out ClientExtendedDamageParameters parameters)
    {
        parameters = default;
        int[] values = effect.Values;
        if (effect.Type == 115) // AttackValue
        {
            if (values.Length < 2)
                return false;

            int mode = values[1];
            parameters = new ClientExtendedDamageParameters(null, values[0], 0,
                mode is 2 or 4, mode is not (2 or 3));
            return true;
        }

        if (battleRateFraction <= 0 || values.Length == 0)
            return false;

        float multiplier;
        int criticalDamageRateAddition = 0;
        switch (effect.Type)
        {
            case 110: // AttackSpecifiedSkillCriticalUp
                if (values.Length < 4 || targetEffectsAtExecution is null)
                    return false;

                multiplier = BattleRate(values[0], battleRateFraction);
                if (targetEffectsAtExecution.Any(active => active.Type == values[1]))
                    criticalDamageRateAddition = values[3];
                break;
            case 111: // AttackExGaugeRate
                if (!spentExAtExecution.HasValue)
                    return false;

                multiplier = BattleRate(values[0], battleRateFraction) * spentExAtExecution.Value;
                break;
            case 116: // AttackNotePosition
                if (values.Length < 2 || !targetNoteCountAtExecution.HasValue)
                    return false;

                int step = (values[1] - values[0]) / 30;
                int rate = values[0] + (targetNoteCountAtExecution.Value - 1) * step;
                multiplier = BattleRate(rate, battleRateFraction);
                break;
            default:
                return false;
        }

        parameters = new ClientExtendedDamageParameters(multiplier, null, criticalDamageRateAddition, false, false);
        return true;
    }

}
