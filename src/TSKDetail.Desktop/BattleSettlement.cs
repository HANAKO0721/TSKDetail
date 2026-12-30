using TSKDetail.Core;

namespace TSKDetail.Desktop;

// A frame interval may span a heal, a reflection, or an overkill. Keep the queue
// and the HP endpoints independent, including intervals outside a player command.
internal sealed record BattleSettlement(int Wave, int Turn, string Kind, long EnemyHpLoss, long PlayerHpLoss,
    long? EnemyRecorded, long? PlayerRecorded, long Overkill, long? Personal, long? DamageCredit, int ExGain,
    long WeakReduction, string Outcome)
{
    internal static string StageSummary(BattleStageSnapshot stage, BattleScoreSnapshot? final)
    {
        var lines = new List<string>();
        if (stage.IsSoloRaid)
        {
            string raid = stage.IsChallenge == true ? "总力战挑战" : "总力战";
            if (stage.IsArchive) raid += "档案";
            if (stage.IsMock) raid += "模拟战";
            if (stage.Round > 0) raid += $" · ROUND {stage.Round}" + (stage.MaxRound is > 0 ? $"/{stage.MaxRound}" : "");
            lines.Add(raid);
        }
        if (final is null)
        {
            if (stage.OpeningScores.Length > 0)
                lines.Add($"入场已有 {stage.OpeningScores.Sum(s => (long)s.Score):N0} 分");
            return string.Join(" · ", lines);
        }
        lines.Add($"总伤害 {final.TotalDamage:N0}");
        if (stage.IsSoloRaid || final.Scores.Length > 0 || final.Details.Length > 0 || final.StageScore != 0)
            lines.Add($"关卡 {final.StageScore:N0} 分 · 最高 {final.HighestScore:N0} 分" + (final.IsNewRecord ? " · 新纪录" : ""));
        foreach (var row in final.Scores.OrderBy(s => s.Round))
        {
            var best = final.BestScores.FirstOrDefault(s => s.Round == row.Round);
            lines.Add($"ROUND {row.Round} · {row.Score:N0} 分" + (best == null ? "" : $" · 最高 {best.Score:N0} 分"));
            AddDetails(row.Details);
        }
        AddDetails(final.Details);
        return string.Join("\n", lines);

        void AddDetails(IEnumerable<ScoreDetailSnapshot> entries)
        {
            foreach (var entry in entries)
                lines.Add($"条件 {entry.Type} · {entry.Value:N0} · {entry.Points:N0} 分");
        }
    }

    internal static long[]? Appended(TeamSnapshot from, TeamSnapshot to)
    {
        if (from.Damage is not { AddedDamage: { } a, QueueVersion: int start } ||
            to.Damage is not { AddedDamage: { } b, QueueVersion: int end } ||
            end - start != b.Length - a.Length || b.Length < a.Length || !b.AsSpan(0, a.Length).SequenceEqual(a))
            return null;
        return b[a.Length..];
    }

    internal static long? Recorded(TeamSnapshot from, TeamSnapshot to)
    {
        var packets = Appended(from, to);
        if (packets != null) return packets.Sum();
        // The team counter survives ClearAddDamage. UnitData.total_damage can be
        // credited before HP corrections and cannot stand in for team damage.
        return CounterDelta(from, to);
    }

    private static long? CounterDelta(TeamSnapshot from, TeamSnapshot to) =>
        from.Damage?.TotalReceivedDamage is long start && to.Damage?.TotalReceivedDamage is long end && end >= start
            ? end - start : null;

    // A retained dead Note may go negative. The next occupant of a lane starts a
    // new HP history. Never turn the loss of a roster entry into a killing blow.
    internal static long? PersonalDamage(BattleSnapshot from, BattleSnapshot to)
    {
        long sum = 0;
        bool compared = false;
        foreach (var prior in from.Enemies)
        {
            if (prior.NoteBattleMode != 5) continue;
            var next = to.Enemies.FirstOrDefault(t => t.Lane == prior.Lane && t.Unit.Id == prior.Unit.Id && t.NoteBattleMode == 5);
            if (next == null || prior.Hp <= 0 && next.Hp > 0) continue;
            compared = true;
            sum += Math.Max(0, prior.Hp - next.Hp);
        }
        return compared ? sum : null;
    }

    internal static long? UnitDamage(BattleSnapshot from, BattleSnapshot to, int lane)
    {
        if (from.Results?.Units.ElementAtOrDefault(lane) is not { } start ||
            to.Results?.Units.ElementAtOrDefault(lane) is not { } end || start.UnitId != end.UnitId ||
            !from.Players.Any(a => a.Lane == lane && a.Unit.Id == start.UnitId) || end.Damage < start.Damage)
            return null;
        return end.Damage - start.Damage;
    }

    internal static long WeakDebit(BattleSnapshot from, BattleSnapshot to) =>
        from.EnemyTeam.WeakGauge is { IsWarning: true } start && to.EnemyTeam.WeakGauge is { } end &&
        start.GaugeId == end.GaugeId && start.WeakSkillId == end.WeakSkillId
            ? Math.Max(0, start.Value - end.Value) : 0;

    internal static BattleSettlement? Observe(BattleSnapshot? previous, BattleSnapshot now)
    {
        if (previous == null || previous.Wave != now.Wave || previous.BattleInstance != now.BattleInstance ||
            ReferenceEquals(previous, now)) return null;
        // The reader can see both empty teams before the first CT0 setup
        // applies the opening HP and EX. Keep real effects between live frames.
        bool initializing = now.Turn == 0 && previous.EnemyTeam.Hp == 0 && previous.PlayerTeam.Hp == 0 &&
            now.EnemyTeam.Hp > 0 && now.PlayerTeam.Hp > 0;
        long enemy = initializing ? 0 : previous.EnemyTeam.Hp - now.EnemyTeam.Hp;
        long ally = initializing ? 0 : previous.PlayerTeam.Hp - now.PlayerTeam.Hp;
        int gain = initializing ? 0 : now.PlayerTeam.EffectiveEx - previous.PlayerTeam.EffectiveEx;
        long? personal = now.BattleMode == 5 ? PersonalDamage(previous, now) : null;
        long? recorded = Recorded(previous.EnemyTeam, now.EnemyTeam);
        // DamageAttackTimeOverEffect queues a visual hit even when no damage
        // reaches the player. Only the received counter commits that amount.
        long? received = now.Scene is 24 or 25 or 27 && now.BattleMode is 6 or 7
            ? CounterDelta(previous.PlayerTeam, now.PlayerTeam) : Recorded(previous.PlayerTeam, now.PlayerTeam);
        long weak = WeakDebit(previous, now);
        bool sameTurn = now.Turn == previous.Turn;
        bool rumble = now.Scene is 12 or 13 || sameTurn && previous.Scene is 12 or 13;
        bool charge = now.Scene is 15 or 16 || sameTurn && previous.Scene is 15 or 16;
        bool moving = previous.Scene is 5 or 6 or 7 && now.Scene is 5 or 6 or 7 or 8;
        bool boss = now.Scene is 22 or 23 or >= 32 and <= 37;
        var beforeGauge = previous.EnemyTeam.WeakGauge;
        var afterGauge = now.EnemyTeam.WeakGauge;
        string outcome = afterGauge is { IsWarning: true } &&
            (beforeGauge?.IsWarning != true || beforeGauge.GaugeId != afterGauge.GaugeId)
            ? $"Weak 警告 · {afterGauge.Value:N0}"
            : afterGauge?.IsBroken == true && beforeGauge?.IsBroken != true ? "Weak 击破"
            : now.Scene == 34 && previous.Scene != 34 ? "SP 发动"
            : beforeGauge?.IsBroken == true && afterGauge?.IsBroken != true ? "BREAK 结束" : "";
        if (rumble && now.Results is { } result && previous.Results is { } prior && result.RumbleCount > prior.RumbleCount)
            outcome = result.RumbleWins > prior.RumbleWins ? "我方胜" : "敌方胜";
        if (charge && now.Results?.ChargeCount > previous.Results?.ChargeCount)
            outcome = $"第 {now.Results.ChargeCount} 次";
        if (enemy == 0 && ally == 0 && !(personal > 0 || recorded > 0 || received > 0) && weak == 0 &&
            !(charge && gain != 0) && outcome.Length == 0) return null;
        bool opening = now.Turn == 0 && previous.Scene is 3 or 4 && now.Scene is 5 or 6 or 7;
        string kind = opening ? "开场效果" : rumble ? "RUMBLE" : charge ? "蓄力" : boss ? "Boss 技能" : now.Scene == 38 ? "魔雾" :
            moving ? Movement() : now.AttackTeam != 0 ? "敌方行动" : now.BattleMode == 5 ? "击破战" :
            now.BattleMode is 6 or 7 ? "计分" : "行动结算";
        long overkill = enemy > 0 && now.EnemyTeam.Hp == 0 && recorded > enemy ? recorded.Value - enemy : 0;
        long? credit = null;
        if (now.Results != null && previous.Results != null)
        {
            long total = 0;
            foreach (var unit in now.Players) total += UnitDamage(previous, now, unit.Lane).GetValueOrDefault();
            if (total > 0) credit = total;
        }
        return new(now.Wave, now.Turn, kind, enemy, ally, recorded, received, overkill, personal, credit, gain, weak, outcome);

        string Movement()
        {
            var ticks = (enemy > 0 ? previous.Enemies : previous.Players).SelectMany(n => n.ActiveEffects)
                .Where(e => e.Type is 500 or 507 && !e.Suppressed).Select(e => e.Type).Distinct().ToArray();
            return ticks.Length == 1 ? ticks[0] == 500 ? "移动中 · 中毒" : "移动中 · 灼烧" : "时间线移动";
        }
    }

    // RUMBLE publishes the winner before it submits damage. A completed
    // confrontation under Weak can legitimately submit zero to both teams.
    internal bool IsResolved(int scene) => Kind != "RUMBLE" || EnemyRecorded > 0 || PlayerRecorded > 0 ||
        EnemyHpLoss != 0 || PlayerHpLoss != 0 ||
        scene is not (12 or 13) && Outcome.Length != 0 && EnemyRecorded == 0 && PlayerRecorded == 0;

    internal string Describe()
    {
        var labels = new List<string> { $"CT {Turn} {Kind}" };
        if (Outcome.Length != 0) labels.Add(Outcome);
        Append("敌", EnemyHpLoss, EnemyRecorded);
        Append("我", PlayerHpLoss, PlayerRecorded);
        if (Overkill > 0) labels.Add($"溢出 {Overkill:N0}");
        if (Personal > 0) labels.Add($"独立 HP −{Personal:N0}");
        if (DamageCredit > 0 && DamageCredit != EnemyRecorded) labels.Add($"角色记账 +{DamageCredit:N0}");
        if (WeakReduction > 0) labels.Add($"Weak −{WeakReduction:N0}");
        if (ExGain != 0) labels.Add($"EX {ExGain:+#;-#}");
        return string.Join(" · ", labels);

        void Append(string side, long loss, long? added)
        {
            if (added > 0 && added != loss) labels.Add($"{side}方记录 {added:N0}");
            if (loss != 0 || added > 0) labels.Add($"{side}方 HP {-loss:+#,0;-#,0;0}");
        }
    }

    internal static string RumbleForecast(BattleSnapshot battle)
    {
        if (ClientRumbleDamage.Predict(battle, EffectCatalog.Names) is not { } prediction) return "";
        string winner = prediction.Player >= prediction.Enemy ? "我方" : "敌方";
        string damage = prediction.Damage is { } hit ? $" · 伤害 {hit.Minimum:N0}–{hit.Maximum:N0}" : "";
        return $"对决预计{winner}胜 · {prediction.Player:N0} 对 {prediction.Enemy:N0}{damage}";
    }
}
