namespace TSKDetail.Core;

/// <summary>Resolves the group finisher using the state after the LAST member, before its own RUSH increment.</summary>
internal static class ClientUnisonDamage
{
    internal static ClientDamageBranch? Estimate(BattleSnapshot battle, IReadOnlyList<ActorSnapshot> members,
        long attackSum, IReadOnlyDictionary<int, string> names, out string issue, out ClientDamageBranch? net, out double reflection,
        out (long Low, long High)? weak, out (long Low, long High)? hpAtFloor, ClientDamageBranch? projectedHp = null)
    {
        weak = null;
        hpAtFloor = null;
        issue = "";
        net = null;
        reflection = 0;
        var calc = battle.Calculation;
        var team = battle.EnemyTeam;
        var targets = battle.Enemies.Where(e => !e.IsDead && !e.IsDefeated && !e.ActiveEffects.Any(a => a.Type == 331)).ToArray();
        if (members.Count < 2 || targets.Length == 0) return null;
        // A group submits one packet. Even a durability-breaking packet is fully absorbed.
        if (team.Barrier is { Type: 308 or 318 or 354 or 395 or 2016, Value: > 0 } && battle.BattleMode is >= 1 and <= 4)
            return new ClientDamageBranch(0, 0, 0);
        if (calc.UnisonOffsets.Count < members.Count) issue = $"缺少 {members.Count} 人合击倍率";
        else if (team.WeakHpState == null) issue = "合击的弱条锁血状态尚未取得";
        else if (team.Barrier is { } shield && battle.BattleMode != 5) issue = $"合击受屏障 {shield.Type} 影响";
        else if (battle.BattleMode is < 1 or > 7) issue = $"模式 {battle.BattleMode} 的合击规则未解析";
        if (issue.Length > 0 || !ClientFieldEffects.TryGetUnisonRate(battle, members, out int fieldRate, out issue)) return null;
        var lead = members[0];
        int rush = battle.PlayerTeam.Rush;
        float factor = ClientAttributeFormula.CalculateRushMultiplier(calc, lead, rush, rush);
        // CaluculationUnisonDamage sums the resolved UnisonDamageRateUp values on
        // participating Notes. The resulting rate is added to the member-count offset.
        int extra = members.Sum(a => a.ActiveEffects.Where(e => e.Type is 3001 or 30005).Sum(e => e.SkillEffectValue));
        float rate = calc.UnisonOffsets[members.Count - 1] + ClientDamageFormula.BattleRate(extra, calc.CorrectionDivisor);
        long min = 0, max = 0, minLoss = 0, maxLoss = 0;
        double sum = 0, loss = 0;
        const int rolls = ClientDamageFormula.MaxFluctuationRoll + 1;
        bool personal = battle.BattleMode == 5;
        var floorRolls = !personal && team.WeakHpState!.MinimumHp > 0 ? new List<long[]>(targets.Length) : null;
        bool reacts = targets.Any(t => t.ActiveEffects.Any(e => e.Type is 306 or 307 or 916));
        // Team.get_GetUnitCount includes Notes with a valid unit even if the packet skips stealth.
        int divisor = battle.Enemies.Count(e => !e.IsDead && !e.IsDefeated);
        foreach (var target in targets)
        {
            int? relation = ClientAttributeFormula.ResolveCompatibility(battle, lead, target, true);
            if (relation is not int match)
            {
                issue = "合击领队的属性相性未取得";
                return null;
            }
            if (!ClientAttributeFormula.TryCalculateAttributeMultiplier(battle, lead, true, match, rush, out float attribute, out issue)
                || !ClientDamageCorrections.TryPrepare(battle, lead, target, 3, true, names, out var corrections, out issue,
                    targetCount: divisor, unisonMembers: members))
                return null;
            float raw = attackSum * attribute * rate * factor;
            var effects = target.ActiveEffects;
            int absorbed = ClientHitOutcome.StrongestEffect(effects, 306)?.Values[0] ?? 0;
            long minHere = long.MaxValue, maxHere = 0, minNet = long.MaxValue, maxNet = 0;
            var laneRolls = floorRolls == null ? null : new long[rolls];
            if (laneRolls != null) floorRolls!.Add(laneRolls);
            for (int roll = 0; roll < rolls; roll++)
            {
                long value = corrections.Apply((long)Math.Ceiling(raw *
                    (1f + ClientDamageFormula.BattleRate(roll, calc.CorrectionDivisor)) * corrections.DownMultiplier / divisor), false);
                if (fieldRate != 0) value += ClientHitOutcome.Scale(value, fieldRate, calc.CorrectionDivisor);
                if (reacts && team.Hp > 0 && team.Barrier == null)
                    reflection += ClientHitOutcome.TotalReflection(effects, value, calc.CorrectionDivisor);
                long drain = absorbed > 0 && !personal && team.Barrier == null
                    ? ClientHitOutcome.Scale(value, absorbed, calc.CorrectionDivisor) : 0;
                if (team.Barrier == null)
                    value = ClientHitOutcome.ApplyDamageBlockingAuras(target, value);
                if (laneRolls != null) laneRolls[roll] = value;
                long hp = value - drain;
                minHere = Math.Min(minHere, value);
                maxHere = Math.Max(maxHere, value);
                minNet = Math.Min(minNet, hp);
                maxNet = Math.Max(maxNet, hp);
                sum += value;
                loss += hp;
            }
            min += minHere;
            max += maxHere;
            minLoss += minNet;
            maxLoss += maxNet;
        }
        reflection /= rolls;
        if (personal) return new(min, max, sum / rolls);
        if (team.WeakHpState!.DamageBlocked)
        {
            if (team.WeakGauge is { IsWarning: true } gauge)
            {
                if (!Reduce(min, out long lower, out issue) || !Reduce(max, out long upper, out issue))
                    return new(0, 0, 0);
                weak = (lower, upper);
                bool Reduce(long damage, out long reduction, out string why)
                {
                    reduction = 0;
                    if (!ClientWeakGauge.TryProjectEvent(gauge, lead, gauge.Value, WeakGaugeAction.Unison, damage, targets.Length,
                            calc.CorrectionDivisor, out var hit, out why)
                        || !ClientWeakGauge.TryProjectEvent(gauge, lead, hit.Remaining, WeakGaugeAction.AttackAction, damage,
                            targets.Length, calc.CorrectionDivisor, out var tail, out why)) return false;
                    reduction = gauge.Value - tail.Remaining;
                    return true;
                }
            }
            return new(0, 0, 0);
        }
        long floor = team.WeakHpState.MinimumHp;
        if (floor > 0)
        {
            var hp = projectedHp ?? new ClientDamageBranch(team.Hp, team.Hp, team.Hp);
            long minRoom = Math.Max(0, hp.Minimum - floor), maxRoom = Math.Max(0, hp.Maximum - floor);
            if (max > minRoom)
            {
                // Constrain each reachable HP endpoint separately. A finisher can have
                // room on a low roll even when the preceding mean already hits the cap.
                double available = Math.Max(0, hp.Mean - floor);
                double mean = min >= available ? available
                    : ClientDamageFormula.ClipGroupAtFloor(floorRolls!, Math.Max(0, team.Hp - floor)).Mean;
                var group = new ClientDamageBranch(Math.Min(min, minRoom), Math.Min(max, maxRoom), mean);
                if (!reacts)
                {
                    net = group;
                    hpAtFloor = (Math.Max(floor, hp.Minimum - max), Math.Max(floor, hp.Maximum - min));
                }
                return group;
            }
        }
        // At zero HP the recorded packet stays uncut. Its net loss, however,
        // cannot be subtracted as one rounded mean from both HP endpoints.
        if (floor == 0 && !reacts && projectedHp is { } remaining && max >= remaining.Minimum)
        {
            hpAtFloor = (Math.Max(0, remaining.Minimum - max), Math.Max(0, remaining.Maximum - min));
            if (min >= remaining.Maximum) net = remaining;
            return new(min, max, sum / rolls);
        }
        if (max < team.Hp && team.Hp <= team.MaxHp)
            net = new(minLoss, maxLoss, loss / rolls);
        else if (min >= team.Hp)
            net = new(team.Hp, team.Hp, team.Hp);
        return new(min, max, sum / rolls);
    }
}

internal readonly struct RushPath
{
    internal RushPath(int before, int afterNormal, int skillStart, int step, int groups, int after, int blocked = 0)
    {
        Before = before;
        AfterNormal = afterNormal;
        SkillStart = skillStart;
        Step = step;
        Groups = groups;
        After = after;
        Blocked = blocked;
    }

    internal int Before { get; }
    internal int AfterNormal { get; }
    internal int SkillStart { get; }
    internal int Step { get; }
    internal int Groups { get; }
    internal int After { get; }
    internal int Blocked { get; }
    internal int At(int index) => SkillStart + Math.Max(0, index - Blocked) * Step;
}

public sealed partial class ClientActionPrediction
{
    internal static (int Minimum, int Maximum, double BonusProbability)? NormalGrowth(BattleSnapshot b, ActorSnapshot actor, int? criticalRate = null)
    {
        int rush = b.PlayerTeam.Rush;
        if (b.EnemyTeam.Barrier is not null)
            return (rush, rush, 0d);
        var defender = b.Enemies.FirstOrDefault(t => t.Lane == b.Command.TargetLane) ?? b.Enemies.First();
        if (RushRequirement(b, actor, defender) == RushRule.Critical)
        {
            if (criticalRate == null) return null;
            if (criticalRate <= 0) return (rush, rush, 0);
            if (criticalRate < b.Calculation.CorrectionDivisor)
            {
                var high = ReadNormalRushRange(b, actor, defender, true, false);
                return high.HasValue ? (rush, high.Value.Maximum, criticalRate.Value / (double)b.Calculation.CorrectionDivisor) : null;
            }
        }
        return ReadNormalRushRange(b, actor, defender, true, usePlan: false);
    }

    internal static RushPath TraceRush(BattleSnapshot battle, ActorSnapshot actor,
        ClientActionPrediction? skill, bool bonus, bool afterNormal = false, int? criticalRate = null)
    {
        int current = battle.PlayerTeam.Rush;
        var growth = NormalGrowth(battle, actor, criticalRate);
        int next = afterNormal || growth is null ? current : bonus ? growth.Value.Maximum : growth.Value.Minimum;
        int start = skill?.FirstSkillRush is int first
            ? first + (afterNormal || growth is null || battle.SimulatedRushBonus != null ? 0 : next - growth.Value.Minimum) : next;
        int step = skill?.NeedsCriticalRush == true && !bonus ? 0 : skill?.RushStep ?? 1;
        int groups = skill is { SkillHasDamageEffect: true } ? skill.SkillHitCount : 0;
        int blocked = 0;
        if (battle.EnemyTeam.Barrier is { } shield && skill?.SkillDamageType is not (105 or 106))
        {
            if (shield.Type is 308 or 395 or 2016)
                blocked = (int)Math.Min(groups, Math.Max(0, shield.Value - (afterNormal ? 0 : 1)));
            else if (skill?.SkillTotal.Expected == 0)
                blocked = groups;
        }
        return new RushPath(current, next, start, step, groups, start + step * (groups - blocked), blocked);
    }
}
