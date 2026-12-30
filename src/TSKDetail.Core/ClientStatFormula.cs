using static TSKDetail.Core.ClientDamageFormula;

namespace TSKDetail.Core;

public static class ClientStatFormula
{
    internal const float BaseCriticalMultiplier = 1.5f;

    public static int CalculateBaseAttack(ActorSnapshot actor, int battleRateFraction, int fieldBaseAttackRate)
    {
        EffectSnapshot? mode = FindLastEffect(actor.ActiveEffects, 720);
        if (mode is null && actor.IsModeAlt)
            mode = FindLastEffect(actor.ActiveEffects, 717);

        int modeRate = mode is null ? 0 : mode.Values[0];
        int configuredAttack = actor.Unit.Attack;
        float increase = configuredAttack * BattleRate(modeRate + fieldBaseAttackRate, battleRateFraction);
        return configuredAttack + (int)Math.Ceiling(increase);
    }

    /// <summary>Reproduces GetAttack(false) using resolved field, source ATK, and missing-HP adjustments.</summary>
    public static int CalculateEffectiveAttack(
        ActorSnapshot actor,
        int baseAttack,
        int battleRateFraction,
        IReadOnlyDictionary<int, string> effectTypeNames,
        int fieldChargeRate,
        int referenceAttackAddition,
        int missingHpAttackAddition,
        int additionalAttackEffectRate = 0)
    {
        float chargeMultiplier = 1f;
        if ((actor.NoteStatus & 6) != 0)
        {
            int chargeRate = 15_000;
            if ((actor.NoteStatus & 4) != 0)
            {
                foreach (EffectSnapshot effect in actor.ActiveEffects)
                {
                    if (effect.Type != 755)
                        continue;
                    chargeRate = 10_000 + effect.Values[0];
                    break;
                }
            }
            chargeMultiplier = BattleRate(chargeRate + fieldChargeRate, battleRateFraction);
        }

        int attack = (int)Math.Ceiling(baseAttack * chargeMultiplier);
        int attackEffectRate = additionalAttackEffectRate;
        foreach (EffectSnapshot effect in actor.ActiveEffects)
        {
            if (effect.Type == 400)
                attackEffectRate -= effect.Values[0];
            else if (effect.Type != 337 && MatchesEffectName(effect, effectTypeNames, "AtkUp"))
                attackEffectRate += effect.SkillEffectValue;
        }

        // The client's attack-effect floor is -8000 in raw rate units.
        float rate = BattleRate(Math.Max(-8000, attackEffectRate), battleRateFraction);
        attack += (int)Math.Ceiling(baseAttack * rate);
        attack += referenceAttackAddition;
        attack += missingHpAttackAddition;
        return attack < 0 ? 1 : attack;
    }

    internal static int CalculateRushAttackRate(SkillEffectDefinition effect, int rush)
        => Math.Min(effect.Values[0] + rush * effect.Values[1], effect.Values[2]);

    public static int CalculateReferenceAttackAddition(int sourceBaseAttack, int effectRate, int battleRateFraction)
    {
        return (int)(sourceBaseAttack * BattleRate(effectRate, battleRateFraction));
    }

    public static int CalculateMissingHpAttackAddition(
        int baseAttack,
        int effectValue,
        long enemyHp,
        long enemyMaxHp,
        int battleRateFraction)
    {
        if (enemyMaxHp <= 0)
            throw new ArgumentOutOfRangeException(nameof(enemyMaxHp));

        float remainingHpRate = (float)enemyHp / (float)enemyMaxHp;
        float remainingUnits = battleRateFraction * remainingHpRate;
        int lostUnits = battleRateFraction - (int)Math.Floor(remainingUnits);
        return (int)(baseAttack * BattleRate(lostUnits * effectValue, battleRateFraction));
    }

    public static int CalculateCriticalRate(
        ActorSnapshot actor,
        IReadOnlyDictionary<int, string> effectTypeNames,
        int fieldCriticalRate,
        bool fieldCriticalCut)
    {
        if (fieldCriticalCut)
            return 0;

        int critical = actor.Unit.Critical + fieldCriticalRate;
        foreach (EffectSnapshot effect in actor.ActiveEffects)
        {
            if (effect.Type == 401)
                critical -= effect.Values[0];
            else if (MatchesEffectName(effect, effectTypeNames, "CrtUp"))
                critical += effect.SkillEffectValue;
        }
        return critical;
    }

    public static float CalculateCriticalMultiplier(
        ActorSnapshot actor,
        IReadOnlyDictionary<int, string> effectTypeNames,
        int skillCriticalDamageRate,
        int beforeRushCount,
        int battleRateFraction)
    {
        if (skillCriticalDamageRate == 0 && actor.ObservedPanel is { } panel && panel.Rush == beforeRushCount)
            return panel.CriticalMultiplier;
        int effectRate = 0;
        foreach (EffectSnapshot effect in actor.ActiveEffects)
        {
            if (!MatchesEffectName(effect, effectTypeNames, "CriticalDamageUp"))
                continue;

            effectRate += effect.Type == 2021
                ? RushCriticalRate(effect, beforeRushCount)
                : effect.SkillEffectValue;
        }

        float multiplier = BaseCriticalMultiplier + BattleRate(skillCriticalDamageRate, battleRateFraction);
        return multiplier + BattleRate(effectRate, battleRateFraction);
    }

    internal static int RushCriticalRate(EffectSnapshot effect, int rush) =>
        Math.Min(effect.Values[0] + effect.Values[1] * rush, effect.Values[2]);

    /// <summary>Returns the deployment CT range for the supported current-effect path.</summary>
    public static (int Minimum, int Maximum)? CalculateActionCtRange(
        ActorSnapshot actor,
        int battleRateFraction,
        int fieldBaseAdjustment,
        int fieldMinimumAdjustment,
        bool noteTutorial,
        TeamSnapshot? team = null,
        int? arrivalCount = null)
    {
        if (battleRateFraction <= 0)
            return null;

        int modeType = actor.IsModeAlt && FindLastEffect(actor.ActiveEffects, 720) is null ? 717 : 720;
        int baseAdjustment = fieldBaseAdjustment;
        float shortening = 0;
        float delay = 0;
        int fixedReduction = 0;
        int shortestLottery = 0;
        int returnCap = 30;
        bool unresolvedRate = false;

        foreach (EffectSnapshot effect in actor.ActiveEffects)
        {
            if (effect.Type == modeType)
                baseAdjustment += effect.Values[2];

            switch (effect.Type)
            {
                case 302: // SpdUp
                case 388: // SpdUpTransform
                    shortening += effect.Values[0];
                    break;
                case 322: // SpdUpType
                case 327: // SpdUpTypeOut
                case 390: // SpdUpTypeCount
                case 394: // SpdUpAffiliatCount
                    shortening += effect.SkillEffectValue;
                    break;
                case 402: // SpdDown
                case 444: // MagicMist
                    delay += effect.Values[0];
                    break;
                case 30002: // SpdUpValue
                    fixedReduction += effect.Values[0];
                    break;
                case 3005: // EnchantCtLottery
                    shortestLottery += effect.Values[0];
                    break;
                case 342: // SpdUpRace
                    if (effect.Values.Length >= 2
                        && ClientAdditionalStats.CountMatchingRace(team?.RaceMembers, effect.Values[1]) is int raceCount)
                        shortening += effect.Values[0] * raceCount;
                    else
                        unresolvedRate = true;
                    break;
                case 3011: // EnchantUnisonCTDown
                    if (actor.IsUnisonActive == false)
                        break;
                    if (actor.IsUnisonActive != true || team?.UnisonCtMemberCount is not int unisonCount || effect.Values.Length < 2)
                    {
                        unresolvedRate = true;
                        break;
                    }
                    if (unisonCount >= effect.Values[1])
                        shortening += effect.Values[0];
                    break;
                case 30014: // DeployNote caps the rolled CT using the committed arrival count.
                    if (effect.Suppressed || effect.IsProhibited) break;
                    if (arrivalCount == null || effect.Values.Length < 2) return null;
                    if (arrivalCount >= effect.Values[0] && effect.Values[1] > 0)
                        returnCap = Math.Min(returnCap, effect.Values[1]);
                    break;
                case 358: // MoveBackTarget
                case 376: // MoveBackTargetFix
                case 30018: // MoveBackEnemy
                    return null;
            }
        }

        if (noteTutorial)
        {
            int fixedCt = actor.Lane == 0 ? 5 : 10;
            return (fixedCt, fixedCt);
        }
        if (unresolvedRate)
            return null;

        shortening /= battleRateFraction;
        delay /= battleRateFraction;
        int lowerBound = 5 + fieldMinimumAdjustment;
        int minimum = Endpoint(actor.Unit.CtMinimum);
        int maximum = shortestLottery >= battleRateFraction ? minimum : Endpoint(actor.Unit.CtMaximum);
        return (minimum, maximum);

        int Endpoint(int configuredCt)
        {
            int basis = configuredCt + baseAdjustment;
            int adjusted = basis + (int)Math.Ceiling(basis * delay)
                - (int)Math.Ceiling(basis * shortening) - fixedReduction;
            return Math.Min(returnCap, Math.Max(lowerBound, adjusted));
        }
    }
    /// <summary>Applies the ordered battle-specific RUSH table and resolved attacker bonuses.</summary>
    public static float CalculateRushMultiplier(
        int rush,
        int rushBaseRate,
        IReadOnlyList<RushCorrection> corrections,
        int percentageBonus,
        int additiveBonus,
        int battleRateFraction)
    {
        if (rush == 0)
            return 1f;

        float rushRate = rushBaseRate;
        foreach (RushCorrection tier in corrections)
        {
            bool inTier = tier.Minimum <= rush && rush <= tier.Maximum;
            int steps = (inTier ? rush : tier.Maximum) - tier.Minimum + 1;
            rushRate += steps * tier.Rate;
            if (inTier)
                break;
        }

        float multiplier = BattleRate(percentageBonus, battleRateFraction) * rushRate;
        multiplier += additiveBonus;
        multiplier += rushRate;
        return multiplier / battleRateFraction;
    }

    private static EffectSnapshot? FindLastEffect(IReadOnlyList<EffectSnapshot> effects, int type)
    {
        for (int i = effects.Count - 1; i >= 0; i--)
        {
            if (effects[i].Type == type)
                return effects[i];
        }
        return null;
    }

    private static bool MatchesEffectName(
        EffectSnapshot effect,
        IReadOnlyDictionary<int, string> effectTypeNames,
        string group)
    {
        return effectTypeNames.TryGetValue(effect.Type, out string? name)
            && name.Contains(group, StringComparison.Ordinal)
            && !name.Contains("Passive", StringComparison.Ordinal);
    }
}
