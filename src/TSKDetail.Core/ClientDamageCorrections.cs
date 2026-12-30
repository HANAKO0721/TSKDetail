using static TSKDetail.Core.ClientDamageFormula;

namespace TSKDetail.Core;

/// <summary>Prepared corrections for one hit, without applying combat state changes.</summary>
public readonly struct ClientDamageCorrections
{
    // DmgUp definitions record an incoming-damage rate. Once registered they
    // still modify hit amounts, without sending a new EX gain or adding RUSH.
    internal static bool IsVulnerabilityRate(int type) => type is
        404 or 410 or 411 or 412 or 415 or 418 or 419 or 420 or 421 or 422 or 424 or 426 or 428 or 432 or 441 or 442 or 447 or 449;

    private readonly int divisor;
    private readonly int damageRate;
    private readonly int extraDamageRate;
    private readonly int boost;
    private readonly int cutRate;
    private readonly int nonCriticalCutRate;
    private readonly long limit;
    private readonly int fieldCutRate;
    private readonly IReadOnlyList<EffectSnapshot>? packetRules;
    private readonly int packetDamageRate;
    private readonly int packetCutRate;

    private ClientDamageCorrections(int divisor, float downMultiplier, int damageRate, int extraDamageRate, int boost,
        int cutRate, int nonCriticalCutRate, long limit, int fieldCutRate, IReadOnlyList<EffectSnapshot>? rules = null)
    {
        packetRules = rules;
        packetDamageRate = packetCutRate = 0;
        this.divisor = divisor;
        DownMultiplier = downMultiplier;
        this.damageRate = damageRate;
        this.extraDamageRate = extraDamageRate;
        this.boost = boost;
        this.cutRate = cutRate;
        this.nonCriticalCutRate = nonCriticalCutRate;
        this.limit = limit;
        this.fieldCutRate = fieldCutRate;
    }

    private ClientDamageCorrections(ClientDamageCorrections source, int additionalRate)
    {
        this = source;
        damageRate += additionalRate;
    }

    private ClientDamageCorrections(ClientDamageCorrections source, int early, int late)
    {
        this = source;
        packetDamageRate = early;
        packetCutRate = late;
    }

    private static int DistinctUnisonTypes(ActorSnapshot[] team, int type) => type switch
    {
        1 => team.Select(a => a.Unit.Attribute).Distinct().Count(),
        2 when team.All(a => a.RaceState != null) => team.SelectMany(a =>
            new[] { a.Unit.Camp, a.RaceState!.AdditionalRace.GetValueOrDefault() }).Where(n => n > 0).Distinct().Count(),
        3 => team.Select(a => a.Unit.AttackKind).Distinct().Count(),
        4 when team.All(a => a.Unit.Affiliations != null) => team.SelectMany(a => a.Unit.Affiliations!)
            .Where(n => n > 0).Distinct().Count(),
        5 => team.Select(a => a.Unit.Role).Distinct().Count(),
        _ => -1
    };

    // 925 acts before the separate extra multiplier. 926/928/929 act after it.
    // 928 reads the zero-based index, independent of shielded or RUSH-blocked hits.
    internal bool ChangesWithIndex => packetRules?.Any(e => e.Type == 928) == true;

    internal ClientDamageCorrections AtPacket(int rush, int index)
    {
        if (packetRules == null) return this;
        int early = damageRate;
        int late = cutRate;
        foreach (var effect in packetRules)
        {
            var v = effect.Values;
            int amount = effect.Type switch
            {
                928 => Math.Max(0, v[0] - index * v[1]),
                929 => rush <= v[1] ? v[0] : 0,
                _ => Math.Max(0, v[0] - rush * v[1])
            };
            if (effect.Type == 925) early -= amount;
            else late -= amount;
        }
        return new ClientDamageCorrections(this, early - damageRate, late - cutRate);
    }

    public float DownMultiplier { get; }

    internal static ClientDamageCorrections? WithDamageRate(ClientDamageCorrections? source, int rate, int divisor)
    {
        if (rate == 0)
            return source;
        if (source is not { } current)
            return new ClientDamageCorrections(divisor, 1f, rate, 0, 1, 0, 0, long.MaxValue, 0);
        return new ClientDamageCorrections(current, rate);
    }

    /// <summary>Applies the numeric stages through the final field cut to a raw roll that already includes DownMultiplier.</summary>
    public long Apply(long rawDamage, bool isCritical)
    {
        long damage = ApplyDamageRate(rawDamage) * boost;
        int cut = cutRate + packetCutRate + (isCritical ? 0 : nonCriticalCutRate);
        damage = Math.Max(1L, AddRate(damage, cut));
        damage = Math.Min(damage, limit);
        return damage - (long)BattleRate(damage * fieldCutRate, divisor);
    }

    // Rumble reads GetDamageRateValue, the battle boost and the 914 limit.
    // Its separate dispatcher never calls the ordinary GetDamageCutValue.
    internal long ApplyRumble(long packet) => Math.Min(limit, ApplyDamageRate(packet) * boost);

    internal long ApplyDamageRate(long rawDamage)
        => Math.Max(1L, AddRate(AddRate(rawDamage, damageRate + packetDamageRate), extraDamageRate));

    /// <summary>Summarizes the numeric damage before hit resolution.</summary>
    public ClientDamagePrediction PredictHit(ClientDamageInput input)
    {
        var hit = new ClientDamageInput(input.EffectiveAttack, input.CriticalRate, input.BattleRateFraction,
            input.AttributeMultiplier, input.CriticalMultiplier, input.ActionMultiplier, input.RushMultiplier, DownMultiplier);
        ClientDamageBranch nonCritical = CalculateBranch(hit, false);
        ClientDamageBranch critical = CalculateBranch(hit, true);
        double criticalProbability = Math.Clamp(hit.CriticalRate, 0, hit.BattleRateFraction) / (double)hit.BattleRateFraction;
        return new ClientDamagePrediction(nonCritical, critical,
            nonCritical.Mean * (1d - criticalProbability) + critical.Mean * criticalProbability);
    }

    private ClientDamageBranch CalculateBranch(ClientDamageInput hit, bool isCritical)
    {
        const int lastRoll = 100;
        long minimum = long.MaxValue;
        long maximum = long.MinValue;
        double sum = 0d;
        for (int roll = 0; roll <= lastRoll; roll++)
        {
            long damage = Apply(ClientDamageFormula.CalculateRawHit(hit, roll, isCritical), isCritical);
            minimum = Math.Min(minimum, damage);
            maximum = Math.Max(maximum, damage);
            sum += damage;
        }
        return new ClientDamageBranch(minimum, maximum, sum / (lastRoll + 1));
    }

    private long AddRate(long damage, int rate)
        => damage + (long)Math.Ceiling((float)damage * BattleRate(rate, divisor));

    internal static IReadOnlyList<EffectSnapshot> AdvancePassiveCooldowns(
        IReadOnlyList<EffectSnapshot> effects, int attackType, bool charged)
    {
        EffectSnapshot[]? updated = null;
        for (int i = 0; i < effects.Count; i++)
        {
            EffectSnapshot effect = effects[i];
            if (effect.Type is < 904 or > 907 || effect.PassiveCooldown > 0
                || effect.Values.Length <= 2 || effect.Values[2] <= 0)
                continue;
            bool matched = effect.Type == 905 ? charged : attackType == effect.Type - 903;
            if (!matched)
                continue;
            updated ??= effects.ToArray();
            updated[i] = new EffectSnapshot
            {
                InstanceAddress = effect.InstanceAddress,
                Id = effect.Id,
                Type = effect.Type,
                Target = effect.Target,
                TargetValues = effect.TargetValues,
                TimeType = effect.TimeType,
                Time = effect.Time,
                TimeMaximum = effect.TimeMaximum,
                Values = effect.Values,
                Apply = effect.Apply,
                ApplyRate = effect.ApplyRate,
                ApplyValues = effect.ApplyValues,
                Trigger = effect.Trigger,
                TriggerRate = effect.TriggerRate,
                TriggerValues = effect.TriggerValues,
                PassiveCooldown = effect.Values[2],
                SkillEffectValue = effect.SkillEffectValue,
                Suppressed = effect.Suppressed,
                RushBaseCount = effect.RushBaseCount,
                SourceUnitId = effect.SourceUnitId,
                SourceLane = effect.SourceLane,
                SourceSisterId = effect.SourceSisterId,
                SisterUses = effect.SisterUses,
                ReferenceBaseAttack = effect.ReferenceBaseAttack,
                IsCopy = effect.IsCopy,
                IsApplyAttackBuffUp = effect.IsApplyAttackBuffUp,
                IsProhibited = effect.IsProhibited,
                IsUsed = effect.IsUsed,
                IconPriority = effect.IconPriority
            };
        }
        return updated ?? effects;
    }

    internal static IReadOnlyList<ActorSnapshot>? CommandMembers(BattleSnapshot battle, ActorSnapshot actor) =>
        actor.IsUnisonActive != false && battle.Command.ArrivalLanes is { Count: > 1 } lanes && lanes.Contains(actor.Lane)
            ? battle.Players.Where(p => lanes.Contains(p.Lane)).ToArray() : null;

    /// <param name="attackType">Client attack kind: 1 normal, 2 charge, 3 unison or rumble, 4 EX.</param>
    public static bool TryPrepare(BattleSnapshot battle, ActorSnapshot? attacker, ActorSnapshot defender, int attackType,
        bool isPlayerAttack, IReadOnlyDictionary<int, string> effectTypeNames, out ClientDamageCorrections corrections,
        out string issue, TeamSnapshot? defendingTeamAtHit = null, int additionalStunRate = 0,
        int targetCount = 1, IReadOnlyList<ActorSnapshot>? unisonMembers = null)
    {
        corrections = default;
        issue = "";
        int divisor = battle.Calculation.CorrectionDivisor;
        if (divisor <= 0 || attackType is < 1 or > 4)
        {
            issue = "战斗修正参数尚未取得";
            return false;
        }
        int flameWorldRate = 0;
        if (attacker is not null && !ClientFlameWorldFormula.TryCalculateDamageRate(battle, attacker, defender, isPlayerAttack,
            out flameWorldRate, out issue, defendingTeamAtHit))
            return false;

        bool stunned = defender.StunWt != 0;
        bool charged = attackType == 3 && unisonMembers != null
            ? unisonMembers.Any(a => (a.NoteStatus & 6) != 0)
            : attacker is not null && (attacker.NoteStatus & 6) != 0;
        var attackingNotes = isPlayerAttack ? battle.Players : battle.Enemies;
        List<EffectSnapshot>? packetRules = null;
        bool collapseApplied = false;
        TenkeiSnapshot? tenkei = attacker?.TenkeiState;
        if (attacker is not null && stunned && tenkei is null)
        {
            issue = "天啓眩晕增伤状态尚未取得";
            return false;
        }

        int damageRate = 0;
        int extraDamageRate = flameWorldRate;
        int cutRate = 0;
        int nonCriticalCutRate = 0;
        int stunRate = (tenkei?.StunDamageRate ?? 0) + additionalStunRate;
        long limit = long.MaxValue;
        foreach (EffectSnapshot effect in defender.ActiveEffects)
        {
            if (stunned && effect is { Type: 304, Trigger: 23, Target: 1 }) continue;
            if (!effectTypeNames.TryGetValue(effect.Type, out string? name))
            {
                issue = $"目标效果 {effect.Type} 尚未识别";
                return false;
            }
            if (!name.Contains("Passive", StringComparison.Ordinal))
            {
                if (name.Contains("DmgUp", StringComparison.Ordinal)) damageRate += effect.SkillEffectValue;
                if (name.Contains("DamageDown", StringComparison.Ordinal)) damageRate -= effect.SkillEffectValue;
            }

            switch (effect.Type)
            {
                case 923 when attacker is not null:
                    if (effect.Values.Length < 5 || ClientFieldEffects.MatchesRaceOrMainAttribute(battle, attacker,
                            isPlayerAttack, effect.Values[1], effect.Values[2], effect.Values[4] != 0) is not bool exempt)
                    {
                        issue = "减伤效果 923 所需的攻击者种族或场地条件尚未取得";
                        return false;
                    }
                    if (!exempt) cutRate -= effect.Values[0];
                    break;
                case 423 when attacker is { Unit.Attribute: 5 } && !collapseApplied:
                    if (defender.CollapseCount is not int stacks || effect.Values.Length < 5 || effect.Values[1] <= 0)
                    {
                        issue = "崩坏 423 的层数或分档尚未取得";
                        return false;
                    }
                    extraDamageRate += effect.Values[0] + Math.Min(effect.Values[4] - 1, stacks / effect.Values[1]) * effect.Values[2];
                    collapseApplied = true;
                    break;
                case 437 when attacker is { Unit.Attribute: 5 }:
                    extraDamageRate += effect.Values[0];
                    break;
                case 440 when attacker is not null:
                    if (!TryMatchRace(battle, attacker, isPlayerAttack, 3, true, 440, out var demon, out issue)) return false;
                    if (demon) extraDamageRate += effect.Values[0];
                    break;
                case 903 or 933:
                    var defenders = isPlayerAttack ? battle.Enemies : battle.Players;
                    foreach (ActorSnapshot unit in defenders)
                    {
                        if (unit.IsDead || unit.IsDefeated || unit.Lane is < 0 or >= 32
                            || (effect.Values[1] & (1 << unit.Lane)) == 0 || unit.StunWt != 0) continue;
                        if (effect.Type == 903) damageRate -= effect.Values[0];
                        else cutRate -= effect.Values[0];
                        break;
                    }
                    break;
                case 908 when attacker is not null && attacker.Unit.Camp != effect.Values[1]:
                    damageRate -= effect.Values[0];
                    break;
                case 910 or 911:
                    int types = Math.Min(6, attackingNotes.Select(a => a.Unit.Attribute).Distinct().Count());
                    damageRate -= effect.Values[0] * (effect.Type == 910 ? types : 6 - types);
                    break;
                case 912:
                    damageRate -= effect.Values[0] * attackingNotes.Count(a => a.Unit.Camp == effect.Values[1]);
                    break;
                case 922:
                    cutRate -= Math.Max(0, effect.Values[0] - (targetCount - 1) * effect.Values[1]);
                    break;
                case 925 or 926 or 928 or 929:
                    (packetRules ??= new()).Add(effect);
                    break;
                case 935 or 940 when attacker is not null:
                    bool? unisonForCount = unisonMembers != null ? unisonMembers.Count > 1 : attacker.IsUnisonActive;
                    if (unisonForCount is not bool isUnisonCount)
                    {
                        issue = $"减伤 {effect.Type} 需要当前合击成员";
                        return false;
                    }
                    cutRate -= effect.Values[0];
                    if (isUnisonCount)
                    {
                        var participants = (unisonMembers ?? attackingNotes).Where(a => a.RemainingNotes == 0
                            && a.StunWt == 0 && !a.IsDead && !a.IsDefeated
                            && !a.ActiveEffects.Any(e => e.Type is 501 or 508 or 443)).ToArray();
                        int distinct = effect.Type == 935 ? participants.Length : DistinctUnisonTypes(participants, effect.Values[2]);
                        if (distinct < 0)
                        {
                            issue = $"合击减伤 940 的分类 {effect.Values[2]} 尚未取得";
                            return false;
                        }
                        cutRate += distinct * effect.Values[1];
                    }
                    break;
                case 414:
                case 416 when attacker is { Unit.Attribute: 1 }:
                case 425 when attacker is { Unit.Attribute: 4 }:
                case 429 when attacker is { Unit.Attribute: 2 }:
                case 430 when attacker is { Unit.AttackKind: 1 }:
                case 434 when attacker is { Unit.Attribute: 3 }:
                case 435 when attacker is { Unit.AttackKind: 3 }:
                case 436 when attacker is { Unit.AttackKind: 2 }:
                    extraDamageRate += effect.Values[0];
                    break;
                case 438 or 439 when attacker is not null:
                    int race = effect.Type == 438 ? 1 : 2;
                    if (!TryMatchRace(battle, attacker, isPlayerAttack, race, true, effect.Type, out bool matchesRace, out issue))
                        return false;
                    if (!matchesRace)
                        break;
                    if (effect.Type == 438)
                    {
                        if (defender.DominationLevel is not int domination)
                        {
                            issue = "目标制压层数尚未取得";
                            return false;
                        }
                        extraDamageRate += (Math.Max(1, domination) - 1) * effect.Values[1];
                    }
                    extraDamageRate += effect.Values[0];
                    break;
                case >= 904 and <= 907:
                    bool matched = effect.Type == 905 ? charged : attackType == effect.Type - 903;
                    if (matched) damageRate += effect.Values[1];
                    else if (effect.PassiveCooldown <= 0) damageRate -= effect.Values[0];
                    break;
                case 919 when attacker is not null:
                    // Native skips the cut when the attacker's unison view is active.
                    bool? unisonForCut = unisonMembers != null ? unisonMembers.Count > 1 : attacker.IsUnisonActive;
                    if (unisonForCut is not bool isUnisonCut)
                    {
                        issue = "攻击者合击状态尚未取得（非合击单位减伤）";
                        return false;
                    }
                    if (!isUnisonCut) cutRate -= effect.Values[0];
                    break;
                case 909 when attacker is not null:
                    if (!TryMatchRaceCut(battle, attacker, isPlayerAttack, effect.Values, out bool raceCut, out issue))
                        return false;
                    if (raceCut) cutRate -= effect.Values[0];
                    break;
                case 913 when attacker is not null && MatchesComparison(attacker.Unit.AttackKind, effect):
                case 915 when attacker is not null && MatchesComparison(attacker.Unit.Attribute, effect):
                    cutRate -= effect.Values[0];
                    break;
                case 914:
                    limit = Math.Min(limit, effect.Values[0]);
                    break;
                case 927:
                    nonCriticalCutRate -= effect.Values[0];
                    break;
                case 30015 when stunned:
                    stunRate -= effect.SkillEffectValue;
                    break;
            }
        }

        int fieldCutRate = 0;
        if (attacker is not null)
        {
            if (stunned)
            {
                var defendingTeam = defendingTeamAtHit ?? (isPlayerAttack ? battle.EnemyTeam : battle.PlayerTeam);
                if (defendingTeam.Sumizome is { } area)
                {
                    int laneIndex = Array.IndexOf(area.Lanes, defender.Lane);
                    if (laneIndex >= 0 && laneIndex < area.Fronts.Length && defender.RemainingNotes >= area.Fronts[laneIndex])
                        stunRate += area.Level * area.StunRatePerLevel;
                }
                foreach (EffectSnapshot effect in attacker.ActiveEffects)
                {
                    if (effect.Type is 30013 or 30034 or 30059) stunRate += effect.SkillEffectValue;
                    if (effect.Type == 3004) stunRate += effect.Values[0];
                }
            }

            int[] attackerFieldTypes = stunned ? new[] { 8, 1003 } : new[] { 8 };
            if (!ClientFieldEffects.TryGetApplicableFields(battle, attacker, isPlayerAttack, attackerFieldTypes,
                    out var attackerFields, out issue))
                return false;

            foreach (FieldEffectSnapshot field in attackerFields)
            {
                // Each field 8 recalculates the cut from the same damage. The last one wins.
                if (field.Type == 8) fieldCutRate = field.Values[0];
                else if (field.Type == 1003) stunRate += field.Values[0];
            }

            if (!stunned)
            {
                if (!ClientFieldEffects.TryGetApplicableFields(battle, defender, !isPlayerAttack, new[] { 5 },
                        out var defenderFields, out issue))
                    return false;
                foreach (FieldEffectSnapshot field in defenderFields)
                    cutRate -= field.Values[0];
            }
        }

        float down = attacker is not null && stunned ? 2f + BattleRate(stunRate, divisor) : 1f;
        int boost = isPlayerAttack && battle.Calculation.BoostRate > 0 ? battle.Calculation.BoostRate : 1;
        corrections = new ClientDamageCorrections(divisor, down, damageRate, extraDamageRate, boost,
            cutRate, nonCriticalCutRate, limit, fieldCutRate, packetRules);
        if (packetRules != null)
            corrections = corrections.AtPacket((isPlayerAttack ? battle.PlayerTeam : battle.EnemyTeam).Rush, 0);
        return true;
    }

    private static bool TryMatchRaceCut(BattleSnapshot battle, ActorSnapshot attacker, bool isPlayerAttack,
        int[] values, out bool applies, out string issue)
    {
        issue = "";
        applies = false;
        if (values.Length < 5)
        {
            issue = "种族承伤效果 909 的原始参数尚未取得";
            return false;
        }

        int race = values[1];
        if (race == 0)
        {
            applies = true;
            return true;
        }

        if (!TryMatchRace(battle, attacker, isPlayerAttack, race, values[4] != 0, 909, out bool matches, out issue))
            return false;
        applies = values[2] == 1 ? matches : !matches;
        return true;
    }

    private static bool TryMatchRace(BattleSnapshot battle, ActorSnapshot attacker, bool isPlayerAttack,
        int race, bool includeAdditional, int effectType, out bool applies, out string issue)
    {
        applies = false;
        issue = "";
        bool? matches = attacker.Unit.Camp == race;
        if (matches == false && includeAdditional)
        {
            matches = attacker.RaceState is null ? null : attacker.RaceState.AdditionalRace == race;
            int side = isPlayerAttack ? 1 : 2;
            if (matches != true && battle.FieldEffects?.Any(field => field.TargetType == side && field.Type == 1008) == true)
            {
                if (attacker.Unit.Affiliations is null)
                {
                    issue = $"种族承伤效果 {effectType} 的场地所属条件尚未取得";
                    return false;
                }
                if (attacker.Unit.Affiliations.Any(affiliation => affiliation > 0))
                {
                    if (!ClientFieldEffects.TryGetApplicableFields(battle, attacker, isPlayerAttack, new[] { 1008 },
                            out var fields, out issue))
                        return false;
                    if (fields.Any(field => (field.Values[0] & 2) != 0))
                        matches = true;
                }
            }
        }

        if (!matches.HasValue)
        {
            issue = $"种族承伤效果 {effectType} 的攻击者种族尚未取得";
            return false;
        }
        applies = matches.Value;
        return true;
    }

    private static bool MatchesComparison(int attackerValue, EffectSnapshot effect)
        => effect.Values[2] switch
        {
            1 => attackerValue == effect.Values[1],
            2 => attackerValue != effect.Values[1],
            _ => false
        };

}
