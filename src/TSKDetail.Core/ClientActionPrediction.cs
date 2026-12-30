namespace TSKDetail.Core;

public enum ClientActionStart
{
    CommandBeforeNormal,
    BeforeEx,
    NativeBeforeNormalSettlement
}

public readonly struct ClientBeforeExSisterAlternative
{
    internal ClientBeforeExSisterAlternative(string? sisterName, double probability, int attackAtExHit,
        float criticalMultiplierAtExHit, float skillMultiplierAtHit, int skillHitCount, int? attackAfterCriticalSister,
        int? attackAfterSecondCriticalSister, ClientRushSisterActivation? rushSisterActivation)
    {
        SisterName = sisterName;
        Probability = probability;
        AttackAtExHit = attackAtExHit;
        CriticalMultiplierAtExHit = criticalMultiplierAtExHit;
        SkillMultiplierAtHit = skillMultiplierAtHit;
        SkillHitCount = skillHitCount;
        AttackAfterCriticalSister = attackAfterCriticalSister;
        AttackAfterSecondCriticalSister = attackAfterSecondCriticalSister;
        RushSisterActivation = rushSisterActivation;
    }

    public string? SisterName { get; }
    public double Probability { get; }
    public int AttackAtExHit { get; }
    public float CriticalMultiplierAtExHit { get; }
    public float SkillMultiplierAtHit { get; }
    public int SkillHitCount { get; }
    public int? AttackAfterCriticalSister { get; }
    internal int? AttackAfterSecondCriticalSister { get; }
    public ClientRushSisterActivation? RushSisterActivation { get; }
}

public readonly struct ClientRushSisterActivation
{
    internal ClientRushSisterActivation(string sisterName, int afterSegment, int attack, float criticalMultiplier,
        int? targetLane = null, IReadOnlyList<int>? followingTargetLanes = null, int? attackAfterCriticalSister = null)
    {
        SisterName = sisterName;
        AfterSegment = afterSegment;
        Attack = attack;
        CriticalMultiplier = criticalMultiplier;
        TargetLane = targetLane;
        FollowingTargetLanes = followingTargetLanes ?? Array.Empty<int>();
        AttackAfterCriticalSister = attackAfterCriticalSister;
    }

    public string SisterName { get; }
    public int AfterSegment { get; }
    public int Attack { get; }
    public float CriticalMultiplier { get; }
    public int? TargetLane { get; }
    public IReadOnlyList<int> FollowingTargetLanes { get; }
    public int? AttackAfterCriticalSister { get; }
    public IReadOnlyList<ClientRushSisterActivation> Later { get; } = Array.Empty<ClientRushSisterActivation>();

    internal ClientRushSisterActivation(ClientRushSisterActivation first, ClientRushSisterActivation next)
    {
        this = first;
        Later = first.Later.Append(next).ToArray();
    }

    internal ClientRushSisterActivation? AtSegment(int completed)
    {
        if (completed < AfterSegment) return null;
        var current = this;
        for (int i = 0; i < Later.Count && Later[i].AfterSegment <= completed; i++) current = Later[i];
        return current;
    }
}

public readonly struct ClientImmediateRushSisterActivation
{
    internal ClientImmediateRushSisterActivation(string triggeringSisterName, string activatedSisterName, int triggerRush, int exStartRush)
    {
        TriggeringSisterName = triggeringSisterName;
        ActivatedSisterName = activatedSisterName;
        TriggerRush = triggerRush;
        ExStartRush = exStartRush;
    }

    public string TriggeringSisterName { get; }
    public string ActivatedSisterName { get; }
    public int TriggerRush { get; }
    public int ExStartRush { get; }
}

public sealed partial class ClientActionPrediction
{
    private ClientActionPrediction(
        SkillSnapshot skill,
        ClientDamagePrediction normal,
        IReadOnlyDictionary<int, ClientDamagePrediction> skillTargets,
        ClientDamagePrediction skillTotal,
        int attackAtExHit,
        float criticalMultiplierAtExHit,
        float skillMultiplierAtHit,
        int skillHitCount,
        float? skillMultiplierAtBonusRush,
        int skillDamageType,
        bool hasNormalPrediction, int? attackAfterCriticalSister = null, ClientWeakSkillPrediction? weakGauge = null,
        string? beforeExSisterName = null, IReadOnlyList<ClientBeforeExSisterAlternative>? beforeExSisterAlternatives = null,
        long? selfHpDamage = null, ClientRushSisterActivation? rushSisterActivation = null)
    {
        Skill = skill;
        Normal = normal;
        HasNormalPrediction = hasNormalPrediction;
        SkillTargets = skillTargets;
        SkillTotal = skillTotal;
        AttackAtExHit = attackAtExHit;
        CriticalMultiplierAtExHit = criticalMultiplierAtExHit;
        SkillMultiplierAtHit = skillMultiplierAtHit;
        SkillHitCount = skillHitCount;
        SkillMultiplierAtBonusRush = skillMultiplierAtBonusRush;
        SkillDamageType = skillDamageType;
        AttackAfterCriticalSister = attackAfterCriticalSister;
        WeakGauge = weakGauge;
        BeforeExSisterName = beforeExSisterName;
        BeforeExSisterAlternatives = beforeExSisterAlternatives ?? Array.Empty<ClientBeforeExSisterAlternative>();
        SelfHpDamage = selfHpDamage;
        RushSisterActivation = rushSisterActivation;
    }

    public SkillSnapshot Skill { get; }
    public ClientDamagePrediction Normal { get; }
    public bool HasNormalPrediction { get; }
    public IReadOnlyDictionary<int, ClientDamagePrediction> SkillTargets { get; }
    public ClientDamagePrediction SkillTotal { get; }
    // The selected target's per-hit ranges and means. Keep whole-attack branch
    // totals separate when a preceding critical or the shared HP changes a hit.
    internal ClientDamagePrediction[]? SelectedHits { get; private set; }
    // During a command the native target order may not exist yet. These are legal totals,
    // not independent per-target extrema or assumed equal-probability outcomes.
    public IReadOnlyList<ClientDamagePrediction> ConditionalTotals { get; private set; } = Array.Empty<ClientDamagePrediction>();
    public string ConditionSummary { get; private set; } = "";
    internal bool StatusDependent => LandedPrediction != null;
    internal int[]? CravingBands { get; private set; }
    internal ClientActionPrediction? LandedPrediction { get; private set; }
    internal ClientDamagePrediction DamageForStatus(bool landed) =>
        StatusDependent && landed ? ConditionalTotals[1] : SkillTotal;
    public int AttackAtExHit { get; }
    public int? AttackAfterCriticalSister { get; }
    internal int? AttackAfterSecondCriticalSister { get; private set; }
    public float CriticalMultiplierAtExHit { get; }
    public float SkillMultiplierAtHit { get; }
    public float? SkillMultiplierAtBonusRush { get; }
    public int SkillHitCount { get; }
    public int SkillDamageType { get; }
    public ClientWeakSkillPrediction? WeakGauge { get; }
    public ClientRushSisterActivation? RushSisterActivation { get; }
    public ClientImmediateRushSisterActivation? ImmediateRushSisterActivation { get; private set; }
    public ClientAllyExCounterForecast? AllyExCounter { get; private set; }
    public long? SelfHpDamage { get; }
    public ClientExHitOutcomePrediction? SkillHitOutcome { get; private set; }
    public string HitOutcomeIssue { get; private set; } = "";
    internal int ReflectionHits { get; private set; }
    public (double Probability, float CriticalNormalMultiplier, ClientDamagePrediction AfterNormal,
        ClientDamagePrediction AfterCritical)? NormalCriticalBranches { get; private set; }
    public IReadOnlyList<ClientBeforeExSisterAlternative> BeforeExSisterAlternatives { get; }
    private string? BeforeExSisterName { get; }
    // First damage group's lookup count, which can differ from the team's count after an EX-start Sister.
    internal IReadOnlyList<(ClientDamagePrediction Hit, int Critical)>? ShieldHits { get; private set; }
    internal int? SkillCriticalRate { get; private set; }
    internal int? FirstSkillRush { get; private set; }
    internal int RushStep { get; private set; } = 1;
    internal bool NeedsCriticalRush { get; private set; }
    internal bool NormalRushOnCritical { get; private set; }
    public bool SkillHasDamageEffect => SkillDamageType != 0;
    public bool SkillCanCritical => SkillHasDamageEffect && SkillDamageType is not (103 or 104 or 105 or 106 or 115);

    public static ClientActionPrediction? PredictEx(
        BattleSnapshot battle,
        ActorSnapshot actor,
        ActorSnapshot target,
        int slot,
        IReadOnlyDictionary<int, string> effectTypeNames,
        out string reason,
        ClientActionStart start = ClientActionStart.CommandBeforeNormal, long? lockedNormalDamage = null)
        => PredictExCore(battle, actor, target, slot, effectTypeNames, out reason, start, lockedNormalDamage, null, null);

    private static ClientActionPrediction? PredictExCore(BattleSnapshot battle, ActorSnapshot actor, ActorSnapshot target,
        int slot, IReadOnlyDictionary<int, string> effectTypeNames, out string reason, ClientActionStart start,
        long? lockedNormalDamage, Dictionary<SisterSnapshot, bool>? assumedReadiness,
        Dictionary<int, bool>? assumedBuffReleases, bool? forcedNormalCritical = null, bool? statusHit = null)
    {
        bool projectNormal = start != ClientActionStart.BeforeEx;
        bool normalIsLocked = start == ClientActionStart.NativeBeforeNormalSettlement;
        bool defeatAttack = battle.BattleMode == 5;
        bool boundDefeatedTarget = defeatAttack && !projectNormal
            && target is { NoteBattleMode: 5, Hp: <= 0, IsDead: true, IsDefeated: true, Unit.Id: > 0 }
            && battle.Action is { ExSelected: true, ExCutinBound: true, ExSequence: > 0, NormalSequence: > 0,
                NormalIsPlayer: true, NormalRawDamage: > 0 } binding
            && binding.SelectedExSlot == slot && binding.CurrentActorLane == actor.Lane && binding.ExActorLane == actor.Lane
            && binding.NormalActorLane == actor.Lane && binding.TargetLane == target.Lane && binding.NormalTargetLane == target.Lane;
        reason = ValidateAction(battle, actor, target, start, boundDefeatedTarget) ?? "";
        if (reason.Length != 0)
            return null;
        if (normalIsLocked && lockedNormalDamage is not >= 0)
            return Unavailable("当前动作尚未取得锁定的原生普攻伤害", out reason);

        // The normal hit can fill NowGauge. The active slots change when the timeline checks awakening.
        (SkillSnapshot? ex1, SkillSnapshot? ex2) = ClientSkillSelection.SelectCurrentExSkills(actor);
        SkillSnapshot? skill = slot switch { 1 => ex1, 2 => ex2, _ => null };
        if (skill is null)
            return Unavailable("当前 EX 技能定义未取得", out reason);
        if (actor.Unit.Skills[slot - 1].Unlock <= 0)
            return Unavailable("当前 EX 槽未解锁", out reason);
        if (BattleRuleChange.Issue(battle, actor, target, skill, projectNormal) is { } changedRule)
            return Unavailable(changedRule, out reason);
        if (boundDefeatedTarget && !CanContinueDefeatSkill(skill))
            return Unavailable("击破后该 EX 的前置或目标分派尚待结算", out reason);
        int equipmentSlot = slot + (skill.Id > 0 ? 2 : 0);
        bool boundBeforeEx = !projectNormal && battle.Action is { ExSelected: true, ExCutinBound: true, ExSequence: > 0 } boundAction
            && boundAction.CurrentActorLane == actor.Lane && boundAction.ExActorLane == actor.Lane
            && boundAction.SelectedExSlot == slot && boundAction.TargetLane == target.Lane;
        var teamTailMove = boundBeforeEx && defeatAttack && battle.EnemyTeam.Barrier is null && battle.EnemyTeam.WeakGauge is null
            ? ReadTeamTailMove(skill, actor, equipmentSlot) : null;
        if (actor.SkillCooldowns.Count >= equipmentSlot && actor.SkillCooldowns[equipmentSlot - 1] > 0)
            return Unavailable("当前 EX 槽仍在冷却", out reason);
        if (skill.Cost < 0)
            return Unavailable("当前 EX 消耗尚未取得", out reason);
        int fraction = battle.Calculation.CorrectionDivisor;
        if (fraction <= 0)
            return Unavailable("当前技能消耗修正分母尚未取得", out reason);
        if (battle.FieldEffects is null) return Unavailable("场地状态尚未取得", out reason);
        if (ClientSkillSelection.Cost(battle, actor, skill) is not int affordabilityThreshold)
            return Unavailable("此 EX 的独立减耗所需的队伍状态尚未取得", out reason);
        if (battle.PlayerTeam.EffectiveEx < affordabilityThreshold)
            return Unavailable("当前 EX 未达到技能消耗", out reason);

        int exAtSkillStart = projectNormal ? -1 : battle.PlayerTeam.EffectiveEx;
        var normalGainSkill = (start is ClientActionStart.CommandBeforeNormal or ClientActionStart.BeforeEx)
            && actor.Unit.AttackKind is >= 1 and <= 3
            && ClientSisterTriggers.CanSeparateWeakResponse(battle) && IsSimpleNormalExGainSkill(battle, actor, skill, start)
            ? ClientSisterTriggers.FindReadyNormalExGainSkill(battle) : null;
        var statusBranch = ClientSisterTriggers.BeforeStatusHit(battle, actor, target, skill, start);
        if (!ClientSisterTriggers.TryResolveOtherBeforeDamage(battle, actor, target, skill, start,
                normalGainSkill is not null, statusBranch, assumedReadiness, out var enhancement, out var debuffSisters, out reason))
            return null;
        var statusListener = statusBranch?.Source;
        if (statusListener == null && debuffSisters != null &&
            skill.Effects.TakeWhile(e => e.Type is not (>= 100 and < 200)).Any(IsTimedStatus))
            statusListener = debuffSisters.SelectMany(s => s.Unit.SisterActiveSkills).FirstOrDefault(k => k.Trigger?.Type == 26);
        bool checksFrostbite = skill.Effects.TakeWhile(e => e.Type is not (>= 100 and < 200))
            .Any(e => e.Type == 508 && e.Target is 2 or 4)
            && battle.Enemies.Any(e => e.Unit.EnemySkills.Any(IsFrostbiteAbility));
        if ((statusListener != null || checksFrostbite) && !statusHit.HasValue)
        {
            var miss = PredictExCore(battle, actor, target, slot, effectTypeNames, out reason, start, lockedNormalDamage,
                assumedReadiness, assumedBuffReleases, forcedNormalCritical, false);
            if (miss == null) return null;
            var landed = PredictExCore(battle, actor, target, slot, effectTypeNames, out reason, start, lockedNormalDamage,
                assumedReadiness, assumedBuffReleases, forcedNormalCritical, true);
            if (landed == null) return null;
            if (miss.SkillTotal.Equals(landed.SkillTotal) && Nullable.Equals(miss.SkillHitOutcome, landed.SkillHitOutcome)) return miss;
            miss.ConditionalTotals = new[] { miss.SkillTotal, landed.SkillTotal };
            miss.LandedPrediction = landed;
            miss.ConditionSummary = checksFrostbite ? "冻伤使对应目标的条件吸收和减伤失效 · 显示未中与全中"
                : $"异常命中时触发 {statusListener!.Name} · 比较两种结算结果";
            return miss;
        }
        bool supportOrDeferred = IsKnownSupportSkill(skill);
        bool forceStunSupport = supportOrDeferred
            && skill.Effects.TakeWhile(effect => !IsCounterMarker(effect.Type)).Any(IsSupportForceStun);
        if (forceStunSupport && GetForceStunSupportIssue(battle, projectNormal) is { } stunSupportIssue)
            return Unavailable(stunSupportIssue, out reason);
        bool selfHpOnly = skill.Effects.Count == 2
            && skill.Effects[0] is { Type: 302, Target: 1, Apply: 0, ApplyRate: 0 }
            && skill.Effects[1] is { Type: 106, Target: 1, Apply: 0, ApplyRate: 0 };
        var beforeExBuffs = new List<EffectSnapshot>();
        (SisterSnapshot? Sister, SkillSnapshot? Skill, double Probability) spendSister = default;
        (SisterSnapshot? Sister, SkillSnapshot? Skill, double Probability) beforeExSister = default;
        int rushFromSister = 0;
        (SisterSnapshot? Sister, int? Rush, double? PendingProbability) immediateRushActivation = default;
        int enemyMainEx = battle.EnemyTeam.Ex;
        int beforeRush = battle.PlayerTeam.Rush;
        int initialRush = beforeRush;
        int rushAfterNormal = initialRush;
        var rushRule = RushRequirement(battle, actor, target);
        if (rushRule == RushRule.Unknown)
            return WithoutNormal("当前目标的 RUSH 增长所需种族或攻击类别未取得", out reason);
        if (!projectNormal)
        {
            int rush = battle.PlayerTeam.Rush;
            if (!TryGetExStartSisters(out reason) || !TryProjectExStartBuffs((rush, rush), 0, null, out reason))
                return null;
            if (supportOrDeferred)
                return WithBoundExDetails(CreateSupportPrediction(skill, default, false));
            if (selfHpOnly)
            {
                SkillEffectDefinition debit = ClientDamageFormula.PrepareSkillEffect(skill.Effects[1], equipmentSlot, 2, actor.ActiveEffects);
                if (!TryProjectSelfHpDamage(battle, actor, battle.PlayerTeam, debit, fraction, true, out long selfDamage, out reason))
                    return null;
                return WithBoundExDetails(CreateSupportPrediction(skill, default, false, selfDamage));
            }
        }

        if (defeatAttack && (target.NoteBattleMode != 5 || target.Hp <= 0 && !boundDefeatedTarget))
            return WithoutNormal("击破模式的目标个人 HP 或 Note 状态尚未取得", out reason);
        if (defeatAttack && projectNormal && battle.Enemies.Any(enemy => !enemy.IsDead && !enemy.IsDefeated
            && enemy.ActiveEffects.Any(effect => effect.Type is 309 or 355)))
            return WithoutNormal("击破模式的挑衅或掩护可能改选目标，尚待结算", out reason);

        bool allowDefeatBlockingAuras = defeatAttack && !projectNormal
            && skill.Effects.Count(effect => effect.Type is >= 100 and < 200) == 1
            && skill.Effects.Any(effect => effect.Type is 100 or 123);
        if (OutgoingStunBonus(battle) is not int stunBonus)
            return WithoutNormal("扣晕场地 1006 缺少参战条件", out reason);
        bool reactionDispatch = battle.BattleMode is >= 1 and <= 4 &&
            (supportOrDeferred || HasSingleReactionHit(actor, skill, fraction));
        long playerShield = battle.PlayerTeam.Barrier is { Type: 308 or 395 or 2016 } counts ? counts.Value : 0;
        bool mayReact = battle.Enemies.Any(enemy => enemy.ActiveEffects.Any(IsReaction)
            || enemy.Unit.EnemySkills.Any(ability => IsKnownExHitReaction(ability, fraction)));
        if (target.ActiveEffects.Any(IsReaction) && battle.EnemyTeam.Barrier is null && !reactionDispatch)
            return WithoutNormal("此 EX 伤害分派的吸收或反伤尚待结算", out reason);
        bool resolveExHitReactions = reactionDispatch && mayReact;
        ActorSnapshot? counterBarrierSource = null;
        (int? Move, int ExGain) counterBarrierResponse = default;
        bool releasesBarrierFirst = !projectNormal && skill.Effects.Count > 0 && IsBarrierRelease(skill.Effects[0])
            && !skill.Effects.Any(effect => effect.Type == 709 && effect.Values.ElementAtOrDefault(3) == 1);
        if (!releasesBarrierFirst && battle.EnemyTeam.Barrier is { Type: 395 or 2016 } counterBarrier)
        {
            if (defeatAttack)
                return WithoutNormal("击破模式的反击屏障与个人 HP 提交尚待结算", out reason, requireNormal: forceStunSupport);
            counterBarrierSource = battle.Enemies.FirstOrDefault(enemy =>
                enemy.Lane == counterBarrier.SourceLane && enemy.Unit.Id == counterBarrier.SourceUnitId);
            if (!ClientHitOutcome.TryReadCountBarrierResponse(counterBarrier, counterBarrierSource, out counterBarrierResponse, out string counterIssue))
                return WithoutNormal(counterIssue, out reason, requireNormal: forceStunSupport);
        }
        WeakGaugeSnapshot? weakSeriesGauge = ReadWeakSeriesGauge(battle, skill, supportOrDeferred);
        // The identified Clotho 705 runs after damage. Type 1 cannot change which Notes were already on ACT.
        string? damageIssue = ValidateDamage(battle, actor, target, skill, effectTypeNames, weakSeriesGauge is not null,
            allowDefeatBlockingAuras, forceStunSupport, resolveExHitReactions: resolveExHitReactions);
        if (damageIssue is not null)
            return WithoutNormal(damageIssue, out reason);

        if (skill.Effects.Any(effect => effect.Type == 708))
            return Unavailable("当前 EX 的技能覆盖条件尚待解析", out reason);

        BarrierProgress? barrierAtSkill = battle.EnemyTeam.Barrier is { } barrier
            ? new BarrierProgress(barrier.Type, new Dictionary<long, double> { [barrier.Value] = 1d }) : null;
        bool normalWasShielded = projectNormal && barrierAtSkill.HasValue;
        int stunAfterNormal = battle.EnemyTeam.Stun;
        bool normalCausesStun = false;
        bool normalTriggersEnemyStun = false;
        int maximumNormalRush = beforeRush;
        double bonusProbability = 0;
        bool hasAlternateRush = false;
        bool enemyHpIsFixed = battle.BattleMode is 6 or 7;
        long normalMaximum = 0;
        long normalMinimum = 0;
        long lockedNormalHpDamage = 0;
        EnemyHpReduction? hpReduction = null;
        long? hpAbilityDamageLimit = enemyHpIsFixed ? null : GetEnemyHpAbilityDamageLimit(battle, skill, out hpReduction);
        if (defeatAttack && (hpAbilityDamageLimit.HasValue || hpReduction.HasValue))
            return WithoutNormal("击破模式的队伍 HP 反应与个人伤害尚待结算", out reason);
        if (!ClientAttackStats.TryRead(battle, actor, true, out var stats, out reason))
            return WithoutNormal(reason, out reason);
        ClientDamageInput? normalInput = null;
        int? criticalNormalAttack = null;
        ClientDamageCorrections? normalCorrections = null;
        ClientDamagePrediction normal = default;
        double normalCriticalProbability = 0;
        IReadOnlyList<EffectSnapshot> sisterBuffs = Array.Empty<EffectSnapshot>();
        IReadOnlyList<EffectSnapshot> stunBuffs = Array.Empty<EffectSnapshot>();
        SisterSnapshot? conditionalCriticalSister = null;
        SisterSnapshot? activatedSister = null;
        SisterSnapshot? stunSister = null;
        bool gaugeBreakResolved = false;
        SisterSnapshot? rushSister = null;
        IReadOnlyList<EffectSnapshot> rushBuffs = Array.Empty<EffectSnapshot>();
        string correctionIssue;
        (SkillEffectDefinition Grant, int Lane)? normalStunMark = null;
        var commandUnisonMembers = ClientDamageCorrections.CommandMembers(battle, actor);
        if (projectNormal)
        {
            if (!normalWasShielded)
            {
                (int minimumNormalStun, int maximumNormalStun) = GetNormalStunRange(actor, target, fraction, stunBonus);
                stunAfterNormal = Math.Max(0, stunAfterNormal - maximumNormalStun);
                if (minimumNormalStun != maximumNormalStun && battle.Enemies.Any(owner =>
                        owner.ActiveEffects.Any(CanCleanse) &&
                        CleansesAtStun(owner, battle.EnemyTeam.Stun, stunAfterNormal, fraction) &&
                        !CleansesAtStun(owner, battle.EnemyTeam.Stun, battle.EnemyTeam.Stun - minimumNormalStun, fraction)))
                    return WithoutNormal("防御型普攻可能在 EX 前触发解除减益", out reason);
                if (maximumNormalStun != minimumNormalStun && battle.Enemies.Any(enemy =>
                    CrossesReflectionThreshold(enemy, battle.EnemyTeam.Stun, maximumNormalStun, fraction) &&
                    !CrossesReflectionThreshold(enemy, battle.EnemyTeam.Stun, minimumNormalStun, fraction)))
                    return WithoutNormal("防御型普攻扣晕分支可能改变 EX 前的反伤", out reason);
                normalCausesStun = !battle.EnemyTeam.IsStunned && stunAfterNormal <= 0;
                if (normalCausesStun && minimumNormalStun < battle.EnemyTeam.Stun)
                    return WithoutNormal("防御型普攻的扣晕结果可能改变 EX 前的眩晕状态", out reason);
            }

            ClientDamageInput? currentHit = null;
            int normalCriticalRate = 0;
            if (normalIsLocked)
            {
                // 0x419EF4 returns the locked numeric packet, including rates, cuts, limits and the field cut.
                // 0x4224AC handles target hit reactions. The admitted targets leave this packet intact,
                // and the ordinary team shield is submitted separately. The critical Sister event has run.
                normal = FixedDamage(lockedNormalDamage!.Value);
            }
            else
            {
                int? compatibility = ClientAttributeFormula.ResolveCompatibility(battle, actor, target, true);
                if (!compatibility.HasValue)
                    return WithoutNormal("当前目标的属性相性尚未取得", out reason);
                currentHit = BuildHit(battle, actor, effectTypeNames, stats, compatibility.Value,
                    beforeRush, beforeRush, battle.PlayerTeam.ElementalBrandLevel, 1f, out reason);
                if (!currentHit.HasValue)
                    return WithoutNormal(reason, out reason);
                if (currentHit.Value.EffectiveAttack <= 0)
                    return WithoutNormal("当前普攻需要下限修正", out reason);
                normalCorrections = ResolveCorrections(battle, actor, target, 1, effectTypeNames, out correctionIssue,
                    unisonMembers: commandUnisonMembers);
                if (correctionIssue.Length != 0)
                    return WithoutNormal(correctionIssue, out reason);
                normal = PredictHit(currentHit.Value, normalCorrections);
                normalCriticalRate = currentHit.Value.CriticalRate;
                if (!ClientSisterTriggers.TryProjectNormalCriticalBuffs(battle, normalCriticalRate,
                    out sisterBuffs, out SisterSnapshot? readyCriticalSister, out reason))
                    return WithoutNormal(reason, out reason);
                normalCriticalProbability = Math.Clamp(normalCriticalRate, 0, fraction) / (double)fraction;
                if (readyCriticalSister != null && normalCriticalProbability is > 0 and < 1 &&
                    battle.SimulatedFirstCritical is int firstCrit)
                    normalCriticalProbability = firstCrit == 0 ? 1d : 0d;
                if (forcedNormalCritical.HasValue && (rushRule == RushRule.Critical || readyCriticalSister != null))
                    normalCriticalProbability = forcedNormalCritical.Value ? 1 : 0;
                conditionalCriticalSister = normalCriticalProbability < 1d ? readyCriticalSister : null;
                activatedSister = conditionalCriticalSister is null ? readyCriticalSister : null;
                if (conditionalCriticalSister is not null && !supportOrDeferred)
                {
                    if (!CanCarryCriticalGrant(actor, skill, fraction, battle.SimulatedFirstCritical.HasValue))
                        return Unavailable("Sister 的普攻暴击分支会改变 EX 前的状态，尚待结算", out reason);
                    if (conditionalCriticalSister.NormalAttackGaugeGainMaximum is not int growth || growth >= conditionalCriticalSister.MaxGauge)
                        return Unavailable("Sister 在普攻暴击后重新达标的量表尚待结算", out reason);
                }
                if (sisterBuffs.Count != 0)
                {
                    ActorSnapshot boostedActor = ProjectAttackActor(actor, actor.ActiveEffects.Concat(sisterBuffs).ToArray(), actor.TenkeiState, actor.NoteStatus);
                    ClientDamageInput? boostedHit = BuildHit(battle, boostedActor, effectTypeNames, stats, compatibility.Value,
                        beforeRush, beforeRush, battle.PlayerTeam.ElementalBrandLevel, 1f, out reason);
                    if (!boostedHit.HasValue)
                        return WithoutNormal(reason, out reason);
                    ClientDamagePrediction boosted = PredictHit(boostedHit.Value, normalCorrections);
                    criticalNormalAttack = boostedHit.Value.EffectiveAttack;
                    normal = new ClientDamagePrediction(normal.NonCritical, boosted.Critical,
                        normal.NonCritical.Mean * (1d - normalCriticalProbability) + boosted.Critical.Mean * normalCriticalProbability);
                    if (activatedSister is not null)
                        currentHit = boostedHit;
                }
            }

            if (barrierAtSkill is { } normalBarrier)
            {
                // The normal's critical trigger runs before the final 308 count is spent.
                if (conditionalCriticalSister is not null && !supportOrDeferred
                    && (start != ClientActionStart.CommandBeforeNormal
                        || battle is not { BattleMode: 3, EnemyTeam: { Barrier: { Type: 308, Value: 1 }, WeakGauge: null } }))
                    return Unavailable("Sister 普攻暴击和屏障的共同分支尚待结算", out reason);
                barrierAtSkill = AdvanceBarrierAfterNormal(normalBarrier, currentHit, normalCorrections,
                    normalIsLocked ? lockedNormalDamage : null);
                if (battle.SimulatedNormalBreak is bool breaks && barrierAtSkill is { IsCount: false } durability)
                {
                    if (breaks) barrierAtSkill = null;
                    else if (durability.OpenProbability > 0)
                    {
                        // Condition this forecast on a surviving shield. The other branch uses no shield.
                        var remaining = durability.Remaining.Where(x => x.Key != 0)
                            .ToDictionary(x => x.Key, x => x.Value / (1 - durability.OpenProbability));
                        barrierAtSkill = new BarrierProgress(durability.Type, remaining);
                    }
                }
                // Defeat mode deducts the normal's Note packet before submitting it to the team shield.
                if (!defeatAttack)
                    normal = FixedDamage(0);
            }
            else
            {
                normalInput = currentHit;
                lockedNormalHpDamage = normalIsLocked ? lockedNormalDamage!.Value : 0;
                // A zero corrected packet skips AddRushCount and can change later EX inputs.
                if ((normalCriticalRate < fraction && normal.NonCritical.Minimum <= 0)
                    || (normalCriticalRate > 0 && normal.Critical.Minimum <= 0))
                    return WithoutNormal("普攻可能零伤，后续 RUSH 与眩晕尚待结算", out reason);
                if (weakSeriesGauge is { IsWarning: true })
                {
                    // The normal's damage is submitted while the warning is still active.
                    normal = FixedDamage(0);
                    lockedNormalHpDamage = 0;
                }
                else if (weakSeriesGauge is not null)
                {
                    long room = battle.EnemyTeam.Hp - battle.EnemyTeam.WeakHpState!.MinimumHp;
                    normal = ClipNormalAtWeakFloor(normal, normalInput, normalCorrections, lockedNormalHpDamage, room);
                    lockedNormalHpDamage = Math.Min(lockedNormalHpDamage, room);
                }
                normalMaximum = MaximumReachableDamage(normal, normalCriticalRate, fraction);
                normalMinimum = normalCriticalRate <= 0 ? normal.NonCritical.Minimum
                    : normalCriticalRate >= fraction ? normal.Critical.Minimum
                    : Math.Min(normal.NonCritical.Minimum, normal.Critical.Minimum);
                // In shared-HP modes the player keeps the selected EX until ActionEnd.
                // In addition to 100/101, the ordinary damage dispatchers below read allied
                // overheal, RUSH, cast counts, effects or Renki independently of remaining target HP.
                if (!enemyHpIsFixed && !defeatAttack && normalMaximum >= battle.EnemyTeam.Hp
                    && skill.Effects.TakeWhile(effect => !IsCounterMarker(effect.Type))
                        .Any(effect => effect.Type is >= 102 and < 200 and not (108 or 112 or 119 or 120 or 122 or 123)
                            && !(effect.Type is 105 or 106 && effect.Target == 1)))
                    return Unavailable("普攻可能耗尽敌方 HP，此类 EX 的归零后伤害尚待结算", out reason);
                if (hpAbilityDamageLimit <= normalMaximum)
                    return WithoutNormal("本次行动可能触发尚待结算的敌方 HP 能力", out reason);
                if (target.ActiveEffects.Any(e => e.Type is 307 or 916) &&
                    ClientHitOutcome.TotalReflection(target.ActiveEffects, normalMaximum, fraction, playerShield) >= battle.PlayerTeam.Hp)
                    return WithoutNormal("普攻反伤可能耗尽队伍 HP，后续技能待确认", out reason);
            }

            if (defeatAttack && normalWasShielded)
                normalMaximum = MaximumReachableDamage(normal, normalCriticalRate, fraction);
            if (defeatAttack && normalMaximum >= target.Hp && !CanContinueDefeatSkill(skill))
                return WithoutNormal("普攻可能先击破目标，后续目标与个人 HP 尚待结算", out reason);

            // 422D8E checks the Note's native E8 flag here. Apply13 separately reads StunWt.
            normalTriggersEnemyStun = normalCausesStun || target.IsStunned;
            if (normalTriggersEnemyStun && conditionalCriticalSister is not null
                && conditionalCriticalSister.Unit.SisterActiveSkills.Any(candidate => candidate.Trigger?.Type == 11))
                return WithoutNormal("同一 Sister 的普攻暴击与眩晕触发顺序尚待结算", out reason);
            if (normalTriggersEnemyStun && FindReadyStunMark(battle) is { } markOnNormal)
            {
                if (ClientSisterTriggers.FirstStunnedLane(battle, e => e.Lane == target.Lane) is not int lane)
                    return WithoutNormal("眩晕标记所需的受效目标顺序尚未取得", out reason);
                normalStunMark = (markOnNormal.Mark, lane);
                stunSister = markOnNormal.Sister;
            }
            else if (normalTriggersEnemyStun
                && !ClientSisterTriggers.TryProjectStunBuffs(battle, actor, normalCausesStun ? new[] { target.Lane } : null,
                    activatedSister, out stunBuffs, out stunSister, out reason))
                return WithoutNormal(reason, out reason);

            // Dispatch 36 belongs to the team gauge and 11 to the stunned Note.
            // Each can spend its own Sister before this normal pays its gauge increment.
            if (normalCausesStun && !normalWasShielded)
            {
                var immediate = ClientSisterTriggers.ProjectGaugeBreakBuffs(battle, actor, out var breakBuffs);
                gaugeBreakResolved = immediate != null || battle.Sisters.All(s => s.MaxGauge > 0 && s.Gauge < s.MaxGauge ||
                    !s.Unit.SisterActiveSkills.Any(k => k.Trigger?.Type == 36));
                if (immediate != null) stunBuffs = breakBuffs.Concat(stunBuffs).ToArray();
            }

            if (!normalWasShielded)
            {
                // The normal's RUSH additions are applied before the EX effect array.
                bool? critical = normalIsLocked ? battle.Action?.NormalCritical :
                    normalCriticalProbability >= 1 ? true : normalCriticalProbability <= 0 ? false : null;
                if (rushRule == RushRule.Critical && !critical.HasValue)
                {
                    if (normalIsLocked)
                        return WithoutNormal("已锁定普攻缺少暴击位，无法判定 RUSH 931", out reason);
                    return PredictWithNormalCritical(out reason);
                }
                if (ReadNormalRushRange(battle, actor, target, critical) is not { } normalRush)
                    return WithoutNormal("当前普攻 RUSH 参数尚未取得", out reason);
                (initialRush, maximumNormalRush, bonusProbability) = normalRush;
                hasAlternateRush = bonusProbability is > 0 and < 1;
                // A bonus point can activate the grant on the normal, before EX effects are registered.
                if (hasAlternateRush && skill.Effects.Any(e => e.Type is 100 or 101 or 123 ||
                        e.Type == 102 && e.Target == 2 || e.Type is 112 or 120 && e.Target != 2) &&
                    ClientSisterTriggers.CanTriggerRushGrant(battle, beforeRush, maximumNormalRush))
                    return PredictWithRushRoll(out reason);
                if (!ClientSisterTriggers.TryProjectRushBuffs(battle, actor, beforeRush, initialRush, maximumNormalRush,
                        out rushBuffs, out rushSister, out _, out _, out reason, resolveKnownSingleEvent: start == ClientActionStart.CommandBeforeNormal))
                    return WithoutNormal(reason, out reason);
            }
        }

        int normalCounterExGain = normalWasShielded && counterBarrierResponse.ExGain > 0 && counterBarrierSource is { } exOwner
            ? ApplyExSendReduction(exOwner, counterBarrierResponse.ExGain, fraction) : 0;
        rushAfterNormal = initialRush;
        if (projectNormal)
        {
            if (hasAlternateRush && (battle.Players.Any(ally => ally.ActiveEffects.Any(e => e.Type == 30058)) ||
                battle.FieldEffects.Any(field => field.Type == 1012)))
                return PredictWithRushRoll(out reason);
            if (start == ClientActionStart.CommandBeforeNormal && normalGainSkill is not null &&
                !TryProjectExAtSkillStart(battle, actor, fraction, out exAtSkillStart, out reason, rushAfterNormal))
                return null;
            if (!TryGetExStartSisters(out reason))
                return null;
            var uncertainSister = spendSister.Probability is > 0 and < 1 ? spendSister : beforeExSister;
            if (uncertainSister.Sister is { } possibleSister && uncertainSister.Probability is > 0 and < 1)
                return PredictWithGaugeBranch(possibleSister, uncertainSister.Probability, out reason);

            // The normal pays its gauge gain before the EX-use Sister adds RUSH.
            // Its bonus can put the same crossing on either side of EX entry.
            if (hasAlternateRush && beforeExSister.Skill is { } grant && IsImmediateTeamRushGrant(grant) &&
                ClientSisterTriggers.CanTriggerRushGrant(battle, initialRush, maximumNormalRush + grant.Effects[^1].Values[0]))
                return PredictWithRushRoll(out reason);
            if (!TryProjectExStartBuffs((initialRush, maximumNormalRush), normalCounterExGain, rushSister, out reason))
                return null;
            if (immediateRushActivation is { Sister: { } pending, PendingProbability: double chance })
                return PredictWithGaugeBranch(pending, chance, out reason);
        }
        initialRush += rushFromSister;
        maximumNormalRush += rushFromSister;
        int enemyRushBaseline = rushFromSister > 0 ? maximumNormalRush : beforeRush;

        // The normal checks type 11 before paying the normal gauge gain. A resolved
        // attribute grant cannot trigger retroactively when the gain fills its meter.
        bool unresolvedNormalStun = normalTriggersEnemyStun && battle.Sisters.Any(s =>
            s.Unit.SisterActiveSkills.Any(k => k.Trigger?.Type == 11 && !ClientSisterTriggers.IsStunStatGrant(k)));
        if (supportOrDeferred)
        {
            if (!ClientSisterTriggers.TryExcludeSkillActivation(battle, activatedSister, stunSister, false, unresolvedNormalStun, normalCausesStun && !gaugeBreakResolved, out reason))
                return null;
            return CreateSupportPrediction(skill, normal, projectNormal);
        }

        bool teamStunnedBeforeSkill = battle.EnemyTeam.IsStunned || normalCausesStun;
        int spentEx = affordabilityThreshold;
        if (skill.Effects.Any(e => e.Type == 743))
            spentEx = ClientSkillSelection.Cost(battle, actor, skill, rushAfterNormal)!.Value;
        if (skill.Cost == 9999 && skill.Effects.Any(effect => effect.Type is 111 or 117 or 118))
        {
            if (exAtSkillStart < 0 && !TryProjectExAtSkillStart(battle, actor, fraction, out exAtSkillStart, out reason, rushAfterNormal))
                return null;
            spentEx = exAtSkillStart;
        }

        ClientActionPrediction? PredictWithNormalCritical(out string issue)
        {
            var missed = PredictExCore(battle, actor, target, slot, effectTypeNames, out issue, start,
                lockedNormalDamage, assumedReadiness, assumedBuffReleases, false, statusHit);
            if (missed == null) return null;
            var landed = PredictExCore(battle, actor, target, slot, effectTypeNames, out issue, start,
                lockedNormalDamage, assumedReadiness, assumedBuffReleases, true, statusHit);
            if (landed == null) return null;
            if (rushRule != RushRule.Critical)
                return MixSisterPredictions(missed, landed, normalCriticalProbability);
            var split = MixActionPredictions(missed, landed, normalCriticalProbability);
            split.NormalRushOnCritical = true;
            split.NormalCriticalBranches = (normalCriticalProbability, landed.SkillMultiplierAtHit, missed.SkillTotal, landed.SkillTotal);
            return split;
        }

        ClientActionPrediction? PredictWithRushRoll(out string issue)
        {
            var branch = battle.Fork();
            branch.SimulatedRushBonus = false;
            var low = PredictExCore(branch, actor, target, slot, effectTypeNames, out issue, start,
                lockedNormalDamage, assumedReadiness, assumedBuffReleases, forcedNormalCritical, statusHit);
            if (low == null) return null;
            branch.SimulatedRushBonus = true;
            var high = PredictExCore(branch, actor, target, slot, effectTypeNames, out issue, start,
                lockedNormalDamage, assumedReadiness, assumedBuffReleases, forcedNormalCritical, statusHit);
            return high == null ? null : MixSisterPredictions(low, high, bonusProbability);
        }

        ClientActionPrediction? PredictWithGaugeBranch(SisterSnapshot sister, double probability, out string issue)
        {
            // The same normal prefix precedes either post-gain readiness.
            Dictionary<SisterSnapshot, bool> assumptions = assumedReadiness is null ? new() : new(assumedReadiness);
            assumptions.Add(sister, false);
            ClientActionPrediction? inactive = PredictExCore(battle, actor, target, slot, effectTypeNames,
                out issue, start, lockedNormalDamage, assumptions, assumedBuffReleases, forcedNormalCritical, statusHit);
            if (inactive is null)
                return null;
            assumptions[sister] = true;
            ClientActionPrediction? active = PredictExCore(battle, actor, target, slot, effectTypeNames,
                out issue, start, lockedNormalDamage, assumptions, assumedBuffReleases, forcedNormalCritical, statusHit);
            return active is null ? null : MixSisterPredictions(inactive, active, probability);
        }

        bool TryGetExStartSisters(out string issue)
        {
            if (affordabilityThreshold > 0 && battle.Sisters.Any(sister => ClientSisterTriggers.CanActivateBeforeEx(sister, projectNormal) != false
                && sister.Unit.SisterActiveSkills.Any(active => active.Trigger?.Type == 35)))
            {
                int exactCost = ClientSkillSelection.Cost(battle, actor, skill, initialRush)!.Value;
                if (exAtSkillStart < 0 && !TryProjectExAtSkillStart(battle, actor, fraction, out exAtSkillStart, out issue, rushAfterNormal))
                    return false;
                TeamSnapshot team = battle.PlayerTeam;
                int subs = team.SkillSubEx + team.FieldSubEx;
                int mainAfter = exAtSkillStart - 100 * subs - ClientSkillSelection.Spend(skill, exactCost, exAtSkillStart);
                // AddExGague applies the whole hundreds of a main-bar deficit to the two subgauges.
                int subAfter = Math.Max(0, subs + Math.Min(0, mainAfter) / 100);
                int exAfter = Math.Max(0, mainAfter) + 100 * subAfter;
                if (!ClientSisterTriggers.TryGetBeforeExUseDefinition(battle, actor, slot, projectNormal, assumedReadiness,
                        out spendSister, out issue, (exAtSkillStart, exAfter)))
                    return false;
            }
            return ClientSisterTriggers.TryGetBeforeExUseDefinition(battle, actor, slot, projectNormal, assumedReadiness,
                out beforeExSister, out issue);
        }

        bool TryProjectExStartBuffs((int Minimum, int Maximum) rush, int counterExGain, SisterSnapshot? normalRushSister,
            out string issue)
        {
            // 42299D sends EX after the normal packet, before the ordinary Sister gauge increase.
            if (start == ClientActionStart.CommandBeforeNormal && normalGainSkill is { } gained
                && battle.PlayerTeam.EffectiveEx < gained.Trigger!.Values[0]
                && exAtSkillStart >= gained.Trigger.Values[0]
                && !TryProjectBeforeExUseBuffs(battle, actor, target, skill, gained, beforeExBuffs,
                    rush, projectNormal, counterExGain, normalRushSister, out _, out _, out _, out issue))
                return false;

            // The acquired cost-triggered Sister only registers 30048 and 357 before the EX-use event.
            if (spendSister.Skill is { } spend
                && !TryProjectBeforeExUseBuffs(battle, actor, target, skill, spend, beforeExBuffs,
                    rush, projectNormal, counterExGain, normalRushSister, out _, out _, out _, out issue))
                return false;
            return TryProjectBeforeExUseBuffs(battle, actor, target, skill, beforeExSister.Skill, beforeExBuffs,
                rush, projectNormal, counterExGain, normalRushSister, out rushFromSister, out enemyMainEx,
                out immediateRushActivation, out issue, assumedReadiness);
        }

        ClientActionPrediction? WithoutNormal(string issue, out string error, bool requireNormal = false)
        {
            if (!supportOrDeferred || requireNormal)
                return Unavailable(issue, out error);
            error = "";
            return CreateSupportPrediction(skill, default, false);
        }

        SkillEffectDefinition[] prepared = skill.Effects.Select((effect, index) =>
            ClientDamageFormula.PrepareSkillEffect(effect, equipmentSlot, index + 1, actor.ActiveEffects)).ToArray();
        if (enhancement != null && hasAlternateRush && prepared.Any(e => ClientSisterTriggers.IsAttackRate(e.Type)
            && e.Apply == 48 && e.ApplyValues.ElementAtOrDefault(0) == initialRush + 1))
            return PredictWithRushRoll(out reason);
        int? cravingAtEx = ProjectCravingLevel(actor.Craving, initialRush - beforeRush);
        int? maximumCravingAtEx = ProjectCravingLevel(actor.Craving, maximumNormalRush - beforeRush);
        foreach (SkillEffectDefinition conditional in prepared.Where(effect => effect.Apply == 97
            && effect.ApplyRate >= fraction && effect.ApplyValues.Length > 0))
        {
            if (!cravingAtEx.HasValue)
            {
                // A missing level is never silently reconstructed from the initial level.
                // A declared cap allows a conditional forecast at every distinct threshold.
                var config = actor.Unit.Skills.SelectMany(k => k.Effects).FirstOrDefault(e =>
                    e is { Type: 758, Target: 1, Values.Length: >= 3 } && e.Values[1] > 0);
                if (config == null) return Unavailable("技能施加所需的渇望等级尚未取得", out reason);
                int[] bands = prepared.Where(e => e.Apply == 97 && e.ApplyValues.Length != 0)
                    .Select(e => e.ApplyValues[0]).Where(level => level > 0 && level <= config.Values[1])
                    .Append(0).Distinct().OrderBy(level => level).ToArray();
                var totals = new List<ClientDamagePrediction>();
                ClientActionPrediction? first = null;
                foreach (int level in bands)
                {
                    var subject = actor.WithActiveEffects(actor.ActiveEffects, actor.AttributeState);
                    subject.Craving = new CravingSnapshot { Level = level, Maximum = config.Values[1] };
                    var branch = battle.Fork();
                    branch.Players = battle.Players.Select(a => a.Lane == actor.Lane ? subject : a).ToArray();
                    var cast = PredictExCore(branch, subject, target, slot, effectTypeNames, out reason,
                        start, lockedNormalDamage, assumedReadiness, assumedBuffReleases, forcedNormalCritical, statusHit);
                    if (cast == null) return null;
                    if (cast.ConditionalTotals.Count != 0)
                        return Unavailable("渇望等级与其他条件分支同时未确定", out reason);
                    first ??= cast;
                    totals.Add(cast.SkillTotal);
                }
                first!.CravingBands = bands;
                first.ConditionalTotals = totals;
                first.ConditionSummary = "渇望等级未取得 · 按各条件门槛分列";
                return first;
            }
            int threshold = conditional.ApplyValues[0];
            if ((cravingAtEx.Value >= threshold) != (maximumCravingAtEx >= threshold))
                return PredictWithRushRoll(out reason);
        }
        // The native dispatcher applies global 703 before recipient-specific overrides.
        int firstCounter = Array.FindIndex(prepared, effect => IsCounterMarker(effect.Type));
        int primaryEffectCount = firstCounter < 0 ? prepared.Length : firstCounter;
        int lastDamageIndex = -1;
        for (int index = 0; index < primaryEffectCount; index++)
            if (prepared[index].Type is >= 100 and < 200)
                lastDamageIndex = index;

        // Target 100 copies the first effect's selected Note list, even when Apply34 rejects that Note.
        bool selectedAttributeStatuses = lastDamageIndex > 1
            && prepared[0] is { Type: 504, Target: 2, Apply: 34 }
            && prepared[1] is { Type: 503, Target: 100, Apply: 34 }
            && (prepared[0].ApplyValues.ElementAtOrDefault(0), prepared[1].ApplyValues.ElementAtOrDefault(0)) == (8, 16)
            && prepared[lastDamageIndex] is { Type: 101, Target: 2, Apply: 0, ApplyRate: 0 };

        // The panic-dependent movement runs after the adjacent direct series.
        bool adjacentPanicSeries = primaryEffectCount == 5
            && prepared[1] is { Type: 362, Target: 44, Apply: 29, TimeType: 0, Time: > 0 }
            && prepared[1].ApplyRate >= fraction && prepared[1].ApplyValues.ElementAtOrDefault(0) == 3
            && prepared[2] is { Type: 502, Target: 21, Apply: 1, ApplyRate: 3300 }
            && prepared[3] is { Type: 101, Target: 21, Apply: 0, ApplyRate: 0 }
            && prepared[4] is { Type: 705, Target: 47, Apply: 42, ApplyValues.Length: 3 }
            && (prepared[4].ApplyValues[0], prepared[4].ApplyValues[1], prepared[4].ApplyValues[2]) == (502, 3, 1);

        SkillEffectDefinition[] recipientOverwrites = prepared.Where(effect => IsRecipientDamageOverwrite(effect, prepared, fraction)).ToArray();
        SkillEffectDefinition[] overwrites = prepared.Where(effect => (effect.Type is 703 or 709
                || effect.Type == 707 && IsSupportedOverwrite(effect, prepared, fraction))
                && !IsDamageNeutralOverwrite(effect, prepared, primaryEffectCount, lastDamageIndex))
            .OrderBy(effect => effect.Type == 703 ? 0 : 1).ToArray();
        if (overwrites.Any(effect => !IsSupportedOverwrite(effect, prepared, fraction)))
            return Unavailable("当前 EX 的技能覆盖条件尚待解析", out reason);
        if (hasAlternateRush && overwrites.Any(effect => effect.Apply == 48 && effect.ApplyValues[0] == initialRush + 1))
            return Unavailable("普攻额外 RUSH 可能改变技能覆盖的 RUSH 门槛", out reason);


        bool? arrivalUnison = battle.Command.ArrivalLanes is { } arrivals ? arrivals.Count > 1 : null;
        bool? activeUnison = actor.IsUnisonActive ?? arrivalUnison;
        int unisonMainAttributes = 0;
        if (prepared.Any(effect => effect.Apply == 94))
        {
            bool? isUnison = start == ClientActionStart.CommandBeforeNormal ? arrivalUnison : activeUnison;
            if (!isUnison.HasValue)
                return Unavailable("技能覆盖所需的联击状态尚未取得", out reason);
            // The native condition counts distinct main attributes among team Notes at the caster's position.
            if (isUnison.Value)
                unisonMainAttributes = battle.Players.Where(ally => ally.RemainingNotes == actor.RemainingNotes)
                    .Select(ally => ally.Unit.Attribute).Distinct().Count();
        }

        int normalStuns = 0;
        if (overwrites.Any(effect => effect.Apply == 90))
        {
            normalStuns = normalCausesStun ? 1 : 0;
            foreach (ActorSnapshot enemy in battle.Enemies)
            {
                if (!enemy.NormalStunCount.HasValue)
                    return Unavailable("敌方累计普通眩晕次数尚未完整取得", out reason);
                normalStuns += enemy.NormalStunCount.Value;
            }
        }

        TenkeiSnapshot? tenkeiAtEx = projectNormal ? ProjectTenkei(actor.TenkeiState, normalCausesStun) : actor.TenkeiState;
        ActorSnapshot actorAtSkill = actor;
        HolyBellSnapshot? holyBellAtSkill = actor.HolyBell;
        IReadOnlyList<ActorSnapshot> playersAtSkill = battle.Players;
        var skillEffects = new List<EffectSnapshot>(actor.ActiveEffects);
        skillEffects.AddRange(beforeExBuffs.Where(e => e.Target != 4));
        if (activatedSister is not null)
            skillEffects.AddRange(sisterBuffs);
        skillEffects.AddRange(rushBuffs);
        skillEffects.AddRange(stunBuffs.Where(e => e.Target != 4));
        var targetEffects = new List<(EffectSnapshot Effect, int? Lane)>();
        foreach (var mark in stunBuffs.Concat(beforeExBuffs).Where(e => e.Target == 4))
            targetEffects.Add((mark, null));
        if (statusHit == true)
        {
            if (statusBranch?.Attack is { } extraAttack) skillEffects.Add(extraAttack);
            if (statusBranch?.Vulnerability is { } markForAll) targetEffects.Add((markForAll, null));
        }
        if (normalStunMark is { } markAt)
            targetEffects.Add((ProjectEffect(markAt.Grant, battle.Players[0], markAt.Grant.Values[0]), markAt.Lane));
        int firstSkillGrant = targetEffects.Count;
        List<int>? registeredDebuffs = debuffSisters == null ? null : new();
        int statusRegistrations = 0;
        Dictionary<int, ActorSnapshot>? buffReleaseTargets = null;
        if (projectNormal && !normalWasShielded)
            foreach (var owner in battle.Enemies)
                if (CleansesAtStun(owner, battle.EnemyTeam.Stun, stunAfterNormal, fraction) && owner.ActiveEffects.Any(CanCleanse))
                    (buffReleaseTargets ??= new())[owner.Lane] = owner.WithActiveEffects(
                        owner.ActiveEffects.Where(e => !CanCleanse(e)).ToArray(), owner.AttributeState);
        TeamSnapshot? defendingTeamAtHit = null;
        TeamSnapshot attackingTeamAtHit = battle.PlayerTeam;
        Dictionary<float, double>? reflectedMultipliers = null;
        bool reflectedNormal = projectNormal && !normalWasShielded && target.ActiveEffects.Any(e => e.Type is 307 or 916);
        if (reflectedNormal && !supportOrDeferred)
        {
            if (battle.PlayerTeam.Barrier is { Type: not (308 or 395 or 2016) } || battle.PlayerTeam.WeakHpState?.DamageBlocked == true)
                return Unavailable("普攻反伤与我方屏障或锁血的交叉尚待结算", out reason);
            long minReturn = ClientHitOutcome.TotalReflection(target.ActiveEffects, normalMinimum, fraction, playerShield);
            long maxReturn = ClientHitOutcome.TotalReflection(target.ActiveEffects, normalMaximum, fraction, playerShield);
            if (minReturn != maxReturn && skill.Effects.Any(e => e.Apply is 23 or 24)
                && attackingTeamAtHit.Hp - minReturn > attackingTeamAtHit.MaxHp
                && attackingTeamAtHit.Hp - maxReturn <= attackingTeamAtHit.MaxHp)
                return Unavailable("普攻反伤浮动跨越过量治疗门槛", out reason);
            if (prepared.FirstOrDefault(e => e.Type == 108) is { } over && minReturn != maxReturn &&
                attackingTeamAtHit.Hp - minReturn > attackingTeamAtHit.MaxHp && normalInput is { } prior)
                reflectedMultipliers = OverhealAfterReflection(attackingTeamAtHit, over,
                    EnumerateDamageRolls(prior, normalCorrections, null), target, fraction, playerShield);
            SetProjectedAttackingHp(attackingTeamAtHit.Hp - minReturn);
            playerShield = Math.Max(0, playerShield - ClientHitOutcome.ReflectionCount(target.ActiveEffects));
        }
        long? selfHpDamage = null;
        int attackingStunAtSkill = battle.PlayerTeam.Stun;
        bool attackingTeamStunnedAtSkill = battle.PlayerTeam.IsStunned;
        int enemyExAtSkill = enemyMainEx;
        int counterSourceNotes = counterBarrierSource?.RemainingNotes ?? 0;
        if (normalWasShielded && counterBarrierResponse.Move is int moveAfterNormal)
        {
            int moved = ClientHitOutcome.MoveCountBarrierSource(counterSourceNotes, moveAfterNormal, 1);
            if (!TryApplyEnemyFlameWorldMove(counterSourceNotes, moved, out reason))
                return null;
            counterSourceNotes = moved;
        }
        Dictionary<int, int>? movedEnemies = null;
        int selectedRemainingNotes = target.Lane == counterBarrierSource?.Lane ? counterSourceNotes : target.RemainingNotes;
        int skillNoteStatus = actor.NoteStatus;
        ClientSkillHitSeries skillHits = default;
        SkillEffectDefinition? damageEffect = null;
        int damageEffectIndex = -1;
        IReadOnlyList<ActorSnapshot> targets = new[] { target };
        int rawTargetCount = 1;
        bool wholeMulti = false;
        bool movedNotes = false;
        Dictionary<int, int>? forcedStunByLane = null;
        bool forceStunAfterDamage = false;
        bool stunGaugeEmptyAfterDamage = false;
        int forcedTailTarget = 0;
        float? bonusMultiplier = null;
        int bonusRushAttackRate = 0;
        int bonusRushCriticalRate = 0;
        int bonusRushCriticalDamageRate = 0;
        int bonusRushSelectedTargetDamageRate = 0;
        int bonusRushStunDamageRate = 0;
        for (int index = 0; index < primaryEffectCount; index++)
        {
            SkillEffectDefinition effect = prepared[index];
            if (effect is { Type: 1, Target: 0, Apply: 0, ApplyRate: 0 })
                continue; // Target 0 provides no recipient to the effect dispatcher.
            // 760 only chooses an animation. Pricing and next-cast grants cannot change a committed cost.
            if (effect.Type is 758 or 760 or 764 or 765 or 766 or 767 or 30058 or 30062 or 30064 or 30065 or 724 or 731 or 741 or 743 or 748 or 754) continue;
            if (effect.Type is 703 or 709 || effect.Type == 707 && (overwrites.Contains(effect) || recipientOverwrites.Contains(effect)))
                continue;
            foreach (SkillEffectDefinition overwrite in overwrites)
            {
                if (overwrite.Values[3] != index + 1)
                    continue;
                if (overwrite.Apply == 55 && movedNotes)
                    return Unavailable("队列移动后的所属联击人数尚待核对", out reason);
                if (overwrite.Apply == 94 && movedNotes)
                    return Unavailable("队列移动后的联击主属性尚待核对", out reason);
                int skillUses = 0;
                if (overwrite.Apply == 47 && !ClientSkillSelection.TryGetUseCountAtExecution(
                        actor.SkillUseCounts, overwrite.ApplyValues[0], equipmentSlot - 1, out skillUses))
                    return Unavailable("技能覆盖所需的 EX 使用次数尚未取得", out reason);
                if (overwrite.Apply == 64 && exAtSkillStart < 0
                    && !TryProjectExAtSkillStart(battle, actor, fraction, out exAtSkillStart, out reason, rushAfterNormal))
                    return null;
                int threshold = overwrite.ApplyValues.ElementAtOrDefault(0);
                int debuffCount = overwrite.Apply == 95 ? skillEffects.Count(active => active.Type is >= 400 and < 600) : 0;
                if (overwrite.Apply == 95 && projectNormal && debuffCount == threshold - 1
                    && target.Unit.EnemySkills.Any(ability => ability.Trigger is { Type: 16, Rate: > 0 }
                        && IsDamageNeutralEnemyReaction(ability)))
                    return Unavailable("普攻后畏缩可能改变自身异常数量与技能覆盖", out reason);
                bool? shouldOverwrite = overwrite.Apply switch
                {
                    0 => true,
                    2 => attackingTeamAtHit.MaxHp > 0
                        ? attackingTeamAtHit.Hp >= NativeHpThreshold(attackingTeamAtHit.MaxHp, threshold, fraction) : null,
                    3 => attackingTeamAtHit.MaxHp > 0
                        ? attackingTeamAtHit.Hp <= NativeHpThreshold(attackingTeamAtHit.MaxHp, threshold, fraction) : null,
                    5 => MeetsEnemyHpUnder(threshold),
                    15 => HasBadStatus(EnemyAtSkill(target).ActiveEffects.Concat(targetEffects
                        .Where(projected => projected.Lane is null || projected.Lane == target.Lane).Select(projected => projected.Effect))),
                    18 => attackingStunAtSkill <= threshold,
                    23 or 24 => MeetsOverHeal(overwrite.Apply == 24),
                    27 => (skillNoteStatus & 6) != 0,
                    28 => HasTeamAttributeCount(playersAtSkill, threshold, overwrite.ApplyValues[1]),
                    30 => Math.Abs(actor.Lane - target.Lane) <= threshold,
                    31 => MeetsUnisonCount(threshold),
                    32 => skillEffects.Any(active => active.Type != 0 && overwrite.ApplyValues.Contains(active.Type)),
                    35 => skillEffects.Any(active => overwrite.ApplyValues.Contains(active.Type)),
                    42 => (overwrite.ApplyValues[2] == 0
                        ? playersAtSkill.Count(ally => (ally.Lane == actor.Lane ? skillEffects : ally.ActiveEffects)
                            .Any(active => active.Type == threshold))
                        : CountEnemiesWithEffect(threshold)) >= overwrite.ApplyValues[1],
                    43 => HasTeamAffiliationCount(playersAtSkill, overwrite.ApplyValues[0], overwrite.ApplyValues[1]),
                    44 => DistinctTeamAttributeCount(playersAtSkill, actor, skillEffects) >= threshold,
                    45 => HasMatchingNotes(playersAtSkill, overwrite.ApplyValues[2], ally =>
                        (threshold == 0 ? false : MatchesRace(ally, threshold)) |
                        (overwrite.ApplyValues[1] == 0 ? false : ClientAttributeFormula.MatchesActorAttribute(ally, overwrite.ApplyValues[1], false))),
                    47 => skillUses >= overwrite.ApplyValues[1],
                    48 => initialRush >= overwrite.ApplyValues[0],
                    55 => activeUnison == true
                        ? HasTeamAffiliationCount(playersAtSkill.Where(ally => ally.RemainingNotes == actor.RemainingNotes),
                            7, overwrite.ApplyValues[2]) : activeUnison,
                    64 => exAtSkillStart >= threshold,
                    71 => MeetsSubAttributeCount(playersAtSkill, actorAtSkill, skillEffects, threshold, overwrite.ApplyValues[1]),
                    74 => actor.MochiCount >= threshold,
                    80 => battle.Enemies.Count(enemy => enemy.ActiveEffects.Any(active => active.Type == threshold
                                || active.Type == overwrite.ApplyValues[1])
                            || targetEffects.Any(projected => (projected.Lane is null || projected.Lane == enemy.Lane)
                                && (projected.Effect.Type == threshold || projected.Effect.Type == overwrite.ApplyValues[1])))
                        >= overwrite.ApplyValues[2],
                    86 => actor.Reincarnation is { } reincarnation ? reincarnation.Level >= overwrite.ApplyValues[0] : null,
                    90 => normalStuns >= overwrite.ApplyValues[0],
                    93 => tenkeiAtEx is { } tenkei ? tenkei.Level >= threshold : null,
                    94 => unisonMainAttributes >= overwrite.ApplyValues[0],
                    95 => debuffCount >= threshold,
                    96 => actor.Delusion is { } state ? state.Level >= overwrite.ApplyValues[0] : null,
                    97 => cravingAtEx.HasValue ? cravingAtEx.Value >= threshold : null,
                    99 => holyBellAtSkill is { } bell ? bell.Enabled && bell.Level >= threshold : null,
                    1000 or 1001 or 1002 => ClientSkillContext.Applies(battle, actor, overwrite),
                    _ => false
                };
                if (!shouldOverwrite.HasValue && overwrite is { Type: 703, Apply: 5 }
                    && effect is { Type: 100, Target: 2 } && forcedNormalCritical is null
                    && normalCriticalProbability is > 0 and < 1 && conditionalCriticalSister is null
                    && assumedReadiness is null && assumedBuffReleases is null && !normalWasShielded && weakSeriesGauge is null)
                {
                    // A normal critical can cross an HP threshold before the selected EX. Each
                    // branch must settle the threshold for its entire roll range.
                    var ordinary = PredictExCore(battle, actor, target, slot, effectTypeNames, out reason,
                        start, lockedNormalDamage, null, null, false);
                    if (ordinary is null) return null;
                    var critical = PredictExCore(battle, actor, target, slot, effectTypeNames, out reason,
                        start, lockedNormalDamage, null, null, true);
                    if (critical is null) return null;
                    if (ordinary.BeforeExSisterAlternatives.Count == 0 && critical.BeforeExSisterAlternatives.Count == 0
                        && ordinary.SkillHitCount == critical.SkillHitCount && ordinary.AttackAtExHit == critical.AttackAtExHit)
                    {
                        var mixed = MixActionPredictions(ordinary, critical, normalCriticalProbability);
                        mixed.NormalCriticalBranches = (normalCriticalProbability, critical.SkillMultiplierAtHit,
                            ordinary.SkillTotal, critical.SkillTotal);
                        return mixed;
                    }
                }
                if (!shouldOverwrite.HasValue)
                    return Unavailable(overwrite.Apply switch
                    {
                        2 or 3 => "技能覆盖所需的我方 HP 尚未取得",
                        5 => "敌方 HP 或普攻跨越技能覆盖门槛的分支尚待结算",
                        15 => "技能覆盖所需的目标异常状态尚未完整取得",
                        23 or 24 => "技能覆盖所需的过量治疗状态尚未取得",
                        28 => "技能覆盖所需的队伍属性人数尚未取得",
                        31 => "技能覆盖所需的联击人数尚未取得",
                        71 => "技能覆盖所需的队伍亚属性人数尚未取得",
                        86 => "技能覆盖所需的转生等级尚未取得",
                        93 => "技能覆盖所需的天啓等级尚未取得",
                        96 => "技能覆盖所需的妄想等级尚未取得",
                        99 => "技能覆盖所需的圣铃等级尚未取得",
                        1000 => "联击所需的各族成员尚未取得",
                        _ => "技能覆盖所需的队伍所属人数尚未完整取得"
                    }, out reason);
                if (!shouldOverwrite.Value)
                    continue;
                if (effect.Values.Length < 5)
                    return Unavailable("技能覆盖目标的原始参数尚未完整取得", out reason);
                effect.Values[0] = overwrite.Values[0];
                effect.Values[1] = overwrite.Values[1];
                effect.Values[2] = overwrite.Values[2];
                effect.Values[4] = overwrite.Values[4];
                effect.Time = overwrite.Time;
                if (overwrite.Type == 709)
                {
                    // 709 copies its own Apply and rate to the effect. The deterministic condition
                    // above remains true when the native dispatcher checks the resulting effect.
                    effect.Apply = 0;
                    effect.ApplyRate = 0;
                }
            }
            if (effect.Apply is 1000 or 1001 or 1002 && effect.ApplyRate >= fraction)
            {
                if (ClientSkillContext.Applies(battle, actor, effect) is not bool appliesAtStart)
                    return Unavailable("技能开始时的联击种族或计数条件尚未取得", out reason);
                if (!appliesAtStart) continue;
                effect.Apply = 0;
                effect.ApplyRate = 0;
            }
            if (effect.Apply == 97 && effect.ApplyRate >= fraction && effect.ApplyValues.Length > 0)
            {
                if (cravingAtEx < effect.ApplyValues[0])
                    continue;
                effect.Apply = 0;
                effect.ApplyRate = 0;
            }
            if (effect.Apply == 99 && effect.ApplyRate >= fraction && effect.ApplyValues.Length > 0)
            {
                if (holyBellAtSkill is not { } bell)
                    return Unavailable("圣铃等级尚未取得", out reason);
                if (!bell.Enabled || bell.Level < effect.ApplyValues[0])
                    continue;
                effect.Apply = 0;
                effect.ApplyRate = 0;
            }
            if (damageEffect is null && effect is { Type: 762, Target: 1, Apply: 0, ApplyRate: 0, Values.Length: >= 2 })
            {
                int max = Math.Max(0, effect.Values[1]);
                holyBellAtSkill = new HolyBellSnapshot { Enabled = true, Maximum = effect.Values[1], Level = Math.Clamp(effect.Values[0], 0, max) };
                actorAtSkill = ProjectActorHolyBell(actorAtSkill, holyBellAtSkill);
                playersAtSkill = playersAtSkill.Select(ally => ally.Lane == actor.Lane ? actorAtSkill : ally).ToArray();
                continue;
            }
            if (damageEffect is null && effect is { Type: 763, Values.Length: >= 2 })
            {
                bool? appliesBell = AppliesToAttacker(playersAtSkill, actorAtSkill, skillEffects, effect, fraction, skillNoteStatus);
                if (!appliesBell.HasValue)
                    return Unavailable("圣铃增减的目标或条件尚未取得", out reason);
                if (appliesBell.Value && holyBellAtSkill is { Enabled: true } bell)
                {
                    int delta = effect.Values[0] == 1 ? effect.Values[1] : -effect.Values[1];
                    holyBellAtSkill = new HolyBellSnapshot
                    {
                        Enabled = true,
                        Maximum = bell.Maximum,
                        Level = Math.Clamp(bell.Level + delta, 0, Math.Max(0, bell.Maximum))
                    };
                    actorAtSkill = ProjectActorHolyBell(actorAtSkill, holyBellAtSkill);
                    playersAtSkill = playersAtSkill.Select(ally => ally.Lane == actor.Lane ? actorAtSkill : ally).ToArray();
                }
                continue;
            }
            bool modeCondition = IsFormCondition(effect, fraction);
            if (modeCondition)
            {
                bool wing = skillEffects.Any(active => active.Type == 717);
                if ((effect.Apply == 35) != wing)
                    continue;
                effect.Apply = 0;
                effect.ApplyRate = 0;
            }
            bool requiresStealth = effect.Apply == 35 && effect.ApplyRate >= fraction && effect.ApplyValues.Length == 3
                && (effect.ApplyValues[0], effect.ApplyValues[1], effect.ApplyValues[2]) == (331, 0, 0);
            if (effect is { Type: 716, Target: 1, Values.Length: >= 5 }
                && effect.Values[0] is 331 or 433 && effect.Values.Skip(1).All(value => value == 0)
                && (effect.Apply == 0 && effect.ApplyRate == 0 || requiresStealth))
            {
                if (!requiresStealth || skillEffects.Any(active => active.Type == 331))
                    skillEffects.RemoveAll(active => active.Type == effect.Values[0]);
                continue;
            }
            if (index == 0 && IsEnemyBuffRelease(effect))
            {
                double probability = EnemyBuffReleaseProbability(effect, fraction);
                IEnumerable<ActorSnapshot> recipients = effect.Target == 2 ? new[] { target } : battle.Enemies;
                foreach (ActorSnapshot recipient in recipients)
                {
                    bool? rolledRelease = assumedBuffReleases?.TryGetValue(recipient.Lane, out bool forcedResult) == true
                        ? forcedResult : null;
                    if (rolledRelease == false)
                        continue;
                    if (!TryProjectEnemyBuffRelease(recipient, out ActorSnapshot released, out bool clearsBarrier, out reason))
                        return null;
                    if (ReferenceEquals(released, recipient))
                        continue;

                    if (!rolledRelease.HasValue && probability < 1d)
                    {
                        // The native action draws separately for each selected Note. Enumerate only
                        // changed recipients so the team barrier and later selectors stay correlated.
                        Dictionary<int, bool> assumptions = assumedBuffReleases is null ? new() : new(assumedBuffReleases);
                        assumptions.Add(recipient.Lane, false);
                        ClientActionPrediction? missed = PredictExCore(battle, actor, target, slot, effectTypeNames,
                            out reason, start, lockedNormalDamage, assumedReadiness, assumptions);
                        if (missed is null)
                            return null;
                        assumptions[recipient.Lane] = true;
                        ClientActionPrediction? applied = PredictExCore(battle, actor, target, slot, effectTypeNames,
                            out reason, start, lockedNormalDamage, assumedReadiness, assumptions);
                        return applied is null ? null : MixActionPredictions(missed, applied, probability);
                    }

                    (buffReleaseTargets ??= new())[recipient.Lane] = released;
                    if (clearsBarrier)
                        barrierAtSkill = null;
                }
                continue;
            }
            if (damageEffect is null && IsBarrierRelease(effect))
            {
                // D4016F clears the Team shield directly. It does not consume a count or dispatch its tail.
                barrierAtSkill = null;
                continue;
            }
            if (effect.Type is 105 or 106 && effect.Target == 1 && effect.Apply == 0 && effect.ApplyRate == 0)
            {
                bool afterVerifiedPacket = damageEffect?.Type == 100 && effect.Type == 106;
                if (damageEffect is not null && !afterVerifiedPacket)
                    continue;
                if (!TryProjectSelfHpDamage(battle, actor, attackingTeamAtHit, effect, fraction, selfHpOnly || afterVerifiedPacket,
                        out long debit, out reason))
                    return null;
                selfHpDamage = (selfHpDamage ?? 0) + debit;
                if (debit > 0)
                    SetProjectedAttackingHp(attackingTeamAtHit.Hp - debit);
                continue;
            }
            if (damageEffect is not null)
            {
                if (effect.Type is >= 100 and < 200)
                    return Unavailable("同一 EX 含多个伤害效果，后续 HP 与伤害状态尚待结算", out reason);
                if (damageEffect is { Type: 100, Target: 4 }
                    && effect is { Type: 728, Target: 3, Apply: 0, ApplyRate: 0, TimeType: 0, Time: -1 }
                    && effect.Values.Length == 5
                    && (effect.Values[0], effect.Values[1], effect.Values[2], effect.Values[3], effect.Values[4]) == (10, 50, 0, 0, 0))
                {
                    // The player 100 has committed and does not fill a Sister gauge before this refund.
                    // The earlier readiness gate still covers any 27 that could activate.
                    continue;
                }
                if (modeCondition && effect is { Type: 715, Target: 2 })
                {
                    stunGaugeEmptyAfterDamage |= !teamStunnedBeforeSkill && effect.Values.ElementAtOrDefault(0) >= stunAfterNormal;
                    continue;
                }
                if (modeCondition && effect is { Type: 405, Target: 21 } && effect.Values.ElementAtOrDefault(1) > 0)
                {
                    forceStunAfterDamage = true;
                    ActorSnapshot[] affected = AdjacentEnemies(battle.Enemies, target.Lane).ToArray();
                    if (battle.Enemies.Any(enemy => enemy.Unit.EnemySkills.Any(ability => ability.Trigger is { Type: 25 } trigger
                        && !MovesSelfAfterStun(ability)
                        && CanTriggerUnverifiedEnemyAbility(battle, enemy, trigger,
                            affected.Count(recipient => recipient.Lane != enemy.Lane && recipient.StunWt == 0)))))
                        return Unavailable("形态技能的强制眩晕可能触发尚待结算的敌方被动", out reason);
                    continue;
                }
                if (effect.Type == 707 && effect.Values.Length >= 4 && effect.Values[3] > damageEffectIndex + 1
                    && effect.Values[3] <= primaryEffectCount && prepared[effect.Values[3] - 1].Type is 702 or 705)
                    continue; // This target-specific overwrite modifies only post-hit movement or EX transfer.
                if (effect.Type is not (703 or 707 or 709) && IsSupportOrDeferredEffect(effect, primaryEffectCount))
                    continue; // These effects execute after the direct packet, without adding a direct packet.
                if (effect is { Type: 405, Target: 2, Apply: 35, TimeType: 0, Time: -1 }
                    && requiresStealth
                    && effect.Values.Length >= 3 && effect.Values[1] > 0)
                {
                    forceStunAfterDamage |= skillEffects.Any(active => active.Type == 331);
                    continue;
                }
                bool reusedSelectedStun = selectedAttributeStatuses && index == primaryEffectCount - 1
                    && effect is { Type: 405, Target: 100, Apply: 1, TimeType: 0, Time: -1, Values.Length: >= 3 }
                    && effect.ApplyRate == 5000 && effect.Values[1] > 0 && effect.Values[2] == 0;
                if (IsKnownTailForceStun(effect, fraction) || reusedSelectedStun)
                {
                    if (effect.Target == 1 && actor.Unit.EnemySkills.Any(ability => ability.Trigger?.Type == 23))
                        return Unavailable("自身强制眩晕可能触发尚待结算的能力", out reason);
                    if (effect.Target != 1)
                        forcedTailTarget = reusedSelectedStun ? 2 : effect.Target;
                    continue;
                }
                // 731 was read when pricing the cast. 732 settles the acting team's stun gauge after the damage.
                if (!(effect.Type is 731 or 732 or 738 or 743 && (effect.Target, effect.Apply, effect.ApplyRate) is (1, 0, 0)))
                    return Unavailable($"EX 命中后的其他效果尚待结算 {effect.Type}（Target {effect.Target}，Apply {effect.Apply}）", out reason);
                continue;
            }

            if (effect is { Type: 707, Apply: 29 } && effect.ApplyRate >= fraction
                && effect.Values.Length >= 4 && effect.Values[3] > 0 && effect.Values[3] <= primaryEffectCount)
            {
                SkillEffectDefinition affected = prepared[effect.Values[3] - 1];
                if ((effect.Target, affected.Type, affected.Target, affected.Apply, affected.ApplyRate)
                    is (25, 302, 25, 0, 0) or (49, 705, 49, 0, 0) or (34, 300, 34, 0, 0))
                    continue; // These role-based variants change CT or the buff on the caster's right.
            }

            bool allTargets = effect.Target == 4 && effect.Values.Length >= 3;
            bool adjacentTargets = (effect.Type, effect.Target) is (100 or 101, 21) or (100, 27 or 28) && effect.Values.Length >= 3;
            bool positionTargets = (effect.Type, effect.Target) is (100, 20 or 45) or (120, 45) && effect.Values.Length >= 3;
            bool extendedDamage = effect.Type is 110 or 111 or 115 or 116;
            bool targetMulti = effect.Type is 109 or 114 or 117 or 118;

            ClientSkillHitSeries hit = default;
            if ((extendedDamage || targetMulti || effect.Type is 100 or 101 or 102 or 103 or 104 or 105 or 106 or 107 or 108 or 112 or 113 or 119 or 120 or 121 or 122 or 123)
                && (effect.Target == 2 || allTargets || adjacentTargets || positionTargets) && effect.Apply == 0 && effect.ApplyRate == 0
                && (extendedDamage ? effect.Values.Length >= 3
                    : TryGetDamageSeries(effect, initialRush, fraction, actor, equipmentSlot - 1,
                        attackingTeamAtHit, spentEx, out hit)
                        && (targetMulti || hit.HitCount > 0 && (effect.Type is 103 or 104 or 105 or 106 or 123 ? hit.Multiplier >= 0 : hit.Multiplier > 0))))
            {
                if (allTargets || adjacentTargets || positionTargets)
                {
                    targets = effect.Target switch
                    {
                        4 => battle.Enemies,
                        21 => AdjacentEnemies(battle.Enemies, target.Lane).ToArray(),
                        // These lane selectors walk their bounded range in ascending order.
                        27 or 28 => AdjacentEnemies(battle.Enemies, target.Lane, effect.Target == 27 ? 2 : 3)
                            .Where(enemy => enemy.Lane is >= 0 and < 5).OrderBy(enemy => enemy.Lane).ToArray(),
                        // The positional selectors keep the original list order.
                        _ => battle.Enemies.Where(enemy => Math.Abs(EnemyNotesBeforeDamage(enemy) - selectedRemainingNotes)
                            <= (effect.Target == 20 ? 3 : 6)).ToArray()
                    };
                    // 1400573..140059F and ExecuteWholeMulti keep stealth in the
                    // non-damage roster but skip these recipients for damage except 105/106.
                    rawTargetCount = targets.Count(enemy => !enemy.IsDead && !enemy.IsDefeated);
                    if (effect.Type is not (105 or 106))
                        targets = targets.Where(enemy => !enemy.ActiveEffects.Any(active => active.Type == 331)).ToArray();
                    if (!reactionDispatch && targets.Any(enemy => enemy.ActiveEffects.Any(IsReaction)))
                        return Unavailable("范围 EX 各目标的吸收或反伤尚待结算", out reason);
                    if (targets.Any(enemy => enemy.IsDefeated || enemy.IsDead || HasUnverifiedTargetEffects(enemy, allowDefeatBlockingAuras, resolveExHitReactions)))
                        return Unavailable(allTargets ? "其他敌人的状态可能影响当前全体攻击" : "范围内其他目标的状态尚待结算", out reason);

                    // The drain callback heals the attacking team before later targets are calculated.
                    if (effect.Type == 102 && targets.Count > 1 && HasPlayerHpAbility(battle.Players))
                        return Unavailable("吸血触发的队伍 HP 能力可能影响后续目标", out reason);

                    // A multi-hit effect can hit the same Note again after a stun from a preceding packet.
                    int earlierHits = hit.HitCount * targets.Count - 1;
                    if (!(defeatAttack && effect is { Type: 101, Target: 4 or 21 })
                        && (effect.Type == 101 || targetMulti) && hit.HitCount > 1 && !teamStunnedBeforeSkill
                        && stunAfterNormal <= Math.Max(0, stunBonus) * earlierHits)
                        return Unavailable(allTargets ? "全体攻击的晕眩顺序尚待结算" : "范围攻击的晕眩顺序尚待结算", out reason);
                }
                if (effect.Type is 109 or 112 && hasAlternateRush
                    && TryGetDamageSeries(effect, initialRush + 1, fraction, actor, equipmentSlot - 1,
                        attackingTeamAtHit, spentEx, out ClientSkillHitSeries bonusHit)
                    && bonusHit.Multiplier != hit.Multiplier)
                    bonusMultiplier = bonusHit.Multiplier;
                skillHits = hit;
                damageEffect = effect;
                damageEffectIndex = index;
                wholeMulti = effect.Type == 101 && !defeatAttack;
                continue;
            }
            if (adjacentPanicSeries && index == 1)
                continue; // Target 44 excludes the caster.

            bool overhealFrostbite = effect is { Type: 508, Target: 4, Apply: 23, ApplyRate: 8800 }
                && index + 3 == primaryEffectCount
                && prepared[index + 1] is { Type: 108, Target: 4, Apply: 0, ApplyRate: 0 }
                && prepared[index + 2] is { Type: 601, Target: 1, Apply: 0, ApplyRate: 0 };
            if (IsTimedStatus(effect) && (effect.Target is 2 or 4 or 27 && effect.Apply == 1
                || effect is { Target: 20, Type: 501 or 508, Apply: 1 }
                    or { Target: 21, Type: 507, Apply: 1 } or { Target: 21, Type: 501, Apply: 1 or 28 }
                || selectedAttributeStatuses && index < 2 && effect.Apply == 34 && effect.ApplyRate >= fraction
                || adjacentPanicSeries && index == 2 || overhealFrostbite))
            {
                // These statuses are registered on the Note. Their timeline and resource effects
                // are separate from the direct packet, unless a later effect reads the new status.
                bool readsStatus = prepared.Take(primaryEffectCount)
                    .Where((candidate, candidateIndex) => candidate.Type is 703 or 707 or 709
                        ? candidate.Values.ElementAtOrDefault(3) > index + 1 : candidateIndex > index)
                    .Any(candidate => candidate.Apply == 15
                        || candidate.Apply is 32 or 35 && candidate.ApplyValues.Contains(effect.Type)
                        || candidate.Type == 110 && candidate.Values.ElementAtOrDefault(1) == effect.Type);
                if (readsStatus)
                    return Unavailable($"后续效果读取本次异常状态 {effect.Type}，施加分支尚待结算", out reason);
                if (statusHit == true && effect.Target != 1 && (effect.Apply switch
                {
                    23 => MeetsOverHeal(false),
                    28 => HasTeamAttributeCount(playersAtSkill, effect.ApplyValues[0], effect.ApplyValues[1]),
                    34 => MatchesAttributeMask(target, effect.ApplyValues[0]),
                    _ => true
                }) == true) statusRegistrations++;
                continue;
            }
            if (effect is { Type: 405, Target: 2 or 4, Apply: 1, TimeType: 0 } && effect.ApplyRate >= fraction
                && effect.Values.Length >= 3 && effect.Values[1] > 0 && effect.Values[2] == 0
                && (effect.Target == 2
                    ? prepared.Skip(index + 1).Take(primaryEffectCount - index - 1)
                        .Any(candidate => candidate is { Type: 100, Target: 2 })
                    : effect.Time == -1 && effect.Values[1] == 1 && index + 3 == primaryEffectCount
                        && prepared[index + 1] is { Type: 100, Target: 4, Apply: 0, ApplyRate: 0 }
                        && prepared[index + 2] is { Type: 200, Target: 4, Apply: 0, ApplyRate: 0 }))
            {
                if (barrierAtSkill is { } shieldAtStun && shieldAtStun.OpenProbability < 1d)
                {
                    if (shieldAtStun.OpenProbability > 0d)
                        return Unavailable("屏障破除的概率可能改变 EX 前置强制眩晕", out reason);
                    continue;
                }
                IEnumerable<ActorSnapshot> recipients = effect.Target == 2 ? new[] { target } : battle.Enemies;
                foreach (ActorSnapshot enemy in recipients)
                {
                    int? existingStunWt = enemy.Lane == target.Lane ? SelectedStunWtAtSkill() : ReadForcedStunWt(enemy) ?? enemy.StunWt;
                    if (!existingStunWt.HasValue)
                        return Unavailable("EX 前置强制眩晕所需的当前眩晕格尚未取得", out reason);
                    if (existingStunWt.Value <= 0 && !enemy.ActiveEffects.Any(active => active.Type == 939))
                        (forcedStunByLane ??= new Dictionary<int, int>())[enemy.Lane] = effect.Values[1];
                }
                if (forcedStunByLane != null) registeredDebuffs?.Add(effect.Type);
                // The normal has already paid its gauge gain. Resolve all newly
                // stunned Notes once, then the first ready listener, before damage.
                if (forcedStunByLane != null && !normalTriggersEnemyStun && stunSister == null &&
                    battle.Enemies.All(e => !e.IsStunned))
                {
                    if (FindReadyStunMark(battle, projectNormal) is { } mark)
                    {
                        if (ClientSisterTriggers.FirstStunnedLane(battle, e => forcedStunByLane.ContainsKey(e.Lane)) is not int lane)
                            return Unavailable($"Sister {ClientSisterTriggers.SisterName(mark.Sister)} 的受效目标顺序尚未取得", out reason);
                        targetEffects.Add((ProjectEffect(mark.Mark, battle.Players[0], mark.Mark.Values[0]), lane));
                        stunSister = mark.Sister;
                    }
                    else if (battle.Sisters.SelectMany(s => s.Unit.SisterActiveSkills).Any(ClientSisterTriggers.IsStunStatGrant))
                    {
                        if (!ClientSisterTriggers.TryProjectStunBuffs(battle, actor, forcedStunByLane.Keys, activatedSister,
                            out var granted, out stunSister, out reason, projectNormal)) return null;
                        foreach (var grant in granted)
                            if (grant.Target == 4) targetEffects.Add((grant, null));
                            else skillEffects.Add(grant);
                    }
                }
                continue;
            }
            if ((effect.Type, effect.Target) is (319, 1) or (402, 1 or 2) && effect.Apply == 0 && effect.ApplyRate == 0
                && effect.TimeType == 0 && effect.Time > 0 && effect.Values.Length > 0)
            {
                EffectSnapshot projected = ProjectEffect(effect, actor, 0);
                if (effect.Target == 1)
                    skillEffects.Add(projected);
                else
                    targetEffects.Add((projected, target.Lane));
                continue;
            }
            if (effect.Type == 331 && effect.Target is 1 or 30 or 34 && effect.Apply == 0 && effect.ApplyRate == 0
                && effect.TimeType == 0 && effect.Time > 0)
            {
                int neighbor = actor.Lane + (effect.Target == 30 ? -1 : 1);
                if (effect.Target is 30 or 34 && !battle.Players.Any(ally => ally.Lane == neighbor))
                    continue;
                bool hidesCaster = prepared.Take(primaryEffectCount).Any(candidate => candidate.Type == 331 && candidate.Target == 1);
                bool hidesLeftAlly = prepared.Take(primaryEffectCount).Any(candidate => candidate.Type == 331 && candidate.Target == 30);
                bool hidesRightAlly = prepared.Take(primaryEffectCount).Any(candidate => candidate.Type == 331 && candidate.Target == 34);
                if (!battle.Players.Any(ally => !ally.IsDead && !ally.IsDefeated
                    && (!hidesCaster || ally.Lane != actor.Lane) && (!hidesLeftAlly || ally.Lane != actor.Lane - 1)
                    && (!hidesRightAlly || ally.Lane != actor.Lane + 1)
                    && !ally.ActiveEffects.Any(active => active.Type == 331)))
                    return Unavailable("队伍最后一位可见成员的隐身移除尚待结算", out reason);
                if (effect.Target == 1)
                {
                    skillEffects.RemoveAll(active => active.Type is 309 or 331 or 355);
                    skillEffects.Add(ProjectEffect(effect, actor, 0));
                }
                continue;
            }
            if (effect is { Type: 403, Target: 2 or 4 or 27, TimeType: 0, Time: > 0 } && effect.Values.Length > 0
                && (effect.Apply == 0 && effect.ApplyRate == 0
                    || effect.Target == 4 && effect.Apply == 23 && effect.ApplyRate >= fraction))
            {
                bool? qualifiesForWeightDown = effect.Apply == 0 ? true : MeetsOverHeal(false);
                if (!qualifiesForWeightDown.HasValue)
                    return Unavailable("减重前置所需的过量治疗状态尚未取得", out reason);
                if (qualifiesForWeightDown.Value)
                {
                    EffectSnapshot projected = ProjectEffect(effect, actor, 0);
                    if (effect.Target == 27)
                    {
                        foreach (ActorSnapshot enemy in AdjacentEnemies(battle.Enemies, target.Lane, 2))
                            targetEffects.Add((projected, enemy.Lane));
                    }
                    else
                        targetEffects.Add((projected, effect.Target == 2 ? target.Lane : null));
                }
                continue;
            }
            if ((effect.Type, effect.Target) is (404, 1 or 2 or 4 or 21 or 27) or (435, 2)
                && (effect.Target != 1 || effect.Apply == 0 && effect.ApplyRate == 0)
                && effect.TimeType == 0 && effect.Time > 0
                && effect.Values.Length >= 4 && effect.Values[1] == 0 && effect.Values[2] == 0
                && (effect.Values[3] == 1 || effect.Type == 404 && effect.Values[3] == 0)
                && (effect.Apply == 0 && effect.ApplyRate == 0
                    || effect.ApplyRate >= fraction && (effect.Apply == 43 && effect.ApplyValues.Length >= 2
                        || effect.Type == 435 && effect.Apply == 66 && effect.ApplyValues.Length >= 2 && effect.ApplyValues[0] is >= 1 and <= 7
                        || effect.Type == 404 && ((effect.Target, effect.Apply) is (2, 13) or (4, 24)
                            || (effect.Target, effect.Apply) is (2, 10 or 74) or (4, 10 or 94) or (21, 10) && effect.ApplyValues.Length > 0))))
            {
                if (effect.Apply == 10)
                {
                    IEnumerable<ActorSnapshot> candidates = effect.Target switch
                    {
                        2 => new[] { target },
                        21 => AdjacentEnemies(battle.Enemies, target.Lane),
                        _ => battle.Enemies
                    };
                    EffectSnapshot projected = ProjectEffect(effect, actor, effect.Values[0]);
                    foreach (ActorSnapshot candidate in candidates)
                    {
                        bool? receives = ClientAttributeFormula.MatchesActorAttribute(EnemyAtSkill(candidate), effect.ApplyValues[0], false);
                        if (!receives.HasValue)
                            return Unavailable("目标承伤效果的实际受益者属性尚未取得", out reason);
                        if (receives.Value)
                            targetEffects.Add((projected, candidate.Lane));
                    }
                    continue;
                }
                bool? appliesTargetRate = effect.Apply switch
                {
                    13 => SelectedStunWtAtSkill() is int stunWt ? stunWt > 0 : null,
                    24 => MeetsOverHeal(true),
                    43 => HasTeamAffiliationCount(playersAtSkill, effect.ApplyValues[0], effect.ApplyValues[1]),
                    66 => HasTeamAttackKindCounts(playersAtSkill, effect.ApplyValues[0], effect.ApplyValues[1]),
                    74 => actor.MochiCount >= effect.ApplyValues[0],
                    94 => movedNotes ? null : unisonMainAttributes >= effect.ApplyValues[0],
                    _ => true
                };
                if (!appliesTargetRate.HasValue)
                    return Unavailable("目标承伤效果所需的队伍条件尚未取得", out reason);
                if (appliesTargetRate.Value)
                {
                    // 404's native registration appends the resolved amount for Value4 equal to 0 or 1.
                    EffectSnapshot projected = ProjectEffect(effect, actor, effect.Type == 404 ? effect.Values[0] : 0);
                    if (effect.Target == 1)
                        skillEffects.Add(projected);
                    else if (effect.Target is 21 or 27)
                    {
                        foreach (ActorSnapshot enemy in AdjacentEnemies(battle.Enemies, target.Lane, effect.Target == 21 ? 1 : 2))
                            targetEffects.Add((projected, enemy.Lane));
                    }
                    else
                        targetEffects.Add((projected, effect.Target == 2 ? target.Lane : null));
                }
                continue;
            }
            if (effect is { Type: 415, Target: 2, Apply: 0, ApplyRate: 0, TimeType: 0, Time: > 0 }
                && effect.Values.Length >= 4 && effect.Values[3] == 1)
            {
                // The native effect stores the rate from the RUSH at registration.
                int rate = Math.Min(effect.Values[0] + initialRush * effect.Values[1], effect.Values[2]);
                targetEffects.Add((ProjectEffect(effect, actor, rate), target.Lane));
                if (hasAlternateRush)
                    bonusRushSelectedTargetDamageRate += Math.Min(
                        effect.Values[0] + maximumNormalRush * effect.Values[1], effect.Values[2]) - rate;
                continue;
            }
            bool conditionalMark = effect.ApplyRate >= fraction && ((effect.Type, effect.Target, effect.Apply) switch
            {
                (417, 2, 74) or (436, 2, 31) => effect.ApplyValues.Length > 0,
                (417, 2, 37) => effect.ApplyValues.Length >= 2 && effect.ApplyValues[0] is >= 1 and <= 3,
                (417, 4, 32) => effect.ApplyValues.Length == 3
                    && (effect.ApplyValues[0], effect.ApplyValues[1], effect.ApplyValues[2]) == (446, 0, 0),
                (439, 2, 43) => effect.ApplyValues.Length >= 2,
                _ => false
            });
            if ((effect.Type, effect.Target) is (413 or 429 or 436 or 439, 2) or (430, 21)
                    or (416 or 417 or 425 or 434, 2 or 4 or 21)
                && (effect.Apply == 0 && effect.ApplyRate == 0 || conditionalMark) && effect.TimeType == 0 && effect.Time > 0
                && effect.Values.Length >= 4 && (effect.Values[1], effect.Values[2], effect.Values[3]) == (0, 0, 1))
            {
                bool? appliesMark = effect.Apply switch
                {
                    31 => MeetsUnisonCount(effect.ApplyValues[0]),
                    37 => HasMatchingNotes(playersAtSkill, effect.ApplyValues[1],
                        ally => MatchesRace(ally, effect.ApplyValues[0])),
                    43 => HasTeamAffiliationCount(playersAtSkill, effect.ApplyValues[0], effect.ApplyValues[1]),
                    74 => actor.MochiCount >= effect.ApplyValues[0],
                    _ => true
                };
                if (!appliesMark.HasValue)
                    return Unavailable("前置承伤标记所需的队伍条件尚未取得", out reason);
                if (!appliesMark.Value)
                    continue;
                EffectSnapshot projected = ProjectEffect(effect, actor, 0);
                if (effect.Apply == 32)
                {
                    foreach (ActorSnapshot enemy in battle.Enemies.Where(enemy => EnemyHasEffect(enemy, effect.ApplyValues[0])))
                        targetEffects.Add((projected, enemy.Lane));
                }
                else if (effect.Target == 21)
                {
                    foreach (ActorSnapshot enemy in AdjacentEnemies(battle.Enemies, target.Lane))
                        targetEffects.Add((projected, enemy.Lane));
                }
                else
                {
                    targetEffects.Add((projected, effect.Target == 2 ? target.Lane : null));
                }
                continue;
            }
            if (effect.Type == 411 && effect.Target == 4 && effect.Apply == 0 && effect.ApplyRate == 0
                && effect.TimeType == 0 && effect.Time > 0 && effect.Values.Length >= 4 && effect.Values[1] >= 0
                && effect.Values[3] == 1)
            {
                if (!ReferenceEquals(attackingTeamAtHit, battle.PlayerTeam) && stunBonus > 0)
                    return Unavailable("自身扣血后的队伍晕值尚待结算", out reason);
                int debit = effect.Values[1] == 99 ? attackingStunAtSkill : Math.Min(effect.Values[1], attackingStunAtSkill);
                if (!attackingTeamStunnedAtSkill)
                {
                    attackingStunAtSkill -= debit;
                    attackingTeamStunnedAtSkill = attackingStunAtSkill <= 0;
                }
                if (attackingTeamStunnedAtSkill && actor.Unit.EnemySkills.Any(ability => ability.Trigger?.Type == 23))
                    return Unavailable("自身眩晕时发动的能力尚待结算", out reason);
                targetEffects.Add((ProjectEffect(effect, actor, effect.Values[0] * debit), null));
                continue;
            }
            if (effect.Type == 414 && effect.Target == 2 && effect.TimeType == 0 && effect.Time > 0 && effect.Values.Length > 0
                && (effect.Apply == 0 && effect.ApplyRate == 0
                    || effect.ApplyRate >= fraction && (effect.Apply == 1
                        || effect.Apply == 28 && effect.ApplyValues.Length >= 3 && effect.ApplyValues[2] == 0)))
            {
                bool? appliesMark = effect.Apply == 28
                    ? HasTeamAttributeCount(playersAtSkill, effect.ApplyValues[0], effect.ApplyValues[1]) : true;
                if (!appliesMark.HasValue)
                    return Unavailable("目标标记所需的队伍属性人数尚未取得", out reason);
                if (appliesMark.Value)
                    targetEffects.Add((ProjectEffect(effect, actor, 0), target.Lane));
                continue;
            }
            if (effect is { Type: 449, Target: 2 or 4, Apply: 0, TimeType: 0, Time: > 0 })
            {
                int rate = effect.Values[0] * playersAtSkill.Select(p => p.Unit.Role).Distinct().Count();
                targetEffects.Add((ProjectEffect(effect, actor, rate), effect.Target == 2 ? target.Lane : null));
                continue;
            }
            if (effect.Type == 428 && effect.Target is 2 or 4 && effect.Apply == 0 && effect.ApplyRate == 0
                && effect.TimeType == 0 && effect.Time > 0 && effect.Values.Length >= 5 && effect.Values[3] == 1)
            {
                if (!ClientSkillSelection.TryGetPreviousOrMaskedUseCount(
                        actor.SkillUseCounts, effect.Values[4], equipmentSlot - 1, out int uses))
                    return Unavailable("承伤效果所需的 EX 使用次数尚未取得", out reason);
                int rate = Math.Min(effect.Values[0] + Math.Max(0, uses) * effect.Values[1], effect.Values[2]);
                targetEffects.Add((ProjectEffect(effect, actor, rate), effect.Target == 2 ? target.Lane : null));
                continue;
            }
            if (effect is { Type: 30057, Target: 1, Apply: 0, ApplyRate: 0, TimeType: 0, Time: > 0 }
                && effect.Values.Length >= 4 && effect.Values[3] == 1)
            {
                if (skillEffects.Any(active => active.Type is >= 400 and <= 599 && active.Values.Length < 4))
                    return Unavailable("解除弱化所需的活动效果保护标志尚未取得", out reason);

                // 1513E20 counts each removable instance before ReleaseDebuffSkill removes the same set.
                int released = skillEffects.RemoveAll(CanCleanse);
                if (released > 0)
                    skillEffects.Add(ProjectEffect(effect, actor, Math.Min(released * effect.Values[0], effect.Values[1])));
                continue;
            }
            if (effect.Type == 30044 && effect.Target == 1 && effect.Apply == 0 && effect.ApplyRate == 0
                && effect.TimeType == 0 && effect.Time > 0 && effect.Values.Length >= 4 && effect.Values[3] == 1)
            {
                if (!ClientSkillSelection.TryGetPreviousOrMaskedUseCount(
                        actor.SkillUseCounts, effect.Values[1], equipmentSlot - 1, out int uses))
                    return Unavailable("EX 上升所需的 EX 使用次数尚未取得", out reason);
                int rate = Math.Min(effect.Values[0] * Math.Max(0, uses), effect.Values[2]);
                if (rate != 0)
                    skillEffects.Add(ProjectEffect(effect, actor, rate));
                continue;
            }
            if (effect is { Type: 366, Target: 1, Apply: 0, ApplyRate: 0, TimeType: 0, Time: > 0 }
                && effect.Values.Length >= 4 && effect.Values[3] == 1)
            {
                int effectType = effect.Values[1];
                int count = battle.Enemies.Count(enemy => enemy.ActiveEffects.Any(active => active.Type == effectType)
                    || targetEffects.Any(projected => projected.Effect.Type == effectType
                        && (projected.Lane is null || projected.Lane == enemy.Lane)));
                if (count > 0)
                    skillEffects.Add(ProjectEffect(effect, actor, effect.Values[0] * count));
                continue;
            }
            if ((effect.Type, effect.Target) is (371 or 372, 1) or (394, 1 or 48) or (374, 48)
                && effect is { Apply: 0, ApplyRate: 0, TimeType: 0, Time: > 0 }
                && effect.Values.Length >= 4 && effect.Values[3] == 1
                && (effect.Type != 374 || effect.Values[1] == 4 && effect.Values[2] > 0))
            {
                bool? receivesAffiliationBuff = AppliesToAttacker(playersAtSkill, actorAtSkill, skillEffects, effect, fraction, skillNoteStatus);
                if (!receivesAffiliationBuff.HasValue)
                    return Unavailable("按所属增益的目标尚未完整取得", out reason);
                if (!receivesAffiliationBuff.Value)
                    continue;
                int affiliation = effect.Type == 374 ? effect.Values[2] : effect.Values[1];
                bool?[] members = playersAtSkill.Select(ally => MatchesAffiliation(ally, affiliation)).ToArray();
                if (members.Any(member => !member.HasValue))
                    return Unavailable("按所属增益的队伍人数尚未取得", out reason);
                int rate = effect.Values[0] * members.Count(member => member == true);
                if (rate != 0)
                    skillEffects.Add(ProjectEffect(effect, actor, rate));
                continue;
            }
            if (effect is { Type: 441, Target: 2, Apply: 0, ApplyRate: 0, TimeType: 0, Time: > 0, Values.Length: >= 4 }
                && effect.Values[1] is >= 1 and <= 3 && effect.Values[2] > 0 && effect.Values[3] == 1)
            {
                bool?[] members = playersAtSkill.Select(ally =>
                    MatchesRace(ally, effect.Values[1]) | MatchesAffiliation(ally, effect.Values[2])).ToArray();
                if (members.Any(member => !member.HasValue))
                    return Unavailable("种族或所属承伤所需的队伍人数尚未完整取得", out reason);
                int rate = effect.Values[0] * members.Count(member => member == true);
                if (rate != 0)
                    targetEffects.Add((ProjectEffect(effect, actor, rate), target.Lane));
                continue;
            }
            if (effect is { Type: 422, Target: 2, Apply: 31, TimeType: 0, Time: > 0, Values.Length: >= 4 }
                && effect.ApplyRate >= fraction && effect.ApplyValues.Length > 0
                && (effect.Values[1], effect.Values[2], effect.Values[3]) == (0, 0, 1))
            {
                if (MeetsUnisonCount(effect.ApplyValues[0]) is not bool qualifies || CountUnisonMembers(false) is not int members)
                    return Unavailable("联击承伤所需的当前联击人数尚未取得", out reason);
                int rate = effect.Values[0] * members;
                if (qualifies && rate != 0)
                    targetEffects.Add((ProjectEffect(effect, actor, rate), target.Lane));
                continue;
            }
            if (effect is { Type: 373 or 385, Target: 1, TimeType: 0, Time: > 0 } && effect.Values.Length >= 4
                && effect.Values[3] == 1 && (effect.Apply == 0 && effect.ApplyRate == 0
                    || effect.Apply == 31 && effect.ApplyRate >= fraction && effect.ApplyValues.Length > 0))
            {
                if (CountUnisonMembers(false) is not int members)
                    return Unavailable("联击前置增益所需的当前联击人数尚未取得", out reason);
                if (members > 0 && (effect.Apply == 0 || members >= effect.ApplyValues[0]))
                    skillEffects.Add(ProjectEffect(effect, actor, effect.Values[0] * members));
                continue;
            }
            if (effect is { Type: 30012, Target: 1, Apply: 0, ApplyRate: 0, TimeType: 0, Time: > 0 }
                && effect.Values.Length >= 4 && effect.Values[3] == 1)
            {
                int markType = effect.Values[1];
                int markedEnemies = battle.Enemies.Count(enemy =>
                    EnemyAtSkill(enemy).ActiveEffects.Any(active => active.Type == markType)
                    || targetEffects.Any(projected => (projected.Lane is null || projected.Lane == enemy.Lane)
                        && projected.Effect.Type == markType));
                skillEffects.Add(ProjectEffect(effect, actor, effect.Values[0] * markedEnemies));
                continue;
            }
            if (effect is { Type: 30016, Target: 1, Apply: 44, TimeType: 0, Time: > 0 }
                && effect.ApplyRate >= fraction && effect.ApplyValues.Length > 0
                && effect.Values.Length >= 4 && effect.Values[3] == 1)
            {
                if (DistinctTeamAttributeCount(playersAtSkill, actor, skillEffects) >= effect.ApplyValues[0])
                {
                    int previous = skillEffects.FindIndex(active => active.Type == 30016);
                    if (previous >= 0)
                        skillEffects.RemoveAt(previous);
                    skillEffects.Add(ProjectEffect(effect, actor, effect.Values[0]));
                }
                continue;
            }
            if (effect is { Type: 30034, Target: 1, Apply: 0, ApplyRate: 0, TimeType: 0, Time: > 0 }
                && effect.Values.Length >= 4 && effect.Values[3] == 1)
            {
                int roles = playersAtSkill.Select(ally => ally.Unit.Role).Distinct().Count();
                skillEffects.Add(ProjectEffect(effect, actor, effect.Values[0] + roles * effect.Values[1]));
                continue;
            }
            if (effect.Type == 30017 && effect.Target == 1 && effect.Apply == 0 && effect.ApplyRate == 0
                && effect.TimeType == 0 && effect.Time > 0 && effect.Values.Length >= 4
                && effect.Values[2] >= 0 && effect.Values[3] == 1)
            {
                if (actor.Awakening?.Uses is not int awakenings)
                    return Unavailable("觉醒次数暴伤的固有状态尚未取得", out reason);
                int rate = AwakeningCriticalBonus(effect.Values, awakenings);
                if (rate != 0)
                    skillEffects.Add(ProjectEffect(effect, actor, rate));
                continue;
            }
            if (effect.Type == 30035 && effect.Target == 1 && effect.Apply == 0 && effect.ApplyRate == 0
                && effect.TimeType == 0 && effect.Time > 0 && effect.Values.Length >= 4 && effect.Values[3] == 1)
            {
                if (!ReferenceEquals(attackingTeamAtHit, battle.PlayerTeam) && stunBonus > 0)
                    return Unavailable("自身扣血后的队伍晕值尚待结算", out reason);
                int rate = effect.Values[0] + attackingStunAtSkill * effect.Values[1];
                skillEffects.Add(ProjectEffect(effect, actor, rate));
                continue;
            }
            bool racialRecipient = (effect.Type, effect.Target, effect.Apply) is (340 or 341, 3, 16)
                && effect.ApplyRate >= fraction && effect.ApplyValues.Length > 0;
            if (((effect.Type, effect.Target) is (320, 1 or 47) or (321, 47 or 50) or (340, 1 or 48) or (341, 48)
                    && effect.Apply == 0 && effect.ApplyRate == 0 || racialRecipient)
                && effect.TimeType == 0 && effect.Time > 0
                && effect.Values.Length >= 4 && effect.Values[1] >= 1 && effect.Values[1] <= (effect.Type is 340 or 341 ? 3 : 6)
                && effect.Values[2] == 0 && effect.Values[3] == 1
                && (effect.Type != 321 || effect.Values.ElementAtOrDefault(4) == 0))
            {
                bool? receivesAttack = AppliesToAttacker(playersAtSkill, actorAtSkill, skillEffects, effect, fraction, skillNoteStatus);
                if (!receivesAttack.HasValue)
                    return Unavailable("按属性或种族增攻的目标尚未完整取得", out reason);
                if (!receivesAttack.Value)
                    continue;
                int? count = effect.Type is 340 or 341 ? CountTeamRaceMask(playersAtSkill, 1 << (effect.Values[1] - 1))
                    : CountTeamAttributeOr(playersAtSkill, effect.Values[1], _ => false);
                if (!count.HasValue)
                    return Unavailable("按属性或种族增攻的队伍成员尚未完整取得", out reason);
                int rate = effect.Values[0] * count.Value;
                if (rate != 0)
                    skillEffects.Add(ProjectEffect(effect, actor, rate));
                continue;
            }
            if (effect is { Type: 30037, Target: 53, Apply: 0, ApplyRate: 0, TimeType: 0, Time: > 0 }
                && effect.Values.Length >= 4 && effect.Values[1] is >= 1 and <= 3 && effect.Values[3] == 1)
            {
                bool? receivesAttackKind = AppliesToAttacker(playersAtSkill, actorAtSkill, skillEffects, effect, fraction, skillNoteStatus);
                if (!receivesAttackKind.HasValue)
                    return Unavailable("按攻击种类增攻的目标尚未完整取得", out reason);
                if (receivesAttackKind.Value)
                {
                    int count = playersAtSkill.Count(ally => ClientFieldEffects.MatchesAttackKind(ally, effect.Values[1]));
                    skillEffects.Add(ProjectEffect(effect, actor, effect.Values[0] + count * effect.Values[2]));
                }
                continue;
            }
            if (effect is { Type: 30059, Target: 1, Apply: 0, ApplyRate: 0, TimeType: 0, Time: > 0 }
                && effect.Values.Length >= 5 && effect.Values[1] == 0 && effect.Values[2] >= 0
                && effect.Values[3] == 1 && effect.Values[4] == 0)
            {
                skillEffects.Add(ProjectEffect(effect, actor, Math.Clamp(effect.Values[0], 0, effect.Values[2])));
                continue;
            }
            if (effect is { Type: 30055 or 30059, Target: 1, Apply: 0, ApplyRate: 0, TimeType: 0, Time: > 0 }
                && effect.Values.Length >= 5 && effect.Values[2] >= 0 && effect.Values[3] == 1 && effect.Values[4] == 1)
            {
                if (effect.Type == 30055 && battle.PlayerTeam.MaxStun <= 0)
                    return Unavailable("失去晕值增攻的队伍最大晕值尚未取得", out reason);
                int count = effect.Type == 30055 ? battle.PlayerTeam.MaxStun - attackingStunAtSkill : initialRush;
                int rate = Math.Clamp(effect.Values[0] + effect.Values[1] * count, 0, effect.Values[2]);
                skillEffects.Add(ProjectEffect(effect, actor, rate));
                if (effect.Type == 30059 && hasAlternateRush)
                    bonusRushStunDamageRate += Math.Clamp(
                        effect.Values[0] + effect.Values[1] * maximumNormalRush, 0, effect.Values[2]) - rate;
                continue;
            }
            if (effect is { Type: 30055, Target: 47, Apply: 96, TimeType: 0, Time: > 0 }
                && effect.ApplyRate >= fraction && effect.ApplyValues.Length > 0
                && effect.Values.Length >= 5 && effect.Values[3] == 1 && effect.Values[4] == 2)
            {
                bool? receivesDelusion = AppliesToAttacker(playersAtSkill, actorAtSkill, skillEffects, effect, fraction, skillNoteStatus);
                if (!receivesDelusion.HasValue)
                    return Unavailable(actor.Delusion is null ? "妄想等级尚未取得" : "妄想增攻的目标属性尚未取得", out reason);
                if (!receivesDelusion.Value)
                    continue;
                // GetTeamAttackTypeCount uses the distinct Unit attack kinds.
                int attackKinds = playersAtSkill.Select(ally => ally.Unit.AttackKind).Distinct().Count();
                int rate = Math.Max(0, Math.Min(effect.Values[0] + effect.Values[1] * attackKinds, effect.Values[2]));
                skillEffects.Add(ProjectEffect(effect, actor, rate));
                continue;
            }
            if ((effect.Type, effect.Target) is (360, 1 or 3 or 50) or (30001, 1)
                && effect.Apply == 0 && effect.ApplyRate == 0 && effect.TimeType == 0 && effect.Time > 0
                && effect.Values.Length >= 4 && effect.Values[3] == 1)
            {
                bool? receivesRushBuff = AppliesToAttacker(playersAtSkill, actorAtSkill, skillEffects, effect, fraction, skillNoteStatus);
                if (!receivesRushBuff.HasValue)
                    return Unavailable("按 RUSH 增益的目标尚未取得", out reason);
                if (!receivesRushBuff.Value)
                    continue;

                // These rates are stored before the skill can add any RUSH from its own packets.
                int rate = ClientStatFormula.CalculateRushAttackRate(effect, initialRush);
                if (hasAlternateRush)
                {
                    int difference = ClientStatFormula.CalculateRushAttackRate(effect, maximumNormalRush) - rate;
                    if (effect.Type == 360)
                        bonusRushAttackRate += difference;
                    else
                        bonusRushCriticalDamageRate += difference;
                }
                skillEffects.Add(ProjectEffect(effect, actor, rate));
                continue;
            }
            if (effect is { Type: 381 or 382, Target: 1, Apply: 0, ApplyRate: 0, TimeType: 0, Time: > 0 }
                && effect.Values.Length >= 4 && effect.Values[3] == 1)
            {
                if (!ClientSkillSelection.TryGetPreviousOrMaskedUseCount(actor.SkillUseCounts, 0, equipmentSlot - 1, out int uses))
                    return Unavailable("前置增益所需的当前 EX 槽使用次数尚未取得", out reason);
                int rate = Math.Min(effect.Values[0] + Math.Max(0, uses) * effect.Values[1], effect.Values[2]);
                skillEffects.Add(ProjectEffect(effect, actor, rate));
                continue;
            }
            if (effect is { Type: 391, Target: 47 or 50 or 67, Apply: 0, ApplyRate: 0, TimeType: 0, Time: > 0 }
                && effect.Values.Length >= 5 && effect.Values[1] > 0 && effect.Values[3] == 1)
            {
                bool? receivesHpBuff = AppliesToAttacker(playersAtSkill, actorAtSkill, skillEffects, effect, fraction, skillNoteStatus);
                if (!receivesHpBuff.HasValue)
                    return Unavailable("HP 阶梯增攻的受益者条件尚未取得", out reason);
                if (!receivesHpBuff.Value)
                    continue;
                if (actor.MaxHp <= 0)
                    return Unavailable("HP 阶梯增攻所需的施法者最大 HP 尚未取得", out reason);
                int rate = (int)Math.Min(effect.Values[2], effect.Values[4] + actor.MaxHp / effect.Values[1] * effect.Values[0]);
                skillEffects.Add(ProjectEffect(effect, actor, rate));
                continue;
            }
            bool stepRush = effect is { Type: 380, Target: 48, Apply: 48 } && effect.ApplyRate >= fraction && effect.ApplyValues.Length > 0;
            bool stepUnison = effect is { Type: 380, Target: 50, Apply: 53 } && effect.ApplyRate >= fraction && effect.ApplyValues.Length >= 3;
            if (effect.Type == 380 && effect.Target is 1 or 3 or 34 or 35 or 47 or 48 or 50 or 53 or 56
                && (effect.Apply == 0 && effect.ApplyRate == 0 || stepRush || stepUnison)
                && effect.TimeType == 0 && effect.Time > 0 && effect.Values.Length >= 5 && effect.Values[1] > 0 && effect.Values[3] == 1)
            {
                // Targets 34 and 35 reach only allies to the caster's right.
                if (effect.Target is 34 or 35)
                    continue;
                if (stepRush)
                {
                    if (hasAlternateRush && effect.ApplyValues[0] == initialRush + 1)
                        return Unavailable("普攻额外 RUSH 可能改变阶梯增攻的发动", out reason);
                    if (initialRush < effect.ApplyValues[0])
                        continue;
                }
                if (stepUnison)
                {
                    if (MeetsFilteredUnison(effect.ApplyValues) is not bool qualifies)
                        return Unavailable("阶梯增攻所需的联击成员尚未完整取得", out reason);
                    if (!qualifies)
                        continue;
                }
                if (stepRush || stepUnison)
                {
                    effect.Apply = 0;
                    effect.ApplyRate = 0;
                }
                bool? appliesStep = AppliesToAttacker(playersAtSkill, actorAtSkill, skillEffects, effect, fraction, skillNoteStatus);
                if (!appliesStep.HasValue)
                    return Unavailable("阶梯增攻的目标条件尚未取得", out reason);
                if (appliesStep.Value)
                {
                    int rate = Math.Min(effect.Values[4] + stats.BaseAttack / effect.Values[1] * effect.Values[0], effect.Values[2]);
                    skillEffects.Add(ProjectEffect(effect, actor, rate));
                }
                continue;
            }
            if (effect.Type == 390 && effect.Target is 1 or 47 && effect.Apply == 0 && effect.ApplyRate == 0
                && effect.TimeType == 0 && effect.Time > 0 && effect.Values.Length >= 4 && effect.Values[1] == 1 && effect.Values[3] == 1)
            {
                bool? receivesRoleCt = AppliesToAttacker(playersAtSkill, actorAtSkill, skillEffects, effect, fraction, skillNoteStatus);
                if (!receivesRoleCt.HasValue)
                    return Unavailable("按角色类型缩短 CT 的目标尚未完整取得", out reason);
                if (!receivesRoleCt.Value)
                    continue;
                int? roles = CountDistinctRoles(playersAtSkill,
                    ally => ClientAttributeFormula.MatchesActorAttribute(ally, effect.Values[2], false));
                if (!roles.HasValue)
                    return Unavailable("按角色类型缩短 CT 的队伍属性尚未完整取得", out reason);
                int rate = effect.Values[0] * roles.Value;
                if (rate != 0)
                    skillEffects.Add(ProjectEffect(effect, actor, rate));
                continue;
            }
            bool adjacentMainSubAttribute = (effect.Target, effect.Apply) == (49, 57)
                && effect.ApplyValues.Length > 0 && effect.TargetValues.Length > 0;
            bool groupSubAttribute = (effect.Target, effect.Apply) == (52, 43)
                && effect.ApplyValues.Length >= 2 && effect.TargetValues.Length >= 2;
            bool leftPairSubAttribute = effect is { Target: 31, Apply: 0, ApplyRate: 0, TargetValues.Length: >= 2 }
                && effect.TargetValues[0] == 1;
            if (effect is { Type: 367, TimeType: 0, Time: > 0 }
                && (leftPairSubAttribute || effect.ApplyRate >= fraction && (adjacentMainSubAttribute || groupSubAttribute))
                && effect.Values.Length >= 4 && effect.Values[1] == 0 && effect.Values[3] == 3)
            {
                bool? qualifies = groupSubAttribute
                    ? HasTeamAffiliationCount(playersAtSkill, effect.ApplyValues[0], effect.ApplyValues[1]) : true;
                if (!qualifies.HasValue)
                    return Unavailable("亚属性所需的队伍所属人数尚未取得", out reason);
                if (!qualifies.Value)
                    continue;

                var projectedPlayers = new ActorSnapshot[playersAtSkill.Count];
                EffectSnapshot projected = ProjectEffect(effect, actor, 0);
                for (int allyIndex = 0; allyIndex < projectedPlayers.Length; allyIndex++)
                {
                    ActorSnapshot ally = playersAtSkill[allyIndex];
                    bool? receives = effect.Target switch
                    {
                        49 => ally.Lane != actor.Lane && Math.Abs(ally.Lane - actor.Lane) <= effect.TargetValues[0]
                            && ally.Unit.Attribute == effect.ApplyValues[0],
                        31 => MatchesLeftPairTarget(actor, ally, effect),
                        _ => MatchesAttributeMask(ally, effect.TargetValues[0]) & MatchesAffiliationMask(ally, effect.TargetValues[1])
                    };
                    if (!receives.HasValue)
                        return Unavailable("亚属性的属性与所属目标尚未完整取得", out reason);
                    projectedPlayers[allyIndex] = ally;
                    if (!receives.Value)
                        continue;

                    bool caster = ally.Lane == actor.Lane;
                    List<EffectSnapshot> active = caster ? skillEffects : new List<EffectSnapshot>(ally.ActiveEffects);
                    active.RemoveAll(existing => existing.Type == 367);
                    active.Add(projected);
                    ActorSnapshot changed = ProjectAttackActor(ally, active, ally.TenkeiState,
                        caster ? skillNoteStatus : ally.NoteStatus, new AttributeSnapshot { AdditionalAttribute = effect.Values[0] });
                    projectedPlayers[allyIndex] = changed;
                    if (caster)
                        actorAtSkill = changed;
                }
                playersAtSkill = projectedPlayers;
                continue;
            }
            if (effect.Type == 367 && effect.Target == 1 && effect.TimeType == 0 && effect.Time > 0
                && effect.Values.Length >= 4 && effect.Values[1] is >= 0 and <= 3
                && (effect.Values[3] == 3 || effect.Apply == 66 && (effect.Values[0], effect.Values[1], effect.Values[3]) == (4, 0, 2)))
            {
                bool? addsAttribute = AppliesToAttacker(playersAtSkill, actorAtSkill, skillEffects, effect, fraction, skillNoteStatus);
                if (!addsAttribute.HasValue)
                    return Unavailable("亚属性前置所需的队伍条件尚未取得", out reason);
                if (!addsAttribute.Value)
                    continue;

                int? subAttribute = ResolveSubAttribute(battle.Players, actor, effect.Values);
                if (!subAttribute.HasValue)
                    continue;

                EffectSnapshot projected = ProjectEffect(effect, actor, 0);
                projected.Values = (int[])effect.Values.Clone();
                projected.Values[0] = subAttribute.Value;
                skillEffects.RemoveAll(active => active.Type == 367);
                skillEffects.Add(projected);
                actorAtSkill = ProjectAttackActor(actor, skillEffects, actor.TenkeiState, skillNoteStatus,
                    new AttributeSnapshot { AdditionalAttribute = subAttribute.Value });
                playersAtSkill = playersAtSkill.Select(ally => ally.Lane == actor.Lane ? actorAtSkill : ally).ToArray();
                continue;
            }
            if (effect.Type == 368 && effect.Target is 1 or 47 && effect.Apply == 0 && effect.ApplyRate == 0
                && effect.TimeType == 0 && effect.Time > 0 && effect.Values.Length >= 4 && effect.Values[0] >= 0 && effect.Values[3] == 1)
            {
                bool? receivesDrain = AppliesToAttacker(playersAtSkill, actorAtSkill, skillEffects, effect, fraction, skillNoteStatus);
                bool? hasDrainRecipient = effect.Target == 1 ? true
                    : effect.TargetValues.Length < 2 ? null
                    : HasMatchingNotes(playersAtSkill, 1, ally => ClientAttributeFormula.MatchesActorAttribute(
                        ally, effect.TargetValues[0], effect.TargetValues[1] == 1));
                if (!hasDrainRecipient.HasValue || !receivesDrain.HasValue)
                    return Unavailable("吸能增益所需的队伍属性尚未完整取得", out reason);
                if (!hasDrainRecipient.Value)
                    continue;
                if (enemyExAtSkill < 0 && !TryProjectEnemyExAfterNormal(battle, target, fraction, normalCounterExGain, out enemyExAtSkill, out reason))
                    return null;
                // The first recipient drains EX; the native dispatcher reuses that rate for the rest.
                int debit = Math.Min(effect.Values[0], enemyExAtSkill);
                enemyExAtSkill -= debit;
                int rate = debit * effect.Values[1];
                if (rate != 0 && receivesDrain.Value)
                    skillEffects.Add(ProjectEffect(effect, actor, rate));
                continue;
            }
            if (effect is { Type: 445, Target: 21, Apply: 0, ApplyRate: 0, TimeType: 0, Time: > 0 }
                && effect.Values.Length > 0)
            {
                foreach (ActorSnapshot enemy in AdjacentEnemies(battle.Enemies, target.Lane))
                {
                    EffectSnapshot mark = ProjectEffect(effect, actor, 0);
                    int remainingNotes = EnemyNotesBeforeDamage(enemy);
                    mark.Type = remainingNotes >= effect.Values[0] ? 446 : 445;
                    targetEffects.Add((mark, enemy.Lane));
                }
                continue;
            }
            if (effect is { Type: 365 or 374 or 30009, Target: 1, Apply: 0, ApplyRate: 0, TimeType: 0, Time: > 0 }
                && effect.Values.Length >= 4 && effect.Values[3] == 1
                && (effect.Type != 374 || effect.Values[1] == 1))
            {
                int? count = effect.Type switch
                {
                    365 => CountTeamAttributeOr(playersAtSkill, effect.Values[1], ally => ClientFieldEffects.MatchesAttackKind(ally, effect.Values[2])),
                    374 => CountTeamAttributeOr(playersAtSkill, effect.Values[2], _ => false),
                    _ => CountTeamRaceMask(playersAtSkill, effect.Values[1])
                };
                if (!count.HasValue)
                    return Unavailable("EX 前置增益所需的队伍计数尚未完整取得", out reason);
                skillEffects.Add(ProjectEffect(effect, actor, effect.Values[0] * count.Value));
                continue;
            }
            if (effect is { Type: 30038, Target: 53 or 66, Apply: 0, ApplyRate: 0, TimeType: 0, Time: > 0 }
                && effect.Values.Length >= 4 && effect.Values[1] is >= 1 and <= 3 && effect.Values[3] == 1)
            {
                bool? receives = AppliesToAttacker(playersAtSkill, actorAtSkill, skillEffects, effect, fraction, skillNoteStatus);
                if (!receives.HasValue)
                    return Unavailable("攻击种类或所属的增攻目标尚未完整取得", out reason);
                if (receives.Value)
                {
                    bool?[] matches = playersAtSkill.Select(ally => ClientFieldEffects.MatchesAttackKind(ally, effect.Values[1])
                        | ally.Unit.Affiliations?.Contains(effect.Values[2])).ToArray();
                    if (matches.Any(match => !match.HasValue))
                        return Unavailable("攻击种类或所属增攻的队伍人数尚未完整取得", out reason);
                    int count = matches.Count(match => match == true);
                    if (count > 0)
                        skillEffects.Add(ProjectEffect(effect, actor, effect.Values[0] * count));
                }
                continue;
            }
            if (effect is { Type: 30041 or 30042, Target: 1, Apply: 0, ApplyRate: 0, TimeType: 0, Time: > 0 }
                && effect.Values.Length >= 4 && effect.Values[3] == 1)
            {
                int? count = CountTeamAttributeOr(playersAtSkill, effect.Values[1], ally => ClientFieldEffects.MatchesAttackKind(ally, effect.Values[2]));
                if (!count.HasValue)
                    return Unavailable("属性或攻击种类增益的队伍人数尚未取得", out reason);
                if (count.Value > 0)
                    skillEffects.Add(ProjectEffect(effect, actor, effect.Values[0] * count.Value));
                continue;
            }
            if (effect is { Type: 410, Target: 2 or 4, Apply: 0, ApplyRate: 0, TimeType: 0, Time: > 0 }
                && effect.Values.Length >= 4 && effect.Values[3] == 1
                && (effect.Values[1] == 1 && effect.Values[2] is >= 1 and <= 6
                    || effect.Values[1] == 2 && effect.Values[2] is >= 1 and <= 3))
            {
                int? count = effect.Values[1] == 1 ? CountTeamAttributeOr(playersAtSkill, effect.Values[2], _ => false)
                    : CountTeamRaceMask(playersAtSkill, 1 << (effect.Values[2] - 1));
                if (!count.HasValue)
                    return Unavailable("按属性或种族承伤的队伍人数尚未完整取得", out reason);
                if (count.Value > 0)
                    targetEffects.Add((ProjectEffect(effect, actor, effect.Values[0] * count.Value), effect.Target == 2 ? target.Lane : null));
                continue;
            }
            if (effect is { Type: 419, Target: 2 or 4, Apply: 0, ApplyRate: 0, TimeType: 0, Time: > 0 }
                && effect.Values.Length >= 4 && (effect.Values[1], effect.Values[2], effect.Values[3]) == (0, 0, 1))
            {
                int rate = effect.Values[0] * DistinctTeamAttributeCount(playersAtSkill, actor, skillEffects);
                targetEffects.Add((ProjectEffect(effect, actor, rate), effect.Target == 2 ? target.Lane : null));
                continue;
            }
            bool conditionalTeamCriticalBuff = effect is { Type: 30000, Target: 3, Apply: 27 or 31 or 48 }
                && effect.ApplyRate >= fraction && effect.ApplyValues.Length > 0;
            bool reincarnationBuff = (effect.Type, effect.Target) is (362, 50) or (420, 4)
                && effect.Apply == 86 && effect.ApplyRate >= fraction && effect.ApplyValues.Length > 0;
            bool chargedTeamDamageRate = effect is { Type: 420, Target: 4, Apply: 27 } && effect.ApplyRate >= fraction;
            if (((effect.Type, effect.Target) is (362, 1 or 3 or 50) or (364, 1 or 50) or (420, 2 or 4) or (421, 2 or 4) or (30000, 1 or 3)
                    && effect.Apply == 0 && (effect.ApplyRate == 0 || effect.Type == 362 && effect.ApplyRate >= fraction)
                    || conditionalTeamCriticalBuff || reincarnationBuff || chargedTeamDamageRate)
                && effect.TimeType == 0 && effect.Time > 0 && effect.Values.Length >= 4 && effect.Values[3] == 1)
            {
                if (chargedTeamDamageRate && (skillNoteStatus & 6) == 0)
                    continue;
                bool bonusCriticalOnly = false;
                if (conditionalTeamCriticalBuff)
                {
                    int threshold = effect.ApplyValues[0];
                    bool? qualifies = effect.Apply switch
                    {
                        27 => (skillNoteStatus & 6) != 0,
                        31 => MeetsUnisonCount(threshold),
                        _ => maximumNormalRush >= threshold
                    };
                    if (!qualifies.HasValue)
                        return Unavailable("联击暴伤所需的到达人数尚未取得", out reason);
                    if (!qualifies.Value)
                        continue;
                    bonusCriticalOnly = effect.Apply == 48 && initialRush < threshold;
                }
                if (reincarnationBuff)
                {
                    if (actor.Reincarnation is not { } reincarnation)
                        return Unavailable("转生等级尚未取得", out reason);
                    if (reincarnation.Level < effect.ApplyValues[0])
                        continue;
                }
                if (effect.Type is 362 or 364 && effect.Target == 50)
                {
                    bool? receives = AppliesToAttacker(playersAtSkill, actorAtSkill, skillEffects, effect, fraction, skillNoteStatus);
                    if (!receives.HasValue)
                        return Unavailable("属性或种族增攻的目标尚未取得", out reason);
                    if (!receives.Value)
                        continue;
                }
                int? count = CountTeamAttributeOr(playersAtSkill, effect.Values[1],
                    ally => effect.Type == 421 ? MatchesAffiliation(ally, effect.Values[2]) : MatchesRace(ally, effect.Values[2]));
                if (!count.HasValue)
                    return Unavailable("队伍属性或种族计数尚未完整取得", out reason);
                int rate = effect.Values[0] * count.Value;
                if (rate == 0)
                    continue;
                if (bonusCriticalOnly)
                {
                    bonusRushCriticalDamageRate += rate;
                    continue;
                }
                EffectSnapshot projected = ProjectEffect(effect, actor, rate);
                if (effect.Type is 362 or 364 or 30000)
                    skillEffects.Add(projected);
                else
                    targetEffects.Add((projected, effect.Target == 2 ? target.Lane : null));
                continue;
            }
            if (effect is { Type: 398, Target: 1, Apply: 0, ApplyRate: 0, TimeType: 0, Time: > 0, Values.Length: > 0 })
            {
                if ((battle.EnemyTeam.RaceMembers is { } members && members.Count != battle.Enemies.Count)
                    || SelectedStunWtAtSkill() is not int selectedStunWt)
                    return Unavailable("眩晕暴伤所需的敌方队员或恢复格尚未完整取得", out reason);
                // get_isStun reads the remaining stun CT, independently of the E8 flag.
                int count = battle.Enemies.Count(enemy => (enemy.Lane == target.Lane ? selectedStunWt : enemy.StunWt) != 0);
                if (count != 0)
                    skillEffects.Add(ProjectEffect(effect, actor, effect.Values[0] * count));
                continue;
            }
            if ((effect.Target == 1 || effect is { Type: 363, Target: 60, Apply: 0 })
                && effect.TimeType == 0 && effect.Time > 0 && effect.Values.Length >= 4 && effect.Values[3] == 1
                && (effect.Type switch
                {
                    363 => true,
                    370 => effect.Values[1] == 2 && effect.Values[2] is >= 1 and <= 3,
                    30013 => effect.Values[2] == 0,
                    _ => false
                })
                && (effect.Apply == 0 && effect.ApplyRate == 0
                    || effect.Apply == 48 && effect.ApplyRate >= fraction && effect.ApplyValues.Length > 0
                    || effect.Type == 30013 && effect.Apply == 23 && effect.ApplyRate >= fraction
                    || effect.Type == 30013 && effect.Apply == 66 && effect.ApplyRate >= fraction
                        && effect.ApplyValues.Length >= 2 && effect.ApplyValues[0] is 1 or 2 or 4))
            {
                if (effect.Target == 60)
                {
                    bool? receives = AppliesToAttacker(playersAtSkill, actorAtSkill, skillEffects, effect, fraction, skillNoteStatus);
                    if (!receives.HasValue)
                        return Unavailable("按属性或所属增攻的目标尚未完整取得", out reason);
                    if (!receives.Value)
                        continue;
                }
                if (effect.Apply == 23)
                {
                    if (MeetsOverHeal(false) is not bool overhealed)
                        return Unavailable("眩晕增伤所需的过量治疗状态尚未取得", out reason);
                    if (!overhealed)
                        continue;
                }
                if (effect.Apply == 66)
                {
                    bool? enoughAttackKind = HasTeamAttackKindCounts(playersAtSkill, effect.ApplyValues[0], effect.ApplyValues[1]);
                    if (!enoughAttackKind.HasValue)
                        return Unavailable("按攻击种类增伤的队伍人数尚未完整取得", out reason);
                    if (!enoughAttackKind.Value)
                        continue;
                }
                if (effect.Apply == 48 && initialRush < effect.ApplyValues[0])
                {
                    if (hasAlternateRush && effect.ApplyValues[0] == initialRush + 1)
                        return Unavailable($"普攻额外 RUSH 可能改变 {effect.Type} 的发动条件", out reason);
                    continue;
                }

                int value = effect.Values[0];
                if (effect.Type is 363 or 370)
                {
                    int? count = effect.Type == 363
                        ? CountTeamAttributeOr(playersAtSkill, effect.Values[1],
                            ally => MatchesAffiliation(ally, effect.Values[2]))
                        : CountTeamRaceMask(playersAtSkill, 1 << (effect.Values[2] - 1));
                    if (!count.HasValue)
                        return Unavailable("前置增益所需的队伍人数尚未完整取得", out reason);
                    if (count.Value == 0)
                        continue;
                    value *= count.Value;
                    if (value == 0)
                        continue;
                }
                else if (effect.Values[1] != 0)
                {
                    int? selectedStunWt = normalCausesStun ? ProjectNormalStunWt(target, battle) : target.StunWt;
                    if (!selectedStunWt.HasValue)
                        return Unavailable("眩晕增伤所需的敌方恢复格尚未取得", out reason);
                    int stunnedEnemies = battle.Enemies.Count(enemy =>
                        (enemy.Lane == target.Lane ? selectedStunWt.Value : enemy.StunWt) > 0);
                    value += stunnedEnemies * effect.Values[1];
                }
                skillEffects.Add(ProjectEffect(effect, actor, value));
                continue;
            }
            if (effect.Apply == 94 && (effect.Type, effect.Target) is (755, 1) or (419, 4)
                && effect.ApplyValues.Length > 0)
            {
                if (movedNotes)
                    return Unavailable("队列移动后的联击主属性尚待核对", out reason);
                if (unisonMainAttributes < effect.ApplyValues[0])
                    continue;
                if (effect.ApplyRate < fraction || effect.Time <= 0 || effect.Values.Length < 4)
                    return Unavailable("联击主属性效果的原始参数尚未完整取得", out reason);
                if (effect.Type == 755 && effect.TimeType == 1)
                {
                    skillEffects.RemoveAll(active => active.Type == 755);
                    skillEffects.Add(ProjectEffect(effect, actor, effect.Values[0]));
                    skillNoteStatus = (skillNoteStatus & ~2) | 4;
                    continue;
                }
                if (effect.Type == 419 && effect.TimeType == 0 && effect.Values[1] == 0
                    && effect.Values[2] == 0 && effect.Values[3] == 1)
                {
                    int rate = effect.Values[0] * DistinctTeamAttributeCount(playersAtSkill, actor, skillEffects);
                    targetEffects.Add((ProjectEffect(effect, actor, rate), null));
                    continue;
                }
                return Unavailable("联击主属性效果的执行方式尚待核对", out reason);
            }
            if (effect is { Type: 335, Target: 25, Apply: 0, ApplyRate: 0 } && !movedNotes)
            {
                if ((skillNoteStatus & 6) == 0 && !battle.Players.Any(ally =>
                        !ally.IsDead && !ally.IsDefeated && ally.RemainingNotes > actor.RemainingNotes))
                    skillNoteStatus |= 2;
                continue;
            }
            if (effect.Type == 705 && effect.Target == 2 && effect.Apply == 0 && effect.ApplyRate == 0
                && effect.Values.Length >= 2 && effect.Values[0] == effect.Values[1] && effect.Values[0] >= 0)
            {
                // The selected Note moves immediately. A Note already on ACT is skipped.
                if (selectedRemainingNotes == 0)
                    continue;
                int movedTo = Math.Max(1, selectedRemainingNotes - effect.Values[0]);
                if (!TryApplyEnemyFlameWorldMove(selectedRemainingNotes, movedTo, out reason))
                    return null;
                selectedRemainingNotes = movedTo;
                continue;
            }
            if (effect is { Type: 6001, Target: 2 or 4, Apply: 0, Values.Length: >= 4 })
            {
                defendingTeamAtHit = new TeamSnapshot
                {
                    HasFlameWorld = false, Sumizome = ClientSkillContext.Deploy(battle, actor, effect.Values)
                };
                continue;
            }
            if (effect.Type == 6000 && effect.Target == 2 && effect.Apply == 0 && effect.ApplyRate == 0
                && effect.TimeType == 0 && effect.Time > 0 && effect.Values.Length >= 5)
            {
                // The native count uses the team's full NoteList, not just the current target list.
                if (battle.EnemyTeam.RaceMembers?.Count != battle.Enemies.Count)
                    return Unavailable("新焔界所需的敌方完整位置尚未取得", out reason);
                defendingTeamAtHit = new TeamSnapshot
                {
                    HasFlameWorld = true,
                    FlameWorld = ProjectEffect(effect, actor, 0),
                    FlameWorldInsideCount = battle.Enemies.Count(enemy => EnemyNotesBeforeDamage(enemy) >= effect.Values[0])
                };
                continue;
            }
            if (effect.Type is 301 or 404 && effect.Apply == 89 && effect.ApplyValues.Length > 0)
            {
                int? count = ClientFlameWorldFormula.GetInsideCount(defendingTeamAtHit ?? battle.EnemyTeam);
                if (!count.HasValue)
                    return Unavailable("EX 前置效果所需的焔界内人数尚未取得", out reason);
                if (count.Value < effect.ApplyValues[0])
                    continue;
                if ((effect.Type, effect.Target) is not ((301, 1) or (404, 4))
                    || effect.ApplyRate < fraction || effect.TimeType != 0 || effect.Time <= 0
                    || effect.Values.Length < 4 || effect.Values[1] != 0 || effect.Values[2] != 0 || effect.Values[3] != 1)
                    return Unavailable("EX 命中前的焔界人数效果参数尚待结算", out reason);
                EffectSnapshot projected = ProjectEffect(effect, actor, effect.Values[0]);
                if (effect.Type == 301)
                    skillEffects.Add(projected);
                else
                    targetEffects.Add((projected, null));
                continue;
            }
            if (effect is { Type: 417, Target: 2 or 4, Apply: 44 or 63, TimeType: 0, Time: > 0 }
                && effect.ApplyRate >= fraction && effect.ApplyValues.Length > 0)
            {
                int attributes = effect.Apply == 63 ? playersAtSkill.Select(ally => ally.Unit.Attribute).Distinct().Count()
                    : DistinctTeamAttributeCount(playersAtSkill, actor, skillEffects);
                if (attributes >= effect.ApplyValues[0])
                    targetEffects.Add((ProjectEffect(effect, actor, 0), effect.Target == 2 ? target.Lane : null));
                continue;
            }
            if (effect.Type == 417 && effect.Target == 4 && effect.Apply == 91)
            {
                int? count = ClientFlameWorldFormula.GetInsideCount(defendingTeamAtHit ?? battle.EnemyTeam);
                if (count == 0)
                    continue;
                if (!count.HasValue || (defendingTeamAtHit ?? battle.EnemyTeam).FlameWorld?.Values is not { Length: > 0 } values
                    || effect.ApplyRate < fraction || effect.TimeType != 0 || effect.Time <= 0)
                    return Unavailable("EX 命中前的焔界范围或强制弱点参数尚未取得", out reason);
                EffectSnapshot projected = ProjectEffect(effect, actor, 0);
                foreach (ActorSnapshot enemy in battle.Enemies)
                {
                    int remainingNotes = EnemyNotesBeforeDamage(enemy);
                    if (remainingNotes >= values[0])
                        targetEffects.Add((projected, enemy.Lane));
                }
                continue;
            }
            if (effect.Type == 30050 && effect.Target == 1 && effect.Apply == 0 && effect.ApplyRate == 0)
            {
                int? count = ClientFlameWorldFormula.GetInsideCount(defendingTeamAtHit ?? battle.EnemyTeam);
                if (!count.HasValue || effect.Values.Length == 0)
                    return Unavailable("焔界减耗所需的人数或参数尚未取得", out reason);
                if (count.Value > 0)
                    skillEffects.Add(ProjectEffect(effect, actor, effect.Values[0] * count.Value));
                continue;
            }
            if (effect is { Type: 30007, Target: 3, Apply: 66, TimeType: 0, Time: > 0 }
                && effect.ApplyRate >= fraction && effect.ApplyValues.Length >= 2
                && effect.Values.Length >= 4 && effect.Values[1] == 1 && effect.Values[3] == 1)
            {
                int attackMask = effect.ApplyValues[0];
                int minimum = effect.ApplyValues[1];
                if (Enumerable.Range(1, 3).Any(kind => (attackMask & (1 << (kind - 1))) != 0
                    && playersAtSkill.Count(ally => ClientFieldEffects.MatchesAttackKind(ally, kind)) < minimum))
                    continue;
                bool?[] matches = playersAtSkill.Select(ally => MatchesAttributeMask(ally, effect.Values[2])).ToArray();
                if (matches.Any(match => !match.HasValue))
                    return Unavailable("暴伤增益所需的队伍属性尚未取得", out reason);
                int rate = effect.Values[0] * matches.Count(match => match == true);
                if (rate != 0)
                    skillEffects.Add(ProjectEffect(effect, actor, rate));
                continue;
            }
            if (effect is { Type: 426, Target: 4, Apply: 0, ApplyRate: 0, TimeType: 0, Time: > 0, Values.Length: >= 4 }
                && (effect.Values[1], effect.Values[2], effect.Values[3]) == (1, 24, 1))
            {
                bool?[] matches = playersAtSkill.Select(ally => MatchesAttributeMask(ally, effect.Values[2])).ToArray();
                if (matches.Any(match => !match.HasValue))
                    return Unavailable("光暗承伤所需的队伍属性尚未完整取得", out reason);
                int teamCount = matches.Count(match => match == true);
                if (teamCount != 0)
                    targetEffects.Add((ProjectEffect(effect, actor, effect.Values[0] * teamCount), null));
                continue;
            }
            bool raceUnisonEffect = (effect.Type, effect.Target) is (426, 4) or (30007, 3)
                && effect.Apply == 53 && effect.ApplyRate >= fraction && effect.Values.ElementAtOrDefault(1) == 2
                && effect.ApplyValues.Length >= 3 && effect.ApplyValues[0] == 0 && effect.ApplyValues[1] is 1 or 2 or 4;
            bool unconditionalTeamRate = (effect.Type, effect.Target) is (426, 4) or (30007, 1)
                && effect.Apply == 0 && effect.ApplyRate == 0 && effect.Values.ElementAtOrDefault(1) is 2 or 3;
            if ((raceUnisonEffect || unconditionalTeamRate) && effect.TimeType == 0 && effect.Time > 0
                && effect.Values.Length >= 4 && effect.Values[2] is >= 1 and <= 7)
            {
                if (raceUnisonEffect)
                {
                    if (MeetsFilteredUnison(effect.ApplyValues) is not bool qualifies)
                        return Unavailable("前置效果所需的联击成员尚未完整取得", out reason);
                    if (!qualifies)
                        continue;
                }

                int mask = effect.Values[2];
                // 426 and 30007 share the native counter. Value2=2 selects races, 3 selects attack kinds.
                int? teamCount = effect.Values[1] == 2 ? CountTeamRaceMask(playersAtSkill, mask)
                    : playersAtSkill.Count(ally => ClientFieldEffects.MatchesAttackKindMask(ally, mask));
                if (!teamCount.HasValue)
                    return Unavailable("队伍种族增益所需的人数尚未完整取得", out reason);
                if (teamCount.Value == 0)
                    continue;
                EffectSnapshot projected = ProjectEffect(effect, actor, effect.Values[0] * teamCount.Value);
                if (effect.Type == 30007)
                    skillEffects.Add(projected);
                else
                    targetEffects.Add((projected, null));
                continue;
            }
            if (effect.Type == 375 && effect.TimeType == 0 && effect.Time > 0
                && effect.Values.Length >= 4 && effect.Values[0] > 0 && effect.Values[3] is 1 or 3
                && ((effect.Target, effect.Apply, effect.ApplyRate) is (1 or 68, 0, 0)
                    || effect.ApplyRate >= fraction && ((effect.Target, effect.Apply) switch
                    {
                        (1, 64) => effect.ApplyValues.Length > 0,
                        (1, 75) => effect.ApplyValues.Length >= 2 && effect.ApplyValues[0] == 1 && effect.ApplyValues[1] == 3,
                        (34, 61) => true,
                        _ => false
                    })))
            {
                if (effect.Target == 34)
                    continue; // A right-lane recipient cannot change the caster's current hit RUSH.
                if (effect.Apply == 75 && !LeftPairMatches(playersAtSkill, actor.Lane, same: true))
                    continue;
                if (effect.Apply == 64)
                {
                    if (exAtSkillStart < 0 && !TryProjectExAtSkillStart(battle, actor, fraction, out exAtSkillStart, out reason, rushAfterNormal))
                        return null;
                    if (exAtSkillStart < effect.ApplyValues[0])
                        continue;
                }
                skillEffects.RemoveAll(active => active.Type is 375 or 30008);
                skillEffects.Add(ProjectEffect(effect, actor, 0));
                continue;
            }
            if (effect.Type == 339 && effect.Target == 1 && effect.TimeType == 0 && effect.Time > 0
                && effect.Values.Length >= 4 && effect.Values[3] == 1
                && (effect.Apply == 0 && effect.ApplyRate == 0
                    || effect.ApplyRate >= fraction && (effect.Apply is 23 or 24 ||
                        effect.Apply is 48 or 63 && effect.ApplyValues.Length > 0
                        || effect.Apply == 37 && effect.ApplyValues.Length >= 2
                        || effect.Apply == 45 && effect.ApplyValues.Length >= 3
                        || effect.Apply == 52 && effect.ApplyValues.Length >= 3
                            && effect.ApplyValues[0] is >= 1 and <= 31 && effect.ApplyValues[1] == 0)))
            {
                int threshold = effect.ApplyValues.ElementAtOrDefault(0);
                if (effect.Apply is 23 or 24 && MeetsOverHeal(effect.Apply == 24) != true)
                {
                    if (attackingTeamAtHit.MaxHp <= 0) return Unavailable("EX 上升所需的过量治疗状态尚未取得", out reason);
                    continue;
                }
                if (effect.Apply == 48 && initialRush < threshold)
                {
                    // Only a later presence check can change this skill's damage when 339 is conditional.
                    if (hasAlternateRush && threshold == initialRush + 1 && !skillEffects.Any(active => active.Type == 339)
                        && overwrites.Any(overwrite => overwrite.Apply == 35 && overwrite.Values[3] > index + 1
                            && overwrite.ApplyValues.Contains(339)))
                        return Unavailable("普攻额外 RUSH 可能改变 EX 上升前置与覆盖条件", out reason);
                    continue;
                }
                if (effect.Apply is 37 or 45)
                {
                    bool? qualifies = effect.Apply == 37
                        ? AppliesToAttacker(playersAtSkill, actorAtSkill, skillEffects, effect, fraction, skillNoteStatus)
                        : HasMatchingNotes(playersAtSkill, effect.ApplyValues[2],
                            ally => MatchesRace(ally, effect.ApplyValues[0])
                                | ClientAttributeFormula.MatchesActorAttribute(ally, effect.ApplyValues[1], false));
                    if (!qualifies.HasValue)
                        return Unavailable("EX 上升所需的队伍种族或属性人数尚未取得", out reason);
                    if (!qualifies.Value)
                        continue;
                }
                if (effect.Apply == 52)
                {
                    int? roles = CountDistinctRoles(playersAtSkill, ally => MatchesAttributeMask(ally, effect.ApplyValues[0]));
                    if (!roles.HasValue)
                        return Unavailable("EX 上升所需的队伍角色类型尚未完整取得", out reason);
                    if (roles.Value < effect.ApplyValues[2])
                        continue;
                }
                if (effect.Apply == 63 && battle.Players.Select(ally => ally.Unit.Attribute).Distinct().Count() < threshold)
                    continue;
                skillEffects.Add(ProjectEffect(effect, actor, 0));
                continue;
            }
            if (effect is { Type: 300 or 302, Target: 1, Apply: 56, TimeType: 0, Time: > 0 }
                && effect.ApplyRate >= fraction && effect.ApplyValues.Length >= 2
                && effect.Values.Length >= 4 && (effect.Values[1], effect.Values[2], effect.Values[3]) == (0, 0, 1))
            {
                bool? qualifies = MeetsUnisonCount(effect.ApplyValues[0], effect.ApplyValues[1]);
                if (!qualifies.HasValue)
                    return Unavailable("联击增益所需的到达人数尚未取得", out reason);
                if (qualifies.Value)
                    skillEffects.Add(ProjectEffect(effect, actor, effect.Type == 300 ? effect.Values[0] : 0));
                continue;
            }
            if (effect is { Type: 300 or 301, Target: 63 or 300, Apply: 31, TimeType: 0, Time: > 0 }
                && effect.ApplyRate >= fraction && effect.ApplyValues.Length > 0
                && effect.Values.Length >= 4 && effect.Values[1] == 0 && effect.Values[2] == 0 && effect.Values[3] == 1)
            {
                bool? qualifies = MeetsUnisonCount(effect.ApplyValues[0]);
                if (!qualifies.HasValue)
                    return Unavailable("联击增益所需的到达人数尚未取得", out reason);
                if (qualifies.Value)
                    skillEffects.Add(ProjectEffect(effect, actor, effect.Values[0]));
                continue;
            }
            if (effect is { Type: 301 or 369, Target: 1, Apply: 23 or 24, TimeType: 0, Time: > 0 }
                && effect.ApplyRate >= fraction)
            {
                bool? qualifiesForOverHeal = MeetsOverHeal(effect.Apply == 24);
                if (!qualifiesForOverHeal.HasValue)
                    return Unavailable("过量治疗增益所需的队伍 HP 尚未取得", out reason);
                if (!qualifiesForOverHeal.Value)
                    continue;
                effect.Apply = 0;
                effect.ApplyRate = 0;
            }
            if (effect is { Type: 369, Target: 1, Apply: 0, ApplyRate: 0, TimeType: 0, Time: > 0 }
                && effect.Values.Length >= 4 && effect.Values[1] >= 0 && effect.Values[3] == 1)
            {
                if (attackingTeamAtHit.MaxHp <= 0)
                    return Unavailable("过量治疗消耗所需的队伍 HP 尚未取得", out reason);
                long excess = attackingTeamAtHit.Hp - attackingTeamAtHit.MaxHp;
                if (excess > 0 && battle.PlayerTeam.WeakHpState?.DamageBlocked != true)
                {
                    if (HasPlayerHpAbility(battle.Players))
                        return Unavailable("过量治疗消耗可能触发尚待结算的我方 HP 能力", out reason);
                    long debit = (long)((float)excess * (float)((double)effect.Values[1] / fraction));
                    SetProjectedAttackingHp(Math.Max(1L, attackingTeamAtHit.Hp - debit));
                }
                // 1294263 applies Value1 even when HealDrive allowed the effect at ordinary HP.
                skillEffects.Add(ProjectEffect(effect, actor, effect.Values[0]));
                continue;
            }
            if (effect is { Type: 413, Target: 2, Apply: 96, TimeType: 0, Time: > 0 }
                && prepared.Skip(index + 1).Take(primaryEffectCount - index - 1).All(candidate => candidate.Type is 101 or 705 or 707))
            {
                // Charm itself only moves the Note later. Its registration can still trigger a grant now.
                if (registeredDebuffs != null)
                {
                    if (actor.Delusion == null) return Unavailable("魅惑所需的妄想等级未取得", out reason);
                    if (actor.Delusion.Level >= effect.ApplyValues[0]) registeredDebuffs.Add(effect.Type);
                }
                continue;
            }

            if (effect is { Type: 705, Target: 47 or 48 or 50, Apply: 0, ApplyRate: 0 } && actor.RemainingNotes == 0)
                continue; // The ACT Notes cannot move and all other Notes remain outside this ACT group.

            if (effect is { Type: 443, Target: 2 or 4, Apply: 0, ApplyRate: 0, TimeType: 0, Time: > 0 }
                && index + 3 == primaryEffectCount
                && prepared[index + 1] is { Type: 108, Target: 2, Apply: 0, ApplyRate: 0 }
                && prepared[index + 2] is { Type: 705, Target: 50, Apply: 0, ApplyRate: 0 })
            {
                registeredDebuffs?.Add(effect.Type); // Sleep has no immediate multiplier, but it sends event 25.
                continue;
            }

            bool deferredStat = effect is { TimeType: 0, Time: > 0 }
                && (effect.Type is 302 or 338 or 339 or 402 or 30019 or 30053
                    || (effect.Type, effect.Target) is (330 or 376 or 433, 1) or (345, 2) or (400, 2 or 4)
                        or (403, 2 or 4 or 21 or 27)
                     || effect is { Type: 427, Target: 2, Apply: 0, ApplyRate: 0 });
            if ((deferredStat || effect is { Type: 338, Target: 30, TimeType: 5, Time: 1, Apply: 0, ApplyRate: 0 }
                    or { Type: 302, Target: 47, Apply: 0, ApplyRate: 0, TimeType: 1, Time: > 0 }
                    or { Type: 319, Target: 1, Apply: 0, ApplyRate: 0, TimeType: 4, Time: > 0 })
                && !prepared.Take(primaryEffectCount)
                    .Where((candidate, candidateIndex) => candidate.Type is 703 or 707 or 709
                        ? candidate.Values.ElementAtOrDefault(3) > index + 1 : candidateIndex > index)
                    .Any(candidate => candidate.Apply is 32 or 35 && candidate.ApplyValues.Contains(effect.Type)
                        || candidate.Apply == 42 && candidate.ApplyValues.ElementAtOrDefault(0) == effect.Type
                        || candidate.Target == 55 && candidate.TargetValues.ElementAtOrDefault(0) == effect.Type
                        || candidate.Type == 110 && candidate.Values.ElementAtOrDefault(1) == effect.Type
                        || effect is { Type: 402 or 433, Target: 1 } && candidate.Apply == 95))
            {
                if (registeredDebuffs != null && ClientSisterTriggers.IsEnemyDebuff(effect))
                {
                    if (effect.Apply == 0)
                        registeredDebuffs.Add(effect.Type);
                    else if (effect.Apply == 10 && effect.ApplyValues.Length > 0)
                    {
                        var recipients = effect.Target == 2 ? new[] { target } : battle.Enemies;
                        bool? applied = HasMatchingNotes(recipients.Where(e => !e.IsDead && !e.IsDefeated), 1,
                            e => ClientAttributeFormula.MatchesActorAttribute(e, effect.ApplyValues[0], false));
                        if (!applied.HasValue) return Unavailable("减益目标的属性尚未取得", out reason);
                        if (applied.Value) registeredDebuffs.Add(effect.Type);
                    }
                    else return Unavailable($"敌方减益条件 {effect.Apply} 尚未解析", out reason);
                }
                continue;
            }

            if (effect is { Type: 308, Target: 1, TimeType: 0, Time: > 0 }
                && (effect is { Apply: 0, ApplyRate: 0 }
                    || effect.Apply == 28 && effect.ApplyRate >= fraction && effect.ApplyValues.Length == 3
                    && (effect.ApplyValues[0], effect.ApplyValues[1], effect.ApplyValues[2]) == (3, 3, 0)
                    && index + 3 == primaryEffectCount
                    && prepared[index + 1] is { Type: 100, Target: 21, Apply: 0, ApplyRate: 0 }
                    && prepared[index + 2] is { Type: 202, Target: 21, Apply: 0, ApplyRate: 0 })
                && !prepared.Skip(index + 1).Take(primaryEffectCount - index - 1)
                    .Any(candidate => candidate is { Type: 105 or 106, Target: 1 }))
                continue; // An allied shield cannot change an admitted outgoing packet.

            if (effect is { Type: 30018, Target: 1, Apply: 70, TimeType: 0 or 5, Time: 1, Values.Length: >= 4 }
                && effect.ApplyRate >= fraction && (effect.Values[0], effect.Values[3]) == (1, 2)
                && index + 2 == primaryEffectCount
                && prepared[index + 1] is { Type: 100, Target: 4, Apply: 0, ApplyRate: 0 })
                continue; // The return-position marker is read after the current packet.

            if (effect is { Type: 30051, Target: 1, Apply: 0, ApplyRate: 0, TimeType: 5, Time: > 0 })
                continue; // _ActionCommand consumes the registration when a subsequent actor arrives.

            if (effect is { Type: 200 or 201 or 203, Target: 2 or 4 or 21 })
            {
                var recipients = battle.Enemies.Where(n => ClientEnemyMovement.Targets(effect, n, target.Lane));
                if (effect.Type == 203)
                {
                    foreach (var victim in recipients)
                    {
                        int before = EnemyNotesBeforeDamage(victim);
                        if (ClientEnemyMovement.Destination(battle, EnemyAtSkill(victim), before, target.Lane,
                            actorAtSkill, null, effect) is not int moved)
                            return Unavailable("强制位移的距离或免疫条件尚未确定", out reason);
                        if (moved == before) continue;
                        if (!TryApplyEnemyFlameWorldMove(before, moved, out reason)) return null;
                        if (victim.Lane == target.Lane) selectedRemainingNotes = moved;
                        else (movedEnemies ??= new())[victim.Lane] = moved;
                    }
                    continue;
                }
                if (recipients.All(victim =>
                    ClientEnemyMovement.Blocked(battle, EnemyAtSkill(victim), actorAtSkill, null, effect.Type) == true)) continue;
            }
            if (IsDamageNeutralPrefix(effect))
            {
                if (effect.Type == 302 && overwrites.Any(overwrite => overwrite.Apply is 32 or 35
                    && overwrite.Values[3] > index + 1 && overwrite.ApplyValues.Contains(302)))
                    return Unavailable("前置速度效果的施加状态会影响后续覆盖", out reason);
                movedNotes |= effect.Type == 705;
                continue;
            }
            if (effect is { Type: 300, Target: 1, Apply: 47 } && effect.ApplyRate >= fraction && effect.ApplyValues.Length >= 2)
            {
                if (!ClientSkillSelection.TryGetUseCountAtExecution(
                        actor.SkillUseCounts, effect.ApplyValues[0], equipmentSlot - 1, out int uses))
                    return Unavailable("增攻所需的 EX 使用次数尚未取得", out reason);
                if (uses < effect.ApplyValues[1])
                    continue;
                effect.Apply = 0;
                effect.ApplyRate = 0;
            }

            bool statBuff = effect.Type is 300 or 301 or 325 or 326 or 357 or 30010;
            bool bonusRushOnlyBuff = false;
            if (statBuff && effect.ApplyRate >= fraction && effect.ApplyValues.Length == 3
                && (effect.Apply is 24 or 31 or 48 or 64 or 94
                     || effect is { Type: 357, Target: 1, Apply: 42 } && effect.ApplyValues[2] == 1
                    || effect.Apply == 55 && effect.ApplyValues[0] == 0 && effect.ApplyValues[1] == 64))
            {
                int threshold = effect.ApplyValues[0];
                if (effect.Apply == 64 && exAtSkillStart < 0
                    && !TryProjectExAtSkillStart(battle, actor, fraction, out exAtSkillStart, out reason, rushAfterNormal))
                    return null;

                bool? qualifiesForStatBuff = effect.Apply switch
                {
                    24 => MeetsOverHeal(true),
                    31 => MeetsUnisonCount(threshold),
                    42 => CountEnemiesWithEffect(threshold) >= effect.ApplyValues[1],
                    48 => maximumNormalRush >= threshold,
                    55 => movedNotes ? null : activeUnison == true
                        ? HasTeamAffiliationCount(playersAtSkill.Where(ally => ally.RemainingNotes == actor.RemainingNotes),
                            7, effect.ApplyValues[2]) : activeUnison,
                    64 => exAtSkillStart >= threshold,
                    _ => movedNotes ? null : unisonMainAttributes >= threshold
                };
                if (!qualifiesForStatBuff.HasValue)
                    return Unavailable(effect.Apply == 24 ? "前置增益所需的过量治疗状态尚未取得"
                        : "前置增益所需的联击状态或成员条件尚未完整取得", out reason);
                if (!qualifiesForStatBuff.Value)
                    continue;
                bonusRushOnlyBuff = effect.Apply == 48 && initialRush < threshold;
                effect.Apply = 0;
                effect.ApplyRate = 0;
            }

            bool addType = effect.Type == 30011 && effect.Target == 1 && effect.Apply == 63;
            bool speedBuff = effect.Type == 302 && ((effect.Target, effect.Apply, effect.ApplyRate) is (1 or 47 or 68, 0, 0)
                || effect.Target == 1 && requiresStealth);
            if (!(addType || speedBuff || statBuff) || effect.TimeType != 0 || effect.Time <= 0
                || effect.Values.Length < 4 || effect.Values[1] != 0 || effect.Values[2] != 0
                || (!addType && effect.Values[3] != 1 && !(effect.Type == 301 && effect.Values[3] == 0)))
                return Unavailable($"EX 命中前存在待解析的技能效果 {effect.Type}（Target {effect.Target}，Apply {effect.Apply}）", out reason);

            bool? applies = AppliesToAttacker(playersAtSkill, actorAtSkill, skillEffects, effect, fraction, skillNoteStatus);
            if (!applies.HasValue)
                return Unavailable(effect.Apply == 96 && actor.Delusion is null
                    ? "妄想等级尚未取得"
                    : effect.Apply == 99 && holyBellAtSkill is null
                    ? "圣铃等级尚未取得"
                    : $"EX 前置效果的目标或施加条件尚未完整取得 {effect.Type}（Target {effect.Target}，Apply {effect.Apply}）", out reason);
            if (applies.Value)
            {
                int value = effect.Type switch
                {
                    325 or 326 or 30010 => effect.Values[0] * DistinctTeamAttributeCount(playersAtSkill, actor, skillEffects),
                    302 or 30011 => 0,
                    _ => effect.Values[0]
                };
                if (bonusRushOnlyBuff)
                {
                    switch (effect.Type)
                    {
                        case 300 or 325:
                            bonusRushAttackRate += value;
                            break;
                        case 301 or 326:
                            bonusRushCriticalRate += value;
                            break;
                        default:
                            bonusRushCriticalDamageRate += value;
                            break;
                    }
                }
                else
                    skillEffects.Add(ProjectEffect(effect, actor, value));
            }
        }
        ActorSnapshot ProjectActorHolyBell(ActorSnapshot source, HolyBellSnapshot bell)
        {
            ActorSnapshot copy = source.WithActiveEffects(source.ActiveEffects, source.AttributeState);
            copy.HolyBell = bell;
            return copy;
        }

        int CountEnemiesWithEffect(int type) => battle.Enemies.Count(enemy => EnemyHasEffect(enemy, type));

        bool EnemyHasEffect(ActorSnapshot enemy, int type)
            => EnemyAtSkill(enemy).ActiveEffects.Any(active => active.Type == type)
                || targetEffects.Any(projected => projected.Effect.Type == type
                    && (projected.Lane is null || projected.Lane == enemy.Lane));

        ActorSnapshot EnemyAtSkill(ActorSnapshot enemy)
            => buffReleaseTargets?.TryGetValue(enemy.Lane, out ActorSnapshot? released) == true ? released : enemy;

        int EnemyNotesBeforeDamage(ActorSnapshot enemy) => enemy.Lane == target.Lane ? selectedRemainingNotes
            : movedEnemies != null && movedEnemies.TryGetValue(enemy.Lane, out int position) ? position
            : enemy.Lane == counterBarrierSource?.Lane ? counterSourceNotes : enemy.RemainingNotes;

        bool TryApplyEnemyFlameWorldMove(int previous, int moved, out string issue)
        {
            issue = "";
            TeamSnapshot current = defendingTeamAtHit ?? battle.EnemyTeam;
            if (current.HasFlameWorld != true || current.FlameWorld is not { Values.Length: > 0 } world
                || (previous < world.Values[0]) == (moved < world.Values[0]))
                return true;
            if (current.FlameWorldInsideCount is not int count)
            {
                issue = "敌方位移后的焔界内人数尚未取得";
                return false;
            }
            defendingTeamAtHit ??= new TeamSnapshot { HasFlameWorld = true, FlameWorld = world };
            defendingTeamAtHit.FlameWorldInsideCount = count + (moved >= world.Values[0] ? 1 : -1);
            return true;
        }

        void SetProjectedAttackingHp(long hp)
        {
            attackingTeamAtHit = new TeamSnapshot
            {
                Hp = hp, MaxHp = attackingTeamAtHit.MaxHp, OverHealRate = attackingTeamAtHit.OverHealRate
            };
        }

        bool? MeetsEnemyHpUnder(int rate)
        {
            if (defeatAttack)
                return null;
            if (battle.EnemyTeam.MaxHp <= 0)
                return null;
            int threshold = NativeHpThreshold(battle.EnemyTeam.MaxHp, rate, fraction);
            long hp = battle.EnemyTeam.Hp;
            if (enemyHpIsFixed)
                return hp <= threshold;
            ClientDamageBranch? branch = forcedNormalCritical switch
            {
                true => normal.Critical,
                false => normal.NonCritical,
                null => null
            };
            if (hp - (branch?.Minimum ?? normalMinimum) <= threshold)
                return true;
            if (hp - (branch?.Maximum ?? normalMaximum) > threshold)
                return false;
            return null;
        }

        bool? MeetsOverHeal(bool full)
        {
            if (playersAtSkill.Any(ally => ally.ActiveEffects.Any(active => active.Type == 739)))
                return true;
            if (attackingTeamAtHit.MaxHp <= 0)
                return null;
            if (!full)
                return attackingTeamAtHit.Hp > attackingTeamAtHit.MaxHp;
            float maximum = attackingTeamAtHit.MaxHp;
            float cap = maximum + maximum * (float)((double)attackingTeamAtHit.OverHealRate / fraction);
            return attackingTeamAtHit.Hp == (int)cap;
        }

        int? CountUnisonMembers(bool livingOnly)
        {
            bool? isUnison = start == ClientActionStart.CommandBeforeNormal ? arrivalUnison : activeUnison;
            if (isUnison is null || isUnison == true && movedNotes)
                return null;
            return isUnison.Value ? playersAtSkill.Count(ally => ally.RemainingNotes == 0
                && (!livingOnly || !ally.IsDead && !ally.IsDefeated)) : 0;
        }

        bool? MeetsFilteredUnison(int[] values)
        {
            if (movedNotes || activeUnison is null)
                return null;
            if (!activeUnison.Value)
                return false;

            return HasMatchingNotes(playersAtSkill.Where(ally => ally.RemainingNotes == actor.RemainingNotes), values[2],
                ally => MatchesAttributeOrRaceMask(ally, values[0], values[1]));
        }

        bool? MeetsUnisonCount(int countThreshold, int? alternativeExactCount = null)
        {
            if (CountUnisonMembers(true) is not int count)
                return null;
            return count > 0 && (alternativeExactCount is int alternative
                ? count == countThreshold || count == alternative
                : count >= countThreshold);
        }

        int? ReadForcedStunWt(ActorSnapshot enemy)
            => forcedStunByLane?.TryGetValue(enemy.Lane, out int projected) == true ? projected : null;

        int? SelectedStunWtAtSkill()
            => ReadForcedStunWt(target) ?? (normalCausesStun ? ProjectNormalStunWt(target, battle) : target.StunWt);

        if (damageEffect is null)
        {
            if (selfHpOnly && selfHpDamage.HasValue)
                return CreateSupportPrediction(skill, normal, projectNormal, selfHpDamage);
            return Unavailable("当前 EX 缺少已验证的伤害段", out reason);
        }
        string? enhancementName = null;
        if (enhancement != null)
        {
            if (!TryAttackEnhancementPrefix(prepared, damageEffectIndex, playersAtSkill, actor, skillEffects,
                    maximumNormalRush, fraction, out int? prefix))
                return Unavailable("EX 增攻的受效对象尚未取得，无法判定 Sister 强化", out reason);
            if (prefix.HasValue)
            {
                if (ClientSisterTriggers.CanActivateBeforeEx(enhancement, projectNormal) == null &&
                    assumedReadiness?.ContainsKey(enhancement) != true)
                {
                    if (!ClientSisterTriggers.TryGetNormalFillProbability(enhancement, false, out double probability, out reason))
                        return null;
                    return PredictWithGaugeBranch(enhancement, probability, out reason);
                }
                // A normal critical registers its grant before 723. A first critical on
                // an EX packet registers it later and must keep the original amount.
                if (conditionalCriticalSister != null && normalCriticalProbability is > 0 and < 1)
                    return PredictWithNormalCritical(out reason);
                var boost = enhancement.Unit.SisterActiveSkills.First(ClientSisterTriggers.IsAttackEnhancement).Effects[0];
                for (int i = 0; i < prefix.Value; i++)
                {
                    if (!skillEffects[i].CanEnhanceAttack().HasValue)
                        return Unavailable($"增攻缺少第 4 个参数，无法判定 Sister {ClientSisterTriggers.SisterName(enhancement)} 强化", out reason);
                    skillEffects[i] = skillEffects[i].EnhanceAttack(boost, fraction);
                }
                enhancementName = ClientSisterTriggers.SisterName(enhancement);
                if (activatedSister != null)
                    enhancementName = ClientSisterTriggers.SisterName(activatedSister) + "、" + enhancementName;
            }
        }
        int damageEffectType = damageEffect.Type;
        bool defeatSingleDamage = defeatAttack && damageEffectType is 100 or 123;
        bool defeatMultiDamage = defeatAttack && damageEffectType == 101;
        bool defeatAreaMulti = defeatMultiDamage && damageEffect.Target is 4 or 21;
        if (defeatAttack && !defeatSingleDamage && !defeatMultiDamage)
            return Unavailable($"击破模式的伤害效果 {damageEffectType} 尚待结算", out reason);
        if (defeatMultiDamage && damageEffect.Target != 2 && !defeatAreaMulti)
            return Unavailable("击破模式 101 的多目标命中顺序尚待结算", out reason);
        if (defeatAreaMulti && barrierAtSkill.HasValue)
            return Unavailable("击破模式范围 101 的共享屏障顺序尚待结算", out reason);
        if (defeatAttack && targets.Any(enemy => enemy.NoteBattleMode != 5
            || enemy.Hp <= 0 && (!boundDefeatedTarget || enemy.Lane != target.Lane)))
            return Unavailable("击破模式的其他受效目标个人 HP 尚未取得", out reason);
        bool ignoresOrdinaryBarrier = damageEffectType is 105 or 106;
        if (barrierAtSkill is { Type: 395 or 2016 } && damageEffectType is not (100 or 101 or 123))
            return Unavailable($"伤害效果 {damageEffectType} 的反击屏障提交顺序尚待结算", out reason);
        if (barrierAtSkill.HasValue && !ignoresOrdinaryBarrier
            && damageEffectType is not (100 or 101 or 102 or 103 or 104 or 109 or 112 or 115 or 117 or 118 or 123))
            return Unavailable($"伤害效果 {damageEffectType} 的屏障提交顺序尚待结算", out reason);
        int hitCount = damageEffectType is 110 or 111 or 115 or 116 ? 1 : skillHits.HitCount;
        int skillRushStep = skillEffects.FirstOrDefault(effect => effect.Type == 375)?.Values[0] ?? 1;
        // Count registrations, not targets. One area grant can reach many enemies.
        string? debuffSisterName = null;
        if (debuffSisters != null)
        {
            registeredDebuffs!.AddRange(targetEffects.Skip(firstSkillGrant).Select(g => g.Effect)
                .Where(e => ClientSisterTriggers.IsDebuffType(e.Type)).Distinct().Select(e => e.Type));
            // On success CheckSkillApply sets the dispatch flag before Execute. The target-side
            // event runs before ApplySkillDamage consumes an HP barrier and before the next effect.
            // Each 4xx sends 25 then 26. A 5xx sends 16 then 26, never 25.
            int combined = registeredDebuffs.Count + statusRegistrations;
            foreach (var sister in debuffSisters)
            {
                var active = sister.Unit.SisterActiveSkills.First(s => s.Trigger?.Type is 25 or 26);
                if (active.Trigger!.Type == 26)
                {
                    if (combined == 0) continue;
                    combined--;
                }
                else
                {
                    int filter = active.Trigger.Values.ElementAtOrDefault(0);
                    int registration = registeredDebuffs.FindIndex(t => filter == 0 || filter == t);
                    if (registration < 0) continue;
                    registeredDebuffs.RemoveAt(registration);
                }
                if (ClientSisterTriggers.CanActivateBeforeEx(sister, projectNormal) == null &&
                    assumedReadiness?.ContainsKey(sister) != true)
                {
                    if (!ClientSisterTriggers.TryGetNormalFillProbability(sister, false, out double probability, out reason))
                        return null;
                    return PredictWithGaugeBranch(sister, probability, out reason);
                }
                foreach (var grant in active.Effects)
                {
                    if (grant.Type is 705 or 413 or 331) continue;
                    bool? receives = AppliesToAttacker(playersAtSkill, actorAtSkill, skillEffects, grant, fraction, skillNoteStatus);
                    if (!receives.HasValue)
                        return Unavailable($"Sister {ClientSisterTriggers.SisterName(sister)} 的受益属性尚未取得", out reason);
                    if (!receives.Value) continue;
                    int? amount = grant.Type == 362
                        ? grant.Values[0] * CountTeamAttributeOr(playersAtSkill, grant.Values[1], a => MatchesRace(a, grant.Values[2]))
                        : grant.Values[0];
                    if (amount == null) return Unavailable("减益响应所需的队伍属性或种族尚未取得", out reason);
                    if (amount == 0) continue;
                    var add = ProjectEffect(grant, actor, amount.Value);
                    add.SourceLane = null;
                    add.SourceUnitId = add.SourceSisterId = sister.Unit.Id;
                    skillEffects.Add(add);
                }
                string name = ClientSisterTriggers.SisterName(sister);
                debuffSisterName = debuffSisterName == null ? name : debuffSisterName + "、" + name;
            }
        }
        // In an action-only phase the normal either opens the entire EX or
        // the whole series stays locked. Critical rolls never change that boundary.
        bool fixedWeakTiming = weakSeriesGauge is { IsWarning: true, MinimumHpAfterBreak: 0 } &&
            ClientWeakGauge.OnlyActionDebits(weakSeriesGauge) && hpReduction == null;
        bool normalOpened = false;
        if (fixedWeakTiming && projectNormal)
        {
            if (!ClientWeakGauge.TryProjectNormal(weakSeriesGauge!, actor, 0, fraction, out var debit, out reason)) return null;
            normalOpened = debit.Broke;
        }

        // SetDamageNormal checks ordinary stun before Weak.CheckAction. A 405
        // from the break can therefore leave new Note flags for SetSkillEffect.
        // It scans the recipients after each effect, including an area 420
        // whose level check failed. ExecuteWholeMulti finishes before its scan.
        bool resolvedBreakFlags = false;
        BattleSnapshot? justBroken = null;
        if (wholeMulti && damageEffect.Target == 4 &&
            (normalOpened || battle.EnemyTeam.WeakGauge is { IsBroken: true, BreakElapsedCt: 0 }) &&
            battle.Sisters.Any(s => s.Unit.SisterActiveSkills.Any(k => k.Trigger?.Type == 11)) &&
            prepared.Take(damageEffectIndex).All(e => e.Target is 1 or 3 or 50 || e is { Type: 420, Target: 4 }))
        {
            if (normalOpened)
            {
                justBroken = ProjectWeakBreak(battle, weakSeriesGauge!, out var issue);
                if (issue.Length != 0) return Unavailable(issue, out reason);
            }
            var atEntry = justBroken ?? battle;
            // A follower's normal has already scanned the selected Note.
            // Each other newly stunned recipient can still spend a ready gauge.
            int checks = 0;
            foreach (var note in atEntry.Enemies)
            {
                if (!note.IsStunned || note.StunWt <= 0 || note.IsDefeated || note.IsDead) continue;
                resolvedBreakFlags = true;
                if (!normalTriggersEnemyStun || note.Lane != target.Lane) checks++;
            }
            if (checks > 0 && prepared.Take(damageEffectIndex).Any(e => e.Target == 4))
            {
                foreach (var sister in battle.Sisters)
                {
                    var listener = sister.Unit.SisterActiveSkills.FirstOrDefault(k => k.Trigger?.Type == 11);
                    if (listener == null || sister == stunSister) continue;
                    bool? ready = ReadyAtEx(sister);
                    if (ready == false) continue;
                    if (!ready.HasValue)
                    {
                        if (!ClientSisterTriggers.TryGetNormalFillProbability(sister, false, out var probability, out reason))
                            return null;
                        return PredictWithGaugeBranch(sister, probability, out reason);
                    }
                    if (ReadStunMark(listener) is { } mark)
                    {
                        if (ClientSisterTriggers.FirstStunnedLane(atEntry, _ => false) is not int lane)
                            return Unavailable("眩晕标记所需的受效目标顺序尚未取得", out reason);
                        targetEffects.Add((ProjectEffect(mark, battle.Players[0], mark.Values[0]), lane));
                    }
                    else
                    {
                        if (!ClientSisterTriggers.TryReadStunGrants(atEntry, actor, null, sister, listener,
                            out var stunGrants, out reason)) return null;
                        foreach (var grant in stunGrants)
                            if (grant.Target == 4) targetEffects.Add((grant, null));
                            else skillEffects.Add(grant);
                    }
                    if (--checks == 0) break;
                }
            }
        }
        ActorSnapshot skillActor = ProjectAttackActor(actorAtSkill, skillEffects, tenkeiAtEx, skillNoteStatus);
        SisterSnapshot? areaRushSister = null;
        IReadOnlyList<EffectSnapshot> areaRushBuffs = Array.Empty<EffectSnapshot>();
        int? areaRushEvent = null;
        bool knownWholeRushSeries = boundBeforeEx && defeatAreaMulti && damageEffect.Target == 4 && hitCount == 4 && skillRushStep == 1
            && barrierAtSkill is null && battle.EnemyTeam.WeakGauge is null && rushFromSister == 0
            && prepared.Length == 3 && prepared[0] is { Type: 340, Target: 1, Apply: 0, ApplyRate: 0 }
            && prepared[1] is { Type: 402, Target: 1, Apply: 0, ApplyRate: 0 }
            && prepared[2] is { Type: 101, Target: 4, Apply: 0, ApplyRate: 0 };
        if (knownWholeRushSeries)
        {
            int end = initialRush + hitCount;
            if (!ClientSisterTriggers.TryProjectRushBuffs(battle, skillActor, initialRush, end, end, out areaRushBuffs,
                    out areaRushSister, out areaRushEvent, out _, out string areaRushIssue, resolveKnownSingleEvent: true))
                return Unavailable(areaRushIssue, out reason);
            if (areaRushSister is not null && areaRushEvent.HasValue)
            {
                // The selected group's position also controls stun and RUSH dependencies before later groups.
                if (battle.SkillEnemyLaneOrder is not { } order
                    || !order.OrderBy(lane => lane).SequenceEqual(targets.Select(enemy => enemy.Lane).OrderBy(lane => lane)))
                    return Unavailable("击破模式全体 101 的原生受效顺序尚未完整取得", out reason);
                targets = order.Select(lane => targets.Single(enemy => enemy.Lane == lane)).ToArray();
            }
        }
        int selectedDefeatGroup = -1;
        int defeatAreaStun = 0;
        if (defeatAreaMulti)
        {
            selectedDefeatGroup = targets.TakeWhile(enemy => enemy.Lane != target.Lane).Count();
            if (selectedDefeatGroup == targets.Count)
                return Unavailable("击破模式范围 101 的选中目标尚未取得", out reason);

            bool selectedLast = selectedDefeatGroup == targets.Count - 1;
            // Every positive packet and every hit group's tail can apply 383.
            // Only the selected group's tail has the nominal stun value.
            int stunPerCheck = Math.Max(0, stunBonus);
            int extraSelectedTail = Math.Max(0, damageEffect.Values[2] + stunBonus) - stunPerCheck;
            int checks = (hitCount + 1) * targets.Count;
            int stunBeforeLastPacket = (checks - 2) * stunPerCheck + (selectedLast ? 0 : extraSelectedTail);
            if (!teamStunnedBeforeSkill && stunAfterNormal <= stunBeforeLastPacket)
                return Unavailable("击破模式范围 101 可能在后续伤害包前触发眩晕", out reason);
            defeatAreaStun = checks * stunPerCheck + extraSelectedTail;

            int rushBeforeLastPacket = maximumNormalRush + Math.Max(0, skillRushStep) * (hitCount - (selectedLast ? 1 : 0));
            if (rushBeforeLastPacket > beforeRush && battle.Players.Any(ally => ally.ActiveEffects.Any(active =>
                    active is { Type: 30058, Time: > 0 } && (active.Values.Length < 2
                        || active.Values[0] > 0 && active.Values[1] > 0
                            && (active.RushBaseCount > beforeRush || rushBeforeLastPacket - active.RushBaseCount >= active.Values[1])))))
                return Unavailable("击破模式范围 101 的 RUSH 回能反应可能影响后续伤害", out reason);
        }
        int countShieldPackets = damageEffectType is 109 or 117 or 118 ? hitCount * targets.Count : hitCount;
        long countRemaining = !ignoresOrdinaryBarrier && barrierAtSkill is { IsCount: true } countShield
            ? countShield.Remaining.Keys.Single() : 0;
        bool countShieldBlocksAll = countRemaining > 0 && countRemaining >= countShieldPackets
            && (damageEffectType != 115 || damageEffect.Values.ElementAtOrDefault(1) is 2 or 3);
        int? counterSourceNotesAtUnshieldedHit = null;
        if (countRemaining > 0 && !countShieldBlocksAll && counterBarrierResponse.Move is int moveDuringEx && counterBarrierSource is { } barrierSource)
        {
            // 101 consumes one count at the end of a group. Its last blocked group moves the source
            // before the first unshielded packet can read its location or the Flame World count.
            int previous = EnemyNotesBeforeDamage(barrierSource);
            int moved = ClientHitOutcome.MoveCountBarrierSource(previous, moveDuringEx, countRemaining);
            if (!TryApplyEnemyFlameWorldMove(previous, moved, out reason))
                return null;
            counterSourceNotesAtUnshieldedHit = moved;
        }
        if (!countShieldBlocksAll && damageEffect.Target == 2 && !teamStunnedBeforeSkill && stunAfterNormal <= Math.Max(0, stunBonus) * (hitCount - 1))
            return Unavailable("技能多段中的晕眩分支尚待结算", out reason);
        if (stunBonus > 0 && !countShieldBlocksAll && !teamStunnedBeforeSkill && hitCount > 1 &&
            targets.Any(t => CleansesAtStun(t, stunAfterNormal, stunAfterNormal - stunBonus * (hitCount - 1), fraction)
                && (EnemyAtSkill(t).ActiveEffects.Any(CanCleanse) || targetEffects.Any(e => CanCleanse(e.Effect)))))
            return Unavailable("EX 段间解除减益会改变后续承伤", out reason);
        int exCriticalRate = stats.Critical(skillActor, effectTypeNames);
        bool conditionalRush = rushRule == RushRule.Critical && exCriticalRate > 0 && exCriticalRate < fraction;
        if (rushRule == RushRule.Never || rushRule == RushRule.Critical && exCriticalRate <= 0) skillRushStep = 0;
        bool exCanCritical = damageEffectType is not (103 or 104 or 105 or 106 or 115) && exCriticalRate + bonusRushCriticalRate > 0;
        if (!projectNormal && exCanCritical && CanCarryCriticalGrant(actor, skill, fraction, battle.SimulatedFirstCritical.HasValue)
            && !ClientSisterTriggers.TryProjectNormalCriticalBuffs(battle, exCriticalRate, out sisterBuffs, out conditionalCriticalSister, out reason))
            return null;
        bool? ReadyAtEx(SisterSnapshot sister) =>
            assumedReadiness?.TryGetValue(sister, out bool filled) == true ? filled :
                ClientSisterTriggers.CanActivateBeforeEx(sister, projectNormal);

        if (projectNormal && activatedSister == null && conditionalCriticalSister == null && exCanCritical &&
            CanCarryCriticalGrant(actor, skill, fraction, battle.SimulatedFirstCritical.HasValue) &&
            battle.Sisters.Any(s => s.Unit.SisterActiveSkills.Any(k => k.Trigger?.Type == 17)))
        {
            // Gauge earned by this normal cannot make the same normal critical trigger.
            // At EX entry the first critical packet can already use the grant.
            var next = battle.Sisters.FirstOrDefault(s => s.Unit.SisterActiveSkills.Any(k => k.Trigger?.Type == 17) &&
                ReadyAtEx(s) != false);
            if (next != null && ReadyAtEx(next) == null)
            {
                if (!ClientSisterTriggers.TryGetNormalFillProbability(next, false, out double probability, out reason))
                    return null;
                return PredictWithGaugeBranch(next, probability, out reason);
            }
            if (next != null)
            {
                if (!ClientSisterTriggers.TryCriticalGrants(battle, next, next.Unit.SisterActiveSkills.First(k => k.Trigger?.Type == 17),
                    out sisterBuffs, out reason)) return null;
                conditionalCriticalSister = next;
                normalCriticalProbability = 0;
            }
        }
        bool frostbiteApplied = checksFrostbite && statusHit == true && prepared.Take(damageEffectIndex)
            .Any(e => e.Type == 508 && (e.Apply == 1 || e.Apply == 23 && MeetsOverHeal(false) == true));
        resolveExHitReactions = resolveExHitReactions && targets.Any(t => t.ActiveEffects.Any(IsReaction) ||
            CrossesReflectionThreshold(t, battle.EnemyTeam.Stun, battle.EnemyTeam.Stun - stunAfterNormal, fraction));
        string hitOutcomeIssue = "";
        int reflectionsPerGroup = 0;
        if (resolveExHitReactions)
        {
            if (hasAlternateRush) return PredictWithRushRoll(out reason);
            if (barrierAtSkill != null || weakSeriesGauge != null || hpReduction != null)
                return Unavailable("敌方屏障、Weak 或 HP 减伤与吸收反伤的交叉尚待结算", out reason);
            if (targets.Any(t => t.ActiveEffects.Any(effect => effect is { Type: 306 or 916, Values.Length: 0 } or { Type: 307, Values.Length: < 2 })))
                return Unavailable("EX 吸收或反伤的原始数值尚未取得", out reason);
            if (conditionalCriticalSister != null && reflectedMultipliers != null)
                return Unavailable("首次暴击与过量治疗的反伤联动尚未确定", out reason);
            foreach (var t in targets)
            {
                reflectionsPerGroup += ClientHitOutcome.ReflectionCount(t.ActiveEffects);
                if (!t.ActiveEffects.Any(e => e.Type == 307) && CrossesReflectionThreshold(t, battle.EnemyTeam.Stun,
                        battle.EnemyTeam.Stun - stunAfterNormal, fraction)) reflectionsPerGroup++;
            }
            bool ordered = battle.SkillEnemyLaneOrder is { } sequence && sequence.Count == targets.Count &&
                sequence.Distinct().Count() == targets.Count && sequence.All(lane => targets.Any(t => t.Lane == lane));
            if (targets.Count > 1 && ordered)
                targets = battle.SkillEnemyLaneOrder!.Select(l => targets.Single(t => t.Lane == l)).ToArray();
            if (!ordered && targets.Count > 1 && reflectionsPerGroup > 0 &&
                (playerShield < hitCount * reflectionsPerGroup && playerShield % reflectionsPerGroup != 0 ||
                    conditionalCriticalSister != null))
                hitOutcomeIssue = "队列伤害可算，逐目标反伤需等实际受击顺序";
            if (targets.Any(t => t.ActiveEffects.Any(e => e.Type is 307 or 916)
                    || CrossesReflectionThreshold(t, battle.EnemyTeam.Stun, battle.EnemyTeam.Stun - stunAfterNormal, fraction)) &&
                (battle.PlayerTeam.Barrier is { Type: not (308 or 395 or 2016) } || battle.PlayerTeam.WeakHpState is not { DamageBlocked: false, MinimumHp: 0 }
                    || prepared.Take(damageEffectIndex).Any(e => e.Type is 308 or 318 or 354 or 395 or 2016)
                    || HasPlayerHpAbility(battle.Players)))
                return Unavailable("EX 反伤与我方受伤能力或屏障的交叉尚待结算", out reason);
            if (!teamStunnedBeforeSkill && targets.Any(t => CrossesReflectionThreshold(t, stunAfterNormal,
                Math.Max(0, stunBonus) * (hitCount - 1), fraction)))
                return Unavailable("EX 段间扣晕可能登记反伤 307，尚待结算", out reason);
        }
        if (conditionalRush && hitCount > 1 && (barrierAtSkill != null || hpReduction != null || weakSeriesGauge != null
            || resolveExHitReactions || conditionalCriticalSister != null || targets.Count > 1))
            return Unavailable("多段暴击限定 RUSH 与本次逐包反应的交叉尚待结算", out reason);
        if (barrierAtSkill.HasValue && conditionalCriticalSister is not null)
            return Unavailable("Sister 首次暴击和 EX 屏障的共同分支尚待结算", out reason);
        if (weakSeriesGauge != null && conditionalCriticalSister != null && hasAlternateRush)
            return PredictWithRushRoll(out reason);
        long? sisterHpCutLimit = conditionalCriticalSister is not null && hpReduction is { } pendingCut
            ? battle.EnemyTeam.Hp - pendingCut.Threshold : null;
        if (sisterHpCutLimit.HasValue)
        {
            if (sisterHpCutLimit <= normalMaximum)
                return Unavailable("Sister 首次暴击和敌方 HP 减伤的共同分支尚待结算", out reason);
            hpReduction = null;
        }
        if (forcedTailTarget != 0 && countRemaining <= countShieldPackets)
        {
            // The final count is removed before this suffix. HP-shield rolls can still leave a
            // possible stun, so only exclude it here when the count shield certainly remains.
            IEnumerable<ActorSnapshot> candidates = forcedTailTarget == 2 ? new[] { target } : battle.Enemies;
            ActorSnapshot[] canStun = candidates.Where(enemy => !enemy.IsDead && !enemy.IsDefeated
                && !enemy.ActiveEffects.Any(active => active.Type == 939)
                && (enemy.Lane == target.Lane ? SelectedStunWtAtSkill() : enemy.StunWt) is null or <= 0).ToArray();
            if (canStun.Length != 0)
            {
                forceStunAfterDamage = true;
                if (battle.Enemies.Any(enemy => enemy.Unit.EnemySkills.Any(ability => ability.Trigger is { Type: 25 } trigger
                    && !MovesSelfAfterStun(ability)
                    && CanTriggerUnverifiedEnemyAbility(battle, enemy, trigger,
                        Math.Min(3, canStun.Count(recipient => recipient.Lane != enemy.Lane))))))
                    return Unavailable("EX 后置强制眩晕可能触发尚待结算的敌方被动", out reason);
            }
        }
        bool shieldPreventsSkillEvents = countShieldBlocksAll || defeatSingleDamage && barrierAtSkill is { OpenProbability: <= 0 };
        bool skillCanEmptyStunGauge = !shieldPreventsSkillEvents && !BlocksStun(skillActor, target)
            && (defeatAreaMulti ? !teamStunnedBeforeSkill && stunAfterNormal <= defeatAreaStun
                : CouldStunWithSkill(damageEffect, teamStunnedBeforeSkill, stunAfterNormal, stunBonus, hitCount, targets.Count));
        // 4386B4 dispatches Type36 on the gauge transition. 405 sets the Note's E8 flag instead,
        // which the ordinary Type11 check can observe even when the team gauge is still positive.
        bool immediateEnemyStunPossible = normalCausesStun && !gaugeBreakResolved || stunGaugeEmptyAfterDamage || skillCanEmptyStunGauge;
        bool enemyStunPossible = !resolvedBreakFlags && (unresolvedNormalStun || targets.Any(enemy => enemy.IsStunned))
            || forcedStunByLane is not null || forceStunAfterDamage || stunGaugeEmptyAfterDamage || skillCanEmptyStunGauge
            || forcedTailTarget == 40 && battle.Enemies.Any(enemy => !enemy.IsDead && !enemy.IsDefeated && enemy.IsStunned);
        (int Start, int End)? exRush = !shieldPreventsSkillEvents && CanBoundDirectExRush(battle, damageEffect)
            ? (initialRush, maximumNormalRush + hitCount * Math.Max(0, skillRushStep)) : null;
        List<SisterSnapshot>? spentDuringEx = immediateRushActivation.Sister is { } spentAtStart ? new() { spentAtStart } : null;
        var rushActor = skillActor;
        ClientRushSisterActivation? afterRushActivation = null;
        int? resolvedExRushEvent = null;
        ActorSnapshot? actorAfterAreaRush = null;
        bool firstRecipientRush = !defeatAttack && damageEffectType is 100 or 112 or 120 or 123 && hitCount == 1 &&
            targets.Count > 1 && hpReduction == null && conditionalCriticalSister == null;
        int? firstSkillEnemyLane = damageEffectType == 100 && damageEffect.Target is 20 or 27 or 28 or 45
            ? targets[0].Lane : battle.FirstSkillEnemyLane;
        if (battle.SkillEnemyLaneOrder is { Count: > 0 } boundOrder && boundOrder.Count == targets.Count &&
            boundOrder.All(l => targets.Any(t => t.Lane == l)))
            firstSkillEnemyLane = boundOrder[0];
        // For a single selected recipient all segments advance the same event stream.
        // A threshold is evaluated after the crossing packet, including a multi-point jump.
        if (areaRushSister is { } wholeSister && areaRushEvent.HasValue)
            RecordRushSister(wholeSister, areaRushBuffs, areaRushEvent.Value, duringArea: true);
        else if ((start is ClientActionStart.CommandBeforeNormal or ClientActionStart.BeforeEx)
            && (damageEffectType == 101 && (damageEffect.Target == 2 || wholeMulti)
                || damageEffectType is 100 or 102 or 123 && damageEffect.Target == 2 || firstRecipientRush)
            && skillRushStep > 0
            && barrierAtSkill is null && (weakSeriesGauge != null || ClientWeakGauge.IsBetweenWarnings(battle.EnemyTeam))
            && !normalWasShielded
            && (conditionalCriticalSister == null || damageEffect.Target == 2 || wholeMulti || battle.SimulatedFirstCritical.HasValue)
            && exRush is { } bounds
            && (!hasAlternateRush || ClientSisterTriggers.CanTriggerRushGrant(battle, bounds.Start, bounds.End)))
        {
            // Use the resolved EX count and step. Each roll can cross on a different segment,
            // including the last one where only subsequent actors benefit.
            if (hasAlternateRush) return PredictWithRushRoll(out reason);
            int startRush = bounds.Start;
            while (startRush < bounds.End)
            {
                int endRush = ClientSisterTriggers.NextRushEvent(battle, startRush, bounds.End);
                bool projected = ClientSisterTriggers.TryProjectRushBuffs(battle, skillActor, startRush, endRush, endRush,
                    out IReadOnlyList<EffectSnapshot> projectedRushBuffs, out SisterSnapshot? projectedRushSister,
                    out int? knownRushEvent, out var uncertainRushSister, out string rushIssue, resolveKnownSingleEvent: true,
                    afterNormalGaugeGain: projectNormal, spentOnNormalRush: rushSister, assumedReadiness: assumedReadiness,
                    spentDuringEx: spentDuringEx);
                if (!projected)
                    return Unavailable(rushIssue, out reason);
                if (uncertainRushSister.Sister is { } possibleRushSister)
                    return PredictWithGaugeBranch(possibleRushSister, uncertainRushSister.Probability, out reason);
                startRush = endRush;
                if (knownRushEvent.HasValue) resolvedExRushEvent = knownRushEvent;
                if (projectedRushSister is not null && knownRushEvent.HasValue)
                {
                    if (firstRecipientRush && projectedRushBuffs.Count != 0 && !targets.Any(t => t.Lane == firstSkillEnemyLane))
                    {
                        // With no bound first Note, compare whole legal totals. Adding each
                        // target's individual maximum would give the buff to the first one too.
                        var totals = new List<ClientDamagePrediction>();
                        ClientActionPrediction? branch = null;
                        foreach (var first in targets)
                        {
                            var ordered = battle.Fork();
                            ordered.FirstSkillEnemyLane = first.Lane;
                            branch = PredictExCore(ordered, actor, target, slot, effectTypeNames, out reason, start,
                                lockedNormalDamage, assumedReadiness, assumedBuffReleases, forcedNormalCritical, statusHit);
                            if (branch == null) return null;
                            if (branch.ConditionalTotals.Count > 0) totals.AddRange(branch.ConditionalTotals);
                            else totals.Add(branch.SkillTotal);
                        }
                        branch!.ConditionalTotals = totals;
                        branch.ConditionSummary = $"首个目标命中后 · {ClientSisterTriggers.SisterName(projectedRushSister)} 增幅其余目标";
                        return branch;
                    }
                    RecordRushSister(projectedRushSister, projectedRushBuffs, knownRushEvent.Value, duringArea: false);
                }
            }
        }

        void RecordRushSister(SisterSnapshot sister, IReadOnlyList<EffectSnapshot> buffs, int threshold, bool duringArea)
        {
            (spentDuringEx ??= new()).Add(sister);
            resolvedExRushEvent = threshold;
            // The crossing packet is already calculated when AddRushCount applies the Sister effect.
            if (buffs.Count > 0)
                rushActor = rushActor.WithActiveEffects(rushActor.ActiveEffects.Concat(buffs).ToArray(), rushActor.AttributeState);
            int attack = stats.Attack(rushActor, effectTypeNames);
            float criticalMultiplier = ClientStatFormula.CalculateCriticalMultiplier(rushActor, effectTypeNames, 0, initialRush, fraction);
            if (duringArea || firstRecipientRush && buffs.Count > 0)
                actorAfterAreaRush = rushActor;
            int? withCritical = conditionalCriticalSister == null ? null :
                stats.Attack(rushActor, effectTypeNames, sisterBuffs.Sum(b => b.SkillEffectValue));
            var activation = new ClientRushSisterActivation(ClientSisterTriggers.SisterName(sister),
                (threshold - initialRush + skillRushStep - 1) / skillRushStep, attack, criticalMultiplier,
                duringArea ? target.Lane : firstRecipientRush ? firstSkillEnemyLane : null,
                duringArea ? targets.Skip(selectedDefeatGroup + 1).Select(enemy => enemy.Lane).ToArray() :
                firstRecipientRush ? targets.Where(e => e.Lane != firstSkillEnemyLane).Select(e => e.Lane).ToArray() : null, withCritical);
            afterRushActivation = afterRushActivation is { } first
                ? new ClientRushSisterActivation(first, activation) : activation;
        }

        // The packet which empties the gauge uses the old ATK. A ready type-36 Sister
        // changes only the remaining recipients of a single-pass area attack.
        ActorSnapshot? boostedOnBreak = null;
        Dictionary<int, ClientDamagePrediction>? laterHits = null;
        string condition = "";
        if (skillCanEmptyStunGauge && stunSister == null && !normalCausesStun && !defeatAttack &&
            damageEffectType is 100 or 112 or 120 or 123 && targets.Count > 1 && hitCount == 1 && stunAfterNormal > 0 &&
            stunBonus == 0 && damageEffect.Values.Length >= 3 && damageEffect.Values[2] > 0 &&
            barrierAtSkill == null && hpReduction == null && weakSeriesGauge == null && conditionalCriticalSister == null &&
            !hasAlternateRush && !resolveExHitReactions &&
            ClientSisterTriggers.ProjectGaugeBreakBuffs(battle, skillActor, out var grants, projectNormal) is { } triggered)
        {
            immediateEnemyStunPossible = false;
            if (grants.Count > 0)
            {
                var afterFirst = actorAfterAreaRush ?? skillActor;
                boostedOnBreak = afterFirst.WithActiveEffects(afterFirst.ActiveEffects.Concat(grants).ToArray(), afterFirst.AttributeState);
                laterHits = new Dictionary<int, ClientDamagePrediction>(targets.Count);
                condition = $"主目标结算后 · {ClientSisterTriggers.SisterName(triggered)} 增幅余下目标";
            }
        }

        // With no intermediate stun bonus the final debit on a single target
        // can only affect subsequent actions.
        if (skillCanEmptyStunGauge && !normalCausesStun && stunBonus == 0 &&
            (forcedStunByLane == null || damageEffect is { Type: 100, Target: 2 }) &&
            (targets.Count == 1 && damageEffectType is 100 or 101 or 102 or 108 or 119 or 120 or 122 or 123 || wholeMulti && damageEffectType == 101) &&
            battle.Sisters.SelectMany(s => s.Unit.SisterActiveSkills).Where(k => k.Trigger?.Type == 36)
                .All(ClientSisterTriggers.IsGaugeBreakAttackGrant))
            immediateEnemyStunPossible = false;
        // Type 11 checks the new stun after the damage series. Its grants affect the
        // following member. Type 36 is dispatched on the gauge transition itself.
        if (stunSister == null && !normalTriggersEnemyStun && skillCanEmptyStunGauge && stunBonus == 0 &&
            damageEffectType is 100 or 101 or 102 or 108 or 112 or 119 or 120 or 122 or 123 &&
            damageEffect.Target is 2 or 4 or 20 or 21 or 27 or 28 or 45 &&
            (resolvedBreakFlags || targets.All(t => !t.IsStunned)) && forcedStunByLane == null)
        {
            // Type 11 is sent once at the end of the group. A second ready Sister
            // on that event must neither fire nor suppress the whole prediction.
            stunSister = FindReadyStunMark(battle)?.Sister;
            if (battle.Sisters.SelectMany(s => s.Unit.SisterActiveSkills).Where(k => k.Trigger?.Type == 11)
                .All(ClientSisterTriggers.IsStunStatGrant))
                enemyStunPossible = false;
        }
        // The second ready critical grant can trigger on the next recipient of
        // the same 101 group. Ready gauges are consumed in the client's slot order.
        int? secondCriticalAttack = null;
        SisterSnapshot? secondCriticalSister = null;
        if (exCanCritical && wholeMulti && battle.BattleMode is >= 1 and <= 4 &&
            barrierAtSkill == null && (weakSeriesGauge is null or { IsWarning: false } || fixedWeakTiming) && hpReduction == null && !resolveExHitReactions &&
            !conditionalRush && battle.Sisters.Count == 2 &&
            battle.Sisters.All(s => s.MaxGauge > 0 && ReadyAtEx(s) != false && s.Unit.SisterActiveSkills.Count == 1 &&
                ClientSisterTriggers.IsFirstCriticalGrant(s.Unit.SisterActiveSkills[0]) &&
                s.Unit.SisterActiveSkills[0].Trigger!.Rate == fraction) &&
            (conditionalCriticalSister != null || activatedSister != null))
        {
            foreach (var sister in battle.Sisters)
            {
                if (ReadyAtEx(sister).HasValue) continue;
                if (!ClientSisterTriggers.TryGetNormalFillProbability(sister, false, out var probability, out reason))
                    return null;
                return PredictWithGaugeBranch(sister, probability, out reason);
            }
            if (hasAlternateRush) return PredictWithRushRoll(out reason);
            var priority = battle.Sisters[0];
            if (activatedSister == null && !ReferenceEquals(conditionalCriticalSister, priority))
            {
                // The right slot was ready first, while the left filled on the
                // normal. On a miss the left slot regains priority for EX.
                if (normalCriticalProbability > 0) return PredictWithNormalCritical(out reason);
                if (!ClientSisterTriggers.TryCriticalGrants(battle, priority, priority.Unit.SisterActiveSkills[0],
                        out sisterBuffs, out reason)) return null;
                conditionalCriticalSister = priority;
            }
            var next = ReferenceEquals(activatedSister, battle.Sisters[1]) ? priority : battle.Sisters[1];
            if (!ClientSisterTriggers.TryCriticalGrants(battle, next, next.Unit.SisterActiveSkills[0],
                    out var nextGrants, out reason)) return null;
            if (activatedSister != null)
            {
                // The guaranteed normal critical is already in skillActor.
                conditionalCriticalSister = next;
                sisterBuffs = nextGrants;
            }
            else
            {
                secondCriticalSister = next;
                secondCriticalAttack = stats.Attack(skillActor, effectTypeNames,
                    sisterBuffs.Sum(e => e.SkillEffectValue) + nextGrants.Sum(e => e.SkillEffectValue));
            }
        }
        if (!ClientSisterTriggers.TryExcludeSkillActivation(battle, activatedSister, stunSister, exCanCritical,
                enemyStunPossible, immediateEnemyStunPossible, out reason, conditionalCriticalSister, exRush,
                rushSister ?? immediateRushActivation.Sister,
                projectNormal, projectedExRush: spentDuringEx, resolvedExRushEvent: resolvedExRushEvent, assumedReadiness: assumedReadiness,
                secondCritical: secondCriticalSister))
            return null;
        if (damageEffectType == 107 && damageEffect.Target == 4 && damageEffect.Values[1] > 0
            && battle.Enemies.Any(enemy => enemy.Unit.EnemySkills.Any(skill => skill.Trigger is { Type: 25 } trigger
                && CanTriggerUnverifiedEnemyAbility(battle, enemy, trigger,
                    targets.Count(recipient => recipient.Lane != enemy.Lane && recipient.StunWt == 0)))))
            return Unavailable("强制眩晕可能触发尚待结算的敌方被动效果", out reason);
        SkillEffectDefinition[] damageRecipientOverwrites = recipientOverwrites
            .Where(overwrite => overwrite.Values[3] == damageEffectIndex + 1).ToArray();
        if (exAtSkillStart < 0 && damageRecipientOverwrites.Any(overwrite => overwrite.Apply == 64)
            && !TryProjectExAtSkillStart(battle, actor, fraction, out exAtSkillStart, out reason, rushAfterNormal))
            return null;
        var skillTargets = new Dictionary<int, ClientDamagePrediction>(targets.Count);
        // Barrier consumption is based on the corrected incoming hit, before HP damage becomes zero.
        List<(ClientDamagePrediction Hit, int Critical)>? shieldHits = null;
        void Absorb(ClientDamagePrediction packet, int critical)
        {
            if (barrierAtSkill is { IsCount: false })
                (shieldHits ??= new()).Add((packet, critical));
        }
        TeamSnapshot? overHealTeam = damageEffectType is 113 or 114
            ? new TeamSnapshot { Hp = attackingTeamAtHit.Hp, MaxHp = attackingTeamAtHit.MaxHp } : null;
        if (damageEffectType is 103 or 104 or 105 or 106)
        {
            ClientDamagePrediction packet = PredictHpRatePacket(
                damageEffectType, skillHits.Multiplier, battle.EnemyTeam, enemyHpIsFixed,
                normalInput, normalCorrections, lockedNormalHpDamage);
            if (!ignoresOrdinaryBarrier)
            {
                foreach (var _ in targets) Absorb(packet, 0);
                packet = ApplyAggregateBarrier(packet, barrierAtSkill);
            }
            ClientDamagePrediction total = default;
            foreach (ActorSnapshot recipient in targets)
            {
                skillTargets.Add(recipient.Lane, packet);
                total = AddDamage(total, packet);
            }
            if (hpAbilityDamageLimit <= normalMaximum + total.NonCritical.Maximum)
                return Unavailable("本次行动可能触发尚待结算的敌方 HP 能力", out reason);
            return new ClientActionPrediction(skill, normal, skillTargets, total, 0, 1f,
                skillHits.Multiplier, 1, null, damageEffectType, projectNormal, selfHpDamage: selfHpDamage)
                { ShieldHits = shieldHits, SkillCriticalRate = 0 };
        }

        bool isFixedValue = damageEffectType == 115;
        ClientExtendedDamageParameters fixedValue = default;
        if (isFixedValue && !ClientExtendedDamageFormula.TryCalculateParameters(
            damageEffect, fraction, null, null, null, out fixedValue))
            return Unavailable("固定伤害的原始技能参数尚未取得", out reason);

        int? skillTargetStunWt = isFixedValue && !fixedValue.AppliesFixedDamageCorrections
            ? (ReadForcedStunWt(target) ?? target.StunWt)
            : SelectedStunWtAtSkill();
        if (!skillTargetStunWt.HasValue)
            return Unavailable("普攻致晕后的恢复格尚未完整取得", out reason);


        (int Attack, double TriggeredProbability)? readyCritical = conditionalCriticalSister is null ? null
            : (stats.Attack(skillActor, effectTypeNames, sisterBuffs.Sum(effect => effect.SkillEffectValue)), activatedSister == null ? normalCriticalProbability : 0);
        int? skillBrandLevel = projectNormal
            ? ClientAttributeFormula.ProjectElementalBrandLevelAfterNormal(battle.PlayerTeam, actor)
            : battle.PlayerTeam.ElementalBrandLevel;
        bool perTargetMulti = defeatMultiDamage || damageEffectType is 109 or 114 or 117 or 118;
        ClientDamagePrediction reflectedDamage = default, exNetLoss = default;
        BattleSnapshot battleAtSkill = battle;
        {
            ActorSnapshot[]? projectedEnemies = null;
            for (int i = 0; i < battle.Enemies.Count; i++)
            {
                ActorSnapshot enemy = battle.Enemies[i];
                bool isSelected = enemy.Lane == target.Lane;
                int nextStunWt = isSelected ? skillTargetStunWt.Value
                    : ReadForcedStunWt(enemy) ?? enemy.StunWt;
                IReadOnlyList<EffectSnapshot> nextEffects = projectNormal && isSelected
                    ? ClientDamageCorrections.AdvancePassiveCooldowns(enemy.ActiveEffects, 1, (actor.NoteStatus & 6) != 0)
                    : enemy.ActiveEffects;
                if (nextStunWt != enemy.StunWt || !ReferenceEquals(nextEffects, enemy.ActiveEffects))
                {
                    projectedEnemies ??= battle.Enemies.ToArray();
                    ActorSnapshot updated = enemy.WithActiveEffects(nextEffects, enemy.AttributeState);
                    updated.StunWt = nextStunWt;
                    if (nextStunWt != enemy.StunWt)
                        updated.IsStunned = nextStunWt > 0 && (enemy.IsStunned || isSelected && normalCausesStun);
                    projectedEnemies[i] = updated;
                }
            }
            if (projectedEnemies is not null)
            {
                battleAtSkill = battle.Fork();
                battleAtSkill.Enemies = projectedEnemies;
            }
        }
        IReadOnlyList<ActorSnapshot>? skillUnisonMembers = commandUnisonMembers is null ? null
            : playersAtSkill.Where(p => battle.Command.ArrivalLanes!.Contains(p.Lane)).ToArray();

        List<SeriesTarget>? shieldSeries = barrierAtSkill.HasValue && (wholeMulti || perTargetMulti)
            ? new List<SeriesTarget>(targets.Count) : null;
        string breakIssue = "";
        BattleSnapshot? afterWeakBreak = justBroken != null && ReferenceEquals(battleAtSkill, battle)
            ? justBroken : weakSeriesGauge is { IsWarning: true }
                ? ProjectWeakBreak(battleAtSkill, weakSeriesGauge, out breakIssue) : null;
        if (normalOpened)
        {
            if (breakIssue.Length != 0) return Unavailable(breakIssue, out reason);
            weakSeriesGauge = null;
        }
        List<SeriesTarget>? hpSeries = hpReduction is not null || weakSeriesGauge is not null
            ? new List<SeriesTarget>(targets.Count) : null;
        List<SeriesTarget>? hpBonusSeries = hpSeries is not null && hasAlternateRush ? new List<SeriesTarget>(targets.Count) : null;
        bool singleArea = targets.Count > 1 && !wholeMulti && !perTargetMulti && !isFixedValue
            && (barrierAtSkill?.OpenProbability ?? 1d) > 0;
        bool areaCritical = (singleArea || wholeMulti && targets.Count > 1) && readyCritical.HasValue &&
            (battle.SimulatedFirstCritical is null or 0 || secondCriticalAttack.HasValue) && damageEffectType is 100 or 101 or 108 or 112 or 120 or 123;
        if (areaCritical && hasAlternateRush)
            return PredictWithRushRoll(out reason);
        var earlierCriticalGain = areaCritical && weakSeriesGauge == null && !secondCriticalAttack.HasValue ? new Dictionary<int, double>(targets.Count) : null;
        bool exactCriticalOrder = false;
        int[] criticalLanes = Array.Empty<int>();
        if (areaCritical && weakSeriesGauge == null)
        {
            var order = battle.SkillEnemyLaneOrder;
            exactCriticalOrder = damageEffect.Target is 20 or 27 or 28 or 45 ||
                order != null && order.Count == targets.Count && order.Distinct().Count() == targets.Count &&
                order.All(lane => targets.Any(t => t.Lane == lane));
            criticalLanes = exactCriticalOrder && damageEffect.Target is 4 or 21 ? order!.ToArray()
                : targets.OrderByDescending(t => t.Lane == firstSkillEnemyLane).Select(t => t.Lane).ToArray();
        }
        var byPosition = secondCriticalAttack.HasValue && areaCritical && !exactCriticalOrder
            ? new Dictionary<int, ClientDamagePrediction[]>(targets.Count) : null;
        var enemyRushCuts = targets.ToDictionary(recipient => recipient.Lane, recipient => ReadEnemyRushReductions(recipient, fraction));
        if (defeatAreaMulti && skillRushStep > 0
            && targets.Skip(selectedDefeatGroup + 1).Any(enemy => enemyRushCuts[enemy.Lane].Any(DefeatAreaTriggersCut)))
            return Unavailable("击破模式范围 101 的 RUSH 减伤会影响后续目标", out reason);
        bool areaRushCut = singleArea && skillRushStep > 0 && (enemyRushCuts.Values.Any(cuts => cuts.Any(cut =>
            (initialRush + skillRushStep) % cut.Interval == 0
            || hasAlternateRush && (initialRush + 1 + skillRushStep) % cut.Interval == 0))
            || targets.Any(enemy => EnemyAtSkill(enemy).ActiveEffects.Any(effect =>
                PacketRushCutChanges(effect, initialRush, skillRushStep)
                || hasAlternateRush && PacketRushCutChanges(effect, initialRush + 1, skillRushStep))));
        if (skillRushStep > 1 && !wholeMulti && !defeatMultiDamage && (hitCount > 1 || perTargetMulti && targets.Count > 1))
            return Unavailable("额外 RUSH 下这类技能的后续伤害包尚待结算", out reason);
        bool areaMajesty = singleArea && skillActor.ActiveEffects.Any(effect => effect.Type == 30020);
        bool areaOverRush = singleArea && initialRush + (hasAlternateRush ? 1 : 0) >= 100
            && skillActor.ActiveEffects.Any(effect => effect.Type == 30043);
        bool knownFirstTarget = (areaMajesty || areaOverRush || areaRushCut)
            && targets.Any(enemy => enemy.Lane == firstSkillEnemyLane);
        ClientDamageInput displayedHit = default;
        ClientDamagePrediction[]? selectedHits = null;
        ClientDamagePrediction baseRushTotal = default;
        ClientDamagePrediction extraRushTotal = default;

        bool needsProjectedTeamAttributeCount = skillEffects.Any(active => active.Type == 2023)
            && playersAtSkill.Where((ally, index) =>
                ally.AttributeState?.AdditionalAttribute != battle.Players[index].AttributeState?.AdditionalAttribute).Any();
        int rushFromCompletedSeries = 0;
        int earlierReflections = 0;
        foreach (ActorSnapshot recipient in targets)
        {
            bool isSelectedTarget = recipient.Lane == target.Lane;
            // A one-pass area EX increments RUSH just once, after its first recipient.
            // Its base RUSH multiplier stays fixed while registered stats change.
            bool afterRushGrant = firstRecipientRush ? recipient.Lane != firstSkillEnemyLane : rushFromCompletedSeries > 0;
            ActorSnapshot hitActor = afterRushGrant && actorAfterAreaRush is { } boostedArea ? boostedArea : skillActor;
            IReadOnlyList<EnemyRushReduction> rushCuts = enemyRushCuts[recipient.Lane];
            ActorSnapshot skillTarget = EnemyAtSkill(recipient);
            if (projectNormal && isSelectedTarget)
            {
                var afterNormalCooldowns = ClientDamageCorrections.AdvancePassiveCooldowns(
                    skillTarget.ActiveEffects, 1, (actor.NoteStatus & 6) != 0);
                if (!ReferenceEquals(afterNormalCooldowns, skillTarget.ActiveEffects))
                    skillTarget = skillTarget.WithActiveEffects(afterNormalCooldowns, skillTarget.AttributeState);
            }
            if (frostbiteApplied && (isSelectedTarget || prepared.Take(damageEffectIndex).Any(e => e is { Type: 508, Target: 4 })))
                skillTarget = skillTarget.WithActiveEffects(AfterFrostbite(skillTarget), skillTarget.AttributeState);
            if (projectNormal && ReflectionAtStun(skillTarget, battle.EnemyTeam.Stun, stunAfterNormal, fraction) is { } reflectionGrant)
                skillTarget = skillTarget.WithActiveEffects(skillTarget.ActiveEffects.Append(reflectionGrant).ToArray(), skillTarget.AttributeState);
            int projectedStunWt = isSelectedTarget ? skillTargetStunWt.Value : ReadForcedStunWt(recipient) ?? recipient.StunWt;
            int remainingNotes = recipient.Lane == counterBarrierSource?.Lane && counterSourceNotesAtUnshieldedHit is int movedByCounter
                ? movedByCounter : EnemyNotesBeforeDamage(recipient);
            if (targetEffects.Count != 0 || projectedStunWt != recipient.StunWt || remainingNotes != recipient.RemainingNotes)
            {
                var activeEffects = new List<EffectSnapshot>(skillTarget.ActiveEffects);
                foreach ((EffectSnapshot projected, int? lane) in targetEffects)
                {
                    if (lane.HasValue && lane.Value != recipient.Lane)
                        continue;
                    if (projected.Type is 416 or 417 or 425 or 429 or 430 or 434 or 435 or 436 or 439)
                    {
                        int previous = activeEffects.FindIndex(active => active.Type == projected.Type);
                        if (previous >= 0)
                            activeEffects.RemoveAt(previous);
                    }
                    activeEffects.Add(projected);
                }
                skillTarget = skillTarget.WithActiveEffects(activeEffects, skillTarget.AttributeState);
                skillTarget.StunWt = projectedStunWt;
                if (projectedStunWt != recipient.StunWt)
                    skillTarget.IsStunned = projectedStunWt > 0 && (recipient.IsStunned || isSelectedTarget && normalCausesStun);
                skillTarget.RemainingNotes = remainingNotes;
            }
            if (isFixedValue)
            {
                long damage = fixedValue.FixedBaseDamage!.Value;
                if (fixedValue.AppliesFixedDamageCorrections)
                {
                    ClientDamageCorrections? fixedCorrections = ResolveCorrections(
                        battleAtSkill, skillActor, skillTarget, 4, effectTypeNames, out correctionIssue,
                        defendingTeamAtHit: defendingTeamAtHit, targetCount: rawTargetCount, unisonMembers: skillUnisonMembers);
                    if (correctionIssue.Length != 0)
                        return Unavailable(correctionIssue, out reason);
                    // The verified target effects have no extra GetSkillCorrectionDamage stage.
                    fixedCorrections = ApplyNormalRushBeforeImmediate(fixedCorrections, rushCuts, rushAfterNormal);
                    fixedCorrections = ApplyEnemyRushReductions(fixedCorrections, rushCuts,
                        enemyRushBaseline, initialRush, initialRush, skillRushStep, fraction);
                    damage = fixedCorrections?.AtPacket(initialRush, 0).ApplyDamageRate(damage) ?? Math.Max(1L, damage);
                }
                ClientDamagePrediction packet = FixedDamage(damage);
                if (!fixedValue.IgnoresBarrier)
                {
                    Absorb(packet, 0);
                    packet = ApplyAggregateBarrier(packet, barrierAtSkill);
                }
                skillTargets.Add(recipient.Lane, packet);
                baseRushTotal = AddDamage(baseRushTotal, packet);
                continue;
            }

            int? recipientCompatibility = ClientAttributeFormula.ResolveCompatibility(battle, skillActor, skillTarget, true);
            if (!recipientCompatibility.HasValue)
                return Unavailable("全体攻击中存在待解析的属性相性", out reason);
            if (recipientCompatibility.Value == 1 && needsProjectedTeamAttributeCount)
                return Unavailable("亚属性变化后的 2023 队伍人数尚待结算", out reason);
            if (defeatAreaMulti && rushFromCompletedSeries > 0 && skillRushStep > 0 && recipientCompatibility.Value == 1
                && skillActor.ActiveEffects.Any(effect => effect.Type == 30020))
                return Unavailable("击破模式范围 101 的后续目标威光累积尚待结算", out reason);

            float multiplier = skillHits.Multiplier;
            float? alternateMultiplier = bonusMultiplier;
            int criticalDamageRate = 0;
            if (damageEffectType is 110 or 111 or 116)
            {
                // Normal knockback commits later. An earlier immediate move has already updated the Note position.
                if (!ClientExtendedDamageFormula.TryCalculateParameters(
                    damageEffect, fraction, skillTarget.ActiveEffects, spentEx, skillTarget.RemainingNotes, out var parameters)
                    || parameters.Multiplier is not float resolvedMultiplier)
                    return Unavailable("扩展伤害的执行参数尚未完整取得", out reason);
                multiplier = resolvedMultiplier;
                criticalDamageRate = parameters.CriticalDamageRateAddition;
            }
            if (damageRecipientOverwrites.Length != 0)
            {
                if (!TryResolveRecipientMultiplier(skillTarget, initialRush, out multiplier, out reason))
                    return null;
                if (hasAlternateRush)
                {
                    if (!TryResolveRecipientMultiplier(skillTarget, initialRush + 1, out float alternative, out reason))
                        return null;
                    alternateMultiplier = alternative;
                }
            }

            ClientDamageCorrections? skillCorrections = ResolveCorrections(
                battleAtSkill, hitActor, skillTarget, 4, effectTypeNames, out correctionIssue, multiplier <= 0, defendingTeamAtHit,
                targetCount: rawTargetCount, unisonMembers: skillUnisonMembers);
            if (correctionIssue.Length != 0)
                return Unavailable(correctionIssue, out reason);

            ClientDamageCorrections? bonusCorrections = skillCorrections;
            if (hasAlternateRush)
            {
                if (bonusRushStunDamageRate != 0 && skillTarget.StunWt != 0)
                {
                    bonusCorrections = ResolveCorrections(battleAtSkill, skillActor, skillTarget, 4, effectTypeNames,
                        out correctionIssue, multiplier <= 0, defendingTeamAtHit, bonusRushStunDamageRate, rawTargetCount, skillUnisonMembers);
                    if (correctionIssue.Length != 0)
                        return Unavailable(correctionIssue, out reason);
                }
                if (isSelectedTarget)
                    bonusCorrections = ClientDamageCorrections.WithDamageRate(bonusCorrections, bonusRushSelectedTargetDamageRate, fraction);
                bonusCorrections = ApplyNormalRushBeforeImmediate(bonusCorrections, rushCuts, rushAfterNormal + 1);
            }
            skillCorrections = ApplyNormalRushBeforeImmediate(skillCorrections, rushCuts, rushAfterNormal);
            bool usesEarlierTarget = areaOverRush || areaRushCut || (areaMajesty && recipientCompatibility.Value == 1);
            if (usesEarlierTarget && !knownFirstTarget)
                return Unavailable("全体攻击的首个原生目标尚未取得", out reason);
            // Mode5 passes the original RUSH to every Execute call even after the selected recipient advanced it.
            int rushFromEarlierTarget = perTargetMulti && !defeatMultiDamage ? rushFromCompletedSeries
                : usesEarlierTarget && recipient.Lane != firstSkillEnemyLane ? skillRushStep : 0;
            bool gainsRushWithinSeries = !perTargetMulti || isSelectedTarget;
            ClientDamagePrediction packetBonus = default;
            if (damageEffectType == 114 && overHealTeam is not null
                && !TryProjectOverHealBonus(battle, overHealTeam, damageEffect, hitCount, targets.Count > 1, out packetBonus, out reason))
                return null;
            ClientDamageInput? hit = BuildHit(battle, hitActor, effectTypeNames, stats, recipientCompatibility.Value,
                initialRush, initialRush + rushFromEarlierTarget, skillBrandLevel, multiplier, out reason, criticalDamageRate);
            if (!hit.HasValue)
                return null;
            if (firstRecipientRush && actorAfterAreaRush != null ? recipient.Lane == firstSkillEnemyLane : isSelectedTarget)
                displayedHit = hit.Value;
            if (shieldSeries is not null)
            {
                shieldSeries.Add(new SeriesTarget(recipient.Lane, recipientCompatibility.Value, hit.Value, skillCorrections, rushCuts, enemyRushBaseline));
                continue;
            }
            ClientDamageCorrections? post = skillCorrections, postBonus = bonusCorrections;
            if (afterWeakBreak != null)
            {
                var victim = afterWeakBreak.Enemies.First(note => note.Lane == recipient.Lane);
                var additions = victim.ActiveEffects.Skip(recipient.ActiveEffects.Count);
                var stunned = skillTarget.WithActiveEffects(skillTarget.ActiveEffects.Concat(additions).ToArray(), skillTarget.AttributeState);
                stunned.StunWt = Math.Max(skillTarget.StunWt, victim.StunWt);
                post = ResolveCorrections(afterWeakBreak, hitActor, stunned, 4, effectTypeNames,
                    out correctionIssue, multiplier <= 0, defendingTeamAtHit, targetCount: rawTargetCount, unisonMembers: skillUnisonMembers);
                if (correctionIssue.Length != 0) return Unavailable(correctionIssue, out reason);
                if (hasAlternateRush)
                {
                    postBonus = post;
                    if (bonusRushStunDamageRate != 0 && stunned.StunWt != 0)
                    {
                        postBonus = ResolveCorrections(afterWeakBreak, hitActor, stunned, 4, effectTypeNames,
                            out correctionIssue, multiplier <= 0, defendingTeamAtHit, bonusRushStunDamageRate, rawTargetCount, skillUnisonMembers);
                        if (correctionIssue.Length != 0) return Unavailable(correctionIssue, out reason);
                    }
                    if (isSelectedTarget)
                        postBonus = ClientDamageCorrections.WithDamageRate(postBonus, bonusRushSelectedTargetDamageRate, fraction);
                    postBonus = ApplyNormalRushBeforeImmediate(postBonus, rushCuts, rushAfterNormal + 1);
                }
                post = ApplyNormalRushBeforeImmediate(post, rushCuts, rushAfterNormal);
            }
            if (normalOpened)
            {
                skillCorrections = post;
                bonusCorrections = postBonus;
            }
            if (hpSeries is not null)
            {
                hpSeries.Add(new SeriesTarget(recipient.Lane, recipientCompatibility.Value, hit.Value, skillCorrections,
                    rushCuts, enemyRushBaseline, post));
                if (hpBonusSeries is not null)
                {
                    ClientDamageInput? bonus = BuildHit(battle, skillActor, effectTypeNames, stats, recipientCompatibility.Value,
                        initialRush + 1, initialRush + 1, skillBrandLevel, alternateMultiplier ?? multiplier,
                        out reason, criticalDamageRate + bonusRushCriticalDamageRate, bonusRushAttackRate, bonusRushCriticalRate);
                    if (!bonus.HasValue)
                        return null;
                    hpBonusSeries.Add(new SeriesTarget(recipient.Lane, recipientCompatibility.Value, bonus.Value, bonusCorrections, rushCuts, enemyRushBaseline, postBonus));
                }
                continue;
            }
            ActorSnapshot? blockingAuraTarget = defeatSingleDamage && barrierAtSkill is null
                && skillTarget.ActiveEffects.Any(effect => effect.Type is 305 or 332 or 333) ? skillTarget : null;
            var hits = isSelectedTarget && damageEffectType == 101 && hitCount > 1 && !conditionalRush &&
                barrierAtSkill == null ? new ClientDamagePrediction[hitCount] : null;
            var atPosition = byPosition == null ? null : new ClientDamagePrediction[targets.Count];
            var result = PredictSeries(battle, hitActor, hit.Value, recipientCompatibility.Value,
                enemyRushBaseline, initialRush, initialRush + rushFromEarlierTarget, hitCount, gainsRushWithinSeries, skillRushStep,
                skillBrandLevel, skillCorrections, rushCuts, out reason, readyCritical, blockingAuraTarget,
                wholeMulti || isSelectedTarget ? afterRushActivation : null,
                resolveExHitReactions || reflectedMultipliers != null ? skillTarget.ActiveEffects : null,
                damageEffectType != 101, reflectedMultipliers, conditionalRush, areaCritical ? targets.Count : 1,
                playerShield - earlierReflections, reflectionsPerGroup, areaCritical ? Array.IndexOf(criticalLanes, recipient.Lane) : 0, hits,
                secondCriticalAttack, atPosition);
            if (result is not { } series)
                return null;
            if (atPosition != null) byPosition!.Add(recipient.Lane, atPosition);
            reflectedDamage = AddDamage(reflectedDamage, series.Reflection);
            if (resolveExHitReactions) earlierReflections += ClientHitOutcome.ReflectionCount(skillTarget.ActiveEffects);
            exNetLoss = AddDamage(exNetLoss, series.Hp);
            if (earlierCriticalGain != null)
            {
                var alreadyActive = PredictSeries(battle, hitActor, hit.Value, recipientCompatibility.Value,
                    enemyRushBaseline, initialRush, initialRush + rushFromEarlierTarget, hitCount, gainsRushWithinSeries, skillRushStep,
                    skillBrandLevel, skillCorrections, rushCuts, out reason, (readyCritical!.Value.Attack, 1),
                    afterRushActivation: wholeMulti || isSelectedTarget ? afterRushActivation : null);
                if (alreadyActive == null) return null;
                earlierCriticalGain.Add(recipient.Lane, alreadyActive.Value.Damage.Expected - series.Damage.Expected);
            }
            if (damageEffectType == 113 && overHealTeam is not null
                && !TryProjectOverHealBonus(battle, overHealTeam, damageEffect, hitCount, targets.Count > 1, out packetBonus, out reason))
                return null;
            ClientDamagePrediction targetDamage = AddDamage(series.Damage, packetBonus);
            if (boostedOnBreak != null)
            {
                var later = BuildHit(battle, boostedOnBreak, effectTypeNames, stats,
                    recipientCompatibility.Value, initialRush, initialRush + rushFromEarlierTarget, skillBrandLevel,
                    multiplier, out reason, criticalDamageRate);
                if (!later.HasValue) return null;
                laterHits!.Add(recipient.Lane, PredictHit(later.Value, skillCorrections?.AtPacket(initialRush + rushFromEarlierTarget, 0)));
            }
            // In defeat mode, 100 deducts the corrected packet from the Note. Its staged team path leaves the shield and queue alone.
            if (!defeatSingleDamage)
            {
                Absorb(targetDamage, hit.Value.CriticalRate);
                targetDamage = ApplyAggregateBarrier(targetDamage, barrierAtSkill);
            }
            baseRushTotal = AddDamage(baseRushTotal, targetDamage);
            if (hasAlternateRush)
            {
                ClientDamageInput? bonusHit = BuildHit(battle, skillActor, effectTypeNames, stats, recipientCompatibility.Value,
                    initialRush + 1, initialRush + 1 + rushFromEarlierTarget, skillBrandLevel,
                    alternateMultiplier ?? multiplier, out reason, criticalDamageRate + bonusRushCriticalDamageRate, bonusRushAttackRate, bonusRushCriticalRate);
                if (!bonusHit.HasValue)
                    return null;
                var bonusHits = hits == null ? null : new ClientDamagePrediction[hitCount];
                var withBonus = PredictSeries(battle, skillActor, bonusHit.Value, recipientCompatibility.Value,
                    enemyRushBaseline, initialRush + 1, initialRush + 1 + rushFromEarlierTarget, hitCount, gainsRushWithinSeries, skillRushStep,
                    skillBrandLevel, bonusCorrections, rushCuts, out reason, readyCritical, blockingAuraTarget, criticalRush: conditionalRush, selectedHits: bonusHits);
                if (!withBonus.HasValue)
                    return null;
                ClientDamagePrediction bonusDamage = AddDamage(withBonus.Value.Damage, packetBonus);
                extraRushTotal = AddDamage(extraRushTotal, bonusDamage);
                targetDamage = Mix(targetDamage, bonusDamage, bonusProbability);
                if (hits != null) hits = MixHits(hits, bonusHits!, bonusProbability);
            }
            if (isSelectedTarget) selectedHits = hits;
            skillTargets.Add(recipient.Lane, targetDamage);
            // Only the selected recipient advances actual RUSH during its own series.
            if (perTargetMulti && isSelectedTarget)
                rushFromCompletedSeries = hitCount * skillRushStep;
        }

        static bool PacketRushCutChanges(EffectSnapshot effect, int rush, int step)
        {
            if (effect.Values.Length < 2) return false;
            return effect.Type switch
            {
                925 or 926 => Math.Max(0, effect.Values[0] - rush * effect.Values[1])
                    != Math.Max(0, effect.Values[0] - (rush + step) * effect.Values[1]),
                929 => effect.Values[0] != 0 && (rush <= effect.Values[1]) != (rush + step <= effect.Values[1]),
                _ => false
            };
        }

        bool DefeatAreaTriggersCut(EnemyRushReduction cut)
        {
            for (int packet = 1; packet <= hitCount; packet++)
            {
                int rush = initialRush + packet * skillRushStep;
                if (rush % cut.Interval == 0 || hasAlternateRush && (rush + 1) % cut.Interval == 0)
                    return true;
            }
            return false;
        }

        ClientDamageCorrections? ApplyNormalRushBeforeImmediate(ClientDamageCorrections? corrections,
            IReadOnlyList<EnemyRushReduction> cuts, int completedNormalRush)
        {
            // The normal's enemy reaction is submitted at its own RUSH. 759 skips those reactions
            // while it advances the RUSH used by the skill, so apply the normal cut first.
            return projectNormal && rushFromSister > 0
                ? ApplyEnemyRushReductions(corrections, cuts, beforeRush, completedNormalRush, completedNormalRush, 1, fraction)
                : corrections;
        }

        bool TryResolveRecipientMultiplier(ActorSnapshot recipient, int rush,
            out float multiplier, out string issue)
        {
            int rate = damageEffect!.Values[0];
            multiplier = 0;
            issue = "";
            foreach (SkillEffectDefinition overwrite in damageRecipientOverwrites)
            {
                int condition = overwrite.ApplyValues.ElementAtOrDefault(0);
                int uses = 0;
                if (overwrite.Apply == 47 && !ClientSkillSelection.TryGetUseCountAtExecution(
                        actor.SkillUseCounts, condition, equipmentSlot - 1, out uses))
                {
                    issue = "逐目标覆盖所需的 EX 使用次数尚未取得";
                    return false;
                }
                bool? applies = overwrite.Apply switch
                {
                    0 => true,
                    11 => recipient.RemainingNotes >= condition,
                    12 => recipient.RemainingNotes <= condition,
                    13 => recipient.StunWt > 0,
                    24 => MeetsOverHeal(true),
                    31 => MeetsUnisonCount(condition),
                    32 => recipient.ActiveEffects.Any(active => active.Type != 0 && overwrite.ApplyValues.Contains(active.Type)),
                    33 => Math.Abs(recipient.RemainingNotes - selectedRemainingNotes) <= condition,
                    47 => uses >= overwrite.ApplyValues[1],
                    48 => rush >= condition,
                    64 => exAtSkillStart >= condition,
                    99 => holyBellAtSkill is { } bell ? bell.Enabled && bell.Level >= condition : null,
                    1000 or 1001 or 1002 => ClientSkillContext.Applies(battle, actor, overwrite),
                    _ => null
                };
                if (!applies.HasValue)
                {
                    issue = overwrite.Apply == 24 ? "逐目标覆盖所需的过量治疗状态尚未取得"
                        : overwrite.Apply == 99 ? "逐目标覆盖所需的圣铃等级尚未取得"
                        : "逐目标覆盖所需的联击人数尚未取得";
                    return false;
                }
                if (applies.Value)
                    rate = overwrite.Values[0];
            }
            multiplier = damageEffect.Type == 123 ? ClientSkillContext.RenkiMultiplier(actor, rate, fraction)
                : ClientDamageFormula.BattleRate(rate, fraction);
            return true;
        }

        if (shieldSeries is not null && barrierAtSkill is { } skillBarrier)
        {
            ClientDamagePrediction? shieldedTotal = PredictShieldedSeries(battle, skillActor, shieldSeries, target.Lane,
                skillBarrier, wholeMulti, hitCount, initialRush, skillRushStep, skillBrandLevel, skillTargets, out reason);
            if (!shieldedTotal.HasValue)
                return null;
            baseRushTotal = shieldedTotal.Value;
            // Before the shield opens RUSH cannot grow. Pressure at this rate determines
            // whether the shield opens and how much survives, not HP damage after it opens.
            if (!skillBarrier.IsCount)
                for (int i = 0; i < hitCount * shieldSeries.Count; i++)
                {
                    var item = shieldSeries[wholeMulti ? i % shieldSeries.Count : i / hitCount];
                    int segment = wholeMulti ? i / shieldSeries.Count : i % hitCount;
                    Absorb(PredictHit(item.Hit, item.Corrections?.AtPacket(initialRush, segment)), item.Hit.CriticalRate);
                }
        }

        ClientWeakSkillPrediction? weakPrediction = null;
        if (hpSeries is not null && weakSeriesGauge is { } gauge)
        {
            bool? forcedCritical = forcedNormalCritical;
            if (criticalNormalAttack.HasValue && battle.SimulatedFirstCritical is int firstCritical)
                forcedCritical = firstCritical == 0;
            WeakRoll[]? normalRolls = normalInput is { } rawNormal
                ? WeakRolls(rawNormal, normalCorrections, forcedCritical, activatedSister == null ? criticalNormalAttack : null, 0)
                : normalIsLocked ? new[] { new WeakRoll(lockedNormalDamage!.Value, 1d, 0) } : null;
            int traceTarget = damageEffectType == 101 && hitCount > 1 ? hpSeries.FindIndex(t => t.Lane == target.Lane) : -1;
            if (!TryPredictWeakSeries(battle, actor, skillActor, gauge, hpSeries, normalRolls,
                    hitCount, initialRush, skillRushStep, skillBrandLevel, damageEffectType != 101,
                    breakIssue, afterWeakBreak != null, afterRushActivation, readyCritical?.Attack, secondCriticalAttack, skillTargets,
                    traceTarget, out selectedHits, out baseRushTotal, out weakPrediction, out reason))
                return null;
            if (hpBonusSeries is not null)
            {
                var bonusTargets = new Dictionary<int, ClientDamagePrediction>(skillTargets.Count);
                if (!TryPredictWeakSeries(battle, actor, skillActor, gauge, hpBonusSeries, normalRolls,
                        hitCount, initialRush + 1, skillRushStep, skillBrandLevel, damageEffectType != 101,
                        breakIssue, afterWeakBreak != null, afterRushActivation, readyCritical?.Attack, secondCriticalAttack, bonusTargets,
                        traceTarget, out var extraHits, out extraRushTotal, out ClientWeakSkillPrediction? bonusWeak, out reason))
                    return null;
                foreach (ActorSnapshot recipient in targets)
                    skillTargets[recipient.Lane] = Mix(skillTargets[recipient.Lane], bonusTargets[recipient.Lane], bonusProbability);
                if (selectedHits != null) selectedHits = MixHits(selectedHits, extraHits!, bonusProbability);
                weakPrediction = MixWeakPredictions(weakPrediction!, bonusWeak!, bonusProbability);
            }
        }
        if (hpSeries is not null && hpReduction is { } reduction)
        {
            IReadOnlyDictionary<long, double> normalRolls = normalInput is { } normalHit
                ? EnumerateDamageRolls(normalHit, normalCorrections, null)
                : new Dictionary<long, double> { [lockedNormalHpDamage] = 1d };
            ClientDamagePrediction? hpTotal = PredictHpReductionSeries(battle, skillActor, hpSeries, reduction, normalRolls,
                hitCount, initialRush, skillRushStep, skillBrandLevel, skillTargets, out reason);
            if (!hpTotal.HasValue)
                return null;
            baseRushTotal = hpTotal.Value;
            if (hpBonusSeries is not null)
            {
                var bonusTargets = new Dictionary<int, ClientDamagePrediction>(skillTargets.Count);
                ClientDamagePrediction? bonusTotal = PredictHpReductionSeries(battle, skillActor, hpBonusSeries, reduction, normalRolls,
                    hitCount, initialRush + 1, skillRushStep, skillBrandLevel, bonusTargets, out reason);
                if (!bonusTotal.HasValue)
                    return null;
                extraRushTotal = bonusTotal.Value;
                foreach (ActorSnapshot recipient in targets)
                    skillTargets[recipient.Lane] = Mix(skillTargets[recipient.Lane], bonusTargets[recipient.Lane], bonusProbability);
            }
        }

        // The preceding normal attack makes one RUSH roll for the entire skill.
        bool mixRushDamage = hasAlternateRush && !isFixedValue;
        ClientDamagePrediction skillTotal = mixRushDamage ? Mix(baseRushTotal, extraRushTotal, bonusProbability) : baseRushTotal;
        IReadOnlyList<ClientDamagePrediction> areaTotals = Array.Empty<ClientDamagePrediction>();
        if (byPosition != null)
        {
            areaTotals = CriticalOrderTotals(criticalLanes,
                firstSkillEnemyLane is int first && byPosition.ContainsKey(first) ? first : null, byPosition);
            if (areaTotals.Count > 0) condition = "两次暴击增攻 · 按可达命中顺序显示期望范围";
        }
        if (earlierCriticalGain != null)
        {
            // Each 100 recipient rolls independently. Its own critical already receives the grant.
            // A prior critical changes only this recipient's noncritical contribution.
            double chance = Math.Clamp(displayedHit.CriticalRate, 0, fraction) / (double)fraction;
            var lanes = criticalLanes;
            var accumulated = skillTotal;
            ClientDamagePrediction ByOrder(IEnumerable<int> sequence, bool save)
            {
                double none = 1, gain = 0;
                foreach (int lane in sequence)
                {
                    double extra = (1 - none) * earlierCriticalGain[lane];
                    if (save)
                    {
                        var value = skillTargets[lane];
                        skillTargets[lane] = new(value.NonCritical, value.Critical, value.Expected + extra);
                    }
                    gain += extra;
                    none *= 1 - chance;
                }
                return new(accumulated.NonCritical, accumulated.Critical, accumulated.Expected + gain);
            }
            skillTotal = ByOrder(lanes, true);
            if (!exactCriticalOrder)
            {
                // The probability of a preceding critical increases with the packet index.
                var low = ByOrder(lanes.OrderByDescending(l => l == firstSkillEnemyLane).ThenByDescending(l => earlierCriticalGain[l]), false);
                var high = ByOrder(lanes.OrderByDescending(l => l == firstSkillEnemyLane).ThenBy(l => earlierCriticalGain[l]), false);
                if (Math.Abs(high.Expected - low.Expected) > 0.000001)
                {
                    areaTotals = new[] { low, high };
                    condition = "首次暴击后增攻 · 按可达命中顺序显示期望范围";
                }
            }
        }
        if (laterHits != null)
        {
            var order = battle.SkillEnemyLaneOrder;
            bool exact = order != null && order.Count == targets.Count && order.All(laterHits.ContainsKey) &&
                order.Distinct().Count() == targets.Count;
            var lanes = exact ? order!.ToArray() : targets.Select(t => t.Lane).ToArray();
            if (!exact)
            {
                if (firstSkillEnemyLane is int first && Array.IndexOf(lanes, first) is int position && position > 0)
                    (lanes[0], lanes[position]) = (lanes[position], lanes[0]);
                areaTotals = AreaBreakTotals(lanes, target.Lane, skillTargets, laterHits, firstSkillEnemyLane);
            }
            // Only the selected Note pays the base stun debit. No grant can affect its own packet.
            int crossing = Array.IndexOf(lanes, target.Lane) + 1;
            skillTotal = default;
            for (int i = 0; i < lanes.Length; i++)
            {
                if (i >= crossing) skillTargets[lanes[i]] = laterHits[lanes[i]];
                skillTotal = AddDamage(skillTotal, skillTargets[lanes[i]]);
            }
            baseRushTotal = skillTotal;
        }
        if (defeatAttack && damageEffect.Target != 2 && !defeatAreaMulti)
        {
            foreach (ActorSnapshot recipient in targets)
            {
                ClientDamagePrediction packets = skillTargets[recipient.Lane];
                long maximum = MaximumReachableDamage(packets, displayedHit.CriticalRate, fraction);
                if (mixRushDamage)
                    maximum = Math.Max(maximum, MaximumReachableDamage(packets, displayedHit.CriticalRate + bonusRushCriticalRate, fraction));
                if ((recipient.Lane == target.Lane ? normalMaximum : 0) + maximum >= recipient.Hp)
                    return Unavailable("EX 可能击破目标，个人 HP 归零后的提交顺序尚待结算", out reason);
            }
        }
        long maximumExDamage = MaximumReachableDamage(baseRushTotal, displayedHit.CriticalRate, fraction);
        if (mixRushDamage)
            maximumExDamage = Math.Max(maximumExDamage,
                MaximumReachableDamage(extraRushTotal, displayedHit.CriticalRate + bonusRushCriticalRate, fraction));
        if (areaTotals.Count > 0)
            maximumExDamage = areaTotals.Max(c => MaximumReachableDamage(c, displayedHit.CriticalRate, fraction));
        ClientExHitOutcomePrediction? skillHitOutcome = null;
        if (resolveExHitReactions)
        {
            long remaining = battle.EnemyTeam.Hp;
            if (projectNormal && !normalWasShielded)
            {
                if (!ClientHitOutcome.TryResolveNormalHit(battle, actor, target, normalMaximum, true, out var normalOutcome, out reason))
                    return null;
                remaining += normalOutcome.TargetHpDelta;
            }
            // On a lethal submission SetHeal is skipped. The queue and reflection are still known.
            if (hitOutcomeIssue.Length > 0) skillHitOutcome = null;
            else if (maximumExDamage < remaining)
                skillHitOutcome = new ClientExHitOutcomePrediction(damageEffectType == 101 ? skillTotal : exNetLoss, reflectedDamage);
            else if (skillTotal.Reachable(displayedHit.CriticalRate, fraction).Minimum >= remaining && remaining == battle.EnemyTeam.Hp)
                skillHitOutcome = new ClientExHitOutcomePrediction(FixedDamage(remaining), reflectedDamage);
            else hitOutcomeIssue = "队列伤害可算，致命伤害后的实际回血与反射需确认";
        }
        long maximumActionDamage = normalMaximum + maximumExDamage;
        if (sisterHpCutLimit <= maximumActionDamage)
            return Unavailable("Sister 首次暴击和敌方 HP 减伤的共同分支尚待结算", out reason);
        if (hpAbilityDamageLimit <= maximumActionDamage)
            return Unavailable("本次行动可能触发尚待结算的敌方 HP 能力", out reason);
        string? startSisterName = spendSister.Sister is { } payingSister ? ClientSisterTriggers.SisterName(payingSister) : null;
        if (rushSister != null)
        {
            string normalGrant = ClientSisterTriggers.SisterName(rushSister);
            startSisterName = startSisterName == null ? normalGrant : normalGrant + "、" + startSisterName;
        }
        if (beforeExSister.Sister is { } appliedSister)
        {
            string useSisterName = ClientSisterTriggers.SisterName(appliedSister);
            startSisterName = startSisterName is null ? useSisterName : startSisterName + "、" + useSisterName;
        }
        if (immediateRushActivation.Sister is { } crossed)
            startSisterName += "、" + ClientSisterTriggers.SisterName(crossed);
        if (enhancementName != null)
            startSisterName = startSisterName == null ? enhancementName : startSisterName + "、" + enhancementName;
        if (debuffSisterName != null)
            startSisterName = startSisterName == null ? debuffSisterName : startSisterName + "、" + debuffSisterName;
        return WithBoundExDetails(new ClientActionPrediction(skill, normal, skillTargets, skillTotal, displayedHit.EffectiveAttack,
            isFixedValue ? 1f : displayedHit.CriticalMultiplier, displayedHit.ActionMultiplier,
            hitCount, bonusMultiplier, damageEffectType, projectNormal, readyCritical?.Attack, weakPrediction,
            startSisterName,
            selfHpDamage: selfHpDamage, rushSisterActivation: afterRushActivation)
        {
            ConditionalTotals = areaTotals, ConditionSummary = condition,
            FirstSkillRush = initialRush, RushStep = skillRushStep, NeedsCriticalRush = conditionalRush,
            SkillCriticalRate = displayedHit.CriticalRate, ShieldHits = shieldHits,
            SelectedHits = selectedHits, AttackAfterSecondCriticalSister = secondCriticalAttack,
            SkillHitOutcome = skillHitOutcome, ReflectionHits = reflectionsPerGroup * hitCount, HitOutcomeIssue = hitOutcomeIssue
        });

        ClientActionPrediction WithBoundExDetails(ClientActionPrediction prediction)
        {
            if (boundBeforeEx)
                prediction.AllyExCounter = ProjectAllyExCounter(battle, actor, prediction, spendSister.Skill,
                    beforeExSister.Skill, teamTailMove);
            if (immediateRushActivation is { Sister: { } triggered, Rush: int crossing } && beforeExSister.Sister is { } source)
                prediction.ImmediateRushSisterActivation = new ClientImmediateRushSisterActivation(
                    ClientSisterTriggers.SisterName(source), ClientSisterTriggers.SisterName(triggered),
                    crossing, rushAfterNormal + rushFromSister);
            return prediction;
        }
    }

    private static ClientActionPrediction CreateSupportPrediction(SkillSnapshot skill, ClientDamagePrediction normal,
        bool hasNormalPrediction, long? selfHpDamage = null)
        => new(skill, normal, new Dictionary<int, ClientDamagePrediction>(), default, 0, 1f, 0f, 0, null, 0,
            hasNormalPrediction, selfHpDamage: selfHpDamage);

    private static bool TryProjectSelfHpDamage(BattleSnapshot battle, ActorSnapshot actor, TeamSnapshot attackingTeam,
        SkillEffectDefinition effect, int divisor, bool allowZeroHp, out long damage, out string issue)
    {
        damage = 0;
        issue = "";
        if (!ClientSpecialDamageFormula.TryCalculateHpRateDamage(effect, attackingTeam, divisor, out long debit, out int debitStun)
            || attackingTeam.Hp <= 0 || effect.Type == 106 && attackingTeam.MaxHp <= 0)
        {
            issue = "EX 自方扣血的队伍 HP 或技能参数尚未取得";
            return false;
        }
        if (debit == 0)
            return true;

        // GetSkillCorrectionDamage returns the uncorrected 105/106 packet behind an ordinary shield.
        // The ignoreBarrier submission deducts HP without consuming that shield.
        bool hasAlliedShield = battle.PlayerTeam.Barrier is not null;
        if (!hasAlliedShield && actor.ActiveEffects.Any(active => active.Type is 305 or 306 or 307 or 332 or 333 or 916))
        {
            issue = "EX 自方扣血遇到光环、反射或吸收，命中修正尚待结算";
            return false;
        }
        int stunBonus = GetStunBonus(battle.Players);
        if (debitStun != 0 || !battle.PlayerTeam.IsStunned && stunBonus > 0 && battle.PlayerTeam.Stun <= stunBonus
            || battle.PlayerTeam.WeakHpState is not { DamageBlocked: false, MinimumHp: 0 }
            || !allowZeroHp && debit >= attackingTeam.Hp || HasPlayerHpAbility(battle.Players)
            || actor.Unit.EnemySkills.Any(ability => ability.Trigger?.Type == 17 && ability.Effects.Count != 0))
        {
            issue = "EX 自方扣血可能改变队伍能力或战斗状态";
            return false;
        }
        damage = Math.Min(debit, attackingTeam.Hp);
        return true;
    }

    public static bool IsKnownSupportSkill(SkillSnapshot skill)
    {
        IReadOnlyList<SkillEffectDefinition> effects = skill.Effects;
        int immediateCount = 0;
        foreach (SkillEffectDefinition effect in effects)
        {
            if (effect.Type == 761 || IsCounterMarker(effect.Type) && effect is { Target: 1, Apply: 0, ApplyRate: 0 })
                return true; // The native loop arms this deferred marker and skips its remaining effects.
            if (!IsSupportOrDeferredEffect(effect, effects.Count) && !IsSupportForceStun(effect))
                return false;
            immediateCount++;
        }
        return immediateCount != 0;
    }

    private static bool IsCounterMarker(int type) => type is 356 or 359 or 395 or 2016 or 761;

    private static bool IsBarrierRelease(SkillEffectDefinition effect)
        => effect is { Type: 704, Target: 2, Apply: 0, ApplyRate: 0 };

    internal static bool CanCleanse(EffectSnapshot active) =>
        active.Type is >= 400 and < 600 && active.Values[3] is not (2 or 3);

    private static bool IsTimedStatus(SkillEffectDefinition effect)
        => effect.Type is 500 or 501 or 502 or 503 or 504 or 507 or 508 && effect.TimeType == 0 && effect.Time > 0;

    internal static bool IsRecipientDamageOverwrite(SkillEffectDefinition effect, IReadOnlyList<SkillEffectDefinition> prepared, int fraction)
    {
        if (effect.Type != 707 || effect.Values.Length < 5 || effect.Values[3] <= 0 || effect.Values[3] > prepared.Count)
            return false;
        SkillEffectDefinition recipient = prepared[effect.Values[3] - 1];
        // These shapes vary only the multiplier, preserving nominal stun and 110's critical-damage marker.
        return (recipient.Type is 100 or 123 || recipient.Type == 110 && effect.Apply == 33)
            && (recipient.Target is 2 or 4 || recipient.Target == 27 && effect.Apply == 12) && effect.Target == recipient.Target
            && recipient.Values.Length >= 5 && effect.Values[0] > 0
            && effect.Values[1] == recipient.Values[1] && effect.Values[2] == recipient.Values[2]
            && effect.Values[4] == recipient.Values[4]
            && (effect.Apply == 0 || effect.ApplyRate >= fraction && effect.ApplyValues.Length == 3
                && (effect.Apply is 11 or 12 or 13 or 24 or 31 or 32 or 33 or 47 or 64 or 99 or 1000 or 1001 or 1002 || effect.Apply == 48 && recipient.Target == 2));
    }

    private static int AwakeningCriticalBonus(int[] values, int uses) =>
        Math.Clamp(values[0] + values[1] * uses, 0, values[2]);

    private static bool IsDamageNeutralOverwrite(SkillEffectDefinition effect, IReadOnlyList<SkillEffectDefinition> prepared,
        int primaryEffectCount, int lastDamageIndex)
    {
        if (effect.Type is not (703 or 707 or 709) || effect.Values.Length < 4 || lastDamageIndex < 0)
            return false;
        int index = effect.Values[3] - 1;
        if (index < 0 || index >= primaryEffectCount)
            return false;
        SkillEffectDefinition recipient = prepared[index];
        if (index > lastDamageIndex && recipient.Type is 702 or 705)
            return true; // The override affects only the later movement or EX transfer.
        return effect.Type == 703 && effect.Apply == 82 && recipient.Type == 339
            && !prepared.Any(candidate => candidate.Apply is 32 or 35 && candidate.ApplyValues.Contains(339));
    }

    internal static bool IsSupportedOverwrite(SkillEffectDefinition effect, IReadOnlyList<SkillEffectDefinition> prepared, int fraction)
    {
        if (effect.Values.Length < 5 || effect.Values[3] <= 0 || effect.Values[3] > prepared.Count)
            return false;
        if (effect.Type == 707)
        {
            if (effect.ApplyRate < fraction || effect.ApplyValues.Length != 3 || effect.TimeType != 0 || effect.Time <= 0)
                return false;
            SkillEffectDefinition recipient = prepared[effect.Values[3] - 1];
            if (recipient.TimeType != 0)
                return false;
            return (effect.Target, effect.Apply, recipient.Type, recipient.Target) switch
            {
                (1, 32, 300 or 357, 1) => true,
                (1, 48, 30042, 1) or (1, 86, 30013, 1) or (1, 24 or 47, 374, 1) or (1, 93, 30009, 1) => true,
                (67, 32, 30042, 67) => effect.ApplyValues[0] == 30040,
                (4, 64, 410, 4) => effect.Values[1] == 3 && recipient.Values.ElementAtOrDefault(1) == 3,
                (4, 42, 404, 4) => effect.ApplyValues[0] == 434 && effect.ApplyValues[2] == 1,
                (2, 42, 420, 2) => effect.ApplyValues[0] == 367 && effect.ApplyValues[2] == 0,
                (2, 47 or 48, 420, 2) or (4, 24 or 47, 420, 4) => true,
                (4, 31, 426, 4) => effect.Values[1] == 3 && recipient.Values.ElementAtOrDefault(1) == 3,
                (4, 28, 410, 4) => effect.Values[1] == 1 && recipient.Values.ElementAtOrDefault(1) == 1 && effect.ApplyValues[2] == 0,
                (4, 48, 410, 4) => effect.Values[1] == 2 && recipient.Values.ElementAtOrDefault(1) == 2,
                (4, 55, 421, 4) => effect.ApplyValues[0] == 0 && effect.ApplyValues[1] == 64,
                _ => false
            };
        }
        if (effect.Type == 709)
        {
            SkillEffectDefinition recipient = prepared[effect.Values[3] - 1];
            return effect.ApplyRate >= fraction && effect.ApplyValues.Length == 3
                && (effect.Target, effect.Apply, recipient.Type, recipient.Target) is
                    (4, 48, 420, 4) or (2, 48, 100, 2) or (2, 23 or 24, 420, 2)
                    or (1, 24, 301 or 369, 1);
        }
        if (effect.Apply == 28)
            return effect.ApplyRate >= fraction && effect.ApplyValues.Length == 3 && effect.ApplyValues[2] == 0;
        return effect.Apply == 0 || effect.Apply is 2 or 3 or 5 or 15 or 18 or 23 or 24 or 27 or 30 or 31 or 35
                or 43 or 44 or 45 or 47 or 48 or 64 or 71 or 74 or 80 or 86 or 90 or 94 or 95 or 96 or 97 or 99 or 1000 or 1001 or 1002
            && effect.ApplyRate >= fraction && effect.ApplyValues.Length == 3;
    }

    private static int? ProjectCravingLevel(CravingSnapshot? state, int addedRush)
    {
        if (state is null)
            return null;
        if (!state.Enabled || state.RushInterval <= 0 || addedRush == 0)
            return state.Level;
        // AddRushCount and AddImmediateRushCount call CravingRushUpCount once per player RUSH step.
        return Math.Min(state.Maximum, state.Level + (state.RushAccumulated + addedRush) / state.RushInterval);
    }
    private static int NativeHpThreshold(long maxHp, int rate, int fraction)
        => (int)((float)maxHp * (float)((double)rate / fraction));

    private static bool? HasBadStatus(IEnumerable<EffectSnapshot> effects)
    {
        bool incomplete = false;
        foreach (EffectSnapshot effect in effects.Where(effect => effect.Type is >= 500 and < 600))
        {
            if (effect.Values.Length < 4)
                incomplete = true;
            else if (effect.Values[3] != 2)
                return true;
        }
        return incomplete ? null : false;
    }

    private static bool TryProjectOverHealBonus(BattleSnapshot battle, TeamSnapshot hpState, SkillEffectDefinition effect,
        int hitCount, bool affectsLaterTargets, out ClientDamagePrediction bonus, out string issue)
    {
        bonus = default;
        issue = "";
        if (!ClientResourceDamageFormula.TryGetOverHealDebit(
            effect, hpState, battle.Calculation.CorrectionDivisor, out long? slipDamage, out long additionalDamage))
        {
            issue = "过量治疗伤害的队伍 HP 或参数尚未取得";
            return false;
        }
        if (slipDamage is long debit && battle.PlayerTeam.WeakHpState?.DamageBlocked != true)
        {
            if ((effect.Type == 114 || affectsLaterTargets) && HasPlayerHpAbility(battle.Players))
            {
                issue = "过量治疗的 HP 扣除可能触发影响本次伤害的队伍能力";
                return false;
            }
            if (affectsLaterTargets)
            {
                if (battle.PlayerTeam.WeakHpState is null)
                {
                    issue = "过量治疗扣除时的队伍弱条状态尚未取得";
                    return false;
                }
                hpState.Hp = Math.Max(1L, hpState.Hp - debit);
            }
        }
        // The verified hit-resolution path leaves the extra packet damage unchanged.
        bonus = FixedDamage(additionalDamage * hitCount);
        return true;
    }

    private static TenkeiSnapshot? ProjectTenkei(TenkeiSnapshot? current, bool normalCausesStun)
    {
        if (current is not { Enabled: true })
            return current;

        int gain = current.PendingIncrease + (normalCausesStun ? current.IncreaseByEnemyStun : 0);
        if (gain <= 0)
            return current;

        return new TenkeiSnapshot
        {
            Enabled = true,
            Level = Math.Min(current.Level + gain, current.MaxLevel),
            MaxLevel = current.MaxLevel,
            DamageRatePerLevel = current.DamageRatePerLevel,
            IncreaseByEnemyStun = current.IncreaseByEnemyStun
        };
    }

    private static ClientActionPrediction? Unavailable(string issue, out string reason)
    {
        reason = issue;
        return null;
    }
}








