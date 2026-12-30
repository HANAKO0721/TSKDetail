namespace TSKDetail.Core;

public sealed partial class ClientActionPrediction
{
    private static (SisterSnapshot Sister, SkillEffectDefinition Mark)? FindReadyStunMark(BattleSnapshot battle, bool afterNormal = false)
    {
        var sister = battle.Sisters.FirstOrDefault(s => ClientSisterTriggers.CanActivateBeforeEx(s, afterNormal) != false
            && s.Unit.SisterActiveSkills.Any(skill => skill.Trigger?.Type == 11));
        if (sister is not { MaxGauge: > 0, Unit.SisterActiveSkills.Count: 1 } ||
            ClientSisterTriggers.CanActivateBeforeEx(sister, afterNormal) != true)
            return null;

        return ReadStunMark(sister.Unit.SisterActiveSkills[0]) is { } mark ? (sister, mark) : null;
    }

    private static SkillEffectDefinition? ReadStunMark(SkillSnapshot skill)
    {
        if (skill is not { Trigger: { Type: 11, Rate: 10_000 }, Effects.Count: 2 }
            || skill.Effects[0] is not { Type: 404, Target: 59, Apply: 0, ApplyRate: 0, TimeType: 0, Time: > 0, Values.Length: >= 4 } mark
            || mark.Values[0] <= 0 || (mark.Values[1], mark.Values[2], mark.Values[3]) != (0, 0, 1)
            || skill.Effects[1] is not { Type: 725, Target: 59, Apply: 0, ApplyRate: 0, TimeType: 0, Time: -1, Values.Length: > 0 } extend
            || extend.Values[0] <= 0 || mark.TargetValues.ElementAtOrDefault(0) != 1 || extend.TargetValues.ElementAtOrDefault(0) != 1)
            return null;

        return mark;
    }

    private static bool IsImmediateTeamRushGrant(SkillSnapshot skill)
    {
        if (skill is not { Effects.Count: >= 1,
            Trigger: { Type: 14, Rate: 10000, Values.Length: 3 } trigger }
            || (trigger.Values[0], trigger.Values[1], trigger.Values[2]) != (0, -1, -1))
            return false;
        if (skill.Effects[^1] is not { Type: 759, Target: 1, Apply: 0, ApplyRate: 0, TimeType: 0, Values.Length: >= 1 } tail
            || tail.Values[0] <= 0)
            return false;
        for (int i = 0; i < skill.Effects.Count - 1; i++)
        {
            if (skill.Effects[i] is not { Type: 300 or 357, Target: 3, Apply: 0, ApplyRate: 0, TimeType: 0, Time: > 0, Values.Length: >= 4 } buff
                || buff.Values[0] <= 0 || (buff.Values[1], buff.Values[2], buff.Values[3]) != (0, 0, 1))
                return false;
        }
        return true;
    }

    private static bool TryProjectBeforeExUseBuffs(BattleSnapshot battle, ActorSnapshot actor, ActorSnapshot target,
        SkillSnapshot cast, SkillSnapshot? sisterSkill, List<EffectSnapshot> projected, (int Minimum, int Maximum) rushBeforeEx,
        bool projectNormal, int normalCounterExGain, SisterSnapshot? normalRushSister, out int addedRush, out int enemyMainEx,
        out (SisterSnapshot? Sister, int? Rush, double? PendingProbability) immediateRushActivation, out string issue,
        IReadOnlyDictionary<SisterSnapshot, bool>? assumedReadiness = null)
    {
        addedRush = 0;
        immediateRushActivation = default;
        enemyMainEx = projectNormal ? -1 : battle.EnemyTeam.Ex;
        issue = "";
        if (sisterSkill is null)
            return true;

        int fraction = battle.Calculation.CorrectionDivisor;
        ActorSnapshot source = battle.Players[0];
        SkillEffectDefinition? firstEffect = sisterSkill.Effects.FirstOrDefault();
        SkillEffectDefinition? roleOverwrite = firstEffect is { Type: 300, Target: 3, Apply: 0, ApplyRate: 0, Values.Length: >= 5 }
            ? sisterSkill.Effects.FirstOrDefault(effect => effect is { Type: 703, Target: 3, Apply: 52, Values.Length: >= 5 }
                && effect.ApplyRate >= fraction && effect.ApplyValues.Length == 3 && effect.ApplyValues[0] == 0
                && effect.ApplyValues[1] is >= 1 and <= 7 && effect.Values[3] == 1
                && effect.TimeType == firstEffect.TimeType && effect.Time == firstEffect.Time
                && effect.Values[1] == firstEffect.Values[1] && effect.Values[2] == firstEffect.Values[2]
                && effect.Values[4] == firstEffect.Values[4])
            : null;
        int? overriddenAttackRate = null;
        if (roleOverwrite is not null)
        {
            int raceMask = roleOverwrite.ApplyValues[1];
            int? roles = CountDistinctRoles(battle.Players, ally => CountTeamRaceMask(new[] { ally }, raceMask) is int matches ? matches > 0 : null);
            if (!roles.HasValue)
            {
                issue = $"Sister「{sisterSkill.Name}」的定位种类尚未完整取得";
                return false;
            }
            if (roles.Value >= roleOverwrite.ApplyValues[2])
                overriddenAttackRate = roleOverwrite.Values[0];
        }

        foreach (SkillEffectDefinition effect in sisterSkill.Effects)
        {
            if (effect is { Type: 410, Target: 4, Apply: 0, Time: > 0, Values.Length: >= 3 })
            {
                int? rate = TeamVulnerability(battle.Players, effect.Values);
                if (rate is null) { issue = $"Sister「{sisterSkill.Name}」的易伤计数条件尚未取得"; return false; }
                if (rate > 0) projected.Add(ProjectEffect(effect, source, rate.Value));
                continue;
            }
            if (effect.Type is 758 or 760 or 762 or 30058 or 30062 or 30064 or 30065) continue;
            if (ReferenceEquals(effect, roleOverwrite))
                continue;
            if ((effect.Type, effect.Target) is (361, 3) or (368, 48)
                && effect is { Apply: 0, ApplyRate: 0, TimeType: 0, Time: > 0 }
                && effect.Values.Length >= 4 && effect.Values[3] == 1)
            {
                bool? receivesDrainBuff = true;
                if (effect.Type == 368)
                {
                    int race = effect.TargetValues.ElementAtOrDefault(0);
                    int? recipients = race is >= 1 and <= 3 ? CountTeamRaceMask(battle.Players, 1 << (race - 1)) : null;
                    receivesDrainBuff = MatchesRace(actor, race);
                    if (!recipients.HasValue || !receivesDrainBuff.HasValue)
                    {
                        issue = $"Sister「{sisterSkill.Name}」的吸能增益受益者尚未完整取得";
                        return false;
                    }
                    if (recipients.Value == 0)
                        continue;
                }
                if (enemyMainEx < 0 && !TryProjectEnemyExAfterNormal(battle, target, fraction, normalCounterExGain, out enemyMainEx, out issue))
                    return false;
                // These drain effects debit once and reuse the resolved rate for remaining recipients.
                int debit = effect.Type == 361
                    ? (int)Math.Ceiling(enemyMainEx * (float)((double)effect.Values[0] / fraction))
                    : Math.Min(effect.Values[0], enemyMainEx);
                enemyMainEx = Math.Max(0, Math.Min(battle.EnemyTeam.MaxEx, enemyMainEx - debit));
                if (receivesDrainBuff == true)
                    projected.Add(ProjectEffect(effect, source, debit * effect.Values[1]));
                continue;
            }
            if (effect is { Type: 759, Target: 1, Apply: 0, ApplyRate: 0 } && effect.Values.ElementAtOrDefault(0) > 0)
            {
                int priorAddedRush = addedRush;
                addedRush += effect.Values[0];
                if (battle.Sisters.Any(sister => !(assumedReadiness?.TryGetValue(sister, out bool ready) == true && !ready)
                    && ClientSisterTriggers.CanActivateBeforeEx(
                        sister, projectNormal, ReferenceEquals(sister, normalRushSister)) != false
                    && sister.Unit.SisterActiveSkills.Any(candidate => candidate.Trigger is { Type: 12 } trigger
                        && (CrossesRushMultiple(rushBeforeEx.Minimum, trigger.Values.ElementAtOrDefault(0))
                            || CrossesRushMultiple(rushBeforeEx.Maximum, trigger.Values.ElementAtOrDefault(0))))))
                {
                    if (rushBeforeEx.Minimum != rushBeforeEx.Maximum || !IsImmediateTeamRushGrant(sisterSkill))
                    {
                        issue = "Sister 的追加 RUSH 可触发另一位 Sister，效果尚待结算";
                        return false;
                    }

                    // Rilibel's ATK and critical damage are already registered when her final 759 dispatches Type 12.
                    int start = rushBeforeEx.Minimum + priorAddedRush;
                    int end = rushBeforeEx.Minimum + addedRush;
                    if (!ClientSisterTriggers.TryProjectRushBuffs(battle, actor, start, end, end,
                        out var rushBuffs, out SisterSnapshot? triggered, out int? resolvedEvent, out var pending, out issue,
                        resolveKnownSingleEvent: true, afterNormalGaugeGain: projectNormal, spentOnNormalRush: normalRushSister,
                        assumedReadiness: assumedReadiness))
                    {
                        issue = $"Sister 追加 RUSH {start}→{end} · {issue}";
                        return false;
                    }
                    if (pending.Sister != null)
                    {
                        immediateRushActivation = (pending.Sister, null, pending.Probability);
                        return true;
                    }
                    if (triggered is null || !resolvedEvent.HasValue)
                    {
                        issue = "Sister 的追加 RUSH 可触发另一位 Sister，效果尚待结算";
                        return false;
                    }
                    projected.AddRange(rushBuffs);
                    immediateRushActivation = (triggered, resolvedEvent, null);
                }
                if (actor.ActiveEffects.Any(active => active.Type == 30020))
                {
                    issue = "Sister 的追加 RUSH 与 Majesty 计数尚待结算";
                    return false;
                }
                continue;

                bool CrossesRushMultiple(int rush, int interval)
                    => interval <= 0 || (rush + priorAddedRush) / interval < (rush + priorAddedRush + effect.Values[0]) / interval;
            }
            if (effect is { Type: 30005, Target: 67 })
                continue; // This effect is read by the unison finisher.
            if (effect is { Type: 706, Target: 25, Apply: 81 })
            {
                if (effect.ApplyValues is { Length: >= 3 } filter &&
                    CountTeamAttributeOr(battle.Players, filter[0], p => ClientFieldEffects.MatchesAttackKind(p, filter[1])) < filter[2])
                    continue;
                // A forward move cannot remove an existing member from ACT. A lower
                // bound already met before the move therefore remains true afterwards.
                var living = battle.Players.Where(a => !a.IsDead && !a.IsDefeated).ToArray();
                int arrived = living.Count(a => a.RemainingNotes == 0);
                // Moving the rear Note to the second Note cannot join the only Note on ACT.
                if (effect.Values[0] == 1 && arrived == 1) continue;
                int rear = living.Max(a => a.RemainingNotes);
                bool CouldChangeCount(SkillEffectDefinition candidate)
                {
                    if (candidate.Apply != 53) return false;
                    if (candidate.ApplyValues.Length < 3) return true;
                    var mask = candidate.ApplyValues;
                    bool? Eligible(ActorSnapshot a) => MatchesAttributeOrRaceMask(a, mask[0], mask[1]);
                    // Only the rear group moves. A minimum already met, or unreachable
                    // even with every rear ally, cannot flip in this cast.
                    return HasMatchingNotes(living.Where(a => a.RemainingNotes == 0), mask[2], Eligible) != true &&
                        HasMatchingNotes(living.Where(a => a.RemainingNotes == 0 || a.RemainingNotes == rear),
                            mask[2], Eligible) != false;
                }
                if (cast.Effects.Any(candidate => candidate.Type != 358 && (candidate.Target == 63 || candidate.Apply is 55 or 56 or 94 ||
                    CouldChangeCount(candidate) || candidate.Apply == 31 &&
                    (arrived < 2 || candidate.ApplyValues.Length == 0 || arrived < candidate.ApplyValues[0]))))
                {
                    issue = "Sister 前置移位可能改变 EX 的联击成员，尚待结算";
                    return false;
                }
                continue;
            }
            if (effect is { Type: 705, Target: 3 or 50, Apply: 0, ApplyRate: 0 } && actor.RemainingNotes == 0)
                continue; // MoveFrontNote skips Notes on ACT and other Notes stay above zero.
            if (effect is { Type: 30048, Target: 3, Apply: 0, ApplyRate: 0, TimeType: 0, Time: > 0 }
                && effect.Values.Length >= 4 && effect.Values[3] == 1)
            {
                int mainAttributes = battle.Players.Select(ally => ally.Unit.Attribute).Distinct().Count();
                projected.Add(ProjectEffect(effect, source, effect.Values[0] * mainAttributes));
                continue;
            }
            if (effect is { Type: 30009, Target: 3, Apply: 0, ApplyRate: 0, TimeType: 0, Time: > 0 }
                && effect.Values.Length >= 4 && effect.Values[3] == 1)
            {
                int? count = CountTeamRaceMask(battle.Players, effect.Values[1]);
                if (!count.HasValue)
                {
                    issue = $"Sister「{sisterSkill.Name}」的种族增攻人数尚未完整取得";
                    return false;
                }
                if (count.Value > 0)
                    projected.Add(ProjectEffect(effect, source, effect.Values[0] * count.Value));
                continue;
            }
            if (effect is { TimeType: 0, Time: > 0, Apply: 0, ApplyRate: 0, Values.Length: >= 4 }
                && effect.Values[3] == 1
                && ((effect.Type, effect.Target) is (300 or 302, 50) or (300, 60) && effect.Values[1] == 0 && effect.Values[2] == 0
                    || effect is { Type: 363, Target: 54, TargetValues.Length: > 0 }
                        && effect.Values[1] == 0 && effect.Values[2] == effect.TargetValues[0] && effect.Values[2] > 0))
            {
                // Attribute-or-affiliation is one grant. The separate affiliation count scales only its own grant.
                bool? eligible = AppliesToAttacker(battle.Players, actor, actor.ActiveEffects, effect, fraction, actor.NoteStatus);
                if (eligible == false) continue;
                if (!eligible.HasValue)
                {
                    issue = $"Sister「{sisterSkill.Name}」的 EX 前属性、种族或所属条件尚未取得";
                    return false;
                }
                int rate = effect.Values[0];
                if (effect.Type == 363)
                {
                    if (battle.Players.Any(ally => ally.Unit.Affiliations is null))
                    {
                        issue = $"Sister「{sisterSkill.Name}」的所属人数尚未完整取得";
                        return false;
                    }
                    rate *= battle.Players.Count(ally => MatchesAffiliation(ally, effect.Values[2]) == true);
                }
                projected.Add(ProjectEffect(effect, source, rate));
                continue;
            }
            if (effect.Type is not (300 or 301 or 357) || effect.TimeType != 0 || effect.Time <= 0
                || (effect.Target is not (3 or 47 or 48 or 67) && (effect.Type, effect.Target) != (357, 53))
                || effect.Target is 47 or 67 && effect.TargetValues.Length < 2 || effect.Target is 48 or 53 && effect.TargetValues.Length == 0
                || effect.Values.Length < 4 || effect.Values[1] != 0 || effect.Values[2] != 0 || effect.Values[3] != 1
                || !(effect.Apply == 0 && effect.ApplyRate == 0
                    || effect.ApplyRate >= fraction && effect.ApplyValues.Length >= 3
                        && (effect.Apply == 45 || (effect.Type, effect.Target, effect.Apply) is (300, 3, 37) or (300, 48, 44))))
            {
                issue = $"Sister「{sisterSkill.Name}」的 EX 前效果尚待结算";
                return false;
            }

            bool? matches = effect.Target switch
            {
                3 => true,
                47 => ClientAttributeFormula.MatchesActorAttribute(actor, effect.TargetValues[0], effect.TargetValues[1] == 1),
                48 => MatchesRace(actor, effect.TargetValues[0]),
                53 => (actor.StarPowerMask & 4) != 0 ? true
                    : actor.Unit.AttackKind is >= 1 and <= 3 ? actor.Unit.AttackKind == effect.TargetValues[0] : null,
                _ => MatchesAttributeMask(actor, effect.TargetValues[0]) | ClientFieldEffects.MatchesAttackKindMask(actor, effect.TargetValues[1])
            };
            if (effect.Apply == 45 && matches != false)
            {
                int race = effect.ApplyValues[0];
                int attribute = effect.ApplyValues[1];
                matches &= HasMatchingNotes(battle.Players, effect.ApplyValues[2],
                    ally => (race == 0 ? false : MatchesRace(ally, race))
                        | (attribute == 0 ? false : ClientAttributeFormula.MatchesActorAttribute(ally, attribute, false)));
            }
            if (effect.Apply == 37 && matches != false)
                matches &= HasMatchingNotes(battle.Players, effect.ApplyValues[1], ally => MatchesRace(ally, effect.ApplyValues[0]));
            if (effect.Apply == 44 && matches != false)
                matches &= DistinctTeamAttributeCount(battle.Players, actor, actor.ActiveEffects) >= effect.ApplyValues[0];
            if (!matches.HasValue)
            {
                issue = $"Sister「{sisterSkill.Name}」的 EX 前属性或种族条件尚未取得";
                return false;
            }
            if (matches.Value)
            {
                int rate = ReferenceEquals(effect, firstEffect) && overriddenAttackRate is int overwritten
                    ? overwritten : effect.Values[0];
                projected.Add(ProjectEffect(effect, source, rate));
            }
        }
        return true;
    }

    private static bool IsSimpleNormalExGainSkill(BattleSnapshot battle, ActorSnapshot actor, SkillSnapshot skill,
        ClientActionStart start)
    {
        if (battle.Command is { ArrivalLanes.Count: > 1, IsSelecting: true } && battle.Command.LeaderLane != actor.Lane ||
            battle.Enemies.Any(e => e.ActiveEffects.Any(HasUnresolvedHitTrigger)) ||
            !HasNoAdditionalExGainBeforeDamage(skill)) return false;
        bool direct = skill.Effects.Any(e => e.Type is 100 or 101 or 102 or 108 or 112 or 119 or 120 or 122 or 123);
        if (battle.EnemyTeam.Barrier is { } shield)
            return start == ClientActionStart.CommandBeforeNormal && shield is { Type: 308, Value: 1 } && direct
                && IsSimpleCriticalSisterSkill(skill);
        // The normal award precedes stat-only or direct damage effects. A deferred counter
        // is armed after the award and cannot spend EX in that prefix.
        return direct || IsKnownSupportSkill(skill);
    }

    // PrepareSkillEffect owns a separate Values array per slot. ProjectEffect keeps
    // that array, so equal-looking grants from an earlier cast cannot fire 19 again.
    private static bool TryAttackEnhancementPrefix(SkillEffectDefinition[] prepared, int damageIndex,
        IReadOnlyList<ActorSnapshot> players, ActorSnapshot caster, List<EffectSnapshot> active,
        int maximumRush, int divisor, out int? prefix)
    {
        prefix = null;
        for (int i = 0; i < damageIndex; i++)
        {
            var grant = prepared[i];
            if (!ClientSisterTriggers.IsAttackRate(grant.Type)) continue;
            int registered = active.FindIndex(e => ReferenceEquals(e.Values, grant.Values));
            if (registered >= 0)
            {
                prefix = registered + 1;
                return true;
            }
            // A self effect which the prefix did not register failed its condition.
            if (grant.Target == 1 || grant.Apply == 48 && grant.ApplyValues.Length > 0 && maximumRush < grant.ApplyValues[0])
                continue;
            if (grant.Target is 30 or 34) return false;
            bool? received = false;
            foreach (var ally in players)
            {
                if (ally.Lane == caster.Lane || ally.IsDead || ally.IsDefeated) continue;
                received |= AppliesToAttacker(players, ally, ally.ActiveEffects, grant, divisor, ally.NoteStatus);
            }
            if (!received.HasValue) return false;
            if (!received.Value) continue;
            // Another ally triggered 723. The caster's later grants are not present yet.
            prefix = active.Count;
            for (int j = i + 1; j < damageIndex; j++)
            {
                if (!ClientSisterTriggers.IsAttackRate(prepared[j].Type)) continue;
                int later = active.FindIndex(e => ReferenceEquals(e.Values, prepared[j].Values));
                if (later >= 0) { prefix = later; break; }
            }
            return true;
        }
        return true;
    }

    private static bool CanCarryCriticalGrant(ActorSnapshot actor, SkillSnapshot skill, int divisor, bool fixedGroup)
    {
        // EX transfers following the final hit cannot change a prior critical.
        var hits = CurrentDamageEffects(actor, skill, divisor).ToArray();
        return hits.Length == 1 && (hits[0] is { Type: 100 or 101 or 102 or 108 or 112 or 119 or 120 or 122 or 123, Target: 2 } ||
            hits[0] is { Type: 100 or 101 or 108 or 112 or 120 or 123, Target: 4 or 20 or 21 or 27 or 28 or 45 } ||
            fixedGroup && hits[0].Type is 100 or 101 or 108 or 112 or 120 or 123) &&
            !skill.Effects.TakeWhile(e => e != hits[0]).Any(e => e.Type is 361 or 368 or 702 or 712 or 730 or 745);
    }

    private static bool IsSimpleCriticalSisterSkill(SkillSnapshot skill) => skill.Effects.All(effect => effect.Type switch
    {
        100 or 101 => effect.Target == 2,
        703 => effect.Apply is 0 or 27,
        302 or 331 or 335 or 339 or 358 or 705 or 706 or 732 => true,
        _ => false
    });
}
