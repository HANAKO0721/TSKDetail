namespace TSKDetail.Core;

internal static class ClientEnemyMovement
{
    // IsInvalidForceMoveByType 1401DF0. Each active 941 restricts the source.
    // The Sister path reads the supporting unit itself, never the acting knight.
    internal static bool? Blocked(BattleSnapshot battle, ActorSnapshot victim, ActorSnapshot caster,
        SisterSnapshot? sister, int type)
    {
        if (type == 200)
            return victim.ActiveEffects.Any(e => e.Type == 345 && !e.Suppressed);
        if (victim.ActiveEffects.Any(e => !e.Suppressed &&
            (e.Type is 305 or 334 || sister != null && e.Type is 932 or 936))) return true;
        if (sister != null)
        {
            if (!ClientFieldEffects.TryGetApplicableFields(battle, victim, false, new[] { 1011 }, out var fields, out _))
                return null;
            if (fields.Count > 0) return true;
        }
        foreach (var e in victim.ActiveEffects)
        {
            if (e.Type != 941 || e.Suppressed) continue;
            if (e.Values.Length < 3) return null;
            if (sister != null)
            {
                if (e.Values[2] == 2 || !ClientFieldEffects.HasBit(e.Values[0], sister.Unit.Camp)
                    && !ClientFieldEffects.HasBit(e.Values[1], sister.Unit.Attribute)) return true;
                continue;
            }
            if (ClientFieldEffects.MatchesRaceOrMainAttribute(battle, caster, true, e.Values[0], e.Values[1], true)
                is not bool allowed) return null;
            if (!allowed) return true;
        }
        return false;
    }

    internal static bool Targets(SkillEffectDefinition move, ActorSnapshot victim, int lane) =>
        !victim.IsDead && !victim.IsDefeated &&
        (move.Target == 4 || Math.Abs(victim.Lane - lane) <= (move.Target == 21 ? 1 : 0));

    // 203 calls MoveSetNote immediately. 200 and 201 are queued on the timeline.
    internal static int? Destination(BattleSnapshot battle, ActorSnapshot victim, int previous, int lane,
        ActorSnapshot caster, SisterSnapshot? sister, SkillEffectDefinition move)
    {
        if (Blocked(battle, victim, caster, sister, move.Type) is not bool blocked) return null;
        if (blocked || battle.BattleMode is 4 or 6) return previous;
        if (move is not { Apply: 0, Values.Length: >= 3 } || move.Values[0] != move.Values[1] ||
            victim.ActiveEffects.Any(e => e.Type == 348 && !e.Suppressed)) return null;
        return Math.Min(30, previous + move.Values[0] - Math.Abs(victim.Lane - lane) * move.Values[2]);
    }
}
