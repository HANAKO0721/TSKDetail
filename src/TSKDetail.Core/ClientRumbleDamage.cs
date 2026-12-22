namespace TSKDetail.Core;

internal static class ClientRumbleDamage
{
    internal static (int Player, int Enemy, ClientDamageBranch? Damage)? Predict(
        BattleSnapshot battle, IReadOnlyDictionary<int, string> names)
    {
        if (battle.Command.ArrivalLanes is not { Count: > 0 } ours || battle.EnemyArrivalLanes is not { Length: > 0 } theirs)
            return null;
        var left = Participants(ours, battle.Players);
        var right = Participants(theirs, battle.Enemies);
        if (left.Length != ours.Count || right.Length != theirs.Length ||
            Power(left, true) is not int player || Power(right, false) is not int enemy) return null;
        bool won = player >= enemy;
        var source = won ? left : right;
        var recipients = won ? right : left;
        var calc = battle.Calculation;
        return (player, enemy, Damage());

        static ActorSnapshot[] Participants(IReadOnlyList<int> lanes, IReadOnlyList<ActorSnapshot> party)
            => lanes.Select(lane => party.FirstOrDefault(n => n.Lane == lane)).OfType<ActorSnapshot>().ToArray();

        int? Power(ActorSnapshot[] participants, bool isPlayer)
        {
            int total = 0;
            int? forced = null;
            foreach (var note in participants)
            {
                if (!ClientAttackStats.TryRead(battle, note, isPlayer, out var stats, out _) ||
                    note.ActiveEffects.Any(e => !names.ContainsKey(e.Type))) return null;
                total += stats.Attack(note, names);
                if (note.ActiveEffects.FirstOrDefault(e => e.Type == 937) is { } win) forced = win.Values[0];
            }
            return forced ?? total;
        }

        ClientDamageBranch? Damage()
        {
            if (source.Length > calc.UnisonOffsets.Count || recipients.Length > calc.RumbleOffsets.Count) return null;
            var defending = won ? battle.EnemyTeam : battle.PlayerTeam;
            if (defending.WeakHpState == null) return null;
            if (defending.WeakHpState.DamageBlocked) return new(0, 0, 0);
            if (defending.Barrier != null ||
                recipients.Any(t => t.ActiveEffects.Any(e => e.Type is 305 or 332 or 333 or 355))) return null;
            int rush = (won ? battle.PlayerTeam : battle.EnemyTeam).Rush;
            int bonus = source.Sum(n => n.ActiveEffects.Where(e => e.Type == 3002).Sum(e => e.Values[0]));
            float factor = 2f + ClientDamageFormula.BattleRate(bonus, calc.CorrectionDivisor);
            float raw = (won ? player : enemy) * calc.UnisonOffsets[source.Length - 1] *
                calc.RumbleOffsets[recipients.Length - 1] * ClientAttributeFormula.CalculateRushMultiplier(calc, source[0], rush, rush);
            long min = 0, max = 0;
            double sum = 0;
            long floor = defending.WeakHpState.MinimumHp;
            var floorRolls = floor > 0 ? new List<long[]>(recipients.Length) : null;
            foreach (var target in recipients)
            {
                if (BattleRuleChange.Issue(battle, source[0], target, null, false) != null ||
                    !ClientDamageCorrections.TryPrepare(battle, source[0], target, 3, won, names, out var correction,
                        out _, targetCount: recipients.Length, unisonMembers: source)) return null;
                var laneRolls = floorRolls == null ? null : new long[ClientDamageFormula.MaxFluctuationRoll + 1];
                if (laneRolls != null) floorRolls!.Add(laneRolls);
                for (int roll = 0; roll <= ClientDamageFormula.MaxFluctuationRoll; roll++)
                {
                    float variance = 1f + ClientDamageFormula.BattleRate(roll, calc.CorrectionDivisor);
                    long packet = correction.ApplyRumble((long)Math.Ceiling(raw * variance * factor));
                    if (laneRolls != null) laneRolls[roll] = packet;
                    sum += packet;
                    if (roll == 0) min += packet;
                    if (roll == ClientDamageFormula.MaxFluctuationRoll) max += packet;
                }
            }
            if (floorRolls != null)
                return ClientDamageFormula.ClipGroupAtFloor(floorRolls, Math.Max(0, defending.Hp - floor));
            return new(min, max, sum / (ClientDamageFormula.MaxFluctuationRoll + 1));
        }
    }
}
