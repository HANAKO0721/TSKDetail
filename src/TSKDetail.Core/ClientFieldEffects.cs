namespace TSKDetail.Core;

public static class ClientFieldEffects
{
    /// <summary>Returns fields for the requested types and actor in client list order.</summary>
    public static bool TryGetApplicableFields(BattleSnapshot battle, ActorSnapshot actor, bool isPlayer,
        IReadOnlyCollection<int> types, out IReadOnlyList<FieldEffectSnapshot> fields, out string reason)
    {
        fields = Array.Empty<FieldEffectSnapshot>();
        reason = "";
        if (types.Count == 0) return true;
        if (battle.FieldEffects is null)
        {
            reason = "场地状态尚未取得";
            return false;
        }

        if (battle.FieldEffects.Count == 0) return true;
        var applicable = new List<FieldEffectSnapshot>();
        foreach (FieldEffectSnapshot field in battle.FieldEffects)
        {
            if (!types.Contains(field.Type)) continue;
            int? count = CountApplicationsToActor(field, actor, isPlayer);
            if (!count.HasValue)
            {
                string name = string.IsNullOrEmpty(field.Name) ? $"场地效果 {field.Id}" : field.Name;
                string dependency = field.Condition switch
                {
                    2 => "种族条件",
                    4 => "所属条件",
                    _ => "条件参数"
                };
                reason = $"「{name}」的{dependency}尚未取得";
                return false;
            }
            for (int i = 0; i < count.Value; i++)
                applicable.Add(field);
        }

        fields = applicable;
        return true;
    }

    /// <summary>Checks the ordinary field path for this actor. Null indicates missing condition data.</summary>
    public static bool? AppliesToActor(FieldEffectSnapshot field, ActorSnapshot actor, bool isPlayer)
        => CountApplicationsToActor(field, actor, isPlayer) is int count ? count > 0 : null;

    /// <summary>Counts how many times the ordinary field path applies this field to the actor. Null indicates missing condition data.</summary>
    public static int? CountApplicationsToActor(FieldEffectSnapshot field, ActorSnapshot actor, bool isPlayer)
        => field.TargetType == (isPlayer ? 1 : 2) ? CountConditionMatches(field, actor) : 0;

    private static int? CountConditionMatches(FieldEffectSnapshot field, ActorSnapshot actor)
    {
        if (field.Condition == 0) return 1;
        // Unison conditions are checked by a separate client method.
        if (field.Condition is < 1 or > 5) return 0;
        if (field.ConditionValues.Length == 0) return null;

        int bits = field.ConditionValues[0];
        return field.Condition switch
        {
            1 => HasBit(bits, actor.Unit.Attribute) ? 1 : 0,
            2 => MatchesRace(bits, actor) is bool race ? (race ? 1 : 0) : null,
            3 => HasBit(bits, actor.Unit.Role) ? 1 : 0,
            4 => actor.Unit.Affiliations?.Count(affiliation => HasBit(bits, affiliation)),
            5 => HasBit(bits, actor.Unit.AttackKind) ? 1 : 0,
            _ => 0
        };
    }

    internal static bool? MatchesRace(int bits, ActorSnapshot actor)
    {
        if (HasBit(bits, actor.Unit.Camp)) return true;
        if (actor.RaceState is null) return null;
        return actor.RaceState.AdditionalRace is int race && HasBit(bits, race);
    }

    internal static bool TryGetUnisonRate(BattleSnapshot battle, IReadOnlyList<ActorSnapshot> members,
        out int rate, out string issue)
    {
        rate = 0;
        issue = "";
        if (battle.FieldEffects == null)
        {
            issue = "合击场地尚未取得";
            return false;
        }
        foreach (var field in battle.FieldEffects)
        {
            if (field.Type != 1000 || field.TargetType != 1 || field.Condition is < 6 or > 9) continue;
            if (field.ConditionValues.Length < 2 || field.Values.Length == 0)
            {
                issue = "合击场地 1000 缺少参战条件或倍率";
                return false;
            }
            int mask = field.ConditionValues[0], required = field.ConditionValues[1];
            if (field.Condition != 8 && members.Count < required) continue;
            int matches = 0, missing = 0;
            foreach (var member in members)
            {
                if (field.Condition == 8)
                {
                    if (member.Unit.Affiliations is null) missing++;
                    else matches += member.Unit.Affiliations.Count(id => HasBit(mask, id));
                    continue;
                }
                bool? include = field.Condition switch
                {
                    6 => HasBit(mask, member.Unit.Attribute),
                    7 => MatchesRace(mask, member),
                    _ => HasBit(mask, member.Unit.AttackKind)
                };
                if (include == true) matches++;
                if (!include.HasValue) missing++;
            }
            if (matches >= required) rate += field.Values[0];
            else if (field.Condition == 8 ? missing > 0 : matches + missing >= required)
            {
                issue = $"合击场地 {field.Name} 的参战种族或所属未取得";
                return false;
            }
        }
        return true;
    }

    internal static int Sum(IReadOnlyList<FieldEffectSnapshot> fields, int type, int index = 0)
    {
        int total = 0;
        foreach (var field in fields)
            if (field.Type == type) total += field.Values[index];
        return total;
    }

    internal static bool IsKnown(int type) => type is >= 1 and <= 10 or >= 1000 and <= 1013;
    internal static bool MatchesAttackKind(ActorSnapshot actor, int kind) =>
        actor.Unit.AttackKind == kind || (actor.StarPowerMask & 4) != 0;

    internal static bool MatchesAttackKindMask(ActorSnapshot actor, int mask) =>
        (mask & 7) != 0 && ((actor.StarPowerMask & 4) != 0
            || actor.Unit.AttackKind is >= 1 and <= 3 && (mask & (1 << (actor.Unit.AttackKind - 1))) != 0);

    internal static bool? MatchesRaceOrMainAttribute(BattleSnapshot battle, ActorSnapshot actor, bool player,
        int races, int attributes, bool includeSubRace)
    {
        // CheckRaceOrType only uses the main attribute, even when subraces are enabled.
        if (HasBit(attributes, actor.Unit.Attribute) || HasBit(races, actor.Unit.Camp)) return true;
        if (!includeSubRace || races == 0) return false;
        if ((actor.StarPowerMask & 2) != 0) return true;
        if (actor.RaceState?.AdditionalRace is int sub && HasBit(races, sub)) return true;
        if (battle.FieldEffects?.Any(field => field.Type == 1008 && field.TargetType == (player ? 1 : 2)) == true)
        {
            if (actor.Unit.Affiliations == null) return null;
            if (actor.Unit.Affiliations.Any(id => id > 0))
            {
                if (!TryGetApplicableFields(battle, actor, player, new[] { 1008 }, out var fields, out _)) return null;
                if (fields.Any(field => (field.Values[0] & 2) != 0)) return true;
            }
        }
        return actor.RaceState == null ? null : false;
    }

    internal static bool HasBit(int bits, int value) => value > 0 && (bits & (1 << (value - 1))) != 0;
}
