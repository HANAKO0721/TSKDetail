namespace TSKDetail.Core;

public readonly struct ClientHitCounterProjection
{
    public int MarkerType { get; }
    public int EffectIndex { get; }
    public int EffectType { get; }
    public int UsesBefore { get; }
    public int UsesAfter { get; }
    public IReadOnlyList<(int Lane, EffectSnapshot Effect)> AttackBuffs { get; }
    public IReadOnlyList<ClientHitCounterMovementProjection> Movements { get; }

    public ClientHitCounterProjection(int markerType, int effectIndex, int effectType, int usesBefore, int usesAfter,
        IReadOnlyList<(int Lane, EffectSnapshot Effect)>? attackBuffs = null,
        IReadOnlyList<ClientHitCounterMovementProjection>? movements = null)
    {
        MarkerType = markerType;
        EffectIndex = effectIndex;
        EffectType = effectType;
        UsesBefore = usesBefore;
        UsesAfter = usesAfter;
        AttackBuffs = attackBuffs ?? Array.Empty<(int Lane, EffectSnapshot Effect)>();
        Movements = movements ?? Array.Empty<ClientHitCounterMovementProjection>();
    }
}

public readonly struct ClientHitCounterMovementProjection
{
    public int Lane { get; }
    public IReadOnlyList<(int Before, int After)> Outcomes { get; }

    internal ClientHitCounterMovementProjection(int lane, IReadOnlyList<(int Before, int After)> outcomes)
    {
        Lane = lane;
        Outcomes = outcomes;
    }
}

public readonly struct ClientBarrierCounterProjection
{
    public int SourceLane { get; }
    public int RemainingNotesBefore { get; }
    public int RemainingNotesAfter { get; }

    public ClientBarrierCounterProjection(int sourceLane, int remainingNotesBefore, int remainingNotesAfter)
    {
        SourceLane = sourceLane;
        RemainingNotesBefore = remainingNotesBefore;
        RemainingNotesAfter = remainingNotesAfter;
    }
}

public readonly struct ClientHitOutcome
{
    private static readonly int[] HitCounterOrder = { 356, 359 };
    private static readonly int[] DamageBlockingAuraOrder = { 305, 332, 333 };
    private static readonly int[] MovementFieldTypes = { 1 };

    public long IncomingDamage { get; }
    public long DamageAfterAuras { get; }
    public long TargetRecordedDamage { get; }
    public long TargetHpDamage { get; }
    public long TargetHpHealing { get; }
    public long TargetHpDelta => TargetHpHealing - TargetHpDamage;
    public long AttackerRecordedDamage { get; }
    public long AttackerHpDamage { get; }
    public long ReflectedDamage { get; }
    public long DrainAmount { get; }
    public bool BlockedByTargetBarrier { get; }
    public bool BlockedByTargetWeakGauge { get; }
    public ClientWeakGaugeProjection? TargetWeakGauge { get; }
    public string WeakGaugeIssue { get; }
    public BarrierSnapshot? TargetBarrierAfter { get; }
    public BarrierSnapshot? AttackerBarrierAfter { get; }
    public IReadOnlyList<ClientHitCounterProjection> TargetCounters { get; }
    public ClientHitCounterProjection? TargetCounter => TargetCounters is { Count: > 0 } ? TargetCounters[0] : null;
    public ClientBarrierCounterProjection? TargetBarrierCounter { get; }
    public string CounterIssue { get; }
    public IReadOnlyList<int> RemovedTargetEffectIndices { get; }

    private ClientHitOutcome(long incomingDamage, long damageAfterAuras, long targetRecordedDamage, long targetHpDamage,
        long targetHpHealing, long attackerRecordedDamage, long attackerHpDamage, long reflectedDamage, long drainAmount,
        bool blockedByTargetBarrier, bool blockedByTargetWeakGauge, ClientWeakGaugeProjection? targetWeakGauge, string weakGaugeIssue,
        BarrierSnapshot? targetBarrierAfter, BarrierSnapshot? attackerBarrierAfter,
        IReadOnlyList<ClientHitCounterProjection> targetCounters, ClientBarrierCounterProjection? targetBarrierCounter, string counterIssue,
        IReadOnlyList<int> removedTargetEffectIndices)
    {
        IncomingDamage = incomingDamage;
        DamageAfterAuras = damageAfterAuras;
        TargetRecordedDamage = targetRecordedDamage;
        TargetHpDamage = targetHpDamage;
        TargetHpHealing = targetHpHealing;
        AttackerRecordedDamage = attackerRecordedDamage;
        AttackerHpDamage = attackerHpDamage;
        ReflectedDamage = reflectedDamage;
        DrainAmount = drainAmount;
        BlockedByTargetBarrier = blockedByTargetBarrier;
        BlockedByTargetWeakGauge = blockedByTargetWeakGauge;
        TargetWeakGauge = targetWeakGauge;
        WeakGaugeIssue = weakGaugeIssue;
        TargetBarrierAfter = targetBarrierAfter;
        AttackerBarrierAfter = attackerBarrierAfter;
        TargetCounters = targetCounters;
        TargetBarrierCounter = targetBarrierCounter;
        CounterIssue = counterIssue;
        RemovedTargetEffectIndices = removedTargetEffectIndices;
    }

    /// <summary>Resolves one hit's recorded damage, direct HP changes, and shields in battle modes 1 through 7.</summary>
    public static bool TryResolveNormalHit(BattleSnapshot battle, ActorSnapshot attacker, ActorSnapshot target,
        long incomingDamage, bool isPlayerAttack, out ClientHitOutcome outcome, out string issue)
    {
        outcome = default;
        issue = "";
        if (battle.BattleMode is < 1 or > 7 || battle.IsTutorialPlay)
        {
            issue = "此战斗模式的扣血规则尚待核对";
            return false;
        }
        if (attacker.IsDead || attacker.IsDefeated || target.IsDead || target.IsDefeated)
        {
            issue = "攻击者或目标已退场";
            return false;
        }
        int divisor = battle.Calculation.CorrectionDivisor;
        if (divisor <= 0 || incomingDamage < 0)
        {
            issue = "本击伤害或战斗修正分母尚未取得";
            return false;
        }

        TeamSnapshot defendingTeam = isPlayerAttack ? battle.EnemyTeam : battle.PlayerTeam;
        TeamSnapshot attackingTeam = isPlayerAttack ? battle.PlayerTeam : battle.EnemyTeam;
        bool isDefeatAttack = battle.BattleMode == 5;
        if (isDefeatAttack && target.NoteBattleMode is null)
        {
            issue = "目标角色的独立 HP 模式尚未取得";
            return false;
        }
        bool targetUsesPersonalHp = isDefeatAttack && target.NoteBattleMode == 5;
        bool enemyHpIsFixed = battle.BattleMode is 6 or 7;
        bool fixedTargetHp = enemyHpIsFixed && isPlayerAttack;
        bool fixedAttackerHp = enemyHpIsFixed && !isPlayerAttack;
        long targetHp = defendingTeam.Hp;
        long attackerHp = attackingTeam.Hp;
        BarrierSnapshot? targetBarrier = CopyBarrier(defendingTeam.Barrier);
        BarrierSnapshot? attackerBarrier = CopyBarrier(attackingTeam.Barrier);
        ActorSnapshot? reflectionShieldOwner = attackerBarrier is { Type: 395 } shield
            ? (isPlayerAttack ? battle.Players : battle.Enemies).FirstOrDefault(n =>
                n.Lane == shield.SourceLane && n.Unit.Id == shield.SourceUnitId) : null;
        long reflected = 0;
        long recordedReflection = 0;
        long drain = 0;
        long damage = incomingDamage;
        List<int>? removed = target.ActiveEffects.Count == 0 ? null : new List<int>();

        // The native correction routine skips all Note effects when the defending team has a shield.
        if (targetBarrier is null && target.ActiveEffects.Count != 0)
        {
            IReadOnlyList<EffectSnapshot> effects = target.ActiveEffects;
            if (targetHp > 0)
            {
                int reflection = StrongestIndex(effects, 307);
                if (reflection >= 0 && !TryReflect(effects[reflection], incomingDamage, divisor, attackingTeam,
                        fixedAttackerHp, reflectionShieldOwner, ref attackerHp, ref attackerBarrier, ref reflected, ref recordedReflection, out issue))
                    return false;
                foreach (EffectSnapshot effect in effects)
                {
                    if (effect.Type == 916 && !TryReflect(effect, incomingDamage, divisor, attackingTeam,
                            fixedAttackerHp, reflectionShieldOwner, ref attackerHp, ref attackerBarrier, ref reflected, ref recordedReflection, out issue))
                        return false;
                }
            }

            int drainIndex = StrongestIndex(effects, 306);
            if (drainIndex >= 0)
                drain = Scale(incomingDamage, effects[drainIndex].Values[0], divisor);

            damage = ApplyDamageBlockingAuras(target, damage, removed);
        }

        ActorSnapshot? barrierSource = targetBarrier is { Type: 395, SourceLane: int sourceLane, SourceUnitId: int sourceUnitId }
            ? (isPlayerAttack ? battle.Enemies : battle.Players)
                .FirstOrDefault(note => note.Lane == sourceLane && note.Unit.Id == sourceUnitId)
            : null;
        if (!TryApplyTeamDamage(defendingTeam, fixedTargetHp, damage, true, barrierSource, ref targetHp, ref targetBarrier,
                out long recordedDamage, out bool blockedByBarrier, out int? barrierMove, out issue))
            return false;

        bool blockedByWeakGauge = defendingTeam.WeakHpState?.DamageBlocked == true;
        ClientWeakGaugeProjection? weakGauge = null;
        string weakGaugeIssue = "";
        if (isPlayerAttack && blockedByWeakGauge)
        {
            if (defendingTeam.WeakGauge is not { IsWarning: true } gauge)
                weakGaugeIssue = "弱点量表的当前值或削减参数尚未取得";
            else if (ClientWeakGauge.TryProjectNormal(gauge, attacker, damage, divisor, out var projected, out weakGaugeIssue))
                weakGauge = projected;
        }
        if (isDefeatAttack && reflected != 0 && attacker.NoteBattleMode is null)
        {
            issue = "受反伤攻击者的独立 HP 模式尚未取得";
            return false;
        }

        // Only Notes initialized with DefeatAttack mode deduct HP before the separate team damage call.
        long damageTaken = targetUsesPersonalHp ? damage : defendingTeam.Hp - targetHp;
        bool attackerUsesPersonalHp = isDefeatAttack && attacker.NoteBattleMode == 5;
        long reflectionTaken = attackerUsesPersonalHp ? reflected : attackingTeam.Hp - attackerHp;
        long healed = !targetUsesPersonalHp && !fixedTargetHp && drain > 0 && targetHp > 0 && targetHp <= defendingTeam.MaxHp
            ? Math.Min(drain, defendingTeam.MaxHp - targetHp)
            : 0;
        string counterIssue = "";
        ClientBarrierCounterProjection? barrierCounter = null;
        if (barrierMove is int distance && barrierSource is { } caster)
        {
            int position = caster.RemainingNotes;
            float rate = 0;
            if (position == 0 || TryGetMovementFieldRate(battle, caster, !isPlayerAttack, out rate, out string fieldIssue))
                barrierCounter = new ClientBarrierCounterProjection(caster.Lane, position, MoveWithFieldCorrection(position, distance, rate));
            else
                AddCounterRecipientIssue(ref counterIssue, caster.Lane, $"次数屏障反击前移 · {fieldIssue}");
        }
        // The shared team can reach zero in SetDamage before the Note dispatches its hit counters.
        IReadOnlyList<ClientHitCounterProjection> counters = target.ActiveEffects.Count != 0 && defendingTeam.Hp > 0 && (!targetUsesPersonalHp || target.Hp > damage)
            ? ProjectHitCounters(battle, target, !isPlayerAttack, barrierCounter, removed, ref counterIssue) : Array.Empty<ClientHitCounterProjection>();
        outcome = new ClientHitOutcome(incomingDamage, damage, recordedDamage, damageTaken, healed, recordedReflection,
            reflectionTaken, reflected, drain, blockedByBarrier, blockedByWeakGauge, weakGauge, weakGaugeIssue,
            targetBarrier, attackerBarrier, counters, barrierCounter, counterIssue, (IReadOnlyList<int>?)removed ?? Array.Empty<int>());
        return true;
    }

    internal static long ApplyDamageBlockingAuras(ActorSnapshot target, long damage, List<int>? removed = null)
    {
        IReadOnlyList<EffectSnapshot> effects = target.ActiveEffects;
        foreach (int type in DamageBlockingAuraOrder)
        {
            int index = StrongestIndex(effects, type);
            if (index < 0)
                continue;
            int[] values = effects[index].Values;
            bool? blocked = type switch
            {
                305 => damage <= values[0],
                332 => damage >= values[0],
                333 when values[2] == 1 => target.RemainingNotes >= values[0],
                333 when values[2] == 2 => target.RemainingNotes <= values[0],
                _ => null
            };
            if (blocked == true)
                damage = 0;
            else if (blocked == false && values[1] != 2)
                removed?.Add(index);
        }
        return damage;
    }

    private static bool TryReflect(EffectSnapshot effect, long incomingDamage, int divisor, TeamSnapshot attackerTeam,
        bool fixedHp, ActorSnapshot? source, ref long attackerHp, ref BarrierSnapshot? barrier, ref long reflected, ref long recordedReflection,
        out string issue)
    {
        // Reflection bypasses the normal team damage call when a count shield is available.
        if (barrier is { Type: 308 or 395 or 2016 })
            return TryConsumeCount(ref barrier, source, out _, out issue);

        long damage = CalculateReflectionDamage(effect, incomingDamage, divisor);
        reflected += damage;
        if (!TryApplyTeamDamage(attackerTeam, fixedHp, damage, false, null, ref attackerHp, ref barrier,
                out long recordedDamage, out _, out _, out issue))
            return false;
        recordedReflection += recordedDamage;
        return true;
    }

    internal static long CalculateReflectionDamage(EffectSnapshot effect, long incomingDamage, int divisor)
    {
        long damage = Scale(incomingDamage, effect.Values[0], divisor);
        return effect.Type == 307 && effect.Values[1] > 0 ? Math.Min(damage, effect.Values[1]) : damage;
    }

    internal static int ReflectionCount(IReadOnlyList<EffectSnapshot> effects) =>
        (effects.Any(e => e.Type == 307) ? 1 : 0) + effects.Count(e => e.Type == 916);

    internal static long TotalReflection(IReadOnlyList<EffectSnapshot> effects, long damage, int divisor, long shield = 0)
    {
        long total = 0;
        if (StrongestEffect(effects, 307) is { } active && shield-- <= 0)
            total += CalculateReflectionDamage(active, damage, divisor);
        foreach (var passive in effects)
            if (passive.Type == 916 && shield-- <= 0)
                total += CalculateReflectionDamage(passive, damage, divisor);
        return total;
    }

    internal static EffectSnapshot? StrongestEffect(IReadOnlyList<EffectSnapshot> effects, int type)
    {
        int index = StrongestIndex(effects, type);
        return index < 0 ? null : effects[index];
    }

    private static bool TryApplyTeamDamage(TeamSnapshot team, bool fixedHp, long damage, bool normalHit, ActorSnapshot? barrierSource,
        ref long hp, ref BarrierSnapshot? barrier, out long recordedDamage, out bool blockedByBarrier,
        out int? barrierMove, out string issue)
    {
        recordedDamage = 0;
        blockedByBarrier = false;
        barrierMove = null;
        issue = "";
        if (damage == 0 && barrier is null) return true;

        WeakHpSnapshot? weak = team.WeakHpState;
        if (weak is null)
        {
            issue = "受伤队伍的弱点量表挡伤和 HP 门槛尚未取得";
            return false;
        }
        if (weak.DamageBlocked) return true;
        if (barrier is not null)
        {
            blockedByBarrier = true;
            switch (barrier.Type)
            {
                case 318 or 354:
                    if (damage > 0)
                    {
                        barrier.Value -= damage;
                        if (barrier.Value <= 0) barrier = null;
                    }
                    return true;
                case 308 or 395 or 2016:
                    return !normalHit || TryConsumeCount(ref barrier, barrierSource, out barrierMove, out issue);
                default:
                    issue = $"队伍屏障 {barrier.Type} 的扣除规则尚待核对";
                    return false;
            }
        }

        if (weak.MinimumHp > 0 && hp - damage < weak.MinimumHp)
            damage = hp - weak.MinimumHp;

        // SetDamage records the packet returned by SubHP even when the mode keeps enemy HP fixed.
        recordedDamage = damage;
        if (!fixedHp)
            hp = Math.Max(0L, hp - damage);
        return true;
    }

    private static bool TryConsumeCount(ref BarrierSnapshot? barrier, ActorSnapshot? source,
        out int? movement, out string issue)
    {
        BarrierSnapshot current = barrier!;
        movement = null;
        if (!TryReadCountBarrierResponse(current, source, out var response, out issue))
            return false;
        movement = response.Move;
        current.Value--;
        if (current.Value <= 0) barrier = null;
        return true;
    }

    internal static bool TryReadCountBarrierResponse(BarrierSnapshot barrier, ActorSnapshot? source,
        out (int? Move, int ExGain) response, out string issue)
    {
        response = default;
        issue = "";
        if (barrier.Type is not (395 or 2016))
            return true;
        if (barrier.CounterSkills is null)
        {
            issue = "次数屏障的反击定义尚未取得";
            return false;
        }

        IReadOnlyList<SkillEffectDefinition>? effects = null;
        int firstFollowUp = 0;
        foreach (SkillSnapshot skill in barrier.CounterSkills)
        {
            for (int index = 0; index < skill.Effects.Count; index++)
            {
                if (skill.Effects[index].Type != barrier.Type)
                    continue;
                effects = skill.Effects;
                firstFollowUp = index + 1;
            }
        }
        if (effects is null || firstFollowUp == effects.Count)
            return true;

        SkillEffectDefinition followUp = effects[firstFollowUp];
        if (barrier.Type != 395 || firstFollowUp != effects.Count - 1
            || followUp is not { Type: 705 or 713, Target: 1, Apply: 0, ApplyRate: 0 }
            || followUp.Values.Length == 0 || followUp.Values[0] < 0
            || followUp.Type == 705 && (followUp.Values.Length < 2 || followUp.Values[0] != followUp.Values[1]))
        {
            issue = $"次数屏障的反击附加效果 {followUp.Type} 尚待结算";
            return false;
        }
        if (source is null || source.IsDead || source.IsDefeated)
        {
            issue = "次数屏障反击的施法者状态尚未取得";
            return false;
        }
        response = followUp.Type == 705 ? (followUp.Values[0], 0) : (null, followUp.Values[0]);
        return true;
    }

    internal static int MoveCountBarrierSource(int position, int distance, long uses)
        => position == 0 ? 0 : (int)Math.Max(1L, position - (long)distance * uses);

    internal static IReadOnlyList<ClientHitCounterProjection> ProjectHitCounters(BattleSnapshot battle, ActorSnapshot target,
        bool targetIsPlayer, ClientBarrierCounterProjection? barrierCounter, List<int>? removed, ref string issue,
        bool projectMovement = true, (int RaceMask, int Distance)? priorRaceMove = null, (int First, int Second)? priorTeamMove = null)
    {
        List<ClientHitCounterProjection>? projections = null;
        foreach (int markerType in HitCounterOrder)
        {
            // The native dispatch consumes the first active instance of each type, in 356 then 359 order.
            int index = 0;
            while (index < target.ActiveEffects.Count && target.ActiveEffects[index].Type != markerType)
                index++;
            if (index == target.ActiveEffects.Count)
                continue;

            if (ProjectHitCounter(battle, target, targetIsPlayer, target.ActiveEffects[index], barrierCounter,
                projectMovement, priorRaceMove, priorTeamMove, out string counterIssue) is { } counter)
            {
                (projections ??= new()).Add(counter);
                if (counter.UsesAfter == 0)
                    removed?.Add(index);
            }
            if (counterIssue.Length > 0 && issue != counterIssue)
                issue = issue.Length == 0 ? counterIssue : $"{issue} · {counterIssue}";
        }
        return projections is null ? Array.Empty<ClientHitCounterProjection>() : projections;
    }

    private static ClientHitCounterProjection? ProjectHitCounter(BattleSnapshot battle, ActorSnapshot target,
        bool targetIsPlayer, EffectSnapshot active, ClientBarrierCounterProjection? barrierCounter, bool projectMovement,
        (int RaceMask, int Distance)? priorRaceMove, (int First, int Second)? priorTeamMove, out string issue)
    {
        issue = "";
        if (active.Suppressed || active.IsProhibited || active.Values.Length == 0
            || active.SourceLane != target.Lane || active.SourceUnitId != target.Unit.Id)
        {
            issue = "受击反击的当前效果或技能变体尚待结算";
            return null;
        }

        IEnumerable<SkillSnapshot?> skills = target.Unit.Skills;
        if (target.Awakening is { IsAwakened: true })
        {
            // GetSkill(false) looks up the Note's current slots before reading the raw effect index.
            (SkillSnapshot? ex1, SkillSnapshot? ex2) = ClientSkillSelection.SelectCurrentExSkills(target);
            skills = new[] { ex1, ex2 };
        }
        int skillSlot = 0;
        foreach (SkillSnapshot? skill in skills)
        {
            skillSlot++;
            if (skill is null)
                continue;
            SkillEffectDefinition? marker = skill.Effects.FirstOrDefault(effect => effect.Type == active.Type);
            if (marker is null)
                continue;
            int effectIndex = marker.Values.ElementAtOrDefault(1);
            if (effectIndex > 0 && effectIndex <= skill.Effects.Count)
            {
                SkillEffectDefinition effect = skill.Effects[effectIndex - 1];
                if (active.Type == 356 && ReferenceEquals(effect, marker) && effect is { Target: 1, Apply: 0, ApplyRate: 0 }
                    && !target.ActiveEffects.Any(activeEffect => activeEffect.Type == 900))
                    return new ClientHitCounterProjection(active.Type, effectIndex, effect.Type, active.Values[0], effect.Values[0]);

                bool movement = effect is { Type: 705, Target: 47 or 48 or 50 or 60, Apply: 0, ApplyRate: 0 };
                bool attackUp = active.Type == 359 && effect is { Type: 300, Target: 47 or 48 or 50, Apply: 0, ApplyRate: 0 };
                if (movement || attackUp)
                {
                    // Execute applies its tail to each recipient before decrementing the original marker.
                    IReadOnlyList<(int Lane, EffectSnapshot Effect)>? buffs = null;
                    IReadOnlyList<ClientHitCounterMovementProjection>? movements = null;
                    if (movement && projectMovement)
                        movements = ProjectCounterMovements(battle, target, targetIsPlayer, skillSlot, effectIndex, effect,
                            barrierCounter, priorRaceMove, priorTeamMove, out issue);
                    else if (attackUp)
                        buffs = ProjectCounterAttackBuffs(battle, target, targetIsPlayer, skillSlot, effectIndex, effect, out issue);
                    return new ClientHitCounterProjection(active.Type, effectIndex, effect.Type, active.Values[0],
                        Math.Max(0, active.Values[0] - 1), buffs, movements);
                }
            }
            issue = "受击反击所引用的附加效果尚待结算";
            return null;
        }

        issue = "受击反击的技能定义尚未取得";
        return null;
    }

    private static IReadOnlyList<ClientHitCounterMovementProjection>? ProjectCounterMovements(BattleSnapshot battle,
        ActorSnapshot source, bool targetIsPlayer, int skillSlot, int effectIndex, SkillEffectDefinition effect,
        ClientBarrierCounterProjection? barrierCounter, (int RaceMask, int Distance)? priorRaceMove,
        (int First, int Second)? priorTeamMove, out string issue)
    {
        issue = "";
        if (effect is not { Target: 47 or 48 or 50, TargetValues.Length: >= 2, Values.Length: >= 5 }
            || (effect.Values[2], effect.Values[3], effect.Values[4]) != (0, 0, 0)
            || effect.Values[0] <= 0 || effect.Values[1] < effect.Values[0]
            || effect.Target == 47 && effect.TargetValues[0] <= 0
            || effect.Target == 48 && effect.TargetValues[0] <= 0
            || effect.Target == 50 && (effect.TargetValues[0] <= 0 || effect.TargetValues[1] <= 0))
        {
            issue = "受击反击的逐目标前移尚待结算";
            return null;
        }
        if (source.ActiveEffects.Any(active => active.Type == 900 && (active.Values.Length < 2
            || (active.Values[0], active.Values[1]) == (skillSlot, effectIndex))))
        {
            issue = "受击反击前移的装备强化尚待结算";
            return null;
        }

        IReadOnlyList<ActorSnapshot> notes = targetIsPlayer ? battle.Players : battle.Enemies;
        TeamSnapshot team = targetIsPlayer ? battle.PlayerTeam : battle.EnemyTeam;
        if (!notes.Any(note => note.Lane == source.Lane) || team.RaceMembers is { } members && members.Count != notes.Count)
            issue = "受击反击前移所需的队伍成员尚未完整取得";

        var movements = new List<ClientHitCounterMovementProjection>();
        foreach (ActorSnapshot note in notes)
        {
            // Execute skips Notes already at ACT before rolling a movement distance.
            if (note.RemainingNotes == 0)
                continue;
            bool? matches = MatchesCounterRecipient(battle, note, targetIsPlayer, effect);
            if (matches == false)
                continue;
            if (!matches.HasValue || note.IsDead || note.IsDefeated)
            {
                string condition = effect.Target switch { 47 => "属性", 48 => "种族", _ => "属性、种族" };
                AddCounterRecipientIssue(ref issue, note.Lane, $"前移所需的{condition}、场地或成员状态尚未取得");
                continue;
            }

            if (!TryGetMovementFieldRate(battle, note, targetIsPlayer, out float rate, out string fieldIssue))
            {
                AddCounterRecipientIssue(ref issue, note.Lane, $"前移 · {fieldIssue}");
                continue;
            }

            // Team damage can move this same Note through 395 before dispatching the hit counter.
            int position = barrierCounter is { } barrier && barrier.SourceLane == note.Lane
                ? barrier.RemainingNotesAfter : note.RemainingNotes;
            if (priorRaceMove is { } earlier)
            {
                // This earlier T50 has an empty attribute mask, so only the race checks participate.
                bool? priorRecipient = ClientFieldEffects.MatchesRace(earlier.RaceMask, note);
                if (priorRecipient != true)
                    priorRecipient |= MatchesCounterAffinityField(battle, note, targetIsPlayer, 2);
                if (!priorRecipient.HasValue)
                {
                    AddCounterRecipientIssue(ref issue, note.Lane, "Sister 前移所需的种族或场地状态尚未取得");
                    continue;
                }
                if (priorRecipient.Value)
                    position = MoveWithFieldCorrection(position, earlier.Distance, rate);
            }
            movements.Add(new ClientHitCounterMovementProjection(note.Lane,
                ReactionMoveOutcomes(position, effect.Values[0], effect.Values[1], rate, priorTeamMove)));
        }
        return movements;
    }

    private static IReadOnlyList<(int Before, int After)> ReactionMoveOutcomes(int position, int firstDistance, int secondDistance,
        float rate, (int First, int Second)? priorTeamMove)
    {
        if (priorTeamMove is not { } prior)
            return OutcomesAt(position);
        int firstStart = MoveWithFieldCorrection(position, prior.First, rate);
        int secondStart = MoveWithFieldCorrection(position, prior.Second, rate);
        if (firstStart == secondStart)
            return OutcomesAt(firstStart);
        return OutcomesAt(Math.Min(firstStart, secondStart)).Concat(OutcomesAt(Math.Max(firstStart, secondStart))).ToArray();

        (int Before, int After)[] OutcomesAt(int start)
        {
            int first = MoveWithFieldCorrection(start, firstDistance, rate);
            int second = MoveWithFieldCorrection(start, secondDistance, rate);
            return first == second ? new[] { (start, first) }
                : new[] { (start, Math.Min(first, second)), (start, Math.Max(first, second)) };
        }
    }

    private static bool TryGetMovementFieldRate(BattleSnapshot battle, ActorSnapshot note, bool isPlayer, out float rate, out string issue)
    {
        rate = 0;
        if (!ClientFieldEffects.TryGetApplicableFields(battle, note, isPlayer, MovementFieldTypes, out var fields, out issue))
            return false;

        int fieldRate = 0;
        foreach (FieldEffectSnapshot field in fields)
        {
            if (field.Values.Length == 0)
            {
                issue = "场地修正值尚未取得";
                return false;
            }
            fieldRate -= field.Values[0];
        }
        rate = (float)((double)fieldRate / battle.Calculation.CorrectionDivisor);
        return true;
    }

    private static int MoveWithFieldCorrection(int position, int distance, float rate)
        // GetNoteMoveCount scales the roll, adds the original distance, and truncates.
        => MoveCountBarrierSource(position, (int)(distance + distance * rate), 1);

    private static IReadOnlyList<(int Lane, EffectSnapshot Effect)>? ProjectCounterAttackBuffs(BattleSnapshot battle,
        ActorSnapshot source, bool targetIsPlayer, int skillSlot, int effectIndex, SkillEffectDefinition effect, out string issue)
    {
        issue = "";
        if (effect is not { Target: 47 or 48 or 50, TimeType: 0, Time: > 0, Values.Length: >= 5, TargetValues.Length: >= 2 }
            || effect.Values[0] <= 0 || (effect.Values[1], effect.Values[2], effect.Values[3], effect.Values[4]) != (0, 0, 1, 0)
            || effect.Target == 47 && effect.TargetValues[0] <= 0
            || effect.Target == 48 && effect.TargetValues[0] <= 0
            || effect.Target == 50 && (effect.TargetValues[0] <= 0 || effect.TargetValues[1] <= 0))
        {
            issue = "受击反击的逐目标增攻尚待结算";
            return null;
        }

        // The counter dispatch numbers the current GetSkill(false) list, including an awakened replacement.
        EffectSnapshot[] upgrades = source.ActiveEffects.Where(active => active.Type == 900 && (active.Values.Length < 2
            || active.Values[0] == skillSlot && active.Values[1] == effectIndex)).ToArray();
        if (upgrades.Any(upgrade => upgrade.Values.Length < 4))
        {
            issue = "受击反击增攻的装备强化尚待结算";
            return null;
        }
        if (upgrades.Length > 0)
        {
            effect = ClientDamageFormula.PrepareSkillEffect(effect, skillSlot, effectIndex, upgrades);
            if (effect.ApplyRate != 0 || effect.Time <= 0 || effect.Values[0] <= 0
                || (effect.Values[1], effect.Values[2], effect.Values[3], effect.Values[4]) != (0, 0, 1, 0))
            {
                issue = "受击反击增攻的装备强化尚待结算";
                return null;
            }
        }

        IReadOnlyList<ActorSnapshot> notes = targetIsPlayer ? battle.Players : battle.Enemies;
        TeamSnapshot team = targetIsPlayer ? battle.PlayerTeam : battle.EnemyTeam;
        if (notes.Any(note => note.IsDead || note.IsDefeated) || team.RaceMembers is { } members && members.Count != notes.Count)
        {
            issue = "受击反击增攻所需的队伍成员尚未完整取得";
            return null;
        }

        var buffs = new List<(int Lane, EffectSnapshot Effect)>();
        foreach (ActorSnapshot note in notes)
        {
            bool? matches = MatchesCounterRecipient(battle, note, targetIsPlayer, effect);
            if (!matches.HasValue)
            {
                AddCounterRecipientIssue(ref issue, note.Lane, "增攻所需的属性、种族或场地状态尚未取得");
                continue;
            }
            if (!matches.Value)
                continue;
            buffs.Add((note.Lane, new EffectSnapshot
            {
                Id = effect.Id, Type = effect.Type, Target = effect.Target, TargetValues = (int[])effect.TargetValues.Clone(),
                TimeType = effect.TimeType, Time = effect.Time, TimeMaximum = effect.Time, Values = (int[])effect.Values.Clone(),
                Apply = effect.Apply, ApplyRate = effect.ApplyRate, ApplyValues = (int[])effect.ApplyValues.Clone(),
                SkillEffectValue = effect.Values[0], SourceLane = source.Lane, SourceUnitId = source.Unit.Id
            }));
        }
        return buffs;
    }

    private static void AddCounterRecipientIssue(ref string issue, int lane, string reason)
    {
        string recipientIssue = $"第 {lane + 1} 位{reason}";
        issue = issue.Length == 0 ? recipientIssue : $"{issue} · {recipientIssue}";
    }

    private static bool? MatchesCounterRecipient(BattleSnapshot battle, ActorSnapshot note, bool isPlayer, SkillEffectDefinition effect)
    {
        (bool? matches, int fieldBits) = effect.Target switch
        {
            47 => (ClientAttributeFormula.MatchesActorAttribute(note, effect.TargetValues[0], false), 1),
            48 => (ClientFieldEffects.MatchesRace(effect.TargetValues[0], note), 2),
            _ => (ClientAttributeFormula.MatchesActorAttribute(note, effect.TargetValues[0], false)
                | ClientFieldEffects.MatchesRace(effect.TargetValues[1], note), 3)
        };
        return matches == true ? true : matches | MatchesCounterAffinityField(battle, note, isPlayer, fieldBits);
    }

    private static bool? MatchesCounterAffinityField(BattleSnapshot battle, ActorSnapshot note, bool isPlayer, int bits)
    {
        if (battle.FieldEffects is null)
            return null;
        if (!battle.FieldEffects.Any(field => field.Type == 1008 && field.TargetType == (isPlayer ? 1 : 2)))
            return false;
        if (note.Unit.Affiliations is not { } affiliations)
            return null;
        if (!affiliations.Any(affiliation => affiliation > 0))
            return false;
        if (!ClientFieldEffects.TryGetApplicableFields(battle, note, isPlayer, new[] { 1008 }, out var fields, out _))
            return null;
        if (fields.Any(field => field.Values.Length > 0 && (field.Values[0] & bits) != 0))
            return true;
        return fields.Any(field => field.Values.Length == 0) ? null : false;
    }

    private static int StrongestIndex(IReadOnlyList<EffectSnapshot> effects, int type)
    {
        int first = -1;
        List<int>? matching = null;
        for (int i = 0; i < effects.Count; i++)
        {
            if (effects[i].Type != type) continue;
            if (first < 0) first = i;
            else (matching ??= new List<int> { first }).Add(i);
        }
        if (matching is null) return first;
        matching.Sort((left, right) => effects[right].Values[0] - effects[left].Values[0]);
        return matching[0];
    }

    internal static long Scale(long damage, int rate, int divisor)
        => (long)Math.Ceiling((float)damage * (float)((double)rate / divisor));

    private static BarrierSnapshot? CopyBarrier(BarrierSnapshot? source) => source is null ? null : new BarrierSnapshot
    {
        Type = source.Type,
        Value = source.Value,
        Time = source.Time,
        Release = source.Release,
        CounterSkills = source.CounterSkills,
        SourceUnitId = source.SourceUnitId,
        SourceLane = source.SourceLane
    };
}
