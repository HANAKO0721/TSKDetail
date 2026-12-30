namespace TSKDetail.Core;

// BeginSkillContext freezes the attacker's counters and linked Notes. The
// requests to expand ink and change Renki commit at EndSkillContext.
internal static class ClientSkillContext
{
    internal static bool? Applies(BattleSnapshot battle, ActorSnapshot caster, SkillEffectDefinition effect)
    {
        var args = effect.ApplyValues;
        if (effect.Apply == 1001) return caster.SumiLevel >= args[0];
        if (effect.Apply == 1002) return caster.Renki >= args[0];

        if (caster.IsUnisonActive != true) return caster.IsUnisonActive;
        var members = battle.Players.Where(p => p.RemainingNotes == caster.RemainingNotes &&
            p.StunWt == 0 && !p.ActiveEffects.Any(e => !e.Suppressed && e.Type is 443 or 501)).ToArray();
        if (members.Length < args[2]) return false;
        for (int race = 1; race <= 3; race++)
        {
            int bit = 1 << (race - 1);
            if ((args[0] & bit) == 0) continue;
            int count = 0, unknown = 0;
            foreach (var member in members)
            {
                bool? match = ClientFieldEffects.MatchesRaceOrMainAttribute(battle, member, true, bit, 0, true);
                if (match == true) count++;
                else if (!match.HasValue) unknown++;
            }
            if (count + unknown < args[1]) return false;
            if (count < args[1]) return null;
        }
        return true;
    }

    internal static float RenkiMultiplier(ActorSnapshot caster, int rate, int divisor) =>
        ClientDamageFormula.BattleRate((long)rate * caster.Renki.GetValueOrDefault(), divisor);

    internal static int RenkiChange(int[] values) =>
        (values[0] == 2 ? -1 : 1) * Math.Max(0, values[1]);

    internal static SumizomeSnapshot Deploy(BattleSnapshot battle, ActorSnapshot caster, int[] values)
    {
        var existing = battle.EnemyTeam.Sumizome;
        int[] lanes = existing?.Lanes ?? battle.Enemies.Select(e => e.Lane).ToArray();
        int[]? prior = existing?.CasterLane == caster.Lane && existing.CasterUnitId == caster.Unit.Id
            ? existing.Fronts : caster.LastSumiFronts;
        int front = Math.Clamp(values[0], 0, 30);
        var fronts = new int[lanes.Length];
        for (int i = 0; i < fronts.Length; i++)
            fronts[i] = prior != null && i < prior.Length ? Math.Max(0, prior[i] - values[1]) : front;
        return Area(caster, lanes, fronts, Math.Clamp(values[3] > 0 ? values[3] : values[0], 0, 30), values[2]);
    }

    internal static SumizomeSnapshot Expand(SumizomeSnapshot zone, ActorSnapshot caster, IReadOnlyDictionary<int, int> additions)
    {
        var fronts = new int[zone.Fronts.Length];
        for (int i = 0; i < fronts.Length; i++)
            fronts[i] = Math.Max(0, zone.Fronts[i] - additions.GetValueOrDefault(zone.Lanes[i]));
        return Area(caster, zone.Lanes, fronts, zone.InitialFront, zone.StunRatePerLevel);
    }

    private static SumizomeSnapshot Area(ActorSnapshot caster, int[] lanes, int[] fronts, int initialFront, int stunRate)
    {
        int addedCells = fronts.Sum(front => Math.Max(0, 31 - front)) - (31 - initialFront) * fronts.Length;
        return new SumizomeSnapshot
        {
            CasterLane = caster.Lane, CasterUnitId = caster.Unit.Id, Lanes = lanes, Fronts = fronts,
            InitialFront = initialFront, StunRatePerLevel = stunRate,
            Level = caster.SumiLevel.HasValue ? Math.Clamp(addedCells, 0, caster.SumiMaximum) : 0
        };
    }
}
