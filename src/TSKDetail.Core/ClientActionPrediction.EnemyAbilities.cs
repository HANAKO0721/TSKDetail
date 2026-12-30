namespace TSKDetail.Core;

public sealed partial class ClientActionPrediction
{
    private static IReadOnlyList<ClientDamagePrediction> AreaBreakTotals(int[] lanes, int selected,
        IReadOnlyDictionary<int, ClientDamagePrediction> before, IReadOnlyDictionary<int, ClientDamagePrediction> after,
        int? firstLane)
    {
        // The selected Note triggers the grant. Other than an already known first recipient,
        // each of the remaining (at most four) Notes can resolve on either side of it.
        var totals = new List<ClientDamagePrediction>();
        Visit(0, default);
        return totals;

        void Visit(int index, ClientDamagePrediction total)
        {
            if (index == lanes.Length) { totals.Add(total); return; }
            int lane = lanes[index];
            if (lane == selected || firstLane != selected) Visit(index + 1, AddDamage(total, before[lane]));
            if (lane != selected && lane != firstLane) Visit(index + 1, AddDamage(total, after[lane]));
        }
    }

    private readonly struct EnemyRushReduction
    {
        public EnemyRushReduction(int interval, int amount)
        {
            Interval = interval;
            Amount = amount;
        }

        public int Interval { get; }
        public int Amount { get; }
    }

    // CheckStunGaugeAbilities sends 6 to every owner after the debit. CheckExecute
    // arms once on reaching the threshold. A new mark applied later must survive.
    private static bool IsStunCleanse(SkillSnapshot skill, int divisor) =>
        skill.Trigger is { Type: 6, Values.Length: > 0 } trigger && trigger.Rate >= divisor &&
        skill.Effects.Count == 1 && skill.Effects[0] is
            { Type: 700, Target: 1, Apply: 0, ApplyRate: <= 0, Values.Length: > 0 } release &&
        release.Values[0] <= 0;

    private static bool CleansesAtStun(ActorSnapshot owner, int before, int after, int divisor)
    {
        if (before <= after) return false;
        foreach (var skill in owner.Unit.EnemySkills)
        {
            if (!IsStunCleanse(skill, divisor)) continue;
            int limit = skill.Trigger!.Values[0];
            if (after > limit || before <= limit) continue;
            if (owner.EnemyAbilities?.Any(a => a.IsExecuting && a.Effect is { Trigger: 6, Type: 700 } actual
                && actual.TriggerValues.ElementAtOrDefault(0) == limit) == true) continue;
            return true;
        }
        return false;
    }

    private static bool IsDamageNeutralEnemyReaction(SkillSnapshot skill)
    {
        if (skill.Effects.Count == 0)
            return false;

        return skill.Trigger?.Type switch
        {
            7 => skill.Effects.All(effect => effect is { Type: 700, Target: 1 }), // Stun recovery is a timeline event.
            16 => skill.Effects.All(effect => effect is { Type: 503, Target: 200, TimeType: 0, Time: > 0 }),
            // The caster's CT delay is dispatched after the EX damage. It is
            // visible on the following Note, not a multiplier on this hit.
            17 => skill.Effects.All(effect => effect is { Type: 500 or 402, Target: 200, TimeType: 0, Time: > 0 }),
            _ => false
        };
    }

    // A move in response to a trailing stun cannot change the preceding damage.
    internal static bool MovesSelfAfterStun(SkillSnapshot ability) =>
        ability.Effects.Count > 0 && ability.Effects.All(e => e is { Type: 705, Target: 1, Time: -1, Apply: <= 0 });

    // Movement modifiers cannot change HP unless a skill reads the status or
    // moves the victim before damage. 345 blocks knockback (200) only.
    private static bool ReadsEnemyStat(SkillSnapshot action, int type) =>
        action.Effects.Any(e => e.Type == 110 && e.Values.ElementAtOrDefault(1) == type ||
            e.Apply is 32 or 42 or 58 or 79 or 80 && e.ApplyValues.Contains(type));

    private static bool ChangesOnlyMovement(SkillSnapshot ability, SkillSnapshot action) =>
        ability.Effects.Count > 0 && ability.Effects.All(a => a is { Type: 302 or 303 or 345, Target: 1 }
            && !ReadsEnemyStat(action, a.Type)) && !MovesEnemyBeforeDamage(action);

    private static bool IsEnemyReactionOutsidePlayerDamage(BattleSnapshot battle, ActorSnapshot actor, ActorSnapshot owner, SkillSnapshot ability, SkillSnapshot playerSkill)
    {
        switch (ability.Trigger?.Type)
        {
            case 35:
            case 36:
                // Only a forced stun with a matching source dispatches these reactions.
                // Ordinary damage and a depleted team stun gauge are separate events.
                if (ability.Trigger.Values is not { Length: >= 3 } v) return false;
                int mask = v[2];
                if ((owner.ForceStunSource & mask) != 0)
                {
                    var source = owner.ForceStunAttacker;
                    var applied = battle.Players.FirstOrDefault(p => p.Lane == source?.Lane && p.Unit.Id == source.UnitId);
                    if (applied == null || !Exempt(applied)) return false;
                }
                // SetForceStun source bits in Execute are EX=1, specific=2, Sister=4.
                if ((mask & 1) != 0 && ClientSisterTriggers.EffectsBeforeCounter(playerSkill).Any(e => e.Type is 107 or 405)
                    && !Exempt(actor)) return false;
                return (mask & 4) == 0 || !battle.Sisters.Any(s => s.Unit.SisterActiveSkills.Any(k =>
                    k.Effects.Any(e => e.Type == 405)) && ClientSisterTriggers.CanActivateBeforeEx(s, true) != false);

                bool Exempt(ActorSnapshot source)
                {
                    if (ability.Trigger.Type == 36)
                        return ClientFieldEffects.MatchesRaceOrMainAttribute(battle, source, true, v[1], v[0], true) == true;
                    return v[0] switch
                    {
                        1 => source.Unit.Attribute == v[1] || (source.StarPowerMask & 1) != 0,
                        2 => source.Unit.Camp == v[1] || source.RaceState?.AdditionalRace == v[1] || (source.StarPowerMask & 2) != 0,
                        3 => ClientFieldEffects.MatchesAttackKind(source, v[1]),
                        4 => source.Unit.Affiliations?.Contains(v[1]) == true,
                        _ => false
                    };
                }
            case 6 when ability.Effects.Count > 0 &&
                ability.Effects.All(e => e is { Type: 301, Target: 1, TimeType: 0, Time: > 0 }):
                // StunGaugeUnder grants the defender critical rate, not the attacking Note.
                return !ReadsEnemyStat(playerSkill, 301);
            case 6:
            case 11:
                return ChangesOnlyMovement(ability, playerSkill);
            case 7:
                // Recovering from stun is a timeline event. Any registered buff or shield is already on ActiveEffects/Barrier.
                return true;
            case 8:
                // An enemy's on-attack trigger only runs when that enemy attacks, never during a player action.
                return true;
            case 10:
                // A periodic cleanse runs when CT advances, outside a single action chain.
                return ability.Effects.Count > 0 && ability.Effects.All(e => e is { Type: 700, Target: 1 });
            case 23:
                // These self effects last only while the recipient is not stunned.
                // The hit correction uses the recipient's projected stun time.
                return ability.Effects.Count > 0 &&
                    ability.Effects.All(e => e is { Type: 304 or 334 or 345, Target: 1, TimeType: 0, Time: > 0 }) &&
                    !MovesEnemyBeforeDamage(playerSkill);
            case 13:
                // Movement immunity and knockback resistance cannot affect hits already dealt.
                // Keep a pre-hit enemy displacement separate from a movement of allies (705).
                return ability.Effects.Count > 0 &&
                    ability.Effects.All(e => e is { Type: 334 or 345, Target: 1, TimeType: 0 }) &&
                    !MovesEnemyBeforeDamage(playerSkill);
            case 22:
                if (ability.Effects.Count != 1)
                    return false;
                SkillEffectDefinition effect = ability.Effects[0];
                // This CT-buff release responds only to non-damage EX. Retain it for support and unknown damage forms.
                if (effect is not { Type: 711, Target: 201, Apply: 0, ApplyRate: <= 0 }
                    || effect.Values.Length == 0 || effect.Values[0] != 3)
                    return false;
                SkillEffectDefinition[] damage = playerSkill.Effects.TakeWhile(packet => !IsCounterMarker(packet.Type))
                    .Where(packet => packet.Type is >= 100 and < 200).ToArray();
                return damage.Length == 1
                    && damage[0] is { Type: 100 or 101 or 112, Target: 2 or 4, Apply: 0, ApplyRate: 0 }
                    && damage[0].Values.Length > 0 && damage[0].Values[0] > 0
                    && (damage[0].Type == 100 || damage[0].Values.ElementAtOrDefault(1) > 0);
            default:
                return false;
        }
    }


    private static bool MovesEnemyBeforeDamage(SkillSnapshot skill)
    {
        bool moves = false;
        foreach (var effect in ClientSisterTriggers.EffectsBeforeCounter(skill))
        {
            if (effect.Type is 200 or 201 or 202 or 203) moves = true;
            if (moves && effect.Type is >= 100 and < 200) return true;
        }
        return false;
    }

    // Already registered knockback immunity and permanent race cuts do not
    // dispatch an additional EX-gauge gain or reapply a debuff on a normal.
    internal static bool HasUnresolvedHitTrigger(EffectSnapshot e) =>
        e.Trigger != 0 && e is not ({ Type: 345, Trigger: 1 or 6, Target: 1, Time: > 0 }
            or { Type: 334 or 345 or 932 or 941, Trigger: 24, Target: 1 or 3 }
            or { Type: 303 or 304 or 334, Trigger: 18, Target: 1, Time: > 0 }
            or { Type: 301, Trigger: 6, Target: 1, Time: > 0 }
            or { Type: 1003 or 2004, Trigger: 2 or 12, Target: 1 }
            // Already registered on recovery from stun. Taking a hit does not restore it.
            or { Type: 308, Trigger: 7, Target: 1, Time: > 0, TimeMaximum: 9999 }
            or { Type: >= 903 and <= 915 or 919 or >= 922 and <= 931 or 933 or 935 or 940, Trigger: 1 or 18, Target: 1, Time: > 0 });

    private static bool HasRegisteredEnemyStatReaction(ActorSnapshot owner, SkillSnapshot skill)
    {
        if (skill.Trigger is not { } trigger || skill.Effects.Count == 0) return false;
        if (trigger.Type == 12)
            return skill.Effects.Count == 1 && skill.Effects[0] is
                { Type: 300 or 302, Target: 1, TimeType: 0, Time: > 0, Apply: 0, ApplyRate: <= 0 } stat && Registered(stat);

        // StartCT is evaluated at CheckStartAbility and NoteUpdate using the
        // owner's CT. A skill may register several effects for the same interval.
        if (trigger.Type != 18 || trigger.Rate != 10000 || trigger.Values.Length == 0) return false;
        return skill.Effects.All(grant => grant is
            { Type: 303 or 304 or 334 or >= 903 and <= 915 or 919 or >= 922 and <= 931 or 933 or 935 or 940,
              Target: 1, TimeType: 0, Time: > 0, Apply: -1 or 0, ApplyRate: <= 0, Values.Length: >= 5 }
            && (owner.Ct >= trigger.Values[0] || Registered(grant)));

        bool Registered(SkillEffectDefinition grant) => owner.ActiveEffects.Any(active =>
            active is { Target: 1, TimeType: 0, Time: > 0, Suppressed: false } &&
            active.Trigger == trigger.Type && active.Type == grant.Type &&
            active.SourceLane == owner.Lane && active.SourceUnitId == owner.Unit.Id &&
            active.TriggerRate == trigger.Rate && active.TriggerValues.SequenceEqual(trigger.Values) &&
            active.Values.SequenceEqual(grant.Values) && (trigger.Type != 18 ||
                active.TimeMaximum == grant.Time && active.Apply == grant.Apply && active.ApplyRate == grant.ApplyRate));
    }

    private static EnemyRushReduction? ReadEnemyRushReduction(SkillSnapshot skill, int divisor)
    {
        if (skill.Trigger is not { Type: 11 } trigger || trigger.Rate < divisor
            || trigger.Values.Length == 0 || trigger.Values[0] <= 0 || skill.Effects.Count != 1
            || skill.Effects[0] is not { Type: 304, Target: 1, Apply: 0, TimeType: 0, Time: > 0 } effect
            || effect.ApplyRate > 0 || effect.Values.Length < 4 || effect.Values[3] != 2)
            return null;

        return new EnemyRushReduction(trigger.Values[0], effect.Values[0]);
    }

    private static IReadOnlyList<EnemyRushReduction> ReadEnemyRushReductions(ActorSnapshot target, int divisor)
    {
        List<EnemyRushReduction>? reductions = null;
        foreach (SkillSnapshot skill in target.Unit.EnemySkills)
        {
            if (ReadEnemyRushReduction(skill, divisor) is { } reduction)
                (reductions ??= new List<EnemyRushReduction>()).Add(reduction);
        }
        return reductions is null ? Array.Empty<EnemyRushReduction>() : reductions;
    }

    private static ClientDamageCorrections? ApplyEnemyRushReductions(ClientDamageCorrections? corrections,
        IReadOnlyList<EnemyRushReduction> reductions, int snapshotRush, int initialRush, int hitRush, int rushStep, int divisor)
    {
        int addedRate = 0;
        foreach (EnemyRushReduction reduction in reductions)
        {
            // 0x41BE8B checks the new RUSH once per normal or completed EX group.
            // The original snapshot already includes cuts active at its own RUSH.
            if (initialRush > snapshotRush && initialRush % reduction.Interval == 0)
                addedRate += reduction.Amount;
            for (int rush = initialRush + rushStep; rushStep > 0 && rush <= hitRush; rush += rushStep)
                if (rush % reduction.Interval == 0)
                    addedRate += reduction.Amount;
        }
        return ClientDamageCorrections.WithDamageRate(corrections, -addedRate, divisor);
    }

    private static bool CanTriggerUnverifiedEnemyAbility(BattleSnapshot battle, ActorSnapshot owner,
        TriggerDefinition? trigger, int? forcedStuns = null)
    {
        if (trigger is null || trigger.Type <= 2)
            return false;
        if (trigger.Type == 12 && trigger.Values.Length > 0 && battle.EnemyTeam.MaxHp > 0
            && battle.EnemyTeam.Hp < NativeHpThreshold(battle.EnemyTeam.MaxHp, trigger.Values[0], battle.Calculation.CorrectionDivisor)
            && !battle.Enemies.Any(e => e.ActiveEffects.Any(a => a.Type == 306)))
            return false;
        if (trigger.Type == 25 && trigger.Values.Length > 0)
        {
            // Normal stun can affect at most one new enemy in the supported attack sequence.
            int newStuns = forcedStuns ?? (battle.EnemyTeam.IsStunned ? 0 : 1);
            int maximumStunned = battle.Enemies.Count(note => note.Lane != owner.Lane && note.StunWt > 0) + newStuns;
            return maximumStunned >= trigger.Values[0];
        }
        return true;
    }

    private static long? GetEnemyHpAbilityDamageLimit(BattleSnapshot battle, SkillSnapshot action, out EnemyHpReduction? reduction)
    {
        TeamSnapshot enemy = battle.EnemyTeam;
        bool canProject = enemy.Barrier is null && enemy.WeakHpState is { DamageBlocked: false, MinimumHp: 0 }
            && action.Effects.Any(effect => effect.Type == 101)
            && action.Effects.Count(effect => effect.Type is >= 100 and < 200) == 1;
        int? highestThreshold = null;
        int? cutThreshold = null;
        var rates = new Dictionary<int, int>();
        bool multipleThresholds = false;
        reduction = null;
        foreach (ActorSnapshot note in battle.Enemies)
        {
            foreach (SkillSnapshot skill in note.Unit.EnemySkills)
            {
                // StartCTAfter is checked by the timeline. HP triggers run in SetDamage.
                if (skill.Trigger is not { Type: 2 } trigger)
                    continue;
                if (ChangesOnlyMovement(skill, action) || skill.Effects.Count > 0 &&
                    skill.Effects.All(e => e is { Type: 1003 or 2004, Target: 1 }))
                    continue;
                if (trigger.Values.Length == 0 || enemy.MaxHp <= 0)
                    return 0;
                int threshold = NativeHpThreshold(enemy.MaxHp, trigger.Values[0], battle.Calculation.CorrectionDivisor);
                // TeamHPUnder runs once while eligible and releases its effect when HP recovers.
                if (enemy.Hp <= threshold && skill.Effects.Count > 0
                    && skill.Effects.All(effect => effect is { Type: 303 or 304, Target: 1 }
                        && note.ActiveEffects.Any(active => active.Type == effect.Type && active.Time > 0
                            && active.Trigger == 2 && active.SourceLane == note.Lane && active.SourceUnitId == note.Unit.Id
                            && active.TriggerValues.SequenceEqual(trigger.Values) && active.Values.SequenceEqual(effect.Values))))
                    continue;
                if (canProject && enemy.Hp > threshold && TryGetEnemyHpReduction(skill, battle.Calculation.CorrectionDivisor, out int amount))
                {
                    multipleThresholds |= cutThreshold.HasValue && cutThreshold.Value != threshold;
                    cutThreshold = Math.Max(cutThreshold.GetValueOrDefault(int.MinValue), threshold);
                    rates[note.Lane] = rates.TryGetValue(note.Lane, out int previous) ? previous + amount : amount;
                }
                else
                    highestThreshold = Math.Max(highestThreshold.GetValueOrDefault(int.MinValue), threshold);
            }
        }
        if (cutThreshold is int known)
        {
            if (multipleThresholds)
                highestThreshold = Math.Max(highestThreshold.GetValueOrDefault(int.MinValue), known);
            else
                reduction = new EnemyHpReduction(known, rates);
        }
        return enemy.Hp - highestThreshold;
    }

    private static bool HasPlayerHpAbility(IReadOnlyList<ActorSnapshot> players)
        => players.Any(ally => ally.Unit.EnemySkills.Any(ability => ability.Trigger?.Type is 2 or 12)
            || ally.PassiveEffects.Any(passive => passive.Effect?.Apply == 3));
}
