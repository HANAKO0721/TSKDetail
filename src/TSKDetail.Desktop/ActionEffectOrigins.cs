using TSKDetail.Core;

namespace TSKDetail.Desktop;

internal sealed class ActionEffectOrigins
{
    private readonly Dictionary<ulong, ObservedExEffectSource> sources = new();
    private BoundCast? pending;

    internal IReadOnlyDictionary<ulong, ObservedExEffectSource> Sources => sources;

    internal void Begin(BattleSnapshot snapshot, ActionExecutionSnapshot action, ActorSnapshot actor, int slot)
    {
        var skills = ClientSkillSelection.SelectCurrentExSkills(actor);
        SkillSnapshot? skill = slot == 1 ? skills.Ex1 : skills.Ex2;
        int skillSlot = slot + (skill is { Id: > 0 } ? 2 : 0);
        if (skill is null || actor.SkillUseCounts.Count < skillSlot) return;

        var source = new ObservedExEffectSource(actor.Unit.Id, actor.Lane, skillSlot, skill.MasterId, skill.Id);
        pending = new BoundCast(action.NormalSequence, action.ExSequence, source, actor.SkillUseCounts,
            ActiveEffects(snapshot).Select(effect => effect.InstanceAddress).ToHashSet());
    }

    internal void Observe(BattleSnapshot snapshot, ActionExecutionSnapshot? action)
    {
        if (sources.Count != 0)
        {
            var active = ActiveEffects(snapshot).Select(effect => effect.InstanceAddress).ToHashSet();
            foreach (ulong address in sources.Keys.Where(address => !active.Contains(address)).ToArray())
                sources.Remove(address);
        }

        if (pending is not { } cast) return;
        if (action is null || action.NormalSequence != cast.NormalSequence || action.CurrentActorLane != cast.Source.Lane)
        {
            pending = null;
            return;
        }

        bool sameBinding = action.ExSequence == cast.ExSequence && action.ExActorLane == cast.Source.Lane;
        bool released = action.ExSequence == cast.ExSequence + 1 && action.ExActorLane is null && !action.ExSelected;
        ActorSnapshot? actor = snapshot.Players.FirstOrDefault(note => note.Lane == cast.Source.Lane && note.Unit.Id == cast.Source.UnitId);
        if ((!sameBinding && !released) || actor is null || actor.SkillUseCounts.Count != cast.UseCounts.Count)
        {
            pending = null;
            return;
        }

        bool used = false;
        for (int index = 0; index < cast.UseCounts.Count; index++)
        {
            int delta = actor.SkillUseCounts[index] - cast.UseCounts[index];
            if (delta == 0) continue;
            if (index != cast.Source.SkillSlot - 1 || delta != 1)
            {
                pending = null;
                return;
            }
            used = true;
        }

        // Any new instance already present before native use belongs to the exclusion set.
        foreach (EffectSnapshot effect in ActiveEffects(snapshot))
        {
            if (effect.InstanceAddress == 0 || !cast.KnownInstances.Add(effect.InstanceAddress)) continue;
            if (used && !action.ExSelected && !effect.IsCopy &&
                effect.SourceUnitId == cast.Source.UnitId && effect.SourceLane == cast.Source.Lane)
                sources.TryAdd(effect.InstanceAddress, cast.Source);
        }

        if (released || (used && action.ExSelected)) pending = null;
    }

    internal void Clear()
    {
        pending = null;
        sources.Clear();
    }

    private static IEnumerable<EffectSnapshot> ActiveEffects(BattleSnapshot snapshot) =>
        snapshot.Players.Concat(snapshot.Enemies).SelectMany(actor => actor.ActiveEffects);

    private sealed record BoundCast(long NormalSequence, long ExSequence, ObservedExEffectSource Source,
        IReadOnlyList<int> UseCounts, HashSet<ulong> KnownInstances);
}
