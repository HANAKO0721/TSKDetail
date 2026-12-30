namespace TSKDetail.Core;

public sealed partial class ClientActionPrediction
{
    private static int? TeamVulnerability(IReadOnlyList<ActorSnapshot> members, int[] v) =>
        v[0] * (v[1] switch
        {
            1 => CountTeamAttributeOr(members, v[2], _ => false),
            2 => CountTeamRaceMask(members, 1 << (v[2] - 1)),
            3 => members.Count(m => ClientFieldEffects.MatchesAttackKind(m, v[2])),
            _ => (int?)null
        });

    internal static int? ResolveSubAttribute(IReadOnlyList<ActorSnapshot> party, ActorSnapshot caster, int[] values)
        => values[1] switch
        {
            0 => values[0],
            3 => party.GroupBy(a => a.Unit.Attribute).OrderByDescending(g => g.Count()).First().Key,
            1 or 2 => party.FirstOrDefault(a => a.Lane == caster.Lane + (values[1] == 1 ? -1 : 1))?.Unit.Attribute,
            _ => null
        };

    internal static bool? AppliesToAttacker(
        IReadOnlyList<ActorSnapshot> players, ActorSnapshot actor, IReadOnlyList<EffectSnapshot> skillEffects,
        SkillEffectDefinition effect, int correctionDivisor, int noteStatus)
    {
        bool? target = AllyTarget(players, actor, skillEffects, effect);
        return target == true ? AllyApplication(players, actor, skillEffects, effect, correctionDivisor, noteStatus) : target;
    }

    private static bool? MatchesLeftPairTarget(ActorSnapshot caster, ActorSnapshot ally, SkillEffectDefinition effect)
    {
        if (caster.Lane - ally.Lane is not (1 or 2)) return false;
        var filter = effect.TargetValues;
        return filter.ElementAtOrDefault(0) switch
        {
            0 => true,
            1 when filter.Length >= 2 => ClientAttributeFormula.MatchesActorAttribute(ally, filter[1], false),
            _ => null
        };
    }

    private static bool LeftPairMatches(IReadOnlyList<ActorSnapshot> party, int lane, bool same)
    {
        var left = party.FirstOrDefault(p => p.Lane == lane - 1);
        var second = party.FirstOrDefault(p => p.Lane == lane - 2);
        return left != null && second != null && (left.Unit.Role == second.Unit.Role) == same;
    }

    private static bool? AllyTarget(IReadOnlyList<ActorSnapshot> players, ActorSnapshot actor,
        IReadOnlyList<EffectSnapshot> skillEffects, SkillEffectDefinition effect)
        => effect.Target switch
        {
            // Target 68 includes allies who match the caster's main or additional attribute.
            1 or 3 or 68 => true,
            30 or 34 => false, // These selectors reach the immediate left or right lane.
            47 when effect.TargetValues.Length >= 2 => ClientAttributeFormula.MatchesActorAttribute(actor, effect.TargetValues[0], effect.TargetValues[1] == 1),
            48 when effect.TargetValues.Length >= 1 => MatchesRace(actor, effect.TargetValues[0]),
            50 when effect.TargetValues.Length >= 2 => MatchesAttributeOrRaceMask(actor, effect.TargetValues[0], effect.TargetValues[1]),
            53 when effect.TargetValues.Length >= 1 && ((actor.StarPowerMask & 4) != 0 || actor.Unit.AttackKind > 0)
                => ClientFieldEffects.MatchesAttackKind(actor, effect.TargetValues[0]),
            54 when effect.TargetValues.Length >= 1 => MatchesAffiliation(actor, effect.TargetValues[0]),
            55 when effect.TargetValues.Length >= 1 => skillEffects.Any(active => active.Type == effect.TargetValues[0]),
            // FindLast scans the team in formation order, independently of timeline position.
            56 when effect.TargetValues.Length >= 3 && effect.TargetValues[0] == 1 && effect.TargetValues[2] == 0
                => players.Skip(Math.Max(0, players.Count - effect.TargetValues[1])).Any(p => p.Lane == actor.Lane),
            60 when effect.TargetValues.Length >= 2 => MatchesAttributeMask(actor, effect.TargetValues[0])
                | MatchesAffiliationMask(actor, effect.TargetValues[1] & 255),
            65 when effect.TargetValues.Length >= 2 => MatchesRaceOrAffiliation(actor, effect.TargetValues[0], effect.TargetValues[1]),
            66 when effect.TargetValues.Length >= 2 => ClientFieldEffects.MatchesAttackKindMask(actor, effect.TargetValues[0])
                | MatchesAffiliationMask(actor, effect.TargetValues[1] & 255),
            67 when effect.TargetValues.Length >= 2 => MatchesAttributeMask(actor, effect.TargetValues[0])
                | ClientFieldEffects.MatchesAttackKindMask(actor, effect.TargetValues[1]),
            _ => null
        };

    private static bool? AllyApplication(IReadOnlyList<ActorSnapshot> players, ActorSnapshot actor,
        IReadOnlyList<EffectSnapshot> skillEffects, SkillEffectDefinition effect, int correctionDivisor, int noteStatus)
    {
        if (effect.Apply == 0 && effect.ApplyRate == 0)
            return true;
        if (effect.ApplyRate < correctionDivisor)
            return null;
        if (effect.Apply == 10 && effect.ApplyValues.Length > 0)
            return ClientAttributeFormula.MatchesActorAttribute(actor, effect.ApplyValues[0], false);
        if (effect.Apply == 16 && effect.ApplyValues.Length > 0)
            return MatchesRace(actor, effect.ApplyValues[0]);
        if (effect.Apply == 27)
            return (noteStatus & 6) != 0;
        if (effect.Apply == 32)
            return skillEffects.Any(active => active.Type != 0 && effect.ApplyValues.Contains(active.Type));
        if (effect.Apply == 35)
            return skillEffects.Any(active => effect.ApplyValues.Contains(active.Type));
        if (effect.Apply == 42 && effect.ApplyValues.Length >= 3 && effect.ApplyValues[2] == 0)
            return players.Count(ally => (ally.Lane == actor.Lane ? skillEffects : ally.ActiveEffects)
                .Any(active => active.Type == effect.ApplyValues[0])) >= effect.ApplyValues[1];
        if (effect.Apply == 43 && effect.ApplyValues.Length >= 2)
            return HasTeamAffiliationCount(players, effect.ApplyValues[0], effect.ApplyValues[1]);
        if (effect.Apply == 71 && effect.ApplyValues.Length >= 2)
            return MeetsSubAttributeCount(players, actor, skillEffects, effect.ApplyValues[0], effect.ApplyValues[1]);
        if (effect.Apply == 86 && effect.ApplyValues.Length > 0)
            return actor.Reincarnation is { } reincarnation ? reincarnation.Level >= effect.ApplyValues[0] : null;
        if (effect.Apply == 96 && effect.ApplyValues.Length > 0)
            return actor.Delusion is { } state ? state.Level >= effect.ApplyValues[0] : null;
        if (effect.Apply == 99 && effect.ApplyValues.Length > 0)
            return actor.HolyBell is { } bell ? bell.Enabled && bell.Level >= effect.ApplyValues[0] : null;
        if (effect.Apply == 74 && effect.ApplyValues.Length > 0)
            return actor.MochiCount >= effect.ApplyValues[0];
        if (effect.Apply == 37 && effect.ApplyValues.Length >= 2 && effect.ApplyValues[0] is >= 1 and <= 3)
        {
            int? raceCount = CountTeamRaceMask(players, 1 << (effect.ApplyValues[0] - 1));
            return raceCount.HasValue ? raceCount.Value >= effect.ApplyValues[1] : null;
        }
        if (effect.Apply == 83 && effect.ApplyValues.Length >= 3 && effect.ApplyValues[0] == 2)
            return HasSameMainAttributeRaceCount(players, effect.ApplyValues[1], effect.ApplyValues[2]);
        if (effect.Apply == 45 && effect.ApplyValues.Length >= 3)
            return HasMatchingNotes(players, effect.ApplyValues[2], ally =>
                (effect.ApplyValues[0] == 0 ? false : MatchesRace(ally, effect.ApplyValues[0]))
                | (effect.ApplyValues[1] == 0 ? false : ClientAttributeFormula.MatchesActorAttribute(ally, effect.ApplyValues[1], false)));
        if (effect.Apply == 66 && effect.ApplyValues.Length >= 2 && effect.ApplyValues[0] is >= 1 and <= 7)
            return HasTeamAttackKindCounts(players, effect.ApplyValues[0], effect.ApplyValues[1]);
        if (effect.Apply == 63 && effect.ApplyValues.Length >= 1)
            return players.Select(ally => ally.Unit.Attribute).Distinct().Count() >= effect.ApplyValues[0];
        if (effect.Apply != 49 || effect.ApplyValues.Length < 3)
            return null;
        if (DistinctTeamAttributeCount(players, actor, skillEffects) >= effect.ApplyValues[2])
            return true;

        return HasTeamAttributeCount(players, effect.ApplyValues[0], effect.ApplyValues[1]);
    }

    private static bool? MeetsSubAttributeCount(IReadOnlyList<ActorSnapshot> players, ActorSnapshot actor,
        IReadOnlyList<EffectSnapshot> casterEffects, int attribute, int minimum)
        => HasMatchingNotes(players, minimum, ally =>
        {
            IReadOnlyList<EffectSnapshot> effects = ally.Lane == actor.Lane ? casterEffects : ally.ActiveEffects;
            if (!effects.Any(effect => effect.Type == 367))
                return false;
            return ally.AttributeState is { } current ? current.AdditionalAttribute == attribute : null;
        });

    private static bool? HasTeamAttackKindCounts(IReadOnlyList<ActorSnapshot> players, int mask, int minimum)
    {
        bool? matches = true;
        for (int kind = 1; kind <= 3; kind++)
        {
            if ((mask & (1 << (kind - 1))) != 0)
                matches &= HasMatchingNotes(players, minimum, ally => (ally.StarPowerMask & 4) != 0 ? true
                    : ally.Unit.AttackKind > 0 ? ally.Unit.AttackKind == kind : null);
        }
        return matches;
    }

    private static bool? HasTeamAttributeCount(IReadOnlyList<ActorSnapshot> players, int attribute, int minimum)
        => HasMatchingNotes(players, minimum, ally => ClientAttributeFormula.MatchesActorAttribute(ally, attribute, false));

    private static bool? HasTeamAffiliationCount(IEnumerable<ActorSnapshot> players, int affiliation, int minimum)
        => HasMatchingNotes(players, minimum, ally => MatchesAffiliation(ally, affiliation));

    private static bool? MatchesAffiliation(ActorSnapshot actor, int affiliation)
        => affiliation > 0 ? actor.Unit.Affiliations?.Contains(affiliation) : false;

    private static bool? HasSameMainAttributeRaceCount(IReadOnlyList<ActorSnapshot> players, int race, int minimum)
    {
        bool unresolved = false;
        foreach (var group in players.GroupBy(ally => ally.Unit.Attribute))
        {
            bool? matches = HasMatchingNotes(group, minimum, ally => MatchesRace(ally, race));
            if (matches == true)
                return true;
            unresolved |= !matches.HasValue;
        }
        return unresolved ? null : false;
    }

    private static bool? HasMatchingNotes(IEnumerable<ActorSnapshot> notes, int minimum, Func<ActorSnapshot, bool?> predicate)
    {
        int matches = 0;
        int unknown = 0;
        foreach (ActorSnapshot note in notes)
        {
            bool? match = predicate(note);
            if (match == true)
                matches++;
            else if (!match.HasValue)
                unknown++;
        }
        if (matches >= minimum)
            return true;
        return matches + unknown < minimum ? false : null;
    }

    private static EffectSnapshot ProjectEffect(SkillEffectDefinition effect, ActorSnapshot source, int resolvedValue)
    {
        return new EffectSnapshot
        {
            Id = effect.Id,
            Type = effect.Type,
            Target = effect.Target,
            TargetValues = effect.TargetValues,
            Apply = effect.Apply,
            ApplyRate = effect.ApplyRate,
            ApplyValues = effect.ApplyValues,
            SkillEffectValue = resolvedValue,
            Values = effect.Values,
            TimeType = effect.TimeType,
            Time = effect.Time,
            TimeMaximum = effect.Time,
            SourceUnitId = source.Unit.Id,
            SourceLane = source.Lane
        };
    }

    private static int? CountDistinctRoles(IReadOnlyList<ActorSnapshot> players, Func<ActorSnapshot, bool?> predicate)
    {
        var roles = new HashSet<int>();
        foreach (ActorSnapshot ally in players)
        {
            bool? matches = predicate(ally);
            if (!matches.HasValue)
                return null;
            if (matches.Value)
                roles.Add(ally.Unit.Role);
        }
        return roles.Count;
    }

    internal static bool? MatchesAttributeMask(ActorSnapshot actor, int mask)
    {
        bool? matches = false;
        for (int attribute = 1; attribute <= 5; attribute++)
        {
            if ((mask & (1 << (attribute - 1))) == 0)
                continue;
            matches |= ClientAttributeFormula.MatchesActorAttribute(actor, attribute, false);
            if (matches == true)
                return true;
        }
        return matches;
    }

    private static int? CountTeamAttributeOr(IReadOnlyList<ActorSnapshot> players, int attribute,
        Func<ActorSnapshot, bool?> otherCondition)
    {
        int count = 0;
        foreach (ActorSnapshot ally in players)
        {
            bool? hasAttribute = ClientAttributeFormula.MatchesActorAttribute(ally, attribute, false);
            bool? matchesOther = otherCondition(ally);
            if (hasAttribute == true || matchesOther == true)
                count++;
            else if (!hasAttribute.HasValue || !matchesOther.HasValue)
                return null;
        }
        return count;
    }

    private static int? CountTeamRaceMask(IEnumerable<ActorSnapshot> players, int raceMask)
    {
        int count = 0;
        foreach (ActorSnapshot ally in players)
        {
            bool matches = false;
            bool unresolved = false;
            for (int race = 1; race <= 3; race++)
            {
                if ((raceMask & (1 << (race - 1))) == 0)
                    continue;
                bool? result = MatchesRace(ally, race);
                if (result == true)
                {
                    matches = true;
                    break;
                }
                unresolved |= !result.HasValue;
            }
            if (matches)
                count++;
            else if (unresolved)
                return null;
        }
        return count;
    }

    private static bool? MatchesRace(ActorSnapshot actor, int race)
    {
        if (actor.Unit.Camp == race || (actor.StarPowerMask & 2) != 0)
            return true;
        return actor.RaceState is null ? null : actor.RaceState.AdditionalRace == race;
    }

    private static bool? MatchesAttributeOrRaceMask(ActorSnapshot actor, int attributeMask, int raceMask)
        => MatchesAttributeMask(actor, attributeMask)
            | (CountTeamRaceMask(new[] { actor }, raceMask) is int races ? races > 0 : null);

    private static bool? MatchesRaceOrAffiliation(ActorSnapshot actor, int raceMask, int affiliationMask)
    {
        int? raceMatches = CountTeamRaceMask(new[] { actor }, raceMask);
        if (raceMatches > 0)
            return true;
        bool? affiliationMatches = MatchesAffiliationMask(actor, affiliationMask);
        if (affiliationMatches == true)
            return true;
        return raceMatches.HasValue && affiliationMatches.HasValue ? false : null;
    }

    private static bool? MatchesAffiliationMask(ActorSnapshot actor, int affiliationMask)
        => affiliationMask == 0 ? false : actor.Unit.Affiliations?.Any(affiliation =>
            affiliation is > 0 and <= 32 && (affiliationMask & (1 << (affiliation - 1))) != 0);

    private static int DistinctTeamAttributeCount(
        IReadOnlyList<ActorSnapshot> players, ActorSnapshot actor, IReadOnlyList<EffectSnapshot> skillEffects)
    {
        var attributes = new HashSet<int>();
        int addition = 0;
        foreach (ActorSnapshot ally in players)
        {
            attributes.Add(ally.Unit.Attribute);
            IReadOnlyList<EffectSnapshot> effects = ally.Lane == actor.Lane ? skillEffects : ally.ActiveEffects;
            EffectSnapshot? subAttribute = effects.FirstOrDefault(effect => effect.Type == 367);
            if (subAttribute is not null)
                attributes.Add(subAttribute.Values[0]);
            EffectSnapshot? countBonus = effects.FirstOrDefault(effect => effect.Type == 30011);
            if (countBonus is not null)
                addition += countBonus.Values[0];
            if (effects.Any(effect => effect.Type == 918))
                addition++;
        }
        return Math.Min(6, attributes.Count + addition);
    }

    private static IEnumerable<ActorSnapshot> AdjacentEnemies(IReadOnlyList<ActorSnapshot> enemies, int selectedLane, int distance = 1)
        => enemies.Where(enemy => Math.Abs(enemy.Lane - selectedLane) <= distance);
}
