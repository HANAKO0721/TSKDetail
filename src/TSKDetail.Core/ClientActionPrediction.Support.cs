namespace TSKDetail.Core;

public sealed partial class ClientActionPrediction
{
    // For a normal followed by EX, an effect which spends, restores or transfers gauge
    // can create another crossing after the initial cost. Unknown actions stay unresolved.
    internal static bool HasNoAdditionalExGainBeforeDamage(SkillSnapshot skill)
    {
        var effects = ClientSisterTriggers.EffectsBeforeCounter(skill).ToArray();
        int lastHit = Array.FindLastIndex(effects, effect => effect.Type is >= 100 and < 200);
        // An EX transfer after the final damage packet cannot alter its amount.
        int count = lastHit < 0 ? effects.Length : lastHit + 1;
        return (count > 0 || skill.Effects.Any(e => e.Type == 761)) && effects.Take(count).All(effect => effect.Type switch
        {
            702 or 712 or 726 or 730 or 745 => false,
            100 or 101 or 102 or 108 or 112 or 119 or 120 or 122 or 123 or 405 => true,
            319 or 400 or 414 or 417 or 443 or 701 or 737 or 738 or 755 or 30007 or 30009 or 30011 or 30018 or 30044 or 30053 => true,
            309 or 321 or 330 or 341 or 352 or 360 or 363 or 364 or 366 or 370 or 373 or 394 or 402 or 427 or 434 or 435
                or 30013 or 30017 or 30034 or 30035 or 30050 or 30057 or 30059 => true,
            _ => ClientDamageCorrections.IsVulnerabilityRate(effect.Type) || IsSupportOrDeferredEffect(effect, skill.Effects.Count)
        });
    }

    private static bool IsSupportOrDeferredEffect(SkillEffectDefinition effect, int effectCount)
    {
        return effect.Type switch
        {
            // These definitions change stats, position, HP recovery, or gauges.
            200 or 201 or 203 or 300 or 301 or 302 or 303 or 304 or 308 or 309 or 310 or 318 or 320 or 321 or 325 or 326 or 331 or 335 or 337 or 338 or 339
                or 340 or 345 or 354 or 355 or 357 or 358 or 362 or 365 or 367 or 374 or 376 or 380 or 381 or 382 or 391 or 402 or 403
                or 404 or 410 or 428 or 447 or 449 or >= 600 and <= 614 or 700 or 702 or 705 or 706 or 716 or 717 or 719 or 726 or 746 or 750 or 754
                or 30000 or 30010 or 30014 or 30022 or 30037 or 30038 or 30040 or 30041 or 30042 or 30060 or 30062 or 30064 or 30065 or 760 or 761 or 762 or 763 or 764 or 765 or 766 or 767 or 6001 => true,
            704 => IsBarrierRelease(effect),
            500 or 501 or 502 or 503 or 504 or 507 or 508 => IsTimedStatus(effect),
            703 or 707 or 709 => effect.Values.Length >= 5 && effect.Values[3] > 0 && effect.Values[3] <= effectCount,
            // These timed stats, barriers' related defenses and movement statuses register on the Note.
            307 or 316 or 324 or 341 or 349 or 350 or 353 or 371 or 372 or 375 or 399 or 413 or 420 or 427 or 432
                or 30001 or 30023 => effect is { TimeType: 0, Time: > 0 },
            // The discount can expire after a number of EX casts instead of CT.
            30028 or 30058 => effect is { TimeType: 0 or 5, Time: > 0 },
            400 => effect is { Target: 2, Apply: 0, ApplyRate: 0, TimeType: 0, Time: > 0 },
            202 => effect.Target is 2 or 21, // The selected Notes warp on the timeline.
            712 or 730 or 745 => effect.Target == 2, // These branches debit and return EX gauge.
            // GetSkillCost reads these definitions. Execute has no effect for these types.
            724 or 731 or 741 or 748 => effect is { Target: 1, Apply: 0, ApplyRate: 0 },
            _ => false
        };
    }

    private static bool IsSupportForceStun(SkillEffectDefinition effect)
    {
        if (effect is not { Type: 405, ApplyRate: 10_000, TimeType: 0, Time: 0, Values.Length: >= 3 })
            return false;
        return (effect.Target, effect.Apply, effect.Values[1], effect.Values[2]) switch
        {
            (39, 1, 5, 0) => true,
            (4, 31, 1, 0) => effect.ApplyValues.Length == 3
                && (effect.ApplyValues[0], effect.ApplyValues[1], effect.ApplyValues[2]) == (5, 0, 0),
            _ => false
        };
    }

    private static string? GetForceStunSupportIssue(BattleSnapshot battle, bool projectNormal)
    {
        // Each affected enemy can dispatch Sister 11, including Notes already stunned.
        foreach (SisterSnapshot sister in battle.Sisters)
        {
            if (sister.Unit.SisterActiveSkills.Any(skill => skill.Trigger?.Type == 11
                    && skill.Effects.Any(effect => effect.Type is not (300 or 301 or 30036 or 404 or 725)))
                && ClientSisterTriggers.CanActivateBeforeEx(sister, projectNormal) != false)
                return $"Sister {ClientSisterTriggers.SisterName(sister)} 的强制眩晕反应尚待结算";
        }
        return battle.Enemies.Any(enemy => enemy.Unit.EnemySkills.Any(skill =>
                skill.Trigger?.Type is 23 or 25 or 26 or 35 or 36 && !IsKnownSupportStunEnemyReaction(skill)))
            ? "强制眩晕可能触发尚待结算的敌方能力"
            : null;
    }

    private static bool IsKnownSupportStunEnemyReaction(SkillSnapshot skill)
        => skill is { Trigger.Type: 25, Effects.Count: 1 }
            && skill.Effects[0] is { Type: 705, Target: 1, Apply: -1, ApplyRate: -1, TimeType: 0, Time: -1 };

    private static bool IsKnownTailForceStun(SkillEffectDefinition effect, int battleRateFraction)
        => effect is { Type: 405, Apply: 1, TimeType: 0, Values.Length: >= 3 }
            && effect.ApplyRate >= battleRateFraction && effect.Values[1] > 0
            && (effect.Target, effect.Values[2]) is (1, 1) or (2 or 40, 0);
}
