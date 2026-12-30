using System;
using System.Collections.Generic;
namespace TSKDetail.Core;

public sealed class BattleSnapshot
{
    internal BattleSnapshot Fork() => (BattleSnapshot)MemberwiseClone();

    internal BattleSnapshot ForAction(IReadOnlyList<int> order, int target)
    {
        var command = Fork();
        command.Scene = 9;
        command.AttackTeam = 0;
        command.Action = null;
        command.ManagedAttack = null;
        command.Command = new CommandSnapshot { ArrivalLanes = order, LeaderLane = order[0], TargetLane = target };
        return command;
    }
    // Set only on a preview branch, never on a captured observation.
    internal bool? SimulatedRushBonus { get; set; }
    // Preview only. -1 means no critical, 0 the normal, 1..N an EX group.
    // An observed command keeps the original probability distribution.
    internal int? SimulatedFirstCritical { get; set; }
    internal bool? SimulatedNormalBreak { get; set; }
    public DateTimeOffset CapturedAt { get; set; }
    public string ClientVersion { get; set; } = "";
    public string? ClientRulesVersion { get; set; }
    public int? ManagedCaptureSchema { get; set; }
    public string? ManagedReaderVersion { get; set; }
    public BattleRuleChange[]? RuleChanges { get; set; }
    public int GameProcessId { get; set; }
    public long BattleInstance { get; set; }
    public ActionExecutionSnapshot? Action { get; set; }
    public ManagedAttackSnapshot? ManagedAttack { get; set; }
    public int Scene { get; set; }
    public int Wave { get; set; }
    public int Turn { get; set; }
    public int Frame { get; set; }
    public int TargetId { get; set; }
    public int BattleMode { get; set; }
    public string? QuestName { get; set; }
    public string? StageName { get; set; }
    public BattleStageSnapshot? Stage { get; set; }
    public BattleScoreSnapshot? FinalScore { get; set; }

    public BattleSnapshot AtResult(DateTimeOffset capturedAt, BattleScoreSnapshot score)
    {
        // Unity may already have removed its notes by the time the result arrives.
        // Keep the last roster for the existing detail panel, never replay its command.
        var end = Fork();
        end.Scene = 28;
        end.CapturedAt = capturedAt;
        end.Command = new CommandSnapshot();
        end.Action = null;
        end.ManagedAttack = null;
        end.FinalScore = score;
        return end;
    }
    public int[]? EnemyArrivalLanes { get; set; }
    public BattleResultSnapshot? Results { get; set; }
    public int AttackTeam { get; set; }
    public int LeaderId { get; set; }
    public int? FirstSkillEnemyLane { get; set; }
    public IReadOnlyList<int>? SkillEnemyLaneOrder { get; set; }
    public bool IsTutorialPlay { get; set; }
    public int TutorialPhase { get; set; }
    public CommandSnapshot Command { get; set; } = new();
    public CalculationParameters Calculation { get; set; } = new();
    public IReadOnlyList<FieldEffectSnapshot>? FieldEffects { get; set; }
    public TeamSnapshot PlayerTeam { get; set; } = new();
    public TeamSnapshot EnemyTeam { get; set; } = new();
    public IReadOnlyList<ActorSnapshot> Players { get; set; } = Array.Empty<ActorSnapshot>();
    public IReadOnlyList<ActorSnapshot> Enemies { get; set; } = Array.Empty<ActorSnapshot>();
    public IReadOnlyList<SisterSnapshot> Sisters { get; set; } = Array.Empty<SisterSnapshot>();
}
public sealed class CommandSnapshot
{
    public int Type { get; set; }
    public bool IsSelecting { get; set; }
    public int LeaderIndex { get; set; } = -1;
    public int TargetIndex { get; set; } = -1;
    public int? LeaderLane { get; set; }
    public int? TargetLane { get; set; }
    public IReadOnlyList<int>? ArrivalLanes { get; set; }
}
public sealed class CalculationParameters
{
    public int ProbabilityDivisor { get; set; }
    public int CorrectionDivisor { get; set; }
    public int RushBaseRate { get; set; }
    public int[]? SkillGaugeBits { get; set; }
    public int[]? SkillGaugeGains { get; set; }
    public int BoostRate { get; set; }
    public IReadOnlyList<RushCorrection> RushCorrections { get; set; } = Array.Empty<RushCorrection>();
    public IReadOnlyList<int[]> PlayerAbilityCompatibilities { get; set; } = Array.Empty<int[]>();
    public IReadOnlyList<int[]> EnemyAbilityCompatibilities { get; set; } = Array.Empty<int[]>();
    public IReadOnlyList<float> AttributeOffsets { get; set; } = Array.Empty<float>();
    public IReadOnlyList<float> UnisonOffsets { get; set; } = Array.Empty<float>();
    public IReadOnlyList<float> RumbleOffsets { get; set; } = Array.Empty<float>();
    public IReadOnlyList<float>? NormalDownRecoveryOffsets { get; set; }
    public int? SpeedSettingAtStart { get; set; }
    public int? AutoSettingAtStart { get; set; }
}
public sealed class RushCorrection
{
    public int Minimum { get; set; }
    public int Maximum { get; set; }
    public int Rate { get; set; }
}
// These are observed fields. A queue can include an earlier normal, several actors,
// or a single combined amount. Its entries are not necessarily individual EX hits.
public sealed class TeamDamageSnapshot
{
    public long[]? AddedDamage { get; set; }
    public int? QueueVersion { get; set; }
    public long OneHitDamage { get; set; }
    public long TotalDamage { get; set; }
    public long TotalSkillDamage { get; set; }
    public int SkillHitCount { get; set; }
    public int TotalSkillCount { get; set; }
    public long? TotalReceivedDamage { get; set; }
    public long TotalSkillBarrierDamage { get; set; }
}

public sealed class BattleResultSnapshot
{
    public int ActionCount { get; set; }
    public int RumbleCount { get; set; }
    public int RumbleWins { get; set; }
    public int UnisonCount { get; set; }
    public int ChargeCount { get; set; }
    public int BreakCount { get; set; }
    public int SisterUses { get; set; }
    public long Overkill { get; set; }
    public UnitResultSnapshot?[] Units { get; set; } = Array.Empty<UnitResultSnapshot?>();
    public WaveResultSnapshot[] Waves { get; set; } = Array.Empty<WaveResultSnapshot>();
}

public sealed class UnitResultSnapshot
{
    public int UnitId { get; set; }
    public int Ex1 { get; set; }
    public int Ex2 { get; set; }
    public int Unisons { get; set; }
    public long Damage { get; set; }
}

public sealed class WaveResultSnapshot
{
    public long EnemyHp { get; set; }
    public int Defeats { get; set; }
    public long TotalDamage { get; set; }
    public int Turn { get; set; }
}

public sealed class ManagedAttackSnapshot
{
    public bool UsingEx { get; set; }
    public int ExSkillIndex { get; set; }
    public int AttackerCount { get; set; }
    public bool? CanSkill { get; set; }
    public int? SelectionLane { get; set; }
    public int? VisibleSlots { get; set; }
    public ManagedNoteReference?[]? Attackers { get; set; }
    public ManagedNoteReference?[]? UnisonAttackers { get; set; }
    public ManagedNoteReference? Target { get; set; }
}

public sealed class ManagedNoteReference
{
    public int Lane { get; set; }
    public int UnitId { get; set; }
}

public sealed class TeamSnapshot
{
    internal TeamSnapshot Fork() => (TeamSnapshot)MemberwiseClone();
    public TeamDamageSnapshot? Damage { get; set; }
    public long Hp { get; set; }
    public long MaxHp { get; set; }
    public int? RemainingDefeats { get; set; }
    public int Stun { get; set; }
    public int MaxStun { get; set; }
    public int Ex { get; set; }
    public int MaxEx { get; set; }
    public int SkillSubEx { get; set; }
    public int FieldSubEx { get; set; }
    public int? BeforeSkillEx { get; set; }
    public int? UsedEx { get; set; }
    public int StunGaugeZeroCount { get; set; }
    public long OverHealCount { get; set; }
    public int MagiTrickEx { get; set; }
    public int RumbleLoseStunCount { get; set; }
    public IReadOnlyDictionary<int, int[]>? Resonance { get; set; }
    public int EffectiveEx => Ex + 100 * (SkillSubEx + FieldSubEx);
    public int Rush { get; set; }
    public bool IsStunned { get; set; }
    // Initial barrier gauge value used by the client UI. Barrier carries the active state.
    public int BarrierHp { get; set; }
    public int OverHealRate { get; set; }
    public int ActionCount { get; set; }
    public long OverHealValue { get; set; }
    public BarrierSnapshot? Barrier { get; set; }
    public bool? HasFlameWorld { get; set; }
    public EffectSnapshot? FlameWorld { get; set; }
    public int? FlameWorldInsideCount { get; set; }
    public SumizomeSnapshot? Sumizome { get; set; }
    public WeakHpSnapshot? WeakHpState { get; set; }
    public WeakGaugeSnapshot? WeakGauge { get; set; }
    // Observed phase inputs and raw pre-break flag, independent of resolved HP rules.
    public WeakGaugeRawSnapshot? WeakGaugeRaw { get; set; }
    public IReadOnlyList<TeamRaceMemberSnapshot>? RaceMembers { get; set; }
    public int? UnisonCtMemberCount { get; set; }
    public int? ElementalBrandLevel { get; set; }
    public int[]? FirstElementalBrandValues { get; set; }
    public ElementalBrandProgressSnapshot? ElementalBrandProgress { get; set; }
}
public sealed class ElementalBrandProgressSnapshot
{
    public int MaxLevel { get; set; }
    public int FragmentGoal { get; set; }
    public IReadOnlyList<int> Fragments { get; set; } = Array.Empty<int>();
    public IReadOnlyList<int> OwnerLanes { get; set; } = Array.Empty<int>();
}
// Getters are read together on the game thread. They describe this particular
// Note, before any projected effects, charge changes or future RUSH increments.
public sealed class ObservedPanelSnapshot
{
    public int BaseAttack { get; set; }
    public int Attack { get; set; }
    public int Critical { get; set; }
    public float CriticalMultiplier { get; set; }
    public int Rush { get; set; }
    public int Weight { get; set; }
}

public sealed class ActorSnapshot
{
    public int Lane { get; set; }
    public UnitParameters Unit { get; set; } = new();
    public bool IsDead { get; set; }
    public bool IsDefeated { get; set; }
    public bool IsStunned { get; set; }
    public bool IsModeAlt { get; set; }
    public int StunWt { get; set; }
    public int? StunCount { get; set; }
    public int? NormalStunCount { get; set; }
    public int? MajestyCount { get; set; }
    public int? DominationLevel { get; set; }
    public bool? IsUnisonActive { get; set; }
    public bool IsMochi { get; set; }
    public int MochiCount { get; set; }
    public bool IsNoteTutorial { get; set; }
    public RaceSnapshot? RaceState { get; set; }
    public AttributeSnapshot? AttributeState { get; set; }
    public TenkeiSnapshot? TenkeiState { get; set; }
    public DelusionSnapshot? Delusion { get; set; }
    public CravingSnapshot? Craving { get; set; }
    public HolyBellSnapshot? HolyBell { get; set; }
    public int? Renki { get; set; }
    public int RenkiMaximum { get; set; }
    public int? SumiLevel { get; set; }
    public int SumiMaximum { get; set; }
    public int[]? LastSumiFronts { get; set; }
    public ReincarnationSnapshot? Reincarnation { get; set; }
    public IReadOnlyList<PresentNoteSnapshot>? PresentNotes { get; set; }
    public int? NoteBattleMode { get; set; }
    public int ForceStunSource { get; set; }
    public ManagedNoteReference? ForceStunAttacker { get; set; }
    public int? CollapseCount { get; set; }
    public int? ExplosionLevel { get; set; }
    public int ExplosionMax { get; set; }
    public bool ExCritical { get; set; }
    public ObservedPanelSnapshot? ObservedPanel { get; set; }
    public int StarPowerMask { get; set; }
    public int KnockBack { get; set; }
    public int ExKnockBack { get; set; }
    public bool ReservedBomb { get; set; }
    public bool ReservedShb { get; set; }
    public bool ReservedMagicMist { get; set; }
    public bool MagicMist { get; set; }
    public IReadOnlyList<PassiveSnapshot>? EnemyAbilities { get; set; }
    public long Hp { get; set; }
    public long MaxHp { get; set; }
    public int ActionCount { get; set; }
    public int Ct { get; set; }
    public int NoteStatus { get; set; }
    public int RemainingNotes { get; set; }
    public int CurrentSpeed { get; set; }
    public int SelectedSkillId { get; set; }
    public IReadOnlyList<int> SkillCooldowns { get; set; } = Array.Empty<int>();
    public IReadOnlyList<int> SkillUseCounts { get; set; } = Array.Empty<int>();
    public AwakeningSnapshot? Awakening { get; set; }
    public DefenceCorrection? DefenceCorrection { get; set; }
    public IReadOnlyList<EffectSnapshot> ActiveEffects { get; set; } = Array.Empty<EffectSnapshot>();
    public IReadOnlyList<PassiveSnapshot> PassiveEffects { get; set; } = Array.Empty<PassiveSnapshot>();
    public IReadOnlyList<EffectSnapshot> QueuedEffects { get; set; } = Array.Empty<EffectSnapshot>();

    internal ActorSnapshot WithActiveEffects(IReadOnlyList<EffectSnapshot> effects, AttributeSnapshot? attribute)
    {
        var copy = (ActorSnapshot)MemberwiseClone();
        copy.ObservedPanel = null;
        copy.ActiveEffects = effects;
        copy.AttributeState = attribute;
        return copy;
    }
}
public sealed class AwakeningSnapshot
{
    public bool IsAwakened { get; set; }
    public int Gauge { get; set; }
    public int MaxGauge { get; set; }
    public int Uses { get; set; }
    public int Releases { get; set; }
    public int Ct { get; set; }
    public int Turn { get; set; }
}
public sealed class DefenceCorrection
{
    public int StunResistRate { get; set; }
    public int RushRetentionRate { get; set; }
    public int RushDecreaseCount { get; set; }
    public int AttackStunGaugeDecreaseRate { get; set; }
    public int AttackStunGaugeDecrease { get; set; }
    public int TakenDamageExGaugeIncrease { get; set; }
}
public sealed class SisterSnapshot
{
    internal SisterSnapshot Fork() => (SisterSnapshot)MemberwiseClone();
    internal int GaugeSpread { get; set; }
    internal bool? SimulatedHighGain { get; set; }
    public int Gauge { get; set; }
    public int MaxGauge { get; set; }
    public IReadOnlyList<SisterGaugeIncreaseRule>? GaugeIncreaseRules { get; set; }
    public int? NormalAttackGaugeGainMinimum { get; set; }
    public int? NormalAttackGaugeGainMaximum { get; set; }
    public int? NormalAttackGaugeGainRuleCount { get; set; }
    public int SkillUses { get; set; }
    public UnitParameters Unit { get; set; } = new();
}

public sealed class SisterGaugeIncreaseRule
{
    public int Event { get; set; }
    // Preserved from the native record. CheckActiveSkillGauge does not read it.
    public int ConditionValue { get; set; }
    public int Minimum { get; set; }
    public int MaximumExclusive { get; set; }
    public int MaximumGain() => Math.Max(Minimum, MaximumExclusive - 1);
}

// Values supplied by the client to battle, before Note-derived effects.
public sealed class UnitParameters
{
    public int Id { get; set; }
    public string CharacterName { get; set; } = "";
    public string UnitName { get; set; } = "";
    public int AttackKind { get; set; }
    public int Attribute { get; set; }
    public int Camp { get; set; }
    public int Role { get; set; }
    public int Hp { get; set; }
    public int Attack { get; set; }
    public int Critical { get; set; }
    public int InitialEx { get; set; }
    public int MaxEx { get; set; }
    public int ExGain { get; set; }
    public int InitialCtMinimum { get; set; }
    public int InitialCtMaximum { get; set; }
    public int CtMinimum { get; set; }
    public int CtMaximum { get; set; }
    public int ChargeWt { get; set; }
    public int ChargeExRate { get; set; }
    public int ChargeAttackExRate { get; set; }
    public int Size { get; set; }
    public int Weight { get; set; }
    public int? DownRecoveryTime { get; set; }
    public int? DownRecoveryType { get; set; }
    public BadStatusResistanceSnapshot? BadStatusResistance { get; set; }
    public int SkillCost { get; set; }
    public int IllustId { get; set; }
    public int RumbleWinWt { get; set; }
    public int RumbleLoseWt { get; set; }
    public int Affiliation { get; set; }
    public IReadOnlyList<int>? Affiliations { get; set; }
    public IReadOnlyList<SkillSnapshot> Skills { get; set; } = Array.Empty<SkillSnapshot>();
    public IReadOnlyList<SkillSnapshot> EquipmentSkills { get; set; } = Array.Empty<SkillSnapshot>();
    public IReadOnlyList<SkillSnapshot> EnemySkills { get; set; } = Array.Empty<SkillSnapshot>();
    public SpecificGaugeDefinition? SpecificGauge { get; set; }
    public IReadOnlyList<SkillSnapshot> SpecificSkills { get; set; } = Array.Empty<SkillSnapshot>();
    public IReadOnlyList<SkillSnapshot> SisterActiveSkills { get; set; } = Array.Empty<SkillSnapshot>();
    public IReadOnlyList<SkillSnapshot> SisterSupportSkills { get; set; } = Array.Empty<SkillSnapshot>();
    public IReadOnlyList<SkillSnapshot> WeakGaugeSkills { get; set; } = Array.Empty<SkillSnapshot>();
    public IReadOnlyList<SkillSnapshot> WeakGaugeSpecialSkills { get; set; } = Array.Empty<SkillSnapshot>();
}
// Native resistance levels before active 310/315 corrections; missing historical data stays null on UnitParameters.
public sealed class BadStatusResistanceSnapshot
{
    public int Poison { get; set; }
    public int Paralysis { get; set; }
    public int Confusion { get; set; }
    public int Atrophy { get; set; }
    public int Seal { get; set; }
    public int Burn { get; set; }
    public int Frostbite { get; set; }
}
public sealed class SkillSnapshot
{
    public int MasterId { get; set; }
    public int Id { get; set; }
    public int WeakId { get; set; }
    public int SpecialId { get; set; }
    public int DataType { get; set; }
    public int SisterType { get; set; }
    public string Name { get; set; } = "";
    public string Description { get; set; } = "";
    public int Level { get; set; }
    public int MaxLevel { get; set; }
    public int Cost { get; set; }
    public int Unlock { get; set; }
    public int Cooldown { get; set; }
    public TriggerDefinition? Trigger { get; set; }
    public IReadOnlyList<SkillEffectDefinition> Effects { get; set; } = Array.Empty<SkillEffectDefinition>();
}
public sealed class TriggerDefinition
{
    public int Type { get; set; }
    public int Rate { get; set; }
    public int[] Values { get; set; } = Array.Empty<int>();
}
public sealed class SkillEffectDefinition
{
    public int Id { get; set; }
    public int Type { get; set; }
    public int[] Values { get; set; } = Array.Empty<int>();
    public int TimeType { get; set; }
    public int Time { get; set; }
    public int Target { get; set; }
    public int[] TargetValues { get; set; } = Array.Empty<int>();
    public int Apply { get; set; }
    public int ApplyRate { get; set; }
    public int[] ApplyValues { get; set; } = Array.Empty<int>();
}
public sealed class EffectSnapshot
{
    internal bool? CanEnhanceAttack()
    {
        // AttackBuffEffectUp2 checks the fourth value, not the duration.
        // A 9999-CT awakening grant with V4=3 is eligible. Opening V4=2 is not.
        if (IsApplyAttackBuffUp || !ClientSisterTriggers.IsAttackRate(Type)) return false;
        return Values.Length >= 4 ? Values[3] != 2 : null;
    }

    internal EffectSnapshot EnhanceAttack(SkillEffectDefinition enhancement, int divisor)
    {
        if (CanEnhanceAttack() != true) return this;
        var next = (EffectSnapshot)MemberwiseClone();
        next.SkillEffectValue += enhancement.Values[0];
        if (TimeType == 0)
            next.Time = (int)Math.Ceiling(Time + Time * ClientDamageFormula.BattleRate(enhancement.Values[1], divisor));
        next.IsApplyAttackBuffUp = true;
        return next;
    }

    internal EffectSnapshot WithRushProgress(int basis, int time)
    {
        var next = (EffectSnapshot)MemberwiseClone();
        next.RushBaseCount = basis;
        next.Time = time;
        return next;
    }

    internal EffectSnapshot WithRemainingUses(int count)
    {
        var next = (EffectSnapshot)MemberwiseClone();
        next.Values = (int[])Values.Clone();
        next.Values[0] = count;
        return next;
    }
    public ulong InstanceAddress { get; set; }
    public int Id { get; set; }
    public int Type { get; set; }
    public int Target { get; set; }
    public int[] TargetValues { get; set; } = Array.Empty<int>();
    public int TimeType { get; set; }
    public int Time { get; set; }
    public int TimeMaximum { get; set; }
    public int[] Values { get; set; } = Array.Empty<int>();
    public int Apply { get; set; }
    public int ApplyRate { get; set; }
    public int[] ApplyValues { get; set; } = Array.Empty<int>();
    public int Trigger { get; set; }
    public int TriggerRate { get; set; }
    public int[] TriggerValues { get; set; } = Array.Empty<int>();
    public int PassiveCooldown { get; set; }
    public int SkillEffectValue { get; set; }
    public bool Suppressed { get; set; }
    public int RushBaseCount { get; set; }
    public int? SourceUnitId { get; set; }
    public int? SourceLane { get; set; }
    public int? SourceSisterId { get; set; }
    public int? SisterUses { get; set; }
    public int? ReferenceBaseAttack { get; set; }
    public bool IsCopy { get; set; }
    public bool IsApplyAttackBuffUp { get; set; }
    public bool IsProhibited { get; set; }
    public bool IsUsed { get; set; }
    public int IconPriority { get; set; }
}

public sealed class FieldEffectSnapshot
{
    public int Id { get; set; }
    public string Name { get; set; } = "";
    public string Detail { get; set; } = "";
    public string ConditionText { get; set; } = "";
    public int TargetType { get; set; }
    public int Condition { get; set; }
    public int[] ConditionValues { get; set; } = Array.Empty<int>();
    public int Type { get; set; }
    public int[] Values { get; set; } = Array.Empty<int>();
}
public sealed class PassiveSnapshot
{
    public bool IsExecuting { get; set; }
    public EffectSnapshot? Effect { get; set; }
}


public sealed class RaceSnapshot
{
    public int? AdditionalRace { get; set; }
}
public sealed class BarrierSnapshot
{
    internal BarrierSnapshot Fork() => (BarrierSnapshot)MemberwiseClone();
    public int Type { get; set; }
    public long Value { get; set; }
    public int Time { get; set; }
    public int Release { get; set; }
    public IReadOnlyList<SkillSnapshot>? CounterSkills { get; set; }
    public int? SourceUnitId { get; set; }
    public int? SourceLane { get; set; }
}

public sealed class SpecificGaugeDefinition
{
    public int ResumeType { get; set; }
    public int ResumeValue { get; set; }
    public int[][]? ResumeList { get; set; }
    public int CumulativeType { get; set; }
    public int[]? CumulativeValues { get; set; }
    public IReadOnlyList<SpecificEffectDefinition> Effects { get; set; } = Array.Empty<SpecificEffectDefinition>();
    public IReadOnlyList<SpecificGaugeRule>? Increase { get; set; }
    public IReadOnlyList<SpecificGaugeRule>? Decrease { get; set; }
}
public sealed class SpecificEffectDefinition
{
    public int Type { get; set; }
    public int Value1 { get; set; }
    public int Value2 { get; set; }
}

public sealed class AttributeSnapshot
{
    public int? AdditionalAttribute { get; set; }
}
public sealed class SpecificGaugeRule
{
    public int Type { get; set; }
    public int Value1 { get; set; }
    public int Value2 { get; set; }
    public int Value3 { get; set; }
    public int Gain { get; set; }
}





public sealed class ReincarnationSnapshot
{
    public bool Enabled { get; set; }
    public int Level { get; set; }
    public int Maximum { get; set; }
    public int AwakeningIncrement { get; set; }
}

public sealed class DelusionSnapshot
{
    public bool Enabled { get; set; }
    public int Level { get; set; }
    public int Maximum { get; set; }
    public int AwakeningIncrement { get; set; }
}

public sealed class CravingSnapshot
{
    public bool Enabled { get; set; }
    public int Level { get; set; }
    public int Maximum { get; set; }
    public int RushInterval { get; set; }
    public int RushAccumulated { get; set; }
}

public sealed class SumizomeSnapshot
{
    public int CasterLane { get; set; }
    public int CasterUnitId { get; set; }
    public int InitialFront { get; set; }
    public int StunRatePerLevel { get; set; }
    public int Level { get; set; }
    public int[] Lanes { get; set; } = Array.Empty<int>();
    public int[] Fronts { get; set; } = Array.Empty<int>();
}

public sealed class HolyBellSnapshot
{
    public bool Enabled { get; set; }
    public int Level { get; set; }
    public int Maximum { get; set; }
}

public sealed class PresentNoteSnapshot
{
    public int Id { get; set; }
    public int Position { get; set; }
    public int CasterLane { get; set; }
    public int CasterUnitId { get; set; }
    public bool IsReserved { get; set; }
    public EffectSnapshot? Effect { get; set; }
}

public sealed class TenkeiSnapshot
{
    public bool Enabled { get; set; }
    public int Level { get; set; }
    public int MaxLevel { get; set; }
    public int IncreaseByEnemyStun { get; set; }
    public int DamageRatePerLevel { get; set; }
    public int PendingIncrease { get; set; }
    public int StunDamageRate => Enabled ? Level * DamageRatePerLevel : 0;
}



public sealed class WeakGaugeRawSnapshot
{
    public bool IsPreBreak { get; set; }
    public IReadOnlyList<WeakGaugePhaseSnapshot?> Phases { get; set; } = Array.Empty<WeakGaugePhaseSnapshot?>();
}

public sealed class WeakGaugePhaseSnapshot
{
    public long? Maximum { get; set; }
    public IReadOnlyList<WeakGaugeTriggerSnapshot?>? Triggers { get; set; }
    public int? GaugeId { get; set; }
    public int WeakSkillId { get; set; }
    public int SpecialSkillId { get; set; }
    public int RecoveryTime { get; set; }
    public int DecreaseLimit { get; set; }
    public string? Detail { get; set; }
    public IReadOnlyList<WeakGaugeDecreaseSnapshot> Decreases { get; set; } = Array.Empty<WeakGaugeDecreaseSnapshot>();
    public int[] CoefficientTypes { get; set; } = Array.Empty<int>();
    public int[] CoefficientRates { get; set; } = Array.Empty<int>();
    public WeakTechniqueTrigger[] SpecialTriggers { get; set; } = Array.Empty<WeakTechniqueTrigger>();
}

public sealed class WeakTechniqueTrigger
{
    public int Type { get; set; }
    public int Value { get; set; }
}

public sealed class WeakGaugeTriggerSnapshot
{
    public int Type { get; set; }
    public long Value1 { get; set; }
    public long Value2 { get; set; }
    public long Value3 { get; set; }
    public string? WarningText { get; set; }
    public string? DecreaseConditionText { get; set; }
}

public sealed class WeakGaugeSnapshot
{
    internal WeakGaugeSnapshot Fork() => (WeakGaugeSnapshot)MemberwiseClone();
    public int? GaugeId { get; set; }
    public long Value { get; set; }
    public long Maximum { get; set; }
    public long? MinimumHpAfterBreak { get; set; }
    public bool IsWarning { get; set; }
    public bool? IsBreaking { get; set; } = false;
    public bool IsBroken { get; set; }
    public int WarningLimit { get; set; }
    public int WarningElapsedCt { get; set; }
    public int BreakElapsedCt { get; set; }
    public int RecoveryTime { get; set; }
    public int DecreaseLimit { get; set; }
    public int? BossLane { get; set; }
    public int? FirstTeamLane { get; set; }
    public int WeakSkillId { get; set; }
    public int SpecialSkillId { get; set; }
    public string Detail { get; set; } = "";
    public IReadOnlyList<WeakGaugeDecreaseSnapshot> Decreases { get; set; } = Array.Empty<WeakGaugeDecreaseSnapshot>();
    public IReadOnlyList<int> CoefficientRates { get; set; } = Array.Empty<int>();
}

public sealed class WeakGaugeDecreaseSnapshot
{
    public int Type { get; set; }
    public int Value { get; set; }
    public int MatchBits { get; set; }
    public int Value3 { get; set; }
    public int Count { get; set; }
}
public sealed class WeakHpSnapshot
{
    public bool DamageBlocked { get; set; }
    public long MinimumHp { get; set; }
}



// Public battle identities and counters only; process addresses remain inside the reader.
public sealed class ActionExecutionSnapshot
{
    public long NormalSequence { get; set; }
    public long ExSequence { get; set; }
    public int AttackerCount { get; set; }
    public IReadOnlyList<int> RemainingActorLanes { get; set; } = Array.Empty<int>();
    public int? CurrentActorLane { get; set; }
    public int? TargetLane { get; set; }
    public bool ExSelected { get; set; }
    public int? SelectedExSlot { get; set; }
    public int? ExActorLane { get; set; }
    public bool ExCutinBound { get; set; }
    public int? NormalActorLane { get; set; }
    public int? NormalTargetLane { get; set; }
    public bool NormalIsPlayer { get; set; }
    public long? NormalRawDamage { get; set; }
    public bool? NormalCritical { get; set; }
    public int EnemyDamageCount { get; set; }
    public int EnemyDamageVersion { get; set; }
    public long EnemyRecordedDamage { get; set; }
}


