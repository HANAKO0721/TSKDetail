namespace TSKDetail.Core;

public enum EffectOriginKind
{
    Ex, Equipment, Enemy, Specific, SisterActive, SisterSupport, WeakGauge, WeakGaugeSpecial
}

public sealed class EffectOrigin
{
    internal EffectOrigin(UnitParameters unit, SkillSnapshot skill, EffectOriginKind kind, int? lane)
    {
        Unit = unit;
        Skill = skill;
        Kind = kind;
        Lane = lane;
    }

    public UnitParameters Unit { get; }
    public SkillSnapshot Skill { get; }
    public EffectOriginKind Kind { get; }
    public int? Lane { get; }
}

public sealed class EffectGroup
{
    private readonly List<EffectSnapshot> instances;

    internal EffectGroup(EffectSnapshot instance, EffectOrigin? origin, SkillEffectDefinition? definition, IReadOnlyList<EffectOrigin> candidates)
    {
        Origin = origin;
        Candidates = candidates;
        Definition = definition;
        instances = new List<EffectSnapshot> { instance };
    }

    public EffectOrigin? Origin { get; }
    public IReadOnlyList<EffectOrigin> Candidates { get; }
    public int Type => instances[0].Type;
    public IReadOnlyList<EffectSnapshot> Instances => instances;
    internal SkillEffectDefinition? Definition { get; }

    internal void Add(EffectSnapshot instance) => instances.Add(instance);
}

public readonly struct ObservedExEffectSource
{
    public ObservedExEffectSource(int unitId, int lane, int skillSlot, int masterId, int skillId)
    {
        UnitId = unitId;
        Lane = lane;
        SkillSlot = skillSlot;
        MasterId = masterId;
        SkillId = skillId;
    }

    public int UnitId { get; }
    public int Lane { get; }
    public int SkillSlot { get; }
    public int MasterId { get; }
    public int SkillId { get; }
}

public static class EffectOrigins
{
    public static IReadOnlyList<EffectGroup> Group(BattleSnapshot battle, ActorSnapshot recipient,
        IReadOnlyDictionary<ulong, ObservedExEffectSource>? observedExSources = null)
    {
        if (recipient.ActiveEffects.Count == 0) return Array.Empty<EffectGroup>();

        ActorSnapshot[] notes = battle.Players.Concat(battle.Enemies).ToArray();
        bool playerRecipient = battle.Players.Any(note => note.Unit.Id == recipient.Unit.Id && note.Lane == recipient.Lane);
        var candidates = new List<EffectOrigin>();
        foreach (ActorSnapshot note in notes)
        {
            UnitParameters unit = note.Unit;
            if (!recipient.ActiveEffects.Any(effect => MatchesSourceNote(effect, unit.Id, note.Lane))
                && !unit.SpecificSkills.Any(skill => skill.Effects.Any(effect => effect.Type == 739))) continue;
            Add(unit, note.Lane, EffectOriginKind.Ex, unit.Skills);
            Add(unit, note.Lane, EffectOriginKind.Equipment, unit.EquipmentSkills);
            Add(unit, note.Lane, EffectOriginKind.Enemy, unit.EnemySkills);
            Add(unit, note.Lane, EffectOriginKind.Specific, unit.SpecificSkills);
            Add(unit, note.Lane, EffectOriginKind.WeakGauge, unit.WeakGaugeSkills);
            Add(unit, note.Lane, EffectOriginKind.WeakGaugeSpecial, unit.WeakGaugeSpecialSkills);
        }
        foreach (SisterSnapshot sister in battle.Sisters)
        {
            Add(sister.Unit, null, EffectOriginKind.SisterActive, sister.Unit.SisterActiveSkills);
            Add(sister.Unit, null, EffectOriginKind.SisterSupport, sister.Unit.SisterSupportSkills);
        }

        var groups = new List<EffectGroup>();
        foreach (EffectSnapshot instance in recipient.ActiveEffects)
        {
            var (origin, definition, possible) = FindOrigin(instance, recipient, notes, battle.Players, playerRecipient, candidates, observedExSources);
            EffectGroup? group = definition is null ? null : groups.Find(candidate =>
                candidate.Origin == origin && candidate.Definition == definition && candidate.Type == instance.Type);
            if (group is null) groups.Add(new EffectGroup(instance, origin, definition, possible));
            else group.Add(instance);
        }
        return groups;

        void Add(UnitParameters unit, int? lane, EffectOriginKind kind, IReadOnlyList<SkillSnapshot> skills)
        {
            foreach (SkillSnapshot skill in skills)
                candidates.Add(new EffectOrigin(unit, skill, kind, lane));
        }
    }

    private static (EffectOrigin? Origin, SkillEffectDefinition? Definition, IReadOnlyList<EffectOrigin> Candidates) FindOrigin(
        EffectSnapshot effect, ActorSnapshot recipient, IReadOnlyList<ActorSnapshot> notes, IReadOnlyList<ActorSnapshot> players, bool playerRecipient,
        IReadOnlyList<EffectOrigin> candidates,
        IReadOnlyDictionary<ulong, ObservedExEffectSource>? observedExSources)
    {
        if (effect.IsCopy || effect.Values.Length != 5
            || effect.SourceSisterId is null && !notes.Any(note => MatchesSourceNote(effect, note.Unit.Id, note.Lane)))
            return (null, null, Array.Empty<EffectOrigin>());

        var matches = new List<(EffectOrigin Origin, SkillEffectDefinition Definition)>();
        foreach (EffectOrigin candidate in candidates)
        {
            // Projected Sister grants have a Sister ID and no source lane. Live support
            // effects can instead borrow the leading Note without identifying a Sister.
            if (effect.SourceSisterId is int sisterId && (candidate.Lane.HasValue || candidate.Unit.Id != sisterId)) continue;
            // HealDrive borrows the healer as SourceNote, even when another ally owns 739.
            bool healDrive = candidate.Kind == EffectOriginKind.Specific
                && candidate.Skill.Effects.Any(definition => MatchesHealDrive(effect, definition))
                && playerRecipient
                && players.Any(note => note.Unit.Role == 5 && MatchesSourceNote(effect, note.Unit.Id, note.Lane))
                && players.Any(note => note.Unit == candidate.Unit && note.Lane == candidate.Lane);
            if (candidate.Lane is int lane && !MatchesSourceNote(effect, candidate.Unit.Id, lane) && !healDrive) continue;
            TriggerDefinition? effectTrigger = candidate.Kind == EffectOriginKind.SisterActive ? null : candidate.Skill.Trigger;
            bool ordinaryTrigger = MatchesTrigger(effect, effectTrigger);
            bool sisterCounterTrigger = !ordinaryTrigger && candidate.Kind == EffectOriginKind.SisterActive
                && MatchesTrigger(effect, candidate.Skill.Trigger);
            if (!ordinaryTrigger && !sisterCounterTrigger) continue;
            ActorSnapshot? source = candidate.Lane is int sourceLane
                ? notes.FirstOrDefault(note => note.Unit == candidate.Unit && note.Lane == sourceLane) : null;
            int slot = EquipmentSlot(candidate);
            SkillEffectDefinition[] prepared = candidate.Skill.Effects.Select((definition, index) =>
                source is not null && slot > 0
                    ? ClientDamageFormula.PrepareSkillEffect(definition, slot, index + 1, source.ActiveEffects)
                    : definition).ToArray();
            // The observed Sister 2016 counter tail retains the skill trigger. The head clears it,
            // and the tail can outlive both the Team barrier and the source Note's marker.
            int counterIndex = sisterCounterTrigger ? Array.FindLastIndex(prepared, item => item.Type == 2016) : -1;
            if (sisterCounterTrigger && counterIndex < 0) continue;
            for (int index = 0; index < prepared.Length; index++)
            {
                if (sisterCounterTrigger && index <= counterIndex) continue;
                if (MatchesDefinition(effect, prepared, index, players, source, notes.Count - players.Count) || MatchesOverwrittenDefinition(effect, prepared, index)
                    || healDrive && MatchesHealDrive(effect, prepared[index]))
                    matches.Add((candidate, candidate.Skill.Effects[index]));
            }
        }
        // An opening support borrows the front Note and loses its target parameters.
        // Only a single, non-removable registration on a single-race member distinguishes
        // the two race buffs. Keep both candidates for a secondary race or duplicate grants.
        if (matches.Count > 1 && effect is { Target: 48, Trigger: 0, TimeMaximum: 9999, Apply: 0 } &&
            playerRecipient && recipient.RaceState is { AdditionalRace: null } && (recipient.StarPowerMask & 2) == 0 &&
            effect.Values[3] == 2 && matches.All(m => m.Origin.Kind == EffectOriginKind.SisterSupport &&
                m.Definition.TargetValues.Length > 0 && m.Definition.TargetValues[0] is >= 1 and <= 3) &&
            !recipient.ActiveEffects.Any(other => !ReferenceEquals(other, effect) && other.Type == effect.Type &&
                other.Target == effect.Target && other.TimeMaximum == effect.TimeMaximum && other.Values.SequenceEqual(effect.Values)) &&
            matches.Any(m => m.Definition.TargetValues[0] == recipient.Unit.Camp))
            matches.RemoveAll(m => m.Definition.TargetValues[0] != recipient.Unit.Camp);

        EffectOrigin[] possible = matches.Select(match => match.Origin).Distinct().ToArray();
        EffectOrigin? origin = possible.Length == 1 ? possible[0] :
            ConfirmedExOrigin(effect, possible, observedExSources);
        if (origin is null) return (null, null, possible);

        SkillEffectDefinition[] definitions = matches.Where(match => match.Origin == origin)
            .Select(match => match.Definition).Distinct().ToArray();
        return (origin, definitions.Length == 1 ? definitions[0] : null, new[] { origin });
    }

    private static EffectOrigin? ConfirmedExOrigin(EffectSnapshot effect, EffectOrigin[] candidates,
        IReadOnlyDictionary<ulong, ObservedExEffectSource>? observedExSources)
    {
        if (candidates.Length < 2 || effect.InstanceAddress == 0 || observedExSources is null ||
            !observedExSources.TryGetValue(effect.InstanceAddress, out var observed) ||
            !MatchesSourceNote(effect, observed.UnitId, observed.Lane))
            return null;

        // A cast disambiguates playable variants of this actor only.
        if (candidates.Any(candidate => candidate.Unit.Id != observed.UnitId || candidate.Lane != observed.Lane ||
            !IsPlayableEx(candidate)))
            return null;

        EffectOrigin[] selected = candidates.Where(candidate => EquipmentSlot(candidate) == observed.SkillSlot &&
            candidate.Skill.MasterId == observed.MasterId && candidate.Skill.Id == observed.SkillId).ToArray();
        return selected.Length == 1 ? selected[0] : null;
    }

    private static bool IsPlayableEx(EffectOrigin origin) => origin.Kind switch
    {
        EffectOriginKind.Ex => EquipmentSlot(origin) is 1 or 2,
        EffectOriginKind.Specific => EquipmentSlot(origin) is 3 or 4,
        _ => false
    };

    private static int EquipmentSlot(EffectOrigin origin)
    {
        if (origin.Kind == EffectOriginKind.Ex)
        {
            for (int index = 0; index < origin.Unit.Skills.Count; index++)
                if (ReferenceEquals(origin.Unit.Skills[index], origin.Skill)) return index + 1;
        }
        if (origin.Kind == EffectOriginKind.Specific && origin.Skill.Id > 0 && origin.Unit.SpecificGauge is { } gauge)
        {
            foreach (SpecificEffectDefinition effect in gauge.Effects.Where(effect => effect.Type == 1))
            {
                if (effect.Value1 == origin.Skill.Id) return 3;
                if (effect.Value2 == origin.Skill.Id) return 4;
            }
        }
        return 0;
    }
    private static bool MatchesSourceNote(EffectSnapshot effect, int unitId, int lane)
        => effect.SourceUnitId == unitId && effect.SourceLane == lane;

    // CheckHealDrive (13C1677–13C17BB) constructs a new 300/T3 from 739, with the healer as source.
    // Its rate records the old heal overflow. Current HP or a still-active 739 cannot reconstruct that history.
    private static bool MatchesHealDrive(EffectSnapshot effect, SkillEffectDefinition definition)
        => definition is { Type: 739, Target: 1, Apply: 0, ApplyRate: 0, Values.Length: 5 }
            && definition.Values[1] > 0 && definition.Values[2] > 0
            && effect is { Id: 0, Type: 300, Target: 3, TimeType: 0, Apply: 1, ApplyRate: 0, Values.Length: 5 }
            && effect.TimeMaximum == definition.Values[2]
            && effect.TargetValues.All(value => value == 0) && effect.ApplyValues.All(value => value == 0)
            && effect.Values[0] >= 0 && effect.Values[0] % 100 == 0
            && effect.Values[1] == 0 && effect.Values[2] == 0 && effect.Values[3] == 1 && effect.Values[4] == 0;
    private static bool MatchesDefinition(EffectSnapshot effect, SkillEffectDefinition[] prepared, int index,
        IReadOnlyList<ActorSnapshot> players, ActorSnapshot? source, int enemyCount)
    {
        var definition = prepared[index];
        if (!MatchesIdentity(effect, definition) || effect.TimeType != definition.TimeType ||
            effect.TimeMaximum != definition.Time || !MatchesApply(effect, definition)) return false;
        var current = effect.Values;
        var initial = definition.Values;
        if (current.AsSpan().SequenceEqual(initial)) return true;
        if (source == null || effect.Target != 1 || initial.Length != 5 ||
            !current.AsSpan(1).SequenceEqual(initial.AsSpan(1))) return false;

        // These self effects replace only Value1 in the live registration.
        switch (definition.Type)
        {
            case 355 or 356 or 359:
                return current[0] > 0 && current[0] < initial[0];
            case 367 when initial[1] is 1 or 2 or 3:
                return players.Contains(source) && current[0] == ClientActionPrediction.ResolveSubAttribute(players, source, initial);
            case 402 when index > 0 && prepared[index - 1] is { Type: 120, Values.Length: 5 } hit:
                // Each hit recipient lowers this self-delay by the attack's Value5.
                // Positions may have changed since that cast, so retain all possible sources.
                int delta = initial[0] - current[0], step = hit.Values[4];
                return step > 0 && delta > 0 && delta % step == 0 && delta / step <= enemyCount;
            default:
                return false;
        }
    }


    private static bool MatchesIdentity(EffectSnapshot effect, SkillEffectDefinition definition)
        => effect.Id == definition.Id
            && effect.Type == definition.Type
            && effect.Target == definition.Target
            // The client's clone constructor retains Target but does not copy its three parameters.
            && (effect.TargetValues.SequenceEqual(definition.TargetValues) || effect.TargetValues.All(value => value == 0));

    private static bool MatchesApply(EffectSnapshot effect, SkillEffectDefinition definition)
        => effect.Apply == definition.Apply
            && effect.ApplyRate == definition.ApplyRate
            && effect.ApplyValues.SequenceEqual(definition.ApplyValues);

    private static bool MatchesOverwrittenDefinition(EffectSnapshot effect,
        IReadOnlyList<SkillEffectDefinition> prepared, int index)
    {
        SkillEffectDefinition basis = prepared[index];
        if (basis.Values.Length != 5 || !MatchesIdentity(effect, basis) || effect.Values[3] != basis.Values[3])
            return false;
        // Global overrides precede recipient overrides. The native clone keeps Value4 and identity.
        SkillEffectDefinition[] overwrites = prepared
            .Where(item => item.Type is 703 or 708 or 707 or 709 && item.Values.Length == 5 && item.Values[3] == index + 1)
            .OrderBy(item => item.Type is 703 or 708 ? 0 : 1).ToArray();
        for (int overwriteIndex = 0; overwriteIndex < overwrites.Length; overwriteIndex++)
        {
            SkillEffectDefinition overwrite = overwrites[overwriteIndex];
            if (effect.TimeType != basis.TimeType || effect.TimeMaximum != overwrite.Time ||
                effect.Values[0] != overwrite.Values[0] || effect.Values[1] != overwrite.Values[1] ||
                effect.Values[2] != overwrite.Values[2] || effect.Values[4] != overwrite.Values[4])
                continue;
            if (overwrite.Type is 708 or 709)
            {
                if (MatchesApply(effect, overwrite)) return true;
                continue;
            }
            if (MatchesApply(effect, basis)) return true;
            // 703/707 preserve any earlier copied Apply; 708/709 replace it. Match the surviving
            // definition, not current HP/RUSH: the cast-time condition may no longer be true.
            for (int prior = 0; prior < overwriteIndex; prior++)
                if (overwrites[prior].Type is 708 or 709 && MatchesApply(effect, overwrites[prior])) return true;
        }
        return false;
    }
    private static bool MatchesTrigger(EffectSnapshot effect, TriggerDefinition? trigger)
        => trigger is null || trigger is { Type: 0, Rate: 0 } && trigger.Values.All(value => value == 0)
            ? effect.Trigger == 0 && effect.TriggerRate == 0 && effect.TriggerValues.All(value => value == 0)
            : effect.Trigger == trigger.Type && effect.TriggerRate == trigger.Rate
                && effect.TriggerValues.SequenceEqual(trigger.Values);
}




