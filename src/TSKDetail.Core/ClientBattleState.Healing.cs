namespace TSKDetail.Core;

public sealed partial class ClientActionPrediction
{
    internal sealed partial class Projection
    {
        private bool recoveryExSent;

        private void SettleRecovery(ActorSnapshot source, long requested, bool fromEx)
        {
            // Team.SetHeal records overflow beyond the permitted ceiling. HP above
            // the ordinary maximum is a different quantity, read from HP itself.
            long maximum = Team.MaxHp;
            float limit = maximum + maximum * ClientDamageFormula.BattleRate(Team.OverHealRate, Divisor);
            long cap = (long)limit;
            long extra = Math.Max(0, Team.Hp + requested - cap);
            Team.Hp = Math.Min(cap, Team.Hp + requested);
            if (extra > 0)
            {
                Team.OverHealValue = extra;
                Team.OverHealCount++;
            }
            foreach (var owner in LivingAllies.Where(a => a.ActiveEffects.Any(e => e.Type == 30061)))
                TriggerFeast(owner);
            if (!fromEx) return;
            if (source.Unit.Role == 5 && LivingAllies.SelectMany(a => a.ActiveEffects)
                .FirstOrDefault(e => e.Type == 739) is { } drive)
            {
                // CheckHealDrive grants V1 once per recovery EX, including a full
                // HP bar. Each new overflow separately computes its ATK grant.
                if (!recoveryExSent)
                {
                    int previous = Team.EffectiveEx;
                    Team.Ex = Math.Min(Team.MaxEx, Team.Ex + drive.Values[0]);
                    if (Team.EffectiveEx > previous)
                    {
                        Events.Add($"治疗强化 EX +{Team.EffectiveEx - previous}");
                        Fire(27, previous, Team.EffectiveEx);
                    }
                    recoveryExSent = true;
                }
                if (extra > 0)
                {
                    int bonus = (int)(drive.Values[1] * ((float)extra / maximum)) * 100;
                    var grant = new SkillEffectDefinition { Type = 300, Target = 3, Time = drive.Values[2],
                        Values = new[] { bonus, 0, 0, 1, 0 } };
                    if (Apply(grant, source)) Fire(19);
                }
            }
            Fire(22);
        }

        private void TriggerFeast(ActorSnapshot owner)
        {
            // CheckGluttonyFeast searches for the marker on a heal. Only its trailing
            // definitions execute. The active marker alone carries no attack value.
            var unit = owner.Unit;
            var source = unit.SpecificSkills.Concat(unit.Skills).Concat(unit.EquipmentSkills)
                .FirstOrDefault(s => s.Effects.Any(e => e.Type == 30061));
            if (source == null)
            {
                Partial("暴食触发后的技能定义未取得");
                return;
            }
            foreach (var grant in source.Effects.SkipWhile(e => e.Type != 30061).Skip(1))
            {
                if (grant is not { Type: 300 or 301 or 339 or 357, Target: 3, Apply: 0 })
                {
                    Partial($"暴食恢复触发 {grant.Type} 的目标或条件待确认");
                    continue;
                }
                if (Apply(grant, owner) && ClientSisterTriggers.IsAttackRate(grant.Type)) Fire(19);
            }
        }
    }
}
