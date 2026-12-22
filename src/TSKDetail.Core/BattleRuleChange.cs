namespace TSKDetail.Core;

public sealed class BattleRuleChange
{
    public string Group { get; set; } = "";
    public int? Number { get; set; }
    public string Name { get; set; } = "";
    public string? Previous { get; set; }

    internal string Title => Previous == null ? $"{Number} {Name}" : $"{Number} {Previous}→{Name}";

    private bool Is(int id) => Number == null || Number == id;

    internal bool Affects(SkillEffectDefinition effect) => Group switch
    {
        "TSKBattleSkillData/SkillType" => Is(effect.Type),
        "TSKBattleSkillData/Target" => Is(effect.Target),
        "TSKBattleSkillData/ApplyType" => Is(effect.Apply),
        "TSKBattleSkillData/SkillTimeType" => Is(effect.TimeType),
        _ => false
    };

    internal static string? Issue(BattleSnapshot battle, ActorSnapshot actor, ActorSnapshot target,
        SkillSnapshot? skill, bool normal)
    {
        if (battle.RuleChanges is not { Length: > 0 }) return null;
        foreach (var change in battle.RuleChanges)
        {
            bool Is(int id) => change.Is(id);
            string title = change.Title;
            if (skill != null)
            {
                for (int i = 0; i < skill.Effects.Count; i++)
                    if (change.Affects(skill.Effects[i])) return $"「{skill.Name}」第 {i + 1} 项规则 {title} 需核对";
            }
            if (change.Group == "TSKBattleSkillData/SkillType")
            {
                if (actor.ActiveEffects.Any(e => Is(e.Type))) return $"攻击者 {actor.Unit.CharacterName} 的效果 {title} 需核对";
                if (target.ActiveEffects.Any(e => Is(e.Type))) return $"目标 {target.Lane + 1} 的承伤效果 {title} 需核对";
                if (skill?.Effects.Any(e => e.Target == 4) == true &&
                    battle.Enemies.Any(t => !t.IsDead && !t.IsDefeated && t.ActiveEffects.Any(e => Is(e.Type))))
                    return $"范围目标的效果 {title} 需核对";
            }
            if (change.Group is "TSKBattleSkillFieldEffect/EffectType" or "TSKBattleSkillFieldEffect/ConditionType"
                && battle.FieldEffects?.Any(f => Is(change.Group.EndsWith("/EffectType", StringComparison.Ordinal) ? f.Type : f.Condition)
                    && (f.TargetType == 1 || f.TargetType == 2)) == true) return $"场地规则 {title} 需核对";
            if (change.Group == "TSKBattleManager/BattleMode" && Is(battle.BattleMode)
                || change.Group == "TSKBattleMain/MainScene" && Is(battle.Scene)) return $"战斗阶段 {title} 需核对";
            if (change.Group == "TSKBattleTeamWeakGauge/WeakGaugeDecrease"
                && battle.EnemyTeam.WeakGauge is { IsWarning: true } gauge && gauge.Decreases.Any(d => Is(d.Type)))
                return $"弱条削减 {title} 需核对";
            if (change.Group == "TSKBattleSkillData/TriggerType" && battle.Enemies.Any(t =>
                t.Unit.EnemySkills.Any(k => k.Trigger is { } trigger && Is(trigger.Type))))
                return $"敌方触发 {title} 需核对";
            foreach (var sister in battle.Sisters)
            {
                if (ClientSisterTriggers.CanActivateBeforeEx(sister, normal) == false) continue;
                foreach (var active in sister.Unit.SisterActiveSkills)
                {
                    if (active.Trigger is not { } trigger) continue;
                    bool triggerChanged = change.Group == "TSKBattleSkillData/SisterSkillTrigger" && Is(trigger.Type);
                    if (!triggerChanged && (skill == null && trigger.Type != 17 || trigger.Type is 1 or 2 or 3 or 4 or 5 or 29 or 30 or 32 or 34 or 100 or 200 or 201 or 202))
                        continue;
                    if (triggerChanged || active.Effects.Any(change.Affects))
                        return $"Sister {ClientSisterTriggers.SisterName(sister)} 的「{active.Name}」规则 {title} 需核对";
                }
            }
        }
        return null;
    }
}
