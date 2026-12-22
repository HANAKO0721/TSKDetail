namespace TSKDetail.Core;

public sealed class ClientAllyExCounterForecast
{
    internal ClientAllyExCounterForecast(int sourceLane, int sourceUnitId, IReadOnlyList<ClientHitCounterProjection> counters,
        string issue, bool includesSisterMove)
    {
        SourceLane = sourceLane;
        SourceUnitId = sourceUnitId;
        Counters = counters;
        Issue = issue;
        IncludesSisterMove = includesSisterMove;
    }

    public int SourceLane { get; }
    public int SourceUnitId { get; }
    public IReadOnlyList<ClientHitCounterProjection> Counters { get; }
    public string Issue { get; }
    public bool IncludesSisterMove { get; }
}

public sealed partial class ClientActionPrediction
{
    private static ClientAllyExCounterForecast? ProjectAllyExCounter(BattleSnapshot battle, ActorSnapshot caster,
        ClientActionPrediction prediction, SkillSnapshot? spendSister, SkillSnapshot? beforeExSister,
        (int First, int Second)? teamTailMove)
    {
        // The native cast tail calls each other Note once if its 30022 list is nonempty.
        ActorSnapshot? owner = battle.Players.FirstOrDefault(note => note.Lane != caster.Lane
            && note.ActiveEffects.Any(effect => effect.Type == 30022)
            && note.ActiveEffects.Any(effect => effect.Type is 356 or 359));
        if (owner is null)
            return null;

        var priorRaceMove = ReadSelectedSisterMove(beforeExSister);
        string? stateIssue = AllyExCounterIssue(battle, owner, prediction, spendSister,
            priorRaceMove.HasValue ? null : beforeExSister, teamTailMove.HasValue, out string? positionIssue);
        string issue = stateIssue ?? "";
        IReadOnlyList<ClientHitCounterProjection> counters = stateIssue is null
            ? ClientHitOutcome.ProjectHitCounters(battle, owner, true, null, null, ref issue,
                projectMovement: positionIssue is null, priorRaceMove: priorRaceMove, priorTeamMove: teamTailMove)
            : Array.Empty<ClientHitCounterProjection>();
        if (positionIssue is not null && counters.Any(counter => counter.EffectType == 705))
            issue = issue.Length == 0 ? positionIssue : $"{positionIssue} · {issue}";
        return new ClientAllyExCounterForecast(owner.Lane, owner.Unit.Id, counters, issue,
            priorRaceMove.HasValue && counters.Any(counter => counter.Movements.Count > 0));
    }

    private static (int First, int Second)? ReadTeamTailMove(SkillSnapshot skill, ActorSnapshot caster, int equipmentSlot)
    {
        var effects = skill.Effects;
        if (caster.RemainingNotes != 0 || effects.Count < 2 ||
            effects.Last() is not { Type: 705, Target: 3, Apply: 0, ApplyRate: 0, TimeType: 0, Time: 0 }) return null;
        var prefix = effects.Take(effects.Count - 1);
        if (!prefix.Any(e => e is { Type: 100, Target: 2, Apply: 0, ApplyRate: 0 }) ||
            prefix.Any(e => e.Type is not (1 or 100 or 300))) return null;
        var move = ClientDamageFormula.PrepareSkillEffect(effects[^1], equipmentSlot, effects.Count, caster.ActiveEffects);
        int[] v = move.Values;
        // The movement projection carries the two possible integer endpoints.
        if (v.Length < 5 || v[0] < 0 || v[1] < v[0] || v[1] - v[0] > 1 || (v[2], v[3], v[4]) != (0, 0, 0))
            return null;
        return (v[0], v[1]);
    }

    private static (int RaceMask, int Distance)? ReadSelectedSisterMove(SkillSnapshot? skill)
    {
        if (skill is not { Trigger: { Type: 14, Rate: 10_000 }, Effects.Count: 2 }
            || skill.Effects[0] is not { Type: 30009, Target: 3, Apply: 0, ApplyRate: 0 })
            return null;

        // Target 50 combines attribute and race masks. This path resolves a race-only move.
        var move = skill.Effects[1];
        if (move is not { Type: 705, Target: 50, Apply: 0, ApplyRate: 0, TimeType: 0, Time: 0,
            TargetValues.Length: 3, Values.Length: 5 }
            || move.TargetValues[0] != 0 || move.TargetValues[1] is < 1 or > 7 || move.TargetValues[2] != 0
            || move.Values[0] <= 0 || move.Values[0] != move.Values[1]
            || (move.Values[2], move.Values[3], move.Values[4]) != (0, 0, 0)) return null;
        return (move.TargetValues[1], move.Values[0]);
    }

    private static string? AllyExCounterIssue(BattleSnapshot battle, ActorSnapshot owner, ClientActionPrediction prediction,
        SkillSnapshot? spendSister, SkillSnapshot? beforeExSister, bool knownTeamMove, out string? positionIssue)
    {
        positionIssue = null;
        if (owner.Unit.Id <= 0)
            return "未取得反应来源的单位定义";
        if (owner.IsDead || owner.IsDefeated)
            return "反应来源的退场状态尚待核对";
        foreach (SkillSnapshot? sister in new[] { spendSister, beforeExSister })
        {
            if (sister?.Effects.Any(effect => effect.Type is 705 or 706) == true)
                positionIssue ??= $"Sister「{sister.Name}」在 EX 开始时移动队友，反应前位置尚待结算";
        }

        // Type 31 is dispatched on the raw cast's effect types before the other Notes' reactions.
        SkillSnapshot skill = prediction.Skill;
        foreach (SisterSnapshot sister in battle.Sisters)
        {
            if (ClientSisterTriggers.CanActivateBeforeEx(sister, false) != false
                && sister.Unit.SisterActiveSkills.Any(candidate => candidate.Trigger is { Type: 31, Rate: > 0 } trigger
                    && candidate.Effects.Any(effect => effect.Type is 705 or 706 or 735)
                    && skill.Effects.Any(effect => trigger.Values.Contains(effect.Type))))
                return $"Sister {ClientSisterTriggers.SisterName(sister)} 可能在反应前移动队友，位置尚待结算";
        }

        foreach (SkillEffectDefinition effect in skill.Effects)
        {
            if (effect is { Type: 356 or 359, Target: 1, Apply: 0, ApplyRate: 0 })
                break; // The remaining effects are counter payloads, not part of this cast.
            if (effect.Type is 1 or 300 or 302 or 303 or 304 or 340 or 355 or 402
                || effect is { Type: 100, Target: 2, Apply: 0, ApplyRate: 0 }
                    or { Type: 101, Target: 4, Apply: 0, ApplyRate: 0 })
                continue;
            if (effect is { Type: 705, Target: 3, Apply: 0, ApplyRate: 0 })
            {
                if (!knownTeamMove)
                    positionIssue ??= "本次 EX 主效果会移动队友，反应前位置尚待结算";
                continue;
            }
            return effect.Type switch
            {
                367 => "本次 EX 主效果会改变队友属性，反应对象尚待结算",
                377 => "本次 EX 主效果会改变队友种族，反应对象尚待结算",
                _ => "本次 EX 主效果后的队友状态尚待结算"
            };
        }

        if (prediction.SkillHasDamageEffect && (battle.BattleMode != 5 || battle.EnemyTeam.Barrier is not null
            || battle.EnemyTeam.WeakGauge is not null))
            return "本次伤害结算后的队友状态尚待核对";
        return null;
    }
}
