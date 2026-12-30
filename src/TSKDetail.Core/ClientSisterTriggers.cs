namespace TSKDetail.Core;

public static class ClientSisterTriggers
{
    private const int AllyActionAfter = 2;
    private const int AllyReceivesEnemyDebuff = 9;
    private const int EnemyStun = 11;
    private const int AllyRushCount = 12;
    private const int EnemyReceivesAllyStatus = 16;
    private const int AnyAllyCritical = 17;
    private const int EnemyReceivesAllyDebuff = 25;
    private const int EnemyReceivesAllyStatusOrDebuff = 26;
    private const int ImmediateEnemyStun = 36;

    /// <summary>Projects direct team ATK effects for the normal hit's critical branch.</summary>
    public static bool TryProjectNormalCriticalBuffs(BattleSnapshot battle, int criticalRate,
        out IReadOnlyList<EffectSnapshot> buffs, out SisterSnapshot? activated, out string issue)
    {
        buffs = Array.Empty<EffectSnapshot>();
        activated = null;
        if (!TryFindReadyCriticalSister(battle, criticalRate, out SisterSnapshot? sister, out SkillSnapshot? skill, out issue))
            return false;
        if (sister is null || skill is null)
            return true;

        if (!TryCriticalGrants(battle, sister, skill, out buffs, out issue)) return false;
        activated = sister;
        return true;
    }

    internal static bool TryCriticalGrants(BattleSnapshot battle, SisterSnapshot sister, SkillSnapshot skill,
        out IReadOnlyList<EffectSnapshot> buffs, out string issue)
    {
        buffs = Array.Empty<EffectSnapshot>();
        issue = "";
        int fraction = battle.Calculation.CorrectionDivisor;
        if (fraction <= 0)
        {
            issue = "当前暴击抽取分母尚未取得";
            return false;
        }
        if (!IsFirstCriticalGrant(skill))
        {
            issue = $"Sister {SisterName(sister)} 的「{skill.Name}」暴击前效果尚待结算";
            return false;
        }

        buffs = skill.Effects.Where(e => e.Type == 300).Select(effect => ProjectStatEffect(effect, sister.Unit.Id, null)).ToArray();
        return true;
    }

    internal static bool IsFirstCriticalGrant(SkillSnapshot skill) =>
        skill.Trigger?.Type == AnyAllyCritical && skill.Effects.Count > 0 &&
        skill.Effects.Any(e => e.Type == 300) &&
        skill.Effects.All(e => e is { Type: 300 or 339 or 404, Target: 3, Apply: 0, ApplyRate: 0,
            TimeType: 0, Time: > 0, Values.Length: >= 4 } && e.Values[1] == 0 && e.Values[2] == 0 && e.Values[3] == 1 ||
            e is { Type: 705, Target: 3, Apply: 0 });

    internal static SkillSnapshot? FindReadyNormalExGainSkill(BattleSnapshot battle)
    {
        foreach (SisterSnapshot sister in battle.Sisters)
        {
            if (ReadReadyNormalExGainSkill(sister) is { } skill)
                return skill; // The native dispatcher stops at its first ready Sister.
        }
        return null;
    }

    private static SkillSnapshot? ReadReadyNormalExGainSkill(SisterSnapshot sister)
    {
        if (sister is not { MaxGauge: > 0, Unit.SisterActiveSkills.Count: 1 }
            || sister.Gauge < sister.MaxGauge)
            return null;
        SkillSnapshot skill = sister.Unit.SisterActiveSkills[0];
        if (skill.Trigger is not { Type: 27, Rate: 10_000, Values.Length: >= 1 } trigger || trigger.Values[0] <= 0
            || skill.Effects.Count == 0)
            return null;

        bool supported = skill.Effects.All(effect =>
            effect is { Type: 300 or 357, Target: 3 or 47 or 48 or 53, TimeType: 0, Time: > 0, Values.Length: >= 4 }
            && effect.Values[0] > 0 && (effect.Values[1], effect.Values[2], effect.Values[3]) == (0, 0, 1)
            && (effect is { Apply: 0, ApplyRate: 0 }
                || effect is { Apply: 45, ApplyRate: 10_000, ApplyValues.Length: 3 }));
        return supported ? skill : null;
    }

    // CheckSkillAfterSisterSkill groups 3xx and 300xx by their AtkUp names.
    internal static bool IsAttackRate(int type) => type is
        300 or 320 or 325 or 336 or 337 or 340 or 349 or 360 or 361 or 362 or 363 or 368 or 369 or 371
        or 378 or 380 or 381 or 386 or 389 or 391 or 397 or 30003 or 30009 or 30023 or 30026 or 30027
        or 30029 or 30035 or 30036 or 30037 or 30038 or 30041 or 30047 or 30048 or 30055 or 30057;

    internal static bool IsAttackEnhancement(SkillSnapshot skill) =>
        skill.Trigger is { Type: 19, Rate: 10000 } && skill.Effects.Count == 1 &&
        skill.Effects[0] is { Type: 723, Target: 3, Apply: 0, ApplyRate: 0, Values.Length: >= 2 };

    internal static SkillSnapshot? ReadyAttackEnhancement(BattleSnapshot battle, bool projectNormal) =>
        battle.Sisters.FirstOrDefault(s => s.Unit.SisterActiveSkills.Count == 1 &&
            IsAttackEnhancement(s.Unit.SisterActiveSkills[0]) && CanActivateBeforeEx(s, projectNormal) == true)
            ?.Unit.SisterActiveSkills[0];

    internal sealed class StatusReaction
    {
        internal SkillSnapshot Source { get; }
        internal EffectSnapshot? Attack { get; set; }
        internal EffectSnapshot? Vulnerability { get; set; }
        internal StatusReaction(SkillSnapshot source) => Source = source;
    }

    // Compare registration and no registration. ApplyRate alone is not the probability
    // after status resistance. Do not give those two results arbitrary weights.
    internal static StatusReaction? BeforeStatusHit(BattleSnapshot battle, ActorSnapshot actor, ActorSnapshot target,
        SkillSnapshot skill, ClientActionStart start)
    {
        if (!battle.Sisters.Any(s => s.Unit.SisterActiveSkills.Any(k => k.Trigger?.Type == EnemyReceivesAllyStatus)) ||
            skill.Effects.Count(e => e.Type is >= 100 and < 200) != 1 ||
            !skill.Effects.Any(e => e is { Type: 100, Target: 2 or 4 }) ||
            battle.EnemyTeam.Barrier != null || !ClientWeakGauge.IsBetweenWarnings(battle.EnemyTeam) ||
            start == ClientActionStart.NativeBeforeNormalSettlement || battle.Enemies.Any(e => e.Unit.EnemySkills.Count > 0 ||
                e.QueuedEffects.Count > 0 || e.PassiveEffects.Count > 0) ||
            !NormalHasNoEnemyDebuffSource(battle, actor, allowKnownRegisteredEffects: true)) return null;
        var prefix = skill.Effects.TakeWhile(e => e.Type != 100).ToArray();
        var rolls = prefix.Where(e => e.Type is >= 500 and < 600).ToArray();
        if (rolls.Length != 1 || rolls[0] is not { Apply: 1, ApplyRate: > 0, Target: 2 or 4, Time: > 0 } status ||
            prefix.Any(e => e.Type is not (300 or 402 or 500 or 501 or 502 or 503 or 504 or 507 or 508))) return null;
        bool normal = start == ClientActionStart.CommandBeforeNormal;
        StatusReaction? branch = null;
        foreach (var sister in battle.Sisters)
        {
            if (sister.Unit.SisterActiveSkills.Count != 1 || sister.Unit.SisterActiveSkills[0].Trigger?.Type is not
                (EnemyReceivesAllyStatus or EnemyReceivesAllyStatusOrDebuff or EnemyStun)) return null;
            var active = sister.Unit.SisterActiveSkills[0];
            if (active.Trigger?.Type != EnemyReceivesAllyStatus || CanActivateBeforeEx(sister, normal) == false) continue;
            if (branch != null || CanActivateBeforeEx(sister, normal) != true || active.Trigger.Rate != 10000 ||
                active.Trigger.Values.Length == 0 || active.Trigger.Values[0] > 0 && active.Trigger.Values[0] != status.Type ||
                active.Effects.Count != 1 || active.Effects[0] is not
                    { Apply: 0, TimeType: 0, Time: > 0, Values.Length: >= 4 } grant) return null;
            branch = new StatusReaction(active);
            if (grant is { Type: 404, Target: 4 })
                branch.Vulnerability = ProjectStatEffect(grant, sister.Unit.Id, null);
            else if (grant is { Type: 389, Target: 3 } && status.Target == 2 && grant.Values[1] == status.Type)
            {
                int count = battle.Enemies.Count(e => e.Lane == target.Lane || e.ActiveEffects.Any(a => a.Type == status.Type));
                branch.Attack = ProjectStatEffect(grant, sister.Unit.Id, null, grant.Values[0] * count);
            }
            else return null;
        }
        return branch;
    }

    internal static bool TryResolveOtherBeforeDamage(BattleSnapshot battle, ActorSnapshot actor, ActorSnapshot target,
        SkillSnapshot skill, ClientActionStart start, bool normalGainChecked,
        StatusReaction? status, IReadOnlyDictionary<SisterSnapshot, bool>? assumedReadiness,
        out SisterSnapshot? enhancement, out List<SisterSnapshot>? debuffSisters, out string issue)
    {
        enhancement = null;
        debuffSisters = null;
        issue = "";
        bool projectNormal = start != ClientActionStart.BeforeEx;
        bool mayGainFromSelfDamage = skill.Effects.Any(effect => effect.Type is 113 or 114
            || (effect.Type is 105 or 106 && effect.Target == 1));
        bool canBoundRush = !mayGainFromSelfDamage
            && skill.Effects.TakeWhile(effect => effect.Type is not (356 or 359 or 395 or 2016))
                .Any(effect => ClientActionPrediction.CanBoundDirectExRush(battle, effect));
        bool? outgoingStatusCannotChangeDamage = null;
        foreach (SisterSnapshot sister in battle.Sisters)
        {
            foreach (SkillSnapshot activeSkill in sister.Unit.SisterActiveSkills)
            {
                if (activeSkill == status?.Source) continue;
                int? trigger = activeSkill.Trigger?.Type;
                if (trigger == 7 && !mayGainFromSelfDamage && !battle.Enemies.Any(e => e.ActiveEffects.Any(a => a.Type is 307 or 916)
                    || e.Unit.EnemySkills.Any(k => k.Effects.Any(v => v.Type is 307 or 916)))) continue;
                // Team recovery and weight do not feed a direct hit that does not read HP.
                if (trigger == 7 && !mayGainFromSelfDamage && activeSkill.Effects.Count > 0 &&
                    activeSkill.Effects.All(e => e.Type is 2013 or 303) &&
                    (ClientActionPrediction.IsKnownSupportSkill(skill) ||
                        !skill.Effects.Any(e => e.Type is 108 or 113 or 114 or 121 || e.Apply is 2 or 3 or 23 or 24)) &&
                    !actor.ActiveEffects.Any(e => e.Type is 349 or 30060) &&
                    !battle.Sisters.Any(s => s.Unit.SisterActiveSkills.Any(k => k.Trigger?.Type is 8 or 22))) continue;
                if (trigger == AllyReceivesEnemyDebuff)
                {
                    if (!projectNormal && !mayGainFromSelfDamage && CanActivateBeforeEx(sister, false) == false)
                        continue;
                    string? risk = EnemyDebuffRiskDuringNormalAndEx(battle, actor, skill, start, mayGainFromSelfDamage);
                    if (risk is null)
                        continue;
                    issue = $"Sister {SisterName(sister)} 在本次普通攻击至 EX 间的触发尚待结算（{risk}）";
                    return false;
                }
                if (trigger is EnemyReceivesAllyStatus or EnemyReceivesAllyStatusOrDebuff
                    && NoMatchingApplicationBeforeHit(battle, actor, skill, activeSkill, start, mayGainFromSelfDamage))
                    continue;
                if (trigger is EnemyReceivesAllyDebuff or EnemyReceivesAllyStatusOrDebuff)
                {
                    if (assumedReadiness?.TryGetValue(sister, out bool active) == true && !active) continue;
                    if (!mayGainFromSelfDamage && CanActivateBeforeEx(sister, projectNormal) == false) continue;
                    if (!mayGainFromSelfDamage && KnownDebuffResponse(activeSkill) &&
                        TryDebuffWindow(battle, skill, start, trigger == EnemyReceivesAllyStatusOrDebuff, out bool beforeHit))
                    {
                        if (!beforeHit) continue;
                        (debuffSisters ??= new()).Add(sister);
                        continue;
                    }
                }
                if (trigger == EnemyReceivesAllyStatus
                    && RequiredEnemyStatusCannotOccur(battle, actor, skill, activeSkill, start, mayGainFromSelfDamage))
                    continue;
                if (trigger is EnemyReceivesAllyStatus or EnemyReceivesAllyStatusOrDebuff
                    && (outgoingStatusCannotChangeDamage ??= OutgoingStatusTriggerCannotChangeDamage(battle, actor, skill, start, mayGainFromSelfDamage)) == true)
                    continue;
                if (trigger == 27 && ClientActionPrediction.IsKnownSupportSkill(skill)
                    && skill.Effects.Any(e => e.Type is 702 or 712) && activeSkill.Effects.Count > 0
                    && activeSkill.Effects.All(effect => effect.Type is 300 or 357))
                    continue; // A refund may grant stats, but this support has no hit after the refund.
                if (trigger == 27 && (normalGainChecked && ReadReadyNormalExGainSkill(sister) is not null
                        || CanExcludeNormalExTrigger(battle, actor, skill, start, sister, activeSkill.Trigger)))
                    continue;
                // Arrival, timeline and Rumble triggers precede this action. 2 and 31 run after direct damage.
                if (trigger is 1 or AllyActionAfter or 3 or 4 or 5 or EnemyStun or AnyAllyCritical or 21 or 24 or 29 or 30 or 31 or 32 or 34 or 100 or 200 or 201 or 202 or 203)
                    continue;
                if (trigger is 13 or 14 or 15 or 28 or 33 or 35)
                    continue; // EX cost and EX-start triggers are resolved after the normal gauge event.
                if (trigger == AllyRushCount && !projectNormal && IsKnownRushSister(sister, activeSkill)
                    && ClientActionPrediction.IsKnownSupportSkill(skill))
                    continue; // The normal has already resolved. The support itself emits no damage packet.
                if (trigger == 18 && !mayGainFromSelfDamage && !skill.Effects.Any(effect => effect.Type == 411))
                    continue;
                if (activeSkill.Trigger is { Type: AllyRushCount } rushTrigger
                    && (canBoundRush || ReadLeaderSupportRushRange(battle, actor, target, skill, start) is { } range
                        && (!CanReachRushMultiple(rushTrigger, battle.PlayerTeam.Rush, range.Maximum)
                            || IsKnownRushSister(sister, activeSkill) &&
                                CanReachRushMultiple(rushTrigger, battle.PlayerTeam.Rush, range.Minimum))))
                    continue;
                if (trigger == ImmediateEnemyStun && !mayGainFromSelfDamage)
                    continue; // The resolved action can check whether the enemy stun event is reachable.
                // 19/723 reacts to a successful EX ATK registration, never to the normal
                // critical Sister's independent grant. Resolve it with the equipped EX prefix.
                if (IsAttackEnhancement(activeSkill))
                {
                    if (ClientActionPrediction.IsKnownSupportSkill(skill) || !EffectsBeforeCounter(skill)
                        .TakeWhile(e => e.Type is not (>= 100 and < 200)).Any(e => IsAttackRate(e.Type)))
                        continue;
                    if (!mayGainFromSelfDamage)
                    {
                        bool? ready = assumedReadiness?.TryGetValue(sister, out bool assumed) == true
                            ? assumed : CanActivateBeforeEx(sister, projectNormal);
                        if (ready != false) enhancement ??= sister;
                        continue;
                    }
                }
                if (trigger == 20 && (!skill.Effects.Any(effect => effect.Type is 335 or 755)
                        || ChargeStatReactionFollowsZeroDamageSupport(battle, skill, activeSkill, start, mayGainFromSelfDamage)))
                    continue;
                if (ClientActionPrediction.IsKnownSupportSkill(skill) && activeSkill.Effects.Count > 0 &&
                    (trigger == 20 && activeSkill.Effects.All(e => e.Target == 62 && e.Type is 300 or 301 or 30010 or 30048) ||
                     trigger == 22 && activeSkill.Effects.All(e => e.Type is 300 or 302 or 349 or 30027 or 705)))
                    continue;
                if (trigger == 22 && !skill.Effects.Any(effect =>
                    (effect.Type >= 10_000 ? effect.Type / 100 : effect.Type) is >= 600 and < 700))
                    continue;
                // The EX gauge gain runs after SetSkillEffect. A supported action without self damage only adds the normal gain before it.
                int? normalGain = projectNormal ? GainUpperBound(sister) : 0;
                if (trigger is AllyRushCount or EnemyReceivesAllyStatus or 18 or 19 or 20 or 22
                        or EnemyReceivesAllyDebuff or EnemyReceivesAllyStatusOrDebuff or 27 or 28
                    && !mayGainFromSelfDamage && sister.MaxGauge > 0 && sister.Gauge + normalGain < sister.MaxGauge)
                    continue;
                if (!mayGainFromSelfDamage && CanActivateBeforeEx(sister, projectNormal) == false) continue;
                issue = $"Sister {SisterName(sister)} 在本次普通攻击至 EX 间的触发尚待结算（「{activeSkill.Name}」触发 {trigger}）";
                return false;
            }
        }
        return true;
    }

    private static bool CanExcludeNormalExTrigger(BattleSnapshot battle, ActorSnapshot actor, SkillSnapshot skill,
        ClientActionStart start, SisterSnapshot sister, TriggerDefinition? trigger)
    {
        int divisor = battle.Calculation.CorrectionDivisor;
        // Only the managed command contract identifies all EX gain sources for this exclusion.
        if (battle.ManagedCaptureSchema != LiveBattleFrame.CurrentSchemaVersion ||
            trigger?.Values is not { Length: 3 } values || values[0] <= 0 || values[1] != -1 || values[2] != -1
            || divisor <= 0 || battle.Players.Any(ally => ally.ActiveEffects.Any(effect => effect is { Type: 30058, Time: > 0 })))
            return false;

        if (battle.Command is { ArrivalLanes.Count: > 1, IsSelecting: true } && battle.Command.LeaderLane != actor.Lane)
            return false;

        // Only the leader gains EX before this skill. The follower and the closing
        // Unison gain come later. No second grant can affect this damage window.
        if (HasUnopposedCommand(battle, actor, start, mayGainFromSelfDamage: false, allowOngoingRushNeutralEffects: true)
            && battle.Sisters.All(support => support.Unit.SisterActiveSkills.All(active =>
                KnownDebuffResponse(active) || IsGaugeBreakAttackGrant(active) || active.Effects.Count > 0
                    && active.Effects.All(effect => effect.Type is 300 or 301 or 357 or 360 or 362 or 363)))
            && ClientActionPrediction.HasNoAdditionalExGainBeforeDamage(skill))
            // The EX crossing is dispatched before the normal fills the Sister gauge.
            // A later follower or closing Unison may trigger it, after this skill has resolved.
            return sister.MaxGauge > 0 && sister.Gauge < sister.MaxGauge
                || battle.PlayerTeam.Ex >= values[0]
                || ClientActionPrediction.TryProjectExAtSkillStart(battle, actor, divisor, out int afterLeader, out _)
                    && afterLeader < values[0];

        if ((actor.NoteStatus & 6) != 0 || actor.Unit.AttackKind is < 1 or > 3
            || !HasUnopposedSoloNormal(battle, actor, start, mayGainFromSelfDamage: false)
            || !IsDirectHitWithAlliedEffects(skill.Effects, divisor) || skill.Effects.Any(effect => effect.Type == 335)
            || battle.Sisters.Any(sister => sister.Unit.SisterActiveSkills.Any(active =>
                active.Effects.Count == 0 || active.Effects.Any(effect => effect.Type is not (300 or 301 or 357 or 360 or 362)))))
            return false;

        // The admitted prefix has only the standard normal gain. Leave a possible
        // crossing to the existing Sister resolution.
        return ClientActionPrediction.TryProjectExAtSkillStart(battle, actor, divisor, out int afterNormal, out _)
            && afterNormal < values[0];
    }

    private static bool ChargeStatReactionFollowsZeroDamageSupport(BattleSnapshot battle, SkillSnapshot skill,
        SkillSnapshot activeSkill, ClientActionStart start, bool mayGainFromSelfDamage)
    {
        // Both triggered bonuses are registered after the normal. The current EX
        // has no direct packet whose damage either bonus could change.
        var effects = skill.Effects;
        return effects.Count == 5 && ClientActionPrediction.IsKnownSupportSkill(skill)
            && effects[0] is { Type: 380, Target: 35, Apply: 0, ApplyRate: 0 }
            && effects[1] is { Type: 302, Target: 65, Apply: 0, ApplyRate: 0 }
            && effects[2] is { Type: 703, Target: 65, Apply: 27, Values.Length: >= 4 }
            && effects[2].Values[3] == 2
            && effects[3] is { Type: 335, Target: 35, Apply: 0, ApplyRate: 0 }
            && effects[4] is { Type: 201, Target: 21, Apply: 0, ApplyRate: 0 }
            && activeSkill.Effects.Count == 2
            && activeSkill.Effects[0] is { Type: 30010, Target: 62, Apply: 0, ApplyRate: 0, TimeType: 0, Time: > 0 }
            && activeSkill.Effects[1] is { Type: 30048, Target: 62, Apply: 0, ApplyRate: 0, TimeType: 0, Time: > 0 }
            && EnemyReactionRisk(battle, start, mayGainFromSelfDamage) is null;
    }

    private static string? EnemyDebuffRiskDuringNormalAndEx(BattleSnapshot battle, ActorSnapshot actor, SkillSnapshot skill,
        ClientActionStart start, bool mayGainFromSelfDamage) =>
        EnemyReactionRisk(battle, start, mayGainFromSelfDamage, allowOngoingNonReactiveDebuffs: true,
            allowOngoingRushNeutralEffects: true) ??
        (ClientActionPrediction.IsKnownSupportSkill(skill) || IsDirectOutgoingEx(actor, skill, battle.Calculation.CorrectionDivisor)
            ? null : "本次 EX 的附加效果尚未排除");

    // A Weak effect is cast by the boss. Its own speed reduction and stun
    // cannot dispatch the player's outgoing debuff or ailment events.
    internal static bool CanSeparateWeakResponse(BattleSnapshot battle)
    {
        var team = battle.EnemyTeam;
        if (ClientWeakGauge.IsBetweenWarnings(team)) return true;
        if (team.WeakGauge is not { IsWarning: true, IsBreaking: false } gauge ||
            team.WeakHpState?.DamageBlocked != true) return false;
        var boss = battle.Enemies.FirstOrDefault(e => e.Lane == gauge.BossLane);
        return boss != null && boss.Unit.WeakGaugeSkills.Where(k => k.WeakId == gauge.WeakSkillId)
            .All(k => k.Effects.All(e => e.Type == 760 || e is { Type: 405, Target: 1 or 3 }
                or { Type: 402, Target: 1 or 3, TimeType: 0, Time: > 0 }
                || e is { Type: 404, Target: 4, TimeType: 0, Time: > 0 } && CanSeparateIncomingDebuff(battle)));
    }

    private static bool CanSeparateIncomingDebuff(BattleSnapshot battle)
    {
        foreach (var sister in battle.Sisters)
        {
            if (CanActivateBeforeEx(sister, true) == false) continue;
            foreach (var skill in sister.Unit.SisterActiveSkills.Where(s => s.Trigger?.Type == AllyReceivesEnemyDebuff))
            {
                // Removing an older attack penalty could change the current EX.
                // Defer that case until the actual cleanse is visible.
                if (skill.Effects.Count == 0 || skill.Effects.Any(e =>
                        !IsSingleCleanse(e) && e is not { Type: 304, Target: 3, Apply: 0 }) ||
                    skill.Effects.Any(IsSingleCleanse) &&
                        battle.Players.Any(p => p.ActiveEffects.Any(ClientActionPrediction.CanCleanse)))
                    return false;
            }
        }
        return true;
    }

    internal static bool IsSingleCleanse(SkillEffectDefinition e) =>
        e is { Type: 700, Target: 3, Apply: 0, Values.Length: >= 2 } && e.Values[0] == 1 && e.Values[1] == 1;

    private static string? EnemyReactionRisk(BattleSnapshot battle, ClientActionStart start, bool mayGainFromSelfDamage,
        bool allowOngoingNonReactiveDebuffs = false,
        bool allowOngoingRaceVulnerability = false, bool allowOngoingRushNeutralEffects = false)
    {
        if (battle.BattleMode is < 1 or > 7)
            return "当前战斗模式的敌方反应尚未排除";
        // A command forecast chooses the arriving actor as leader. The leader resolves normal and
        // EX before the other arrivals attack and before the closing Unison attack.
        // Once EX is bound the acting member and all effects from its normal
        // are already known, even during a multi-member action.
        if (start == ClientActionStart.NativeBeforeNormalSettlement && battle.Command.ArrivalLanes is not { Count: 1 })
            return "领队与随员的当前结算顺序尚未取得";
        if (mayGainFromSelfDamage)
            return "本次 EX 可能扣减己方 HP";
        if (battle.FieldEffects is null || battle.FieldEffects.Any(f => !ClientFieldEffects.IsKnown(f.Type)))
            return "战场或敌方场地效果尚未排除";
        // A 318 HP barrier absorbs damage. Its source skill list is present even
        // when nothing is dispatched on hit. ClientHitOutcome handles absorption.
        if (battle.EnemyTeam.Barrier is { Type: not 318 })
            return "敌方屏障的反击或附加效果尚未排除";
        if (!CanSeparateWeakResponse(battle))
            return "敌方 Weak 反应尚未排除";
        // Existing timed speed-down, panic and vulnerability do not reapply on hit.
        // Poison damage is a later NoteUpdate event, not a new poison application during this hit.
        if (battle.Enemies.Any(enemy => enemy.ActiveEffects.Any(effect =>
                !(battle.EnemyTeam.Barrier?.Type == 318 && effect is
                    { Type: 318, Target: 1, Apply: 0, ApplyRate: 0, TimeType: 0, Time: > 0, Trigger: 0 })
                && (!allowOngoingRaceVulnerability || effect is not { Type: 420, TimeType: 0, Time: > 0, Trigger: 0 })
                && (!allowOngoingRushNeutralEffects || !IsKnownRushNeutralEnemyEffect(effect))
                && (!allowOngoingNonReactiveDebuffs || effect is not
                    ({ Type: 402 or 502, TimeType: 0, Trigger: 0 }
                    or { Type: 404 or 434 or 443 or 500, TimeType: 0, Time: > 0, Trigger: 0 }))) || enemy.PassiveEffects.Count > 0
            || enemy.QueuedEffects.Count > 0 || enemy.Unit.EnemySkills.Any(EnemyCanRespond)
            || enemy.Awakening is { MaxGauge: > 0 }))
            return "敌方反应尚未排除";

        return null;
    }

    private static bool EnemyCanRespond(SkillSnapshot ability) => ability.Trigger?.Type switch
    {
        1 or 7 or 8 or 10 or 18 or 19 or 24 => false,
        25 => !ClientActionPrediction.MovesSelfAfterStun(ability),
        2 or 6 or 11 or 12 or 13 or 23 => ability.Effects.Any(e => e.Type is not (300 or 302 or 303 or 304 or 334 or 345 or 1003 or 2004)),
        _ => true
    };

    private static bool IsKnownRushNeutralEnemyEffect(EffectSnapshot effect)
        // The registered effects modify stats or recovery in the existing calculation.
        // They do not dispatch more hits during the player's one normal and support EX.
        => effect is { Type: 334 or 345 or 932 or 941 or 1003 or 2004, Target: 1 or 3 }
            or { Type: 909, Target: 1, Trigger: 1 or 18, TimeType: 0, Time: > 0 }
            or { Type: 915, TimeType: 0, Trigger: 0 or 1 or 18 }
            or { Type: 922 or 923 or 924 or 928 or 930 or 931 or 939, Target: 1, TimeType: 0 }
            || effect is { TimeType: 0, Time: > 0, Trigger: 0 }
            && (ClientDamageCorrections.IsVulnerabilityRate(effect.Type)
                || effect is { Type: 300, Target: 3, Apply: 0, ApplyRate: 0 }
                    or { Type: 400, Target: 2, Apply: 0, ApplyRate: 0 }
                    or { Type: 301 or 302, Target: 1, Apply: 0, ApplyRate: 0 }
                    or { Type: 403 } // Already registered weight changes do not send EX or RUSH.
                    or { Type: 413 or 414, Target: 2 } // Existing charm and marks do not add RUSH.
                    or { Type: 501 or 503 or 507, Target: 2 or 4 or 21, Apply: 1, ApplyRate: > 0 }
                    or { Type: 508, Target: 2 or 4, Apply: 1, ApplyRate: > 0 });

    private static bool AddsOneAlliedSpecificGauge(SkillEffectDefinition effect)
        // Gauge fill is recorded now. CheckTurnStart is where the native awakening state changes.
        => effect is { Type: 719, Target: 48, Apply: 0, ApplyRate: 0, TimeType: 0, Time: -1, Values.Length: >= 1 }
            && effect.Values[0] == 1;

    internal static IEnumerable<SkillEffectDefinition> EffectsBeforeCounter(SkillSnapshot skill)
        // The verified 356/359/395/2016/761 markers arm their deferred suffix and stop SetSkillEffect.
        => skill.Effects.TakeWhile(effect => effect is not
            ({ Type: 356 or 359 or 395 or 2016, Target: 1, Apply: 0, ApplyRate: 0 } or { Type: 761 }));

    private static bool IsAlliedSupportOverwrite(SkillEffectDefinition effect, SkillSnapshot skill)
    {
        if (effect is not { Type: 703, ApplyRate: 10000, Values.Length: >= 4 } ||
            effect.Values[3] <= 0 || effect.Values[3] > skill.Effects.Count) return false;
        var original = skill.Effects[effect.Values[3] - 1];
        // An overwrite of allied speed, position or next-cast price does not add a RUSH packet.
        return original.Target == effect.Target && (original.Type, effect.Apply) is
            (705, 10 or 73) or (302, 10) or (338, 56);
    }

    private static bool IsOwnDeferredCounterFlag(ActorSnapshot actor, EffectSnapshot effect)
        // 356 and 359 respond to an incoming hit. 30022 responds to a different ally's EX.
        => effect is { Type: 356 or 359 or 30022, Target: 1, Apply: 0, ApplyRate: 0, TimeType: 0, Time: > 0, Trigger: 0 }
            && effect.SourceLane == actor.Lane && effect.SourceUnitId == actor.Unit.Id;

    private static bool HasOtherAllyExCounter(BattleSnapshot battle, ActorSnapshot actor)
        => battle.Players.Any(ally => ally.Lane != actor.Lane && ally.ActiveEffects.Any(effect => effect.Type == 30022));

    private static bool HasPendingAllyReaction(ActorSnapshot ally) =>
        ally.QueuedEffects.Count > 0 || ally.Unit.EnemySkills.Any(ability =>
            // Opening gauge, secondary race and defensive passives have already run.
            ability.Trigger?.Type != 1 || ability.Effects.Count == 0
            || ability.Effects.Any(effect => effect is not
                { Type: 719 or 304 or 377 or 1003, Target: 1, TimeType: 0, Time: 9999, Apply: 0, ApplyRate: -1 }));

    private static bool PendingRegistration(EffectSnapshot e) => e.Trigger != 0 &&
        e is not { Type: 304 or 377 or 1003, Trigger: 1, Target: 1, TimeMaximum: 9999 };

    private static bool NormalHasNoEnemyDebuffSource(BattleSnapshot battle, ActorSnapshot actor,
        bool allowOwnCounters = false, bool allowKnownRegisteredEffects = false) =>
        !battle.Players.Any(HasPendingAllyReaction)
        && actor.ActiveEffects.All(effect => effect.Type is 300 or 301 or 302 or 304 or 310 or 363 or 380 or 391 or 393 or 900 or 920 or 3005 or 3006 or 3008 or 3016
            || effect is { Type: 325, Target: 48, TimeType: 0, Time: > 0, Trigger: 0, Apply: 0, ApplyRate: 0 }
            || effect is { Type: 362 or 364 or 2000, TimeType: 0, Time: > 0, Trigger: 0, Apply: 0, ApplyRate: 0 }
            || allowKnownRegisteredEffects && ClientActionPrediction.IsOpeningStunReduction(actor, effect)
            || allowKnownRegisteredEffects && effect is { TimeType: 0, Time: > 0, Trigger: 0 } and
                ({ Type: 311 or 320 or 321 or 337 or 339 or 352 or 357 or 367 or 368 or 374 or 389 or 403 or 404 or 507 or 739 or 30000 or 30028 or 30037 or 30038 or 30057 } or { Type: 309 or 331 or 355 or 394, Target: 1, Apply: 0, ApplyRate: 0 })
            || allowOwnCounters && IsOwnDeferredCounterFlag(actor, effect))
        && actor.PassiveEffects.All(passive => passive.Effect is { Trigger: 0, Type: 300 or 301 or 311 or 900 or 920 or 3005 or 3006 or 3008 or 3016 });

    private static (int Minimum, int Maximum, double BonusProbability)? ReadLeaderSupportRushRange(BattleSnapshot battle, ActorSnapshot actor, ActorSnapshot target,
        SkillSnapshot skill, ClientActionStart start)
    {
        // These support definitions register stats, charge, move or cleanse allies, heal, or transfer EX.
        // The leader's normal and EX precede the other arrivals and the closing Unison hit.
        // During selection, only the native leader can provide this action prefix.
        if (!ClientActionPrediction.IsKnownSupportSkill(skill)
            || EffectsBeforeCounter(skill).Any(e => e.Type is 703 or 707 or 709 &&
                !IsAlliedSupportOverwrite(e, skill) && !ClientActionPrediction.IsSupportedOverwrite(e, skill.Effects, battle.Calculation.CorrectionDivisor))
            || battle.Command is { ArrivalLanes.Count: > 1, IsSelecting: true } && battle.Command.LeaderLane != actor.Lane
            || !HasUnopposedCommand(battle, actor, start, mayGainFromSelfDamage: false, allowOngoingRushNeutralEffects: true)
            || battle.PlayerTeam.HasFlameWorld != false || target.Unit.Role == 3
            || battle.Players.Any(HasPendingAllyReaction)
            || actor.ActiveEffects.Any(effect => PendingRegistration(effect)
                || (effect.Type is 356 or 359 or 395 or 2016 or 30022)
                    && (!IsOwnDeferredCounterFlag(actor, effect) || HasOtherAllyExCounter(battle, actor))
                || !ClientActionPrediction.SupportedAttackerEffect(effect.Type)
                    && !ClientActionPrediction.IsOpeningStunReduction(actor, effect)
                    && effect is not { Type: 30061, Target: 1, SkillEffectValue: 0 })
            || battle.Sisters.Any(sister => CanActivateBeforeEx(sister, true) != false
                && sister.Unit.SisterActiveSkills.Any(active => active.Effects.Any(effect => effect.Type is 759 or >= 100 and < 200))))
            return null;

        return ClientActionPrediction.ReadNormalRushRange(battle, actor, target, null);
    }

    private static bool HasUnopposedSoloNormal(BattleSnapshot battle, ActorSnapshot actor, ClientActionStart start, bool mayGainFromSelfDamage) =>
        HasUnopposedSoloCommand(battle, actor, start, mayGainFromSelfDamage) && NormalHasNoEnemyDebuffSource(battle, actor);

    private static bool HasUnopposedSoloCommand(BattleSnapshot battle, ActorSnapshot actor, ClientActionStart start,
        bool mayGainFromSelfDamage) =>
        battle.Command.ArrivalLanes is { Count: 1 } && HasUnopposedCommand(battle, actor, start, mayGainFromSelfDamage);

    private static bool HasUnopposedCommand(BattleSnapshot battle, ActorSnapshot actor, ClientActionStart start,
        bool mayGainFromSelfDamage, bool allowOngoingRushNeutralEffects = false) =>
        start == ClientActionStart.CommandBeforeNormal
        && battle.Command.ArrivalLanes?.Contains(actor.Lane) == true
        && EnemyReactionRisk(battle, start, mayGainFromSelfDamage, allowOngoingNonReactiveDebuffs: true,
            allowOngoingRushNeutralEffects: allowOngoingRushNeutralEffects) is null
        && battle.Players.All(ally => ally.PassiveEffects.All(passive => passive.Effect is { Trigger: 0 }));

    // A trigger reacts to a fresh application. Existing effects and conditions which only
    // inspect them do not emit that event. A stat grant after the last hit affects the next actor.
    private static bool NoMatchingApplicationBeforeHit(BattleSnapshot battle, ActorSnapshot actor,
        SkillSnapshot skill, SkillSnapshot active, ClientActionStart start, bool selfDamage)
    {
        if (active.Trigger is not { Values.Length: > 0 } trigger || selfDamage ||
            active.Effects.Count == 0 || active.Effects.Any(e => e.Type is not (300 or 331 or 362 or 389 or 404 or 705)) ||
            (start == ClientActionStart.BeforeEx
                ? EnemyReactionRisk(battle, start, false, allowOngoingNonReactiveDebuffs: true, allowOngoingRushNeutralEffects: true) != null
                : !HasUnopposedCommand(battle, actor, start, false, allowOngoingRushNeutralEffects: true) ||
                  !NormalHasNoEnemyDebuffSource(battle, actor, allowKnownRegisteredEffects: true)) ||
            battle.Players.Any(p => p.ActiveEffects.Any(e => e.Type is 356 or 359 or 395 or 2016 or 30022))) return false;

        bool Relevant(SkillEffectDefinition e) => e.Type switch
        {
            >= 500 and < 600 =>
                (trigger.Type != EnemyReceivesAllyStatus || trigger.Values[0] <= 0 || e.Type == trigger.Values[0]),
            >= 400 and < 500 => trigger.Type != EnemyReceivesAllyStatus && e.Target != 1,
            _ => false
        };
        if (battle.Sisters.Any(sister => CanActivateBeforeEx(sister, true) != false &&
            sister.Unit.SisterActiveSkills.Any(other => other != active
                && other.Trigger?.Type is not (EnemyReceivesAllyStatus or EnemyReceivesAllyStatusOrDebuff)
                && other.Effects.Any(Relevant)))) return false;
        bool application = false, hit = false;
        foreach (var e in EffectsBeforeCounter(skill))
        {
            if (e.Type is >= 100 and < 200)
            {
                if (application || e.Type is not (100 or 101)) return false;
                hit = true;
            }
            else if (Relevant(e))
            {
                if (!hit && trigger.Type == EnemyReceivesAllyStatus && trigger.Values[0] == 0) return false;
                application = true;
            }
            else if (e.Type is not (200 or 201 or 202 or 300 or 301 or 302 or 303 or 304 or 307 or 308 or 309 or 310 or 320 or 331 or 335 or 338 or 339 or 340 or 357 or 358
                or 360 or 362 or 363 or 367 or 380 or 389 or 391 or 402 or 404 or 410 or 411 or 420 or 500 or 501 or 502 or 503 or 504 or 507 or 508
                or 601 or 608 or 702 or 703 or 705 or 707 or 709 or 743 or 30013)) return false;
        }
        return true;
    }

    private static bool RequiredEnemyStatusCannotOccur(BattleSnapshot battle, ActorSnapshot actor, SkillSnapshot skill,
        SkillSnapshot activeSkill, ClientActionStart start, bool mayGainFromSelfDamage)
    {
        if (activeSkill.Trigger?.Values is not { Length: 3 } filter
            || filter[0] is not (500 or 501 or 502 or 503 or 504 or 507 or 508) || filter[1] != -1 || filter[2] != -1
            || !HasUnopposedSoloNormal(battle, actor, start, mayGainFromSelfDamage)
            || battle.Players.Any(ally => ally.ActiveEffects.Any(effect => effect.Type is 356 or 359 or 30022)))
            return false;

        // A qualified Type16 matches the applied status, not the status read by an EX condition.
        // Other ready Sisters may still have their own events, such as Putra's stun response.
        return skill.Effects.Count > 0 && skill.Effects.All(LeavesRequiredStatusUnapplied)
            && battle.Sisters.All(sister => CanActivateBeforeEx(sister, true) == false
                || sister.Unit.SisterActiveSkills.All(candidate => ReferenceEquals(candidate, activeSkill)
                    || candidate.Effects.Count > 0 && candidate.Effects.All(LeavesRequiredStatusUnapplied)));

        bool LeavesRequiredStatusUnapplied(SkillEffectDefinition effect) => (effect.Type, effect.Target) switch
        {
            (500 or 501 or 502 or 503 or 504 or 507 or 508, 2 or 4 or 21 or 27) => effect.Type != filter[0]
                && effect is { Apply: 1, TimeType: 0, Time: > 0 },
            (300, 56) or (302 or 357, 48) or (404, 59) => effect is { Apply: 0, ApplyRate: 0, TimeType: 0, Time: > 0 },
            (100, 4) or (705, 48) or (725, 59) => effect is { Apply: 0, ApplyRate: 0 },
            (702, 4) => effect is { Apply: 32, ApplyValues.Length: 3, TimeType: 0, Time: -1 }
                && effect.ApplyRate == battle.Calculation.CorrectionDivisor
                && (effect.ApplyValues[0], effect.ApplyValues[1], effect.ApplyValues[2]) == (500, 0, 0),
            _ => false
        };
    }

    private static bool OutgoingStatusTriggerCannotChangeDamage(BattleSnapshot battle, ActorSnapshot actor,
        SkillSnapshot skill, ClientActionStart start, bool mayGainFromSelfDamage)
    {
        if (!HasUnopposedSoloNormal(battle, actor, start, mayGainFromSelfDamage)
            || battle.Sisters.Any(sister => sister.Unit.SisterActiveSkills.Any(active =>
                    active.Trigger?.Type is not (EnemyReceivesAllyStatus or EnemyReceivesAllyStatusOrDebuff))
                && CanActivateBeforeEx(sister, true) != false))
            return false;

        // The projected normal cannot apply an enemy status. An EX-gain registration may
        // precede the sole direct packet; adjacent charge and the observed poison are tails.
        var effects = skill.Effects;
        int packet = 0;
        while (packet < effects.Count && effects[packet] is { Type: 339, Target: 1, Apply: 0, ApplyRate: 0, TimeType: 0, Time: > 0 })
            packet++;
        if (packet == effects.Count || effects[packet] is not { Type: 100, Target: 2, Apply: 0, ApplyRate: 0, Values.Length: >= 3 })
            return false;

        bool hasPoison = false;
        foreach (SkillEffectDefinition effect in effects.Skip(packet + 1))
        {
            if (effect is { Type: 500, Target: 2, Apply: 1, TimeType: 0, Time: > 0 })
                hasPoison = true;
            else if (effect is not ({ Type: 335, Target: 30 or 34, Apply: 27 }
                or { Type: 705, Target: 25, Apply: 28 } or { Type: 705, Target: 30, Apply: 0, ApplyRate: 0 }))
                return false;
        }
        // The CT43 poison registered both Sisters after the packet. Limit the tail to
        // registrations of the observed kinds, with no direct Sister damage to add.
        return !hasPoison || battle.Sisters.SelectMany(sister => sister.Unit.SisterActiveSkills)
            .Where(active => active.Trigger?.Type is EnemyReceivesAllyStatus or EnemyReceivesAllyStatusOrDebuff)
            .All(active => active.Effects.Count > 0 && active.Effects.All(effect =>
                effect is { Apply: 0, ApplyRate: 0 } && (effect.Type, effect.Target) is (404, 4) or (362, 3) or (331, 305) or (705, 3)));
    }

    // CheckSkillAfterSisterSkill dispatches on the effect family and the two
    // teams. An enemy-directed 4xx grant differs from a 5xx ailment or a self cost.
    internal static bool IsDebuffType(int type) =>
        (type >= 10000 ? type / 100 : type) is >= 400 and < 500;

    internal static bool IsEnemyDebuff(SkillEffectDefinition effect) =>
        IsDebuffType(effect.Type) && effect.Target is 2 or 4 or 20 or 21 or 27 or 40 or 45 or 58 or 59;

    internal static bool IsFrontCharm(SkillEffectDefinition effect) =>
        effect is { Type: 413, Target: 58, Apply: 0, ApplyRate: 0, TimeType: 0, Time: > 0,
            TargetValues.Length: > 0, Values.Length: >= 4 } && effect.TargetValues[0] == 1;

    private static bool KnownDebuffResponse(SkillSnapshot active) =>
        active.Trigger is { Type: EnemyReceivesAllyDebuff or EnemyReceivesAllyStatusOrDebuff, Rate: 10000 } &&
        active.Effects.Count > 0 &&
        active.Effects.All(e => IsFrontCharm(e) || e switch
        {
            { Type: 300 or 301 or 357, Target: 3 or 47 or 48 or 50 or 53 or 54 or 60 or 65 or 67,
                TimeType: 0, Time: > 0, Values.Length: >= 4 } => e.Values[3] == 1 &&
                (e is { Apply: 0, ApplyRate: 0 } || e is { Apply: 45, ApplyRate: 10000, ApplyValues.Length: >= 3 }),
            { Type: 362, Target: 3, Apply: 0, ApplyRate: 0, TimeType: 0, Time: > 0, Values.Length: >= 4 } => true,
            { Type: 331, Target: 305, Apply: 0, ApplyRate: 0 } => true,
            { Type: 705, Target: 3 or 50, Apply: 0, ApplyRate: 0 } => true,
            _ => false
        });

    private static bool IsEnemyDebuffType(int type) => type is >= 400 and < 600;
    private static bool CanInspectDebuffPrefix(BattleSnapshot battle, ClientActionStart start) =>
        battle.BattleMode is >= 1 and <= 7 &&
        start is ClientActionStart.BeforeEx or ClientActionStart.CommandBeforeNormal &&
        battle.EnemyTeam.Barrier is null or { Type: 318 } && CanSeparateWeakResponse(battle) &&
        battle.FieldEffects != null && battle.FieldEffects.All(f => ClientFieldEffects.IsKnown(f.Type)) &&
        !battle.Players.Any(p => p.ActiveEffects.Any(PendingRegistration) ||
            p.PassiveEffects.Any(e => e.Effect is { Trigger: not 0 } effect && IsEnemyDebuffType(effect.Type))) &&
        !battle.Enemies.Any(p => p.ActiveEffects.Any(e => ClientActionPrediction.HasUnresolvedHitTrigger(e) || e.Type is 306 or 307 or 331) ||
            p.QueuedEffects.Count > 0 || p.Unit.EnemySkills.Any(k => EnemyCanRespond(k) && k.Effects.Any(IsEnemyDebuff))) &&
        !battle.Sisters.Any(s => s.Unit.SisterActiveSkills.Any(k => k.Trigger?.Type == ImmediateEnemyStun && !IsGaugeBreakAttackGrant(k))) &&
        (start == ClientActionStart.BeforeEx || !battle.Players.Any(HasPendingAllyReaction));

    // A Sister's own ExecuteActiveSkill does not call CheckSkillAfterSisterSkill.
    // Its 4xx effects still apply, but do not dispatch another 25 or 26.
    // Check effect order once, independently of the cast's name or the positions
    // of unrelated buffs. Only the successfully resolved prefix can boost the hit.
    private static bool TryDebuffWindow(BattleSnapshot battle, SkillSnapshot skill,
        ClientActionStart start, bool includeStatus, out bool beforeHit)
    {
        beforeHit = false;
        if (!CanInspectDebuffPrefix(battle, start)) return false;
        bool hit = false;
        foreach (var effect in EffectsBeforeCounter(skill))
        {
            if (effect.Type is 703 or 707 or 709)
            {
                int index = effect.Values.ElementAtOrDefault(3) - 1;
                if (index < 0 || index >= skill.Effects.Count) return false;
                var destination = skill.Effects[index];
                if (destination.Type is >= 100 and < 200 &&
                    (destination.Target != effect.Target ||
                    !ClientActionPrediction.IsSupportedOverwrite(effect, skill.Effects, battle.Calculation.CorrectionDivisor) &&
                    !ClientActionPrediction.IsRecipientDamageOverwrite(effect, skill.Effects, battle.Calculation.CorrectionDivisor)))
                    return false;
            }
            if (effect.Type is >= 100 and < 200)
            {
                if (hit || effect.Target == 1) return false;
                hit = true;
            }
            else if (!hit && IsEnemyDebuff(effect))
            {
                if (effect.Values.Length < 4 && effect.Type != 413 || effect.Apply != 0 && effect.ApplyRate < battle.Calculation.CorrectionDivisor)
                    return false;
                beforeHit = true;
            }
            else if (includeStatus && !hit && effect.Type is >= 500 and < 600 && effect.Target != 1)
                beforeHit = true;
        }
        beforeHit &= hit;
        return true;
    }

    private static bool IsDamage(SkillEffectDefinition effect, int laneTarget) =>
        effect is { Type: 100, Apply: 0, ApplyRate: 0, Values.Length: >= 3 } && effect.Target == laneTarget;

    private static bool IsDirectHitWithAlliedEffects(IReadOnlyList<SkillEffectDefinition> effects, int fraction)
    {
        int hitIndex = -1;
        for (int index = 0; index < effects.Count; index++)
        {
            SkillEffectDefinition effect = effects[index];
            if (hitIndex < 0 && (IsDamage(effect, 4) || effects.Count > 1 && IsDamage(effect, 2)))
            {
                hitIndex = index;
                continue;
            }
            if ((effect.Type, effect.Target) is (301 or 302 or 325 or 30010, 48) or (338 or 367, 1) or (300, 3) or (335, 44))
                continue;
            if (hitIndex >= 0 && effect is { Type: 705 } && effect.Target is 3 or 48)
                continue;
            if (hitIndex >= 0 && effect is { Type: 703, Target: 48, Apply: 71 }
                && ClientActionPrediction.IsSupportedOverwrite(effect, effects, fraction)
                && effect.Values[3] - 1 > hitIndex
                && effects[effect.Values[3] - 1] is { Type: 705, Target: 48, Apply: 0, ApplyRate: 0 })
                continue;
            return false;
        }
        return hitIndex >= 0;
    }

    private static bool IsDirectOutgoingEx(ActorSnapshot actor, SkillSnapshot skill, int fraction) =>
        ClientActionPrediction.CurrentDamageEffects(actor, skill, fraction).Count() == 1
        && skill.Effects.All(effect => (effect.Type, effect.Target) switch
        {
            (100 or 101 or 108 or 123, 2 or 4) or (100 or 101, 21) or (111, 4) => effect is { Apply: 0, ApplyRate: 0, Values.Length: >= 3 }
                || effect is { Type: 100, Values.Length: >= 3 } && ClientActionPrediction.IsFormCondition(effect, fraction),
            (715, 2) or (405, 21) => ClientActionPrediction.IsFormCondition(effect, fraction),
            (402, 1) => effect is { Apply: 0, ApplyRate: 0, TimeType: 0, Time: > 0 },
            (300 or 301 or 302 or 338 or 339 or 340 or 391 or 705 or 760, 1 or 3 or 31 or 47 or 48 or 49 or 50 or 56) => true,
            // An allied ATK multiplier, an outgoing vulnerability and a RUSH
            // price rule do not apply an enemy-origin debuff to a player.
            (362, 50) or (420, 4) => effect.Apply is 0 or 86,
            (743, 1) => true,
            (357 or 363 or 367 or 30013 or 30044, 1) or (357, 55) =>
                effect is { Apply: 0, ApplyRate: 0, TimeType: 0, Time: > 0 },
            (367, 49) => effect is { Apply: 57, TimeType: 0, Time: > 0 } && effect.ApplyRate >= fraction,
            // The HP condition replaces the selected enemy's damage multiplier.
            (703, 2) => effect.Apply == 5 && ClientActionPrediction.IsSupportedOverwrite(effect, skill.Effects, fraction)
                && skill.Effects[effect.Values[3] - 1] is { Type: 100, Target: 2 },
            (707, 1) => effect.Apply is 32 or 86
                && skill.Effects.ElementAtOrDefault(effect.Values.ElementAtOrDefault(3) - 1) is { Type: 357 or 30013, Target: 1 }
                && ClientActionPrediction.IsSupportedOverwrite(effect, skill.Effects, fraction),
            (705, 35) => effect is { Apply: 0, ApplyRate: 0 }, // Only the caster's two right-hand allies.
            (443, 2) => effect is { Apply: 0, ApplyRate: 0, TimeType: 0, Time: > 0 },
            (426, 4) => effect.Apply == 53,
            (434, 2 or 4 or 21) or (404, 4) => effect is { Apply: 0, ApplyRate: 0, TimeType: 0, Time: > 0 },
            // The electrified-enemy condition modifies only the existing enemy vulnerability definition.
            (707, 4) => effect.Apply == 42
                && skill.Effects.ElementAtOrDefault(effect.Values.ElementAtOrDefault(3) - 1) is { Type: 404, Target: 4 }
                && ClientActionPrediction.IsSupportedOverwrite(effect, skill.Effects, fraction),
            _ => false
        });

    private static int? GainUpperBound(SisterSnapshot sister) => sister.SimulatedHighGain == false
        ? sister.NormalAttackGaugeGainMinimum : sister.NormalAttackGaugeGainMaximum;

    internal static bool? CanActivateBeforeEx(SisterSnapshot sister, bool projectNormal, bool resetBeforeGain = false)
    {
        if (sister.MaxGauge <= 0)
            return null;
        int gauge = resetBeforeGain ? 0 : sister.Gauge;
        if (gauge >= sister.MaxGauge)
            return true;
        if (!projectNormal || sister.NormalAttackGaugeGainRuleCount == 0
            || sister.NormalAttackGaugeGainMaximum is int max && gauge + max < sister.MaxGauge)
            return false;
        if (sister.NormalAttackGaugeGainMinimum is int min && gauge + min >= sister.MaxGauge) return true;
        return sister.NormalAttackGaugeGainMinimum.HasValue && sister.NormalAttackGaugeGainMaximum.HasValue
            ? sister.SimulatedHighGain : null;
    }

    // CheckAllyDesignationTypeAndEx: V1 selects the predicate; V3 restricts the EX slot.
    internal static bool? MatchesExDesignation(ActorSnapshot actor, int slot, TriggerDefinition trigger)
    {
        int[] v = trigger.Values;
        if (v.Length < 3) return null;
        if (v[2] is 1 or 2 && v[2] != slot) return false;
        return v[0] switch
        {
            1 => ClientAttributeFormula.MatchesActorAttribute(actor, v[1], false),
            2 => actor.Unit.Camp == v[1] || (actor.StarPowerMask & 2) != 0 ? true
                : actor.RaceState == null ? null : actor.RaceState.AdditionalRace == v[1],
            3 => ClientFieldEffects.MatchesAttackKind(actor, v[1]),
            4 => (actor.StarPowerMask & 8) != 0 ? true : actor.Unit.Affiliations?.Contains(v[1]),
            _ => null
        };
    }

    internal static bool TryGetBeforeExUseDefinition(BattleSnapshot battle, ActorSnapshot actor, int slot,
        bool projectNormal, IReadOnlyDictionary<SisterSnapshot, bool>? assumedReadiness,
        out (SisterSnapshot? Sister, SkillSnapshot? Skill, double Probability) selection, out string issue,
        (int Before, int After)? exSpend = null)
    {
        selection = default;
        issue = "";
        int trigger = exSpend.HasValue ? 35 : slot == 1 ? 13 : 14;
        foreach (SisterSnapshot sister in battle.Sisters)
        {
            bool? ready = assumedReadiness?.TryGetValue(sister, out bool assumedReady) == true
                ? assumedReady : CanActivateBeforeEx(sister, projectNormal);
            if (ready == false)
                continue;
            SkillSnapshot? match = sister.Unit.SisterActiveSkills.FirstOrDefault(candidate =>
                candidate.Trigger?.Type == trigger || !exSpend.HasValue && candidate.Trigger?.Type is 15 or 28 or 33);
            if (match is null)
                continue;
            if (exSpend is { } gauges)
            {
                if (match.Trigger?.Values.Length is not > 0)
                {
                    issue = $"Sister {SisterName(sister)} 的扣费触发阈值尚未取得";
                    return false;
                }
                int threshold = match.Trigger.Values[0];
                if (gauges.Before <= threshold || gauges.After > threshold)
                    continue;
            }
            if (match.Trigger is { Type: 28 } typed)
            {
                bool? applies = MatchesExDesignation(actor, slot, typed);
                if (applies is null) { issue = $"Sister {SisterName(sister)} 的 EX 分类条件尚未取得"; return false; }
                if (!applies.Value) continue;
            }
            if (match.Trigger is { Type: 33 } designation)
            {
                bool? applies = designation.Values.Length < 2 ? null
                    : (designation.Values[0] > 0
                        ? ClientAttributeFormula.MatchesActorAttribute(actor, designation.Values[0], false) : false)
                        | (designation.Values[1] > 0 && ClientFieldEffects.MatchesAttackKind(actor, designation.Values[1]));
                if (!applies.HasValue)
                {
                    issue = $"Sister {SisterName(sister)} 的施放者属性或攻击种类尚未取得";
                    return false;
                }
                if (!applies.Value)
                    continue;
            }
            if (sister.Unit.SisterActiveSkills.Count != 1 || match.Effects.Count == 0)
            {
                issue = $"Sister {SisterName(sister)} 在 EX 开始时的主动技能尚待结算";
                return false;
            }
            double probability = 1d;
            if (!ready.HasValue && !TryGetNormalFillProbability(sister, false, out probability, out issue))
                return false;
            // _SetExSkill_b__0 exits the Sister iteration after the first qualifying entry executes.
            selection = (sister, match, probability);
            return true;
        }
        return true;
    }

    internal static bool TryGetNormalFillProbability(SisterSnapshot sister, bool resetBeforeGain, out double probability, out string issue)
    {
        probability = 0;
        issue = "";
        if (sister.MaxGauge <= 0)
        {
            issue = $"Sister {SisterName(sister)} 的主动技能量表上限尚未取得";
            return false;
        }
        if (sister.NormalAttackGaugeGainMinimum is not int minimum || sister.NormalAttackGaugeGainMaximum is not int maximum
            || minimum > maximum || sister.NormalAttackGaugeGainRuleCount is null)
        {
            issue = $"Sister {SisterName(sister)} 的普攻量表结算尚未完整取得";
            return false;
        }
        int required = sister.MaxGauge - (resetBeforeGain ? 0 : sister.Gauge);
        if (sister.NormalAttackGaugeGainRuleCount == 1)
        {
            probability = (maximum - required + 1d) / (maximum - minimum + 1d);
            return true;
        }
        var rules = sister.GaugeIncreaseRules?.Where(r => r.Event == 1).ToArray();
        if (rules == null || rules.Length != sister.NormalAttackGaugeGainRuleCount)
        {
            issue = $"Sister {SisterName(sister)} 多条普攻量表缺少各自范围";
            return false;
        }
        // Each rule draws its own uniform integer. Sum their distributions, not their endpoints.
        var mass = new Dictionary<int, double> { [0] = 1 };
        foreach (var rule in rules)
        {
            var next = new Dictionary<int, double>();
            int width = rule.MaximumGain() - rule.Minimum + 1;
            foreach (var entry in mass)
                for (int offset = 0; offset < width; offset++)
                {
                    int total = entry.Key + rule.Minimum + offset;
                    next.TryGetValue(total, out double prior);
                    next[total] = prior + entry.Value / width;
                }
            mass = next;
        }
        probability = mass.Where(p => p.Key >= required).Sum(p => p.Value);
        return true;
    }

    internal static bool IsGaugeBreakAttackGrant(SkillSnapshot active)
    {
        if (active.Trigger is not { Type: ImmediateEnemyStun, Rate: 10000 } || active.Effects.Count == 0)
            return false;
        foreach (var e in active.Effects)
        {
            if (e is { Type: 300 or 301 or 357, Target: 3 or 47 or 48 or 50 or 53 or 54 or 60 or 65 or 67,
                Apply: 0, TimeType: 0, Time: > 0, Values.Length: >= 4 } && e.Values[3] == 1) continue;
            if (e is not { Type: 703, Apply: 69, ApplyRate: 10000, ApplyValues.Length: > 0, Values.Length: >= 4 })
                return false;
            int destination = e.Values[3] - 1;
            if (destination < 0 || destination >= active.Effects.Count || active.Effects[destination].Type == 703)
                return false;
        }
        return true;
    }

    // CheckStun dispatches 36 inside the gauge debit. SetStun writes the new
    // note's recovery CT only after that call returns. Event 11 sees it later.
    internal static int StunnedCount(BattleSnapshot battle, IReadOnlyCollection<int>? added = null) =>
        battle.Enemies.Count(e => e.StunWt > 0 || added?.Contains(e.Lane) == true);

    internal static SisterSnapshot? ProjectGaugeBreakBuffs(BattleSnapshot battle, ActorSnapshot actor,
        out IReadOnlyList<EffectSnapshot> buffs, bool afterNormalGain = false)
    {
        buffs = Array.Empty<EffectSnapshot>();
        var sister = battle.Sisters.FirstOrDefault(s => CanActivateBeforeEx(s, afterNormalGain) != false
            && s.Unit.SisterActiveSkills.Any(skill => skill.Trigger?.Type == ImmediateEnemyStun));
        if (sister is not { MaxGauge: > 0, Unit.SisterActiveSkills.Count: 1 } || CanActivateBeforeEx(sister, afterNormalGain) != true)
            return null;
        var active = sister.Unit.SisterActiveSkills[0];
        var effects = active.Effects;
        if (!IsGaugeBreakAttackGrant(active))
            return null;
        int already = StunnedCount(battle);
        var granted = new List<EffectSnapshot>();
        for (int i = 0; i < effects.Count; i++)
        {
            var effect = effects[i];
            if (effect.Type == 703) continue;
            bool? applies = ClientActionPrediction.AppliesToAttacker(battle.Players, actor, actor.ActiveEffects,
                effect, battle.Calculation.CorrectionDivisor, actor.NoteStatus);
            if (!applies.HasValue) return null;
            if (!applies.Value) continue;
            int value = effect.Values[0];
            foreach (var change in effects)
                if (change.Type == 703 && change.Values[3] == i + 1 && already >= change.ApplyValues[0])
                    value = change.Values[0];
            granted.Add(ProjectStatEffect(effect, actor.Unit.Id, actor.Lane, value));
        }
        buffs = granted;
        return sister;
    }

    internal static bool IsStunStatGrant(SkillSnapshot skill) =>
        skill.Trigger?.Type == EnemyStun && skill.Effects.Count > 0 &&
        skill.Effects.All(effect => effect is
            { Apply: 0, ApplyRate: 0, TimeType: 0, Time: > 0, TargetValues.Length: >= 2, Values.Length: >= 4 }
            && effect.Values[3] == 1 && effect.Values[2] == 0
            && (effect is { Type: 300 or 301, Target: 47 or 48 } && effect.Values[1] == 0 ||
                effect is { Type: 404, Target: 4 } && effect.Values[1] == 0 ||
                effect is { Type: 30036, Target: 50 }));

    internal static int StunAttackRate(BattleSnapshot battle, SkillEffectDefinition effect, IReadOnlyCollection<int>? added = null)
        => effect.Values[0] + effect.Values[1] * StunnedCount(battle, added);

    internal static int? FirstStunnedLane(BattleSnapshot battle, Func<ActorSnapshot, bool> newlyStunned)
    {
        var lanes = battle.Enemies.Where(e => !e.IsDead && !e.IsDefeated && (e.StunWt > 0 || newlyStunned(e)))
            .Select(e => e.Lane).ToArray();
        if (lanes.Length == 1) return lanes[0];
        if (battle.SkillEnemyLaneOrder is { } order)
            foreach (int lane in order)
                if (lanes.Contains(lane)) return lane;
        return battle.FirstSkillEnemyLane is int first && lanes.Contains(first) ? first : null;
    }

    internal static bool TryProjectStunBuffs(BattleSnapshot battle, ActorSnapshot actor, IReadOnlyCollection<int>? newlyStunnedLanes, SisterSnapshot? activatedOnCritical,
        out IReadOnlyList<EffectSnapshot> buffs, out SisterSnapshot? activated, out string issue, bool afterNormalGain = false)
    {
        buffs = Array.Empty<EffectSnapshot>();
        activated = null;
        issue = "";
        foreach (SisterSnapshot sister in battle.Sisters)
        {
            if (ReferenceEquals(sister, activatedOnCritical))
                continue;
            SkillSnapshot? skill = sister.Unit.SisterActiveSkills.FirstOrDefault(candidate => candidate.Trigger?.Type == EnemyStun);
            if (skill is null)
                continue;
            if (sister.MaxGauge <= 0)
            {
                issue = $"Sister {SisterName(sister)} 的主动技能量表上限尚未取得";
                return false;
            }
            bool? ready = CanActivateBeforeEx(sister, afterNormalGain);
            if (ready == false)
                continue;
            if (!ready.HasValue)
            {
                issue = $"Sister {SisterName(sister)} 的强制眩晕触发取决于普攻回能";
                return false;
            }
            activated = sister;
            return TryReadStunGrants(battle, actor, newlyStunnedLanes, sister, skill, out buffs, out issue);
        }
        return true;
    }

    internal static bool TryReadStunGrants(BattleSnapshot battle, ActorSnapshot actor,
        IReadOnlyCollection<int>? newlyStunnedLanes, SisterSnapshot sister, SkillSnapshot skill,
        out IReadOnlyList<EffectSnapshot> buffs, out string issue)
    {
        buffs = Array.Empty<EffectSnapshot>();
        issue = "";
        if (!IsStunStatGrant(skill))
        {
            issue = $"Sister {SisterName(sister)} 在本次敌方眩晕时的效果尚待结算";
            return false;
        }

        var matched = new List<EffectSnapshot>();
        ActorSnapshot? source = battle.Players.FirstOrDefault();
        foreach (SkillEffectDefinition effect in skill.Effects)
        {
            if (effect is { Type: 404, Target: 4 })
            {
                matched.Add(ProjectStatEffect(effect, source?.Unit.Id, source?.Lane));
                continue;
            }
            bool? applies = ClientActionPrediction.AppliesToAttacker(battle.Players, actor, actor.ActiveEffects,
                effect, battle.Calculation.CorrectionDivisor, actor.NoteStatus);
            if (!applies.HasValue)
            {
                issue = $"Sister {SisterName(sister)} 的目标属性尚未取得";
                return false;
            }
            if (applies.Value)
                matched.Add(ProjectStatEffect(effect, source?.Unit.Id, source?.Lane,
                    effect.Type == 30036 ? StunAttackRate(battle, effect, newlyStunnedLanes) : effect.Values[0]));
        }
        buffs = matched;
        return true;
    }

    // AddRushCount visits each integer. At the same value the party order
    // picks one Sister, but another full gauge may trigger at a later value.
    internal static int NextRushEvent(BattleSnapshot battle, int start, int end)
    {
        foreach (var sister in battle.Sisters)
            foreach (var skill in sister.Unit.SisterActiveSkills)
                if (skill.Trigger is { Type: AllyRushCount, Values.Length: > 0 } trigger && trigger.Values[0] > 0)
                {
                    int interval = trigger.Values[0];
                    end = Math.Min(end, start + interval - start % interval);
                }
        return end;
    }

    internal static bool TryProjectRushBuffs(BattleSnapshot battle, ActorSnapshot actor, int startingRush, int minimumRush, int maximumRush,
        out IReadOnlyList<EffectSnapshot> buffs, out SisterSnapshot? activated, out int? resolvedEvent,
        out (SisterSnapshot? Sister, double Probability) uncertainReadiness,
        out string issue, bool resolveKnownSingleEvent = false, bool afterNormalGaugeGain = false,
        SisterSnapshot? spentOnNormalRush = null, IReadOnlyDictionary<SisterSnapshot, bool>? assumedReadiness = null,
        IReadOnlyList<SisterSnapshot>? spentDuringEx = null)
    {
        buffs = Array.Empty<EffectSnapshot>();
        activated = null;
        resolvedEvent = null;
        uncertainReadiness = default;
        issue = "";
        if (maximumRush <= startingRush)
            return true;

        foreach (SisterSnapshot sister in battle.Sisters)
        {
            if (spentDuringEx?.Contains(sister) == true) continue;
            SkillSnapshot? skill = sister.Unit.SisterActiveSkills.FirstOrDefault(candidate =>
                candidate.Trigger is { Type: AllyRushCount } trigger && CanReachRushMultiple(trigger, startingRush, maximumRush));
            if (skill is null)
                continue;

            bool resetBeforeGain = afterNormalGaugeGain && ReferenceEquals(sister, spentOnNormalRush);
            bool? ready = ReadRushReadiness(sister, afterNormalGaugeGain, resetBeforeGain, assumedReadiness);
            if (ready == false)
            {
                if (afterNormalGaugeGain && assumedReadiness?.ContainsKey(sister) == true &&
                    skill.Trigger!.Values[0] is > 0 and int step)
                    resolvedEvent = startingRush + step - startingRush % step;
                continue;
            }

            // ExecuteActiveSkill leaves the list after the first qualifying Sister at this RUSH value.
            int interval = skill.Trigger!.Values.ElementAtOrDefault(0);
            if (interval <= 0)
            {
                issue = $"Sister {SisterName(sister)} 的 RUSH 间隔未取得";
                return false;
            }
            int knownThreshold = startingRush + interval - startingRush % interval;
            bool selectedKnown = resolveKnownSingleEvent && minimumRush >= knownThreshold && activated is null
                && IsKnownRushSister(sister, skill)
                && !CanReachOtherRushEvent(battle, sister, startingRush, maximumRush, knownThreshold,
                    afterNormalGaugeGain, spentOnNormalRush, assumedReadiness);
            if (afterNormalGaugeGain && !ready.HasValue)
            {
                if (!selectedKnown)
                {
                    issue = $"Sister {SisterName(sister)} 的普通攻击后量表尚未确定，EX 的 RUSH 触发尚待结算";
                    return false;
                }
                if (!TryGetNormalFillProbability(sister, resetBeforeGain, out double probability, out issue))
                    return false;
                uncertainReadiness = (sister, probability);
                return true;
            }
            if (afterNormalGaugeGain && !selectedKnown && (resetBeforeGain || sister.Gauge < sister.MaxGauge))
            {
                issue = $"Sister {SisterName(sister)} 在本次 EX 达到指定 RUSH 时的效果尚待结算";
                return false;
            }
            if (selectedKnown && skill.Effects.All(e => e.Type is 300 or 357))
            {
                buffs = skill.Effects.Select(e => ProjectStatEffect(e, sister.Unit.Id, null)).ToArray();
                activated = sister;
                resolvedEvent = knownThreshold;
                return true;
            }
            if (selectedKnown && skill.Effects.Count == 1 && skill.Effects[0] is { Type: 360, Target: 3 } teamRushGrant)
            {
                int rate = ClientStatFormula.CalculateRushAttackRate(teamRushGrant, knownThreshold);
                buffs = new[] { ProjectStatEffect(teamRushGrant, actor.Unit.Id, actor.Lane, rate) };
                activated = sister;
                resolvedEvent = knownThreshold;
                return true;
            }
            if (selectedKnown && skill.Effects.Count == 2
                && skill.Effects[0] is { Type: 362, Target: 3 } attackUp
                && skill.Effects[1] is { Type: 357, Target: 3 } critUp)
            {
                int? count = ClientAttributeFormula.CountAttributeOrRace(battle.PlayerTeam.RaceMembers, attackUp.Values[1], attackUp.Values[2]);
                if (!count.HasValue)
                {
                    issue = $"Sister {SisterName(sister)} 的队伍属性或种族人数尚未完整取得";
                    return false;
                }
                ActorSnapshot? source = battle.Players.FirstOrDefault();
                EffectSnapshot criticalDamage = ProjectStatEffect(critUp, source?.Unit.Id, source?.Lane);
                buffs = count.Value == 0 ? new[] { criticalDamage }
                    : new[] { ProjectStatEffect(attackUp, source?.Unit.Id, source?.Lane, attackUp.Values[0] * count.Value), criticalDamage };
                activated = sister;
                resolvedEvent = knownThreshold;
                return true;
            }

            if (sister.MaxGauge <= 0 || activated is not null || !CanReachRushMultiple(skill.Trigger, startingRush, minimumRush)
                || skill.Effects.Count != 1 || skill.Effects[0] is not { Type: 360, Target: 47, Apply: 0, ApplyRate: 0, TimeType: 0, Time: > 0 } effect
                || effect.Values.Length < 4 || effect.Values[3] != 1 || effect.TargetValues.Length < 2)
            {
                issue = $"Sister {SisterName(sister)} 可能在达到指定 RUSH 倍数时发动，尚待结算";
                return false;
            }

            bool? matches = ClientAttributeFormula.MatchesActorAttribute(actor, effect.TargetValues[0], effect.TargetValues[1] == 1);
            if (!matches.HasValue)
            {
                issue = $"Sister {SisterName(sister)} 的目标属性尚未取得";
                return false;
            }

            activated = sister;
            if (matches.Value)
            {
                // AddRushCount visits each integer RUSH before applying the normal's gauge gain.
                int triggerRush = startingRush + interval - startingRush % interval;
                ActorSnapshot? source = battle.Players.FirstOrDefault();
                int value = ClientStatFormula.CalculateRushAttackRate(effect, triggerRush);
                buffs = new[] { ProjectStatEffect(effect, source?.Unit.Id, source?.Lane, value) };
            }
            if (selectedKnown)
            {
                resolvedEvent = knownThreshold;
                return true;
            }
        }
        return true;
    }

    internal static bool CanTriggerRushGrant(BattleSnapshot battle, int before, int end) =>
        battle.Sisters.Any(s => CanActivateBeforeEx(s, true) != false && s.Unit.SisterActiveSkills.Any(k =>
            IsKnownRushSister(s, k) && CanReachRushMultiple(k.Trigger!, before, end)));

    private static bool IsKnownRushSister(SisterSnapshot sister, SkillSnapshot skill)
    {
        if (sister.MaxGauge <= 0 || sister.Unit.SisterActiveSkills.Count != 1
            || skill.Trigger is not { Type: AllyRushCount, Rate: 10000, Values.Length: 3 } trigger
            || trigger.Values[0] <= 0 || trigger.Values[1] != -1 || trigger.Values[2] != -1)
            return false;

        if (skill.Effects.Count > 0 && skill.Effects.All(e => e is
            { Type: 300 or 357, Target: 3, Apply: 0, ApplyRate: 0, TimeType: 0, Time: > 0, Values.Length: >= 4 }
            && e.Values[3] == 1))
            return true;
        if (skill.Effects.Count == 1)
            return skill.Effects[0] is { Type: 360, Target: 3 or 47, Apply: 0, ApplyRate: 0, TimeType: 0, Time: > 0, Values.Length: >= 4 } e
                && e.Values[3] == 1 && (e.Target == 3 || e.TargetValues.Length >= 2);

        if (skill.Effects.Count == 2)
            return skill.Effects[0] is { Type: 362, Target: 3, Apply: 0, ApplyRate: 0, TimeType: 0, Time: > 0, Values.Length: >= 4 } atk
                && atk.Values[0] > 0 && atk.Values[3] == 1
                && skill.Effects[1] is { Type: 357, Target: 3, Apply: 0, ApplyRate: 0, TimeType: 0, Time: > 0, Values.Length: >= 4 } crit
                && crit.Values[0] > 0 && crit.Values[3] == 1;

        return false;
    }

    private static bool CanReachOtherRushEvent(BattleSnapshot battle, SisterSnapshot selected, int start, int maximum, int selectedRush,
        bool afterNormalGaugeGain, SisterSnapshot? spentOnNormalRush, IReadOnlyDictionary<SisterSnapshot, bool>? assumedReadiness)
    {
        foreach (SisterSnapshot sister in battle.Sisters)
        {
            // A known stat grant consumes its entire gauge on the first crossing.
            // The next gauge gain is after this RUSH sequence, even in a multi-hit EX.
            if (ReferenceEquals(sister, selected)) continue;
            foreach (SkillSnapshot skill in sister.Unit.SisterActiveSkills)
            {
                if (skill.Trigger is not { Type: AllyRushCount } trigger)
                    continue;
                int interval = trigger.Values.ElementAtOrDefault(0);
                if (interval > 0)
                {
                    int first = start + interval - start % interval;
                    if (first > maximum || first == selectedRush && maximum - first < interval)
                        continue;
                }
                bool resetBeforeGain = afterNormalGaugeGain && ReferenceEquals(sister, spentOnNormalRush);
                if (ReadRushReadiness(sister, afterNormalGaugeGain, resetBeforeGain, assumedReadiness) != false)
                    return true;
            }
        }
        return false;
    }

    private static bool? ReadRushReadiness(SisterSnapshot sister, bool afterNormalGaugeGain, bool resetBeforeGain,
        IReadOnlyDictionary<SisterSnapshot, bool>? assumedReadiness)
        => afterNormalGaugeGain && assumedReadiness?.TryGetValue(sister, out bool ready) == true
            ? ready : CanActivateBeforeEx(sister, afterNormalGaugeGain, resetBeforeGain);

    internal static bool TryExcludeSkillActivation(BattleSnapshot battle, SisterSnapshot? activatedOnCritical, SisterSnapshot? activatedOnStun,
        bool exCanCritical, bool enemyStunPossible, bool immediateEnemyStunPossible, out string issue, SisterSnapshot? conditionalCritical = null,
        (int MinimumAfterNormal, int MaximumAfterSkill)? exRush = null, SisterSnapshot? activatedBeforeExRush = null,
        bool projectNormal = true, IReadOnlyList<SisterSnapshot>? projectedExRush = null, int? resolvedExRushEvent = null,
        IReadOnlyDictionary<SisterSnapshot, bool>? assumedReadiness = null, SisterSnapshot? secondCritical = null)
    {
        issue = "";
        foreach (SisterSnapshot sister in battle.Sisters)
        {
            bool onImmediateEnemyStun = immediateEnemyStunPossible && !ReferenceEquals(activatedOnStun, sister)
                && sister.Unit.SisterActiveSkills.Any(candidate => candidate.Trigger?.Type == ImmediateEnemyStun);
            bool onEnemyStun = onImmediateEnemyStun || enemyStunPossible
                && sister.Unit.SisterActiveSkills.Any(candidate => candidate.Trigger?.Type == EnemyStun);
            bool onExCritical = exCanCritical && !ReferenceEquals(sister, conditionalCritical) && !ReferenceEquals(sister, secondCritical)
                && !(assumedReadiness?.TryGetValue(sister, out bool afterGain) == true && !afterGain)
                && sister.Unit.SisterActiveSkills.Any(candidate => candidate.Trigger?.Type == AnyAllyCritical);
            bool onRush = projectedExRush?.Contains(sister) != true
                && !(assumedReadiness?.TryGetValue(sister, out bool rushReady) == true && !rushReady)
                && exRush is { } bounds && bounds.MaximumAfterSkill > bounds.MinimumAfterNormal
                && sister.Unit.SisterActiveSkills.Any(candidate => candidate.Trigger is { Type: AllyRushCount } trigger
                    && CanReachRushMultiple(trigger, bounds.MinimumAfterNormal, bounds.MaximumAfterSkill, resolvedExRushEvent));
            if (!onEnemyStun && !onExCritical && !onRush)
                continue;
            if (sister.MaxGauge <= 0)
            {
                issue = $"Sister {SisterName(sister)} 的主动技能量表上限尚未取得";
                return false;
            }

            // The EX gauge event runs after SetSkillEffect. Only the normal hit can fill the gauge before its damage.
            bool consumed = ReferenceEquals(activatedBeforeExRush, sister) || !onImmediateEnemyStun && !onRush
                && (ReferenceEquals(activatedOnCritical, sister) || ReferenceEquals(activatedOnStun, sister));
            // Check the reachable bound even if an older observation records only the
            // maximum. An already spent Sister cannot fill 150 from a gain of at most 19.
            var ready = CanActivateBeforeEx(sister, projectNormal, consumed);
            if (ready == false) continue;
            if (!ready.HasValue && !sister.NormalAttackGaugeGainMaximum.HasValue)
            {
                issue = $"Sister {SisterName(sister)} 的普攻量表增长尚未取得";
                return false;
            }

            issue = onEnemyStun
                ? $"Sister {SisterName(sister)} 可能在本次敌方眩晕时发动，尚待结算"
                : onRush ? $"Sister {SisterName(sister)} 可能在本次达到指定 RUSH 倍数时发动，尚待结算"
                : $"Sister {SisterName(sister)} {(projectNormal ? "在普攻回能后" : "")}可能由 EX 暴击发动，尚待结算";
            return false;
        }
        return true;
    }

    private static bool CanReachRushMultiple(TriggerDefinition trigger, int initial, int maximum, int? resolvedEvent = null)
    {
        int interval = trigger.Values.ElementAtOrDefault(0);
        if (interval <= 0)
            return true;
        int reachableEvents = maximum / interval - initial / interval;
        if (resolvedEvent is int rush && rush > initial && rush <= maximum && rush % interval == 0)
            reachableEvents--;
        return reachableEvents > 0;
    }

    /// <summary>Checks whether a single player normal hit can be resolved without a Sister activation before damage.</summary>
    public static bool TryExcludeNormalCriticalActivation(BattleSnapshot battle, int criticalRate, out string issue)
    {
        if (!TryFindReadyCriticalSister(battle, criticalRate, out SisterSnapshot? sister, out SkillSnapshot? skill, out issue))
            return false;
        if (sister is null || skill is null)
            return true;

        string skillName = string.IsNullOrEmpty(skill.Name) ? $"技能 #{skill.MasterId}" : skill.Name;
        issue = $"Sister {SisterName(sister)} 的「{skillName}」可能在本次暴击时发动（量表 {sister.Gauge}/{sister.MaxGauge}），效果尚待结算";
        return false;
    }

    private static bool TryFindReadyCriticalSister(BattleSnapshot battle, int criticalRate,
        out SisterSnapshot? readySister, out SkillSnapshot? readySkill, out string issue)
    {
        readySister = null;
        readySkill = null;
        issue = "";
        if (criticalRate <= 0)
            return true;

        foreach (SisterSnapshot sister in battle.Sisters)
        {
            if (sister.MaxGauge > 0 && sister.Gauge < sister.MaxGauge)
                continue;
            foreach (SkillSnapshot skill in sister.Unit.SisterActiveSkills)
            {
                TriggerDefinition? trigger = skill.Trigger;
                if (trigger is not null && trigger.Type != AnyAllyCritical)
                    continue;
                if (sister.MaxGauge <= 0)
                {
                    issue = $"Sister {SisterName(sister)} 的主动技能量表上限尚未取得";
                    return false;
                }
                if (trigger is null)
                {
                    issue = $"Sister {SisterName(sister)} 的主动技能触发条件尚未取得";
                    return false;
                }

                readySister = sister;
                readySkill = skill;
                return true;
            }
        }
        return true;
    }

    private static EffectSnapshot ProjectStatEffect(SkillEffectDefinition effect, int? sourceUnitId, int? sourceLane, int? resolvedValue = null) => new()
    {
        Type = effect.Type,
        Target = effect.Target,
        TargetValues = effect.TargetValues,
        Values = effect.Values,
        SkillEffectValue = resolvedValue ?? effect.Values[0],
        TimeType = effect.TimeType,
        Time = effect.Time,
        TimeMaximum = effect.Time,
        SourceUnitId = sourceUnitId,
        SourceLane = sourceLane
    };

    internal static string SisterName(SisterSnapshot sister)
    {
        if (!string.IsNullOrEmpty(sister.Unit.CharacterName))
            return sister.Unit.CharacterName;
        return string.IsNullOrEmpty(sister.Unit.UnitName) ? $"#{sister.Unit.Id}" : sister.Unit.UnitName;
    }
}




