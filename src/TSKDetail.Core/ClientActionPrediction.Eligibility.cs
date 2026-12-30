namespace TSKDetail.Core;

public sealed partial class ClientActionPrediction
{
    private static bool CanContinueDefeatSkill(SkillSnapshot skill)
    {
        foreach (SkillEffectDefinition effect in skill.Effects)
        {
            if (effect.Type is >= 100 and < 200)
                return effect is { Type: 100 or 101, Target: 2 };

            // The verified prefixes select allies or retain the original enemy Note through the T2/T4 Unit filter.
            if (effect is not ({ Type: 1, Target: 0 } or { Type: 300, Target: 1 or 3 or 63 }
                or { Type: 410, Target: 2 or 4, Apply: 0, ApplyRate: 0 } or { Type: 703 or 707 or 709 }))
                return false;
        }
        return false;
    }

    private static string? ValidateAction(BattleSnapshot battle, ActorSnapshot actor, ActorSnapshot target,
        ClientActionStart start, bool boundDefeatedTarget)
    {
        bool command = start == ClientActionStart.CommandBeforeNormal;
        bool knownInputs = battle.ManagedCaptureSchema is int schema
            ? schema == LiveBattleFrame.CurrentSchemaVersion
            : ClientReleaseVersion.HasSupportedLayout(battle.ClientRulesVersion ?? battle.ClientVersion);
        if (!knownInputs || battle.BattleMode is not (1 or 2 or 3 or 4 or 5 or 6 or 7) || battle.IsTutorialPlay)
            return "当前版本或战斗模式的 EX 动作规则尚待核对";
        if (battle.AttackTeam != 0 || (command ? battle.Scene != 9 : battle.Scene is not (10 or 11)))
            return command ? "EX 动作预测需要等待指令阶段的战场快照" : "EX 试算需要玩家施放前的战场快照";
        if (command)
        {
            if (battle.Command.ArrivalLanes is not { } arrivalLanes)
                return "当前行动名单尚未取得";
            if (!arrivalLanes.Contains(actor.Lane))
                return "当前角色未进入本次行动名单";
        }
        if (actor.IsDefeated || actor.IsDead || !boundDefeatedTarget && (target.IsDefeated || target.IsDead))
            return "当前攻击者或目标处于不同的行动状态";
        if (command && actor.ActiveEffects.Any(effect => effect.Type == 504))
            return "当前角色处于封印，无法选择 EX";
        if (actor.ActiveEffects.Any(effect => effect.Type == 502))
            return "当前角色处于恐慌，无法使用 EX";
        return null;
    }

    private static string? ValidateDamage(BattleSnapshot battle, ActorSnapshot actor, ActorSnapshot target, SkillSnapshot skill,
        IReadOnlyDictionary<int, string> effectTypeNames, bool projectWeak, bool allowBlockingAuras, bool forceStunSupport,
        bool resolveExHitReactions)
    {
        if (battle.FieldEffects is null) return "场地状态尚未取得";
        foreach (var field in battle.FieldEffects)
            if (!ClientFieldEffects.IsKnown(field.Type) && ClientFieldEffects.AppliesToActor(field,
                    field.TargetType == 1 ? actor : target, field.TargetType == 1) != false)
                return $"场地效果 {field.Type} 影响当前行动，规则未解析";

        if ((actor.NoteStatus & 4) != 0 && actor.ActiveEffects.FirstOrDefault(effect => effect.Type == 755)?.Values.Length is not > 0)
            return "当前超蓄力的攻击倍率尚未取得";

        if (battle.EnemyTeam.WeakHpState is not { } weakHp)
            return "敌方弱条锁血状态尚未取得";
        if (battle.EnemyTeam.WeakGauge is { IsWarning: true } && !weakHp.DamageBlocked)
            return "弱点警告与锁血状态尚未同步";
        if (weakHp.DamageBlocked && !projectWeak)
            return "当前技能的 Weak 警告逐段提交或量表参数尚未取得";
        if (weakHp.MinimumHp > 0 && !projectWeak)
            return "当前 EX 的 Weak HP 地板逐段提交尚待结算";
        if (battle.EnemyTeam.WeakGauge is { IsBreaking: true })
            return "Weak 击破正在提交";
        if (battle.EnemyTeam.Barrier is { Type: not (308 or 318 or 354 or 395 or 2016) } unknownBarrier)
            return $"敌队屏障 {unknownBarrier.Type} 的扣除与反击尚待结算";
        if (target.ActiveEffects.Any(e => e.Type == 331))
            return "所选主目标处于隐身，请选择当前可攻击目标";
        if (HasUnverifiedTargetEffects(target, allowBlockingAuras, resolveExHitReactions))
            return "当前目标存在尚待结算的承伤或受击效果";
        if (battle.Calculation.CorrectionDivisor <= 0 || battle.Calculation.RushBaseRate <= 0
            || battle.Calculation.RushCorrections.Count == 0)
            return "当前伤害和 RUSH 参数尚未取得";
        if (actor.PassiveEffects.Any(passive => passive.Effect?.Apply == 100)
            || actor.Unit.EnemySkills.Any(skill => skill.Trigger?.Type == 8)
            || battle.Players.Any(ally => ally.Unit.EnemySkills.Any(skill => skill.Trigger?.Type == 5))
            || battle.Enemies.Any(enemy => enemy.PassiveEffects.Any(passive => passive.Effect?.Apply == 106)
                || enemy.Unit.EnemySkills.Any(ability => CanTriggerUnverifiedEnemyAbility(battle, enemy, ability.Trigger)
                    && !IsDamageNeutralEnemyReaction(ability)
                    && !IsStunCleanse(ability, battle.Calculation.CorrectionDivisor)
                    && !IsEnemyReactionOutsidePlayerDamage(battle, actor, enemy, ability, skill)
                    && !HasRegisteredEnemyStatReaction(enemy, ability)
                    && !(resolveExHitReactions && IsKnownExHitReaction(ability, battle.Calculation.CorrectionDivisor))
                    && !(forceStunSupport && IsKnownSupportStunEnemyReaction(ability))
                    && !ReadEnemyRushReduction(ability, battle.Calculation.CorrectionDivisor).HasValue
                    && ability.Trigger?.Type != 24)
                || enemy.Awakening is { MaxGauge: > 0 }))
            return "攻击或受伤触发的被动效果尚待结算";
        bool KnownAttackerEffect(EffectSnapshot effect)
        {
            if (!effectTypeNames.ContainsKey(effect.Type)) return false;
            if (effect is { Type: 337, Trigger: 0, TimeType: 0, Time: > 0 }) return true;
            // The marker may outlive its team shield. Only the live shield intercepts a reflected packet.
            if (effect is { Type: 395, Target: 1, Time: > 0 } &&
                effect.SourceLane == actor.Lane && effect.SourceUnitId == actor.Unit.Id) return true;
            if (IsOpeningStunReduction(actor, effect)) return true;
            // The personal shield is consumed by incoming hits. Keep reflected damage on its own path.
            if (effect is { Type: 308, Target: 1, Trigger: 0, TimeType: 0, Time: > 0 })
                return effect.SourceUnitId == actor.Unit.Id && effect.SourceLane == actor.Lane && !resolveExHitReactions;
            // The transformation marker has no stat value. The separate 378 and 379 grants remain active.
            if (effect is { Type: 917, Target: 0, Trigger: 0, TimeType: 0, Time: > 0, SkillEffectValue: 0 })
                return actor.Awakening is { IsAwakened: true };
            return SupportedAttackerEffect(effect.Type);
        }

        if (actor.ActiveEffects.FirstOrDefault(effect => !KnownAttackerEffect(effect)) is { } unknown)
            return $"未解析的动作效果 {unknown.Type}";
        if (battle.PlayerTeam.Resonance is null && battle.Players.Any(ally => ally.ActiveEffects.Any(effect => effect.Type == 742)))
            return "队伍效果 742 的共鸣返还量尚未取得";
        // Native ATK and critical rate read the resolved 363/393 registrations.
        // A later sub-attribute cannot change the count used at grant time.
        return null;
    }

    internal static bool SupportedAttackerEffect(int type)
    {
        // The registered ATK rate is already resolved for transformation (386) and stun-count (30036).
        // It lasts until removal even if the gauge or the number of stunned enemies changes.
        // 335 registers the charge already reflected in NoteStatus. It has no separate ATK value.
        return type is 300 or 301 or 302 or 303 or 304 or 307 or 309 or 310 or 311 or 312 or 313 or 314 or 315 or 316 or 317 or 319 or 320 or 321 or 324 or 325 or 326 or 327 or 330 or 331 or 335 or 338 or 339 or 340 or 341 or 349 or 350 or 351 or 352 or 353 or 355 or 356 or 357 or 358 or 359 or 360 or 361 or 362 or 363 or 364 or 365 or 366 or 367 or 368 or 369 or 370 or 371 or 372 or 373 or 374 or 375 or 376 or 377 or 378 or 379 or 380 or 381 or 382 or 383 or 384 or 385 or 386 or 388 or 389 or 390 or 391 or 393 or 394 or 398 or 399 or 400 or 401 or 402 or 403 or 404 or 431 or 433 or 434 or 449 or 500 or 503 or 507 or 508
            or 717 or 739 or 742 or 755 or 900 or 902 or 918 or 920 or 2000 or 2001 or 2002 or 2012 or 2019 or 2022 or 2023 or 2024 or 5000 or 3000 or 3001 or 3002 or 3003 or 3004 or 30005 or 30006 or 3005 or 3006 or 3012 or 3013 or 3016 or 30000 or 30001 or 30007 or 30008 or 30009 or 30010 or 30011 or 30012 or 30013 or 30014 or 30016 or 30017 or 30019 or 30020 or 30022 or 30023 or 30027 or 30028 or 30034 or 30035 or 30036 or 30037 or 30038 or 30039 or 30040 or 30041 or 30042 or 30043 or 30044 or 30048 or 30049 or 30050 or 30051 or 30052 or 30053 or 30055 or 30056 or 30057 or 30058 or 30059 or 30060 or 30061 or 30062 or 30063 or 30064 or 30065;
    }

    private static bool IsDamageNeutralPrefix(SkillEffectDefinition effect)
    {
        return effect.Type switch
        {
            304 or 309 or 345 or 346 or 352 or 355 or 358 or 724 or 731 or 737 or 741 or 743 or 744 or 748 or 751 or 754 or 757 or 760 or 762 or 30022 or 30062 or 30064 or 30065 => effect.Target == 1 && effect.Apply == 0 && effect.ApplyRate == 0,
            // AddKnockBackValue queues the displacement. The current position still drives the packet.
            201 => effect is { Target: 2, Apply: 0, ApplyRate: 0, TimeType: 0, Time: -1, Values.Length: >= 3 }
                && effect.Values[0] == effect.Values[1] && effect.Values[2] == 1,
            303 or 327 => effect.Target == 3 && effect.Apply == 0 && effect.ApplyRate == 0,
            // Targets 34–37 cover, respectively, up to one through four lanes on the right.
            335 => effect.Target is 34 or 35 or 36 or 37 or 49 && effect.Apply == 0 && effect.ApplyRate == 0
                || (effect.Target, effect.Apply) is (35, 37) or (44, 71),
            302 => (effect.Target, effect.Apply) is (3, 29) or (3, 37) or (25, 0) or (31, 39) or (48, 71) or (50, 0) or (50, 37) or (50, 86) or (54, 0),
            404 => effect.Target == 49 && effect.Apply == 0 && effect.ApplyRate == 0, // Adjacent allies, as chosen by their lane.
            705 => effect.Target is 3 or 49 && effect.Apply == 0 && effect.ApplyRate == 0,
            338 => (effect.Target, effect.Apply) is (31, 39) or (1, 71),
            _ => false
        };
    }

    private static bool HasUnverifiedTargetEffects(ActorSnapshot target, bool allowBlockingAuras, bool resolveExHitReactions = false)
        => target.ActiveEffects.Any(effect => !(allowBlockingAuras && effect.Type is 305 or 332 or 333)
            && !(resolveExHitReactions && effect is { Type: 306 or 307 or 916, TimeType: 0 })
            && effect is not { Type: 334 or 345 or 932 or 941, Target: 1, TimeType: 0 }
            && effect is not { Type: 346, Values.Length: >= 3, TimeType: 0 }
            && effect is not { Type: 1003 or 2004, TimeType: 0, Values.Length: > 0 }
            && (effect.Type is not (300 or 301 or 302 or 303 or 304 or 308 or 318 or 319 or 345 or 354 or 367 or 400 or 401 or 402 or 403 or 404 or 410 or 411 or 413 or 414 or 415 or 416 or 417 or 419 or 420 or 421 or 422 or 425 or 426 or 427 or 428 or 429 or 430 or 432 or 433 or 434 or 435 or 436 or 438 or 439 or 441 or 443 or 445 or 446 or 447 or 449 or 500 or 501 or 502 or 503 or 504 or 507 or 508 or 423 or 437 or 440 or >= 903 and <= 915 or 919 or >= 922 and <= 931 or 933 or 935 or 939 or 940 or 941) || effect.TimeType != 0));
}
