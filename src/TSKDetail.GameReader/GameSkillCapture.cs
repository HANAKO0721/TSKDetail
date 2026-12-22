using Il2CppInterop.Runtime.InteropTypes;
using Il2CppInterop.Runtime.InteropTypes.Arrays;
using TKS.Network.Domain;
using TSKDetail.Core;

namespace TSKDetail.GameReader;

internal static class GameSkillCapture
{
    internal static SkillSnapshot Read(BattleStartSkillDatumEntity skill)
    {
        BattleStartTriggerEntity? trigger = skill.trigger;
        return new SkillSnapshot
        {
            MasterId = skill.m_skill_id,
            Id = skill.skill_id,
            WeakId = skill.weak_skill_id,
            SpecialId = skill.special_skill_id,
            DataType = skill.skill_data_type,
            SisterType = skill.sister_skill_type,
            Name = skill.skill_name ?? "",
            Description = skill.detail ?? "",
            Level = skill.lv,
            MaxLevel = skill.max_lv,
            Cost = skill.cost_ex_gauge,
            Unlock = skill.is_unlock,
            Cooldown = skill.cool_time,
            Trigger = trigger is null ? null : new TriggerDefinition
            {
                Type = trigger.type,
                Rate = trigger.rate,
                Values = new[] { trigger.value_1, trigger.value_2, trigger.value_3 }
            },
            Effects = ReadArray(skill.skill_effect, ReadDefinition)
        };
    }

    internal static EffectSnapshot ReadEffect(TSKBattleSkillData effect)
    {
        TSKBattleNote? source = effect.Note;
        var sister = effect.SisterUnit;
        return new EffectSnapshot
        {
            Id = effect.ID,
            Type = (int)effect.Type,
            Target = (int)effect.SkillTarget,
            TargetValues = new[] { effect.SkillTargetValue, effect.SkillTargetValue2, effect.SkillTargetValue3 },
            TimeType = (int)effect.TimeType,
            Time = effect.Time,
            TimeMaximum = effect.TimeMax,
            Values = new[] { effect.SkillValue1, effect.SkillValue2, effect.SkillValue3, effect.SkillValue4, effect.SkillValue5 },
            Apply = (int)effect.Apply,
            ApplyRate = effect.ApplyRate,
            ApplyValues = ReadList(effect.ApplyValueList, value => value),
            Trigger = (int)effect.Trigger,
            TriggerRate = effect.TriggerRate,
            TriggerValues = new[] { effect.TriggerValue1, effect.TriggerValue2, effect.TriggerValue3 },
            PassiveCooldown = effect.PassiveCoolTime,
            SkillEffectValue = effect.SkillEffectValue,
            Suppressed = effect.IsEffectSuppressed,
            RushBaseCount = effect.RushBaseCount,
            SourceUnitId = source?.UnitData?.Id ?? sister?.UnitData?.Id,
            SourceSisterId = sister?.UnitData?.Id,
            SisterUses = sister?.ActiveSkillUsesCount,
            ReferenceBaseAttack = (int)effect.Type == 337 && source && source!.UnitData != null ? source.GetBaseAttack() : null,
            SourceLane = source?.LaneId,
            IsCopy = effect.IsCopy,
            IsApplyAttackBuffUp = effect.IsApplyAttackBuffUp,
            IsProhibited = effect.IsProhibited,
            IsUsed = effect.IsUsed,
            IconPriority = effect.IconPriority
        };
    }

    internal static PassiveSnapshot ReadPassive(TSKBattleSkillPassive passive)
    {
        TSKBattleSkillData? effect = passive.GetSkillData;
        return new PassiveSnapshot
        {
            IsExecuting = passive.isExecute,
            Effect = effect is null ? null : ReadEffect(effect)
        };
    }

    internal static SpecificGaugeDefinition? ReadSpecificGauge(BattleStartSpecificGaugeData? gauge) =>
        gauge is null ? null : new SpecificGaugeDefinition
        {
            ResumeType = gauge.resume_type, ResumeValue = gauge.resume_value,
            ResumeList = ReadArray(gauge.resume_list, rule => new[] { rule.resume_type, rule.resume_value_1, rule.resume_value_2, rule.resume_value_3 }),
            CumulativeType = gauge.trans_cumulative_effect_type,
            CumulativeValues = new[] { gauge.trans_cumulative_effect_value_1, gauge.trans_cumulative_effect_value_2, gauge.trans_cumulative_effect_value_3 },
            Effects = ReadArray(gauge.effect_list, effect => new SpecificEffectDefinition
            {
                Type = effect.effect_type,
                Value1 = effect.effect_value_1,
                Value2 = effect.effect_value_2
            }),
            Increase = ReadArray(gauge.increase, ReadGaugeRule),
            Decrease = ReadArray(gauge.decrease, ReadGaugeRule)
        };

    internal static TResult[] ReadList<TSource, TResult>(
        Il2CppSystem.Collections.Generic.List<TSource>? list, Func<TSource, TResult> read)
    {
        if (list is null || list.Count == 0)
            return Array.Empty<TResult>();
        var result = new TResult[list.Count];
        for (int i = 0; i < result.Length; i++)
            result[i] = read(list[i]);
        return result;
    }

    internal static TResult[] ReadArray<TSource, TResult>(Il2CppReferenceArray<TSource>? array, Func<TSource, TResult> read)
        where TSource : Il2CppObjectBase
    {
        if (array is null || array.Length == 0)
            return Array.Empty<TResult>();
        var result = new TResult[array.Length];
        for (int i = 0; i < result.Length; i++)
            result[i] = read(array[i]);
        return result;
    }

    private static SkillEffectDefinition ReadDefinition(BattleStartSkillEffectEntity effect) => new()
    {
        Id = effect.effect_id,
        Type = effect.effect_type,
        Values = new[] { effect.effect_value_1, effect.effect_value_2, effect.effect_value_3, effect.effect_value_4, effect.effect_value_5 },
        TimeType = effect.effect_time_type,
        Time = effect.effect_time,
        Target = effect.effect_target_type,
        TargetValues = new[] { effect.effect_target_value, effect.effect_target_value_2, effect.effect_target_value_3 },
        Apply = effect.apply_type,
        ApplyRate = effect.apply_rate,
        ApplyValues = new[] { effect.apply_value_1, effect.apply_value_2, effect.apply_value_3 }
    };

    private static SpecificGaugeRule ReadGaugeRule(BattleStartSpecificGauge rule) => new()
    {
        Type = rule.condition_type,
        Value1 = rule.condition_value,
        Value2 = rule.condition_value_2,
        Value3 = rule.condition_value_3,
        Gain = rule.value
    };
}
