namespace TSKDetail.Core;

public enum WeakGaugeAction
{
    NormalDamage = 1,
    SkillDamage = 2,
    Unison = 3,
    AttackCount = 4,
    KnockBack = 5,
    SlipDamage = 6,
    BadStatus = 7,
    AttackAction = 8
}

public readonly struct ClientWeakGaugeProjection
{
    public ClientWeakGaugeProjection(long remaining, long reduction, bool broke)
    {
        Remaining = remaining;
        Reduction = reduction;
        Broke = broke;
    }

    public long Remaining { get; }
    public long Reduction { get; }
    public bool Broke { get; }
}

public static class ClientWeakGauge
{
    // CheckPreMode runs on Move. Reaching a floor during one action cannot
    // start a new warning in the middle of that action.
    internal static bool IsBetweenWarnings(TeamSnapshot team) =>
        team.WeakHpState is { DamageBlocked: false } &&
        team.WeakGauge is null or { IsWarning: false, IsBreaking: false };

    internal static bool OnlyActionDebits(WeakGaugeSnapshot gauge) =>
        gauge.Decreases.Count != 0 && gauge.Decreases.All(r => r.Type is 16 or 17 or 18);

    public static WeakGaugeSnapshot FromPhase(WeakGaugePhaseSnapshot phase, int? bossLane, long remaining) => new()
    {
        GaugeId = phase.GaugeId, Value = remaining, Maximum = phase.Maximum!.Value, BossLane = bossLane,
        WeakSkillId = phase.WeakSkillId, SpecialSkillId = phase.SpecialSkillId,
        Detail = phase.Detail ?? "", RecoveryTime = phase.RecoveryTime, DecreaseLimit = phase.DecreaseLimit,
        Decreases = phase.Decreases, CoefficientRates = phase.CoefficientRates
    };

    // CheckWeakHPCondition reads the FIRST trigger of the selected phase. Value1 has
    // already been initialized to HP by the game. Never interpret it as a percentage.
    public static WeakHpSnapshot? ResolvePhase(WeakGaugeRawSnapshot raw, WeakGaugeSnapshot gauge)
    {
        long? Floor(int index)
        {
            var phase = raw.Phases[index];
            if (phase?.Maximum is null) return null;
            if (phase.Maximum == 0) return 0;
            if (phase.Triggers is { Count: 0 }) return 0;
            if (phase.Triggers == null || phase.Triggers[0] is not { } trigger) return null;
            return trigger.Type is 1 or 5 ? Math.Max(0, trigger.Value1) : 0;
        }

        int broken = raw.Phases.Count > 1 ? 1 : 0;
        gauge.IsBreaking = raw.IsPreBreak;
        gauge.MinimumHpAfterBreak = Floor(broken);
        if (raw.IsPreBreak) return null;
        if (gauge.IsWarning) return new WeakHpSnapshot { DamageBlocked = true };
        return Floor(gauge.IsBroken ? broken : 0) is long floor ? new WeakHpSnapshot { MinimumHp = floor } : null;
    }

    // The game advances these counters on a timeline check, never between
    // members of one ACT. A new HP threshold may supersede the recovery timer.
    internal static (WeakGaugeSnapshot? Gauge, bool StartWarning, bool SpecialDue, bool Recovered)
        NextMove(TeamSnapshot team, int nextCt, int playerActions)
    {
        var current = team.WeakGauge;
        if (current is not { IsBreaking: false } || team.WeakGaugeRaw is not { Phases.Count: > 0 } raw)
            return (current, false, false, false);
        var gauge = current.Fork();
        if (current.IsWarning)
        {
            // CheckCT compares checkValue < ++nowCT only for a CT technique.
            if (raw.Phases[0]?.SpecialTriggers.FirstOrDefault()?.Type != 1)
                return (gauge, false, false, false);
            gauge.WarningElapsedCt++;
            return (gauge, false, gauge.WarningElapsedCt > gauge.WarningLimit, false);
        }

        bool expired = current.IsBroken && ++gauge.BreakElapsedCt > current.RecoveryTime;
        int index = current.IsBroken ? 1 : 0;
        if (index == raw.Phases.Count || raw.Phases[index] is not { Maximum: > 0 } phase)
            return (expired ? null : gauge, false, false, expired);
        var trigger = phase.Triggers?.FirstOrDefault();
        bool warning = trigger?.Type switch
        {
            1 or 5 => team.Hp <= trigger.Value1,
            2 => nextCt >= trigger.Value1,
            3 => team.ActionCount >= trigger.Value1,
            4 => playerActions >= trigger.Value1,
            _ => false
        };
        if (!warning && !expired) return (gauge, false, false, false);
        var next = FromPhase(phase, current.BossLane, warning ? phase.Maximum.Value : 0);
        next.FirstTeamLane = current.FirstTeamLane;
        next.IsWarning = warning;
        if (phase.SpecialTriggers.Length > 0) next.WarningLimit = phase.SpecialTriggers[0].Value;
        var remaining = index == 0 ? raw : new WeakGaugeRawSnapshot { Phases = raw.Phases.Skip(index).ToArray() };
        ResolvePhase(remaining, next);
        // CheckPreMode consumes the first trigger. On the last phase its
        // activation threshold must not become a permanent post-BREAK floor.
        if (warning && remaining.Phases.Count == 1)
            next.MinimumHpAfterBreak = phase.Triggers!.Skip(1).FirstOrDefault() is { Type: 1 or 5 } following
                ? Math.Max(0, following.Value1) : 0;
        return (next, warning, false, expired);
    }

    // Shown as the base packet before target-specific modifiers. In particular,
    // an archived HP-rate SP reads current team HP when the CT threshold fires.
    internal static (long Value, bool Pierces)? SpecialPacket(BattleSnapshot battle, SkillSnapshot skill)
    {
        var hits = skill.Effects.Where(e => e.Type is >= 100 and < 200).ToArray();
        if (hits.Length != 1 || hits[0].Apply is not (0 or -1)) return null;
        var hit = hits[0];
        if (battle.RuleChanges?.Any(change => change.Affects(hit)) == true) return null;
        int divisor = battle.Calculation.CorrectionDivisor;
        if (hit.Type == 115 && ClientExtendedDamageFormula.TryCalculateParameters(hit, divisor, null, null, null, out var fixedHit))
            return (fixedHit.FixedBaseDamage!.Value, fixedHit.IgnoresBarrier);
        if (hit.Type is 103 or 104 &&
            ClientSpecialDamageFormula.TryCalculateHpRateDamage(hit, battle.PlayerTeam, divisor, out long amount, out _))
            return (amount, false);
        return null;
    }

    /// <summary>Applies the two Weak gauge events issued after a player normal hit.</summary>
    public static bool TryProjectNormal(WeakGaugeSnapshot gauge, ActorSnapshot attacker, long damageAfterAuras, int divisor,
        out ClientWeakGaugeProjection projection, out string issue)
    {
        projection = default;
        if (!TryProjectEvent(gauge, attacker, gauge.Value, WeakGaugeAction.NormalDamage, damageAfterAuras, 0,
                divisor, out var damage, out issue)
            || !TryProjectEvent(gauge, attacker, damage.Remaining, WeakGaugeAction.AttackAction, 0, 0,
                divisor, out var action, out issue))
            return false;

        projection = new(action.Remaining, damage.Reduction + action.Reduction, damage.Broke || action.Broke);
        return true;
    }

    /// <summary>Applies one CheckAction event to the remaining gauge. The caller settles any ensuing break effects.</summary>
    public static bool TryProjectEvent(WeakGaugeSnapshot gauge, ActorSnapshot attacker, long remaining, WeakGaugeAction action,
        long value, int count, int divisor, out ClientWeakGaugeProjection projection, out string issue, int sourceEffect = 0)
    {
        projection = new(remaining, 0, false);
        issue = "";
        if (!gauge.IsWarning || remaining <= 0 || action == WeakGaugeAction.BadStatus)
            return true;
        if (gauge.IsBreaking is null)
        {
            issue = "弱点量表是否正在结算击破尚未取得";
            return false;
        }
        if (gauge.IsBreaking == true)
            return true;

        bool isFlatAction = action == WeakGaugeAction.AttackAction;
        if (count == -1 && action is WeakGaugeAction.NormalDamage or WeakGaugeAction.SkillDamage || !isFlatAction && value <= 0)
            return true;

        long reduction = 0;
        foreach (WeakGaugeDecreaseSnapshot rule in gauge.Decreases)
        {
            if (action is >= WeakGaugeAction.Unison and <= WeakGaugeAction.SlipDamage)
            {
                bool match = action switch
                {
                    WeakGaugeAction.Unison => rule.Type == 10,
                    WeakGaugeAction.AttackCount => rule.Type == 11,
                    WeakGaugeAction.KnockBack => rule.Type == 12,
                    _ => rule.Type == 13 && sourceEffect == 500 || rule.Type == 14 && sourceEffect == 507
                };
                if (match && rule.Value > 0) reduction = (long)Math.Ceiling((double)value / rule.Value);
                continue;
            }
            int selector = (action, rule.Type) switch
            {
                (WeakGaugeAction.NormalDamage, >= 1 and <= 6) => (rule.Type - 1) % 3 + 1,
                (WeakGaugeAction.SkillDamage, >= 1 and <= 3) => rule.Type,
                (WeakGaugeAction.SkillDamage, >= 7 and <= 9) => rule.Type - 6,
                (WeakGaugeAction.AttackAction, >= 16 and <= 18) => rule.Type - 15,
                _ => 0
            };
            if (selector == 0 || rule.Value <= 0) continue;
            bool? matches = Matches(attacker, selector, rule.MatchBits);
            if (!matches.HasValue)
            {
                issue = selector == 1 ? "弱点量表判定所需的攻击者属性尚未取得" : "弱点量表判定所需的攻击者种族尚未取得";
                return false;
            }
            if (!matches.Value) continue;
            long candidate = isFlatAction ? rule.Value : (long)Math.Ceiling((double)value / rule.Value);
            reduction = Math.Max(reduction, candidate);
        }

        if (reduction == 0)
            return true;
        if (count > 0 && gauge.CoefficientRates.Count > 0)
        {
            if (divisor <= 0)
            {
                issue = "弱点量表修正分母尚未取得";
                return false;
            }
            foreach (int rate in gauge.CoefficientRates)
                reduction = (long)Math.Ceiling(reduction * Math.Pow(count, (float)((double)rate / divisor)));
        }

        long applied = Math.Min(remaining, Math.Min(reduction, gauge.DecreaseLimit));
        projection = new(remaining - applied, applied, applied == remaining);
        return true;
    }

    private static bool? Matches(ActorSnapshot attacker, int selector, int bits)
    {
        return selector switch
        {
            1 => attacker.ActiveEffects.Any(effect => effect.Type == 30006) || HasBit(bits, attacker.Unit.Attribute)
                ? true : attacker.AttributeState is { } attributes
                    ? attributes.AdditionalAttribute is int attribute && HasBit(bits, attribute) : null,
            2 => HasBit(bits, attacker.Unit.Camp) ? true : attacker.RaceState is { } races
                ? races.AdditionalRace is int race && HasBit(bits, race) : null,
            _ => HasBit(bits, attacker.Unit.AttackKind)
        };
    }

    private static bool HasBit(int bits, int value) => (bits & (1 << (value - 1))) != 0;
}
