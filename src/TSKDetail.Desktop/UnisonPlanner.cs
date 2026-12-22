using TSKDetail.Core;

namespace TSKDetail.Desktop;

internal readonly record struct TurnKey(long Battle, int Wave, int Turn)
{
    internal static TurnKey Of(BattleSnapshot b) => new(b.BattleInstance, b.Wave, b.Turn);
}

// Viewing a teammate does not change who leads the group.
internal sealed record UnisonPlan(TurnKey Key, int? Inspect, IReadOnlyDictionary<int, int> Choices)
{
    internal IReadOnlyList<int> BonusLanes { get; init; } = Array.Empty<int>();
    internal UnisonPlan ToggleBonus(int lane) => this with
    {
        Inspect = lane,
        BonusLanes = BonusLanes.Contains(lane) ? BonusLanes.Where(l => l != lane).ToArray() : BonusLanes.Append(lane).ToArray()
    };
    internal (int Lane, int Slot)? BreakAt { get; init; }
    internal bool HighGauge { get; init; }
    internal int StunChoice { get; init; }
    internal bool StatusHit { get; init; }
    internal (int Lane, int Hit)? FirstCritical { get; init; }
    internal static UnisonPlan Empty(TurnKey key) => new(key, null, new Dictionary<int, int>());
    internal UnisonPlan Choose(int lane, int slot) =>
        this with { Inspect = lane, Choices = new Dictionary<int, int>(Choices) { [lane] = slot } };
}

internal sealed record MemberStep(ActorSnapshot Actor, int Slot, int Ex, int? Cost1, int? Cost2,
    RushPath Rush, double? Estimate, string Issue, string[] Events, ComputedBattleView View)
{
    internal int Lane => Actor.Lane;
    internal int? Paid { get; init; }
    internal int? Price => Slot == 1 ? Cost1 : Slot == 2 ? Cost2 : 0;
    internal (long Low, long High)? HpAfter { get; init; }
    internal (long Low, long High)? ShieldAfter { get; init; }
    internal long? Actual { get; init; }
    internal long? RecordedDamage { get; init; }
    // Shared HP stops at zero while the original UNISON can still submit more packets.
    internal long? DisplayDamage => RecordedDamage > Actual ? RecordedDamage : Actual;
    internal bool Settled { get; init; }
    internal bool Recorded { get; init; }
    internal long? NormalActual { get; init; }
    internal int? RushObserved { get; init; }
    internal int? Packets { get; init; }
    internal long? LastGroup { get; init; }
    internal int? GroupCount { get; init; }
    internal double BonusChance { get; init; }
    internal bool BonusSelected => BonusChance > 0 && View.Snapshot.SimulatedRushBonus == true;
    internal double? Lower { get; init; }
    internal double? Upper { get; init; }
}

internal sealed record UnisonDisplay(TurnKey Key, IReadOnlyList<MemberStep> Members, int Focus, bool IsLive,
    bool Preview, IReadOnlyDictionary<int, double> EndRush, ClientDamageBranch? Finisher,
    long? ActualFinisher, int? RushAfterFinisher, string Notice, string FinishIssue)
{
    internal ClientDamageBranch? FinisherNet { get; init; }
    internal long? RecordedFinisher { get; init; }
    internal string[] FinisherEvents { get; init; } = Array.Empty<string>();
    internal IReadOnlyList<(int Lane, int Hit)> CriticalWindows { get; init; } = Array.Empty<(int, int)>();
    internal (int Lane, int Hit)? FirstCritical { get; init; }
    internal long? RecordedTotal { get; init; }
    internal IReadOnlyList<(int Lane, int Slot)> ShieldBreaks { get; init; } = Array.Empty<(int, int)>();
    internal (int Lane, int Slot)? BreakAt { get; init; }
    internal bool GaugeMatters { get; init; }
    internal int StunChoices { get; init; } = 1;
    internal bool StatusRoll { get; init; }
    internal bool StatusHit { get; init; }
    internal UnisonDisplay? OtherStatus { get; init; }
    internal MemberStep Selected => Members.First(s => s.Lane == Focus);
    internal bool AllBonusesSelected => Members.Where(m => m.BonusChance > 0).All(m => m.BonusSelected);
    internal double? MembersTotal => Members.All(s => s.Settled ? s.DisplayDamage.HasValue : s.Estimate.HasValue)
        ? Members.Sum(s => s.Settled ? s.DisplayDamage!.Value : s.Estimate!.Value) : null;
    internal (long Low, long High)? HpAfterFinisher
    {
        get
        {
            if (Members[^1].HpAfter is not { } hp) return null;
            return (FinisherNet ?? Finisher) is { } hit
                ? (Math.Max(0, hp.Low - hit.Maximum), Math.Max(0, hp.High - hit.Minimum)) : hp;
        }
    }
    internal bool HasSpread => Members.Any(m => !m.Settled && m.Lower.HasValue)
        || OtherStatus != null && OtherStatus.MembersTotal != MembersTotal;
    internal double SumEdge(bool high) => Members.Sum(m => m.Settled ? m.DisplayDamage!.Value :
        (high ? m.Upper : m.Lower) ?? m.Estimate!.Value);
    internal long DisplayTotal => RecordedTotal > Confirmed ? RecordedTotal.Value : Confirmed;
    internal long Confirmed => Members.Sum(s => s.Actual.GetValueOrDefault()) + ActualFinisher.GetValueOrDefault();
}

internal static class UnisonPlanner
{
    internal static int[] Order(BattleSnapshot b, int leader) =>
        b.Command.ArrivalLanes!.Where(lane => b.Players.Any(p => p.Lane == lane && !p.IsDead && !p.IsDefeated))
            .OrderBy(lane => lane == leader ? -1 : lane).ToArray();

    internal static ComputedBattleView AtCommand(ComputedBattleView view, OverlaySelection selection)
    {
        BattleSnapshot b = view.Snapshot;
        if (view.Forecast is not { Target: { } target } current ||
            b.Command.ArrivalLanes is not { Count: > 0 } arrived || !arrived.Contains(current.Actor.Lane))
            return view;
        int[] lanes = Order(b, current.Actor.Lane);
        if (lanes.Length == 0) return view;
        return Render(view, selection, b, lanes, target.Lane, Array.Empty<MemberStep>(), null, null, false);
    }

    internal static ComputedBattleView Render(ComputedBattleView live, OverlaySelection selection, BattleSnapshot seed,
        int[] lanes, int target, IReadOnlyList<MemberStep> done, long? actualFinisher, int? afterFinisher,
        bool running, MemberStep? pending = null, MemberStep? executing = null)
    {
        TurnKey key = TurnKey.Of(seed);
        var plan = selection.Plan is { } chosen && chosen.Key == key ? chosen : UnisonPlan.Empty(key);
        UnisonDisplay Project(bool hit)
        {
            UnisonDisplay Compute((int Lane, int Slot)? at)
            {
                // In the no-proc path a ready Sister remains eligible at later hits.
                // Use those opportunities for the picker even after selecting an early one.
                UnisonDisplay Path((int Lane, int Hit)? first) => RenderPath(live, selection, seed, lanes, target,
                    done, actualFinisher, afterFinisher, running, pending, executing, plan, hit, at, first);
                var baseline = Path(null);
                // A real command has no chosen random outcomes. Only the picker fixes
                // individual rolls. Observed normal hits have already spent their RUSH.
                if (!selection.Preview && lanes.Length > 1 && actualFinisher == null && plan.Choices.Count == 0 &&
                    baseline.Members.All(m => m.Slot == 0 && m.Issue.Length == 0) &&
                    (baseline.Members.Any(m => !m.Settled && m.BonusChance > 0) ||
                     !running && seed.Sisters.Any(s => s.Gauge >= s.MaxGauge && s.MaxGauge > 0 &&
                         s.Unit.SisterActiveSkills.Any(ClientSisterTriggers.IsFirstCriticalGrant))))
                {
                    var paths = new List<(UnisonDisplay Path, double Weight)>();
                    var bonus = baseline.Members.Where(m => !m.Settled && m.BonusChance > 0).ToArray();
                    var branchSelection = selection with { Preview = true };
                    for (int bits = 0; bits < 1 << bonus.Length; bits++)
                    {
                        double weight = 1;
                        var chosenBonuses = new List<int>();
                        for (int index = 0; index < bonus.Length; index++)
                        {
                            bool high = (bits & (1 << index)) != 0;
                            weight *= high ? bonus[index].BonusChance : 1 - bonus[index].BonusChance;
                            if (high) chosenBonuses.Add(bonus[index].Lane);
                        }
                        if (weight == 0) continue;
                        var roll = plan with { BonusLanes = chosenBonuses };
                        UnisonDisplay Evaluate((int Lane, int Hit)? first) => RenderPath(live, branchSelection, seed, lanes, target,
                            done, actualFinisher, afterFinisher, running, pending, executing, roll, hit, at, first);
                        var plain = Evaluate(null);
                        foreach (var window in plain.CriticalWindows)
                        {
                            var member = plain.Members.First(m => m.Lane == window.Lane);
                            double probability = member.View.Panel!.Critical / (double)seed.Calculation.ProbabilityDivisor;
                            paths.Add((Evaluate(window), weight * probability));
                            weight *= 1 - probability;
                        }
                        if (weight > 0) paths.Add((plain, weight));
                    }
                    return CombineOutcomes(baseline, paths);
                }
                return plan.FirstCritical is { } choice && baseline.CriticalWindows.Contains(choice)
                    ? Path(choice) with { CriticalWindows = baseline.CriticalWindows } : baseline;
            }
            var intact = Compute(null);
            if (plan.BreakAt is { } step && intact.ShieldBreaks.Contains(step))
                return Compute(step) with { ShieldBreaks = intact.ShieldBreaks };
            return intact;
        }
        var selected = Project(plan.StatusHit);
        if (selected.StatusRoll)
        {
            var other = Project(!plan.StatusHit);
            if (selected.Notice != other.Notice || selected.FinishIssue != other.FinishIssue ||
                selected.Finisher?.Mean != other.Finisher?.Mean ||
                selected.Members.Zip(other.Members).Any(pair => ChangesTurn(pair.First, pair.Second)))
                selected = selected with { OtherStatus = other };
        }
        return live with { Group = selected };
    }

    private static UnisonDisplay CombineOutcomes(UnisonDisplay live, List<(UnisonDisplay Path, double Weight)> paths)
    {
        // Preserve the actual member panels and observed values. Range endpoints belong
        // to complete reachable plans, not to one independently maximised attack per lane.
        if (paths.Any(p => !p.Path.Finisher.HasValue || p.Path.Members.Any(m => !m.Settled && !m.Estimate.HasValue)))
            return live with { Finisher = null, FinishIssue = paths.Select(p => p.Path.FinishIssue.Length == 0
                ? p.Path.Notice : p.Path.FinishIssue).FirstOrDefault(s => s.Length > 0) ?? "合击结果取决于未确认的后续状态" };
        var members = live.Members.ToArray();
        for (int i = 0; i < members.Length; i++)
        {
            if (members[i].Settled) continue;
            members[i] = members[i] with { Estimate = paths.Sum(p => p.Path.Members[i].Estimate!.Value * p.Weight) };
        }
        ClientDamageBranch Combine(Func<UnisonDisplay, ClientDamageBranch> get) =>
            new(paths.Min(p => get(p.Path).Minimum), paths.Max(p => get(p.Path).Maximum),
                paths.Sum(p => get(p.Path).Mean * p.Weight));
        return live with
        {
            Members = members, Notice = paths.Select(p => p.Path.Notice).FirstOrDefault(n => n.Length != 0) ?? "",
            Finisher = Combine(d => d.Finisher!.Value),
            FinisherNet = paths.All(p => p.Path.FinisherNet.HasValue) ? Combine(d => d.FinisherNet!.Value) : null,
            EndRush = paths.GroupBy(p => p.Path.Members[^1].Rush.After).ToDictionary(g => g.Key, g => g.Sum(p => p.Weight))
        };
    }

    private static bool ChangesTurn(MemberStep a, MemberStep b) =>
        a.Estimate != b.Estimate || a.Issue != b.Issue || a.Ex != b.Ex ||
        a.Rush.After != b.Rush.After || a.View.Panel?.Attack != b.View.Panel?.Attack ||
        a.View.Panel?.Critical != b.View.Panel?.Critical || a.View.Ex1?.SkillTotal.Expected != b.View.Ex1?.SkillTotal.Expected ||
        a.View.Ex2?.SkillTotal.Expected != b.View.Ex2?.SkillTotal.Expected;

    private static UnisonDisplay RenderPath(ComputedBattleView live, OverlaySelection selection, BattleSnapshot seed,
        int[] lanes, int target, IReadOnlyList<MemberStep> done, long? actualFinisher, int? afterFinisher,
        bool running, MemberStep? pending, MemberStep? executing, UnisonPlan plan, bool statusHit,
        (int Lane, int Slot)? breakAt, (int Lane, int Hit)? firstCritical)
    {
        var steps = new List<MemberStep>(done);
        var criticalWindows = new List<(int Lane, int Hit)>();
        var branches = new Dictionary<int, double> { [seed.PlayerTeam.Rush] = 1 };
        string notice = "";
        string finishIssue = "";
        var projection = new ClientActionPrediction.Projection(seed, lanes, target, plan.HighGauge, statusHit)
            { BreakAt = breakAt, StunChoice = plan.StunChoice };
        if (executing?.GroupCount is int count && count < executing.Rush.Groups)
        {
            projection.ContinueSkill(executing.Lane, executing.View.Panel!.BaseAttack, executing.Rush, count);
            branches = new Dictionary<int, double> { [projection.Battle.PlayerTeam.Rush] = 1 };
        }
        int? conflictLane = null;

        foreach (int lane in lanes.Skip(done.Count))
        {
            if (conflictLane.HasValue)
            {
                var waiting = seed.Players.First(a => a.Lane == lane);
                var available = ComputedBattleView.Compute(seed, new OverlaySelection(lane, target, false, selection.Revision));
                var skills = ClientSkillSelection.SelectCurrentExSkills(waiting);
                int? CostNow(SkillSnapshot? sk) => sk == null ? null : ClientSkillSelection.Cost(seed, waiting, sk);
                steps.Add(new MemberStep(waiting, plan.Choices.GetValueOrDefault(lane), -1, CostNow(skills.Ex1), CostNow(skills.Ex2),
                    default, null, "前一位行动未定 · 显示当前面板和费用", Array.Empty<string>(), available with { Forecast = null }));
                continue;
            }
            var before = projection.Battle;
            var actor = before.Players.First(a => a.Lane == lane);
            int slot = pending?.Slot ?? plan.Choices.GetValueOrDefault(lane);
            bool normalDone = pending?.NormalActual is not null;
            int? normalRate = before.Enemies.Any(e => e.ActiveEffects.Any(s => s.Type == 931))
                ? BattlePresentation.Panel(before, actor, out _)?.Critical : null;
            double chance = !normalDone && ClientActionPrediction.NormalGrowth(before, actor, normalRate)
                is { BonusProbability: > 0 and < 1 } growth ? growth.BonusProbability : 0;
            bool chooseBonus = chance > 0 && (selection.Preview || running && pending == null);
            bool high = chooseBonus && plan.BonusLanes.Contains(lane);
            before.SimulatedRushBonus = chooseBonus ? high : null;
            if (before.EnemyTeam.Barrier is { Type: 318 or 354 })
                before.SimulatedNormalBreak = breakAt == (lane, 0);
            if (selection.Preview)
                foreach (var sister in before.Sisters) sister.SimulatedHighGain = plan.HighGauge;
            var critical = selection.Preview && !running ? before.Sisters.FirstOrDefault(s =>
                ClientSisterTriggers.CanActivateBeforeEx(s, true) == true &&
                s.Unit.SisterActiveSkills.Any(k => k.Trigger?.Type == 17)) : null;
            before.SimulatedFirstCritical = critical is { Unit.SisterActiveSkills.Count: 1 } &&
                ClientSisterTriggers.IsFirstCriticalGrant(critical.Unit.SisterActiveSkills[0])
                ? firstCritical is { } chosen && chosen.Lane == lane ? chosen.Hit : -1 : null;
            var view = pending?.View ?? (!running && steps.Count == 0 && !selection.Preview ? live :
                ComputedBattleView.Compute(before, new OverlaySelection(lane, target, false, selection.Revision)));
            var skill = slot == 1 ? view.Ex1 : slot == 2 ? view.Ex2 : null;
            var options = ClientSkillSelection.SelectCurrentExSkills(actor);
            int? Price(SkillSnapshot? s) => s == null ? null : ClientSkillSelection.Cost(before, actor, s);
            int? price1 = pending?.Cost1 ?? Price(options.Ex1);
            int? price2 = pending?.Cost2 ?? Price(options.Ex2);
            int startEx = pending?.Ex ?? before.PlayerTeam.EffectiveEx;
            var normal = view.Normal;
            var next = projection.Fork();
            var rush = ClientActionPrediction.TraceRush(before, actor, skill, high, normalDone, normalRate);
            string issue = slot == 0 ? view.NormalIssue : slot == 1 ? view.Ex1Issue : view.Ex2Issue;
            int? price = slot == 1 ? price1 : price2;
            if (slot != 0 && price > startEx) issue = $"EX 不足 · {startEx}/{price}，还差 {price - startEx}";
            if (slot != 0 && skill == null && issue.Length == 0) issue = "当前技能不可预演";
            if (!normalDone && normal?.Outcome == null)
                issue = normal?.OutcomeIssue is { Length: > 0 } reason ? reason : view.NormalIssue;
            if (issue.Length == 0 && view.Panel is null) issue = view.PanelIssue;
            double? estimate = null;
            if (issue.Length == 0 && view.Panel != null && (normalDone || normal != null))
            {
                var hit = normalDone ? default : before.BattleMode == 5 ? normal!.Outcome!.TargetHpDamage : normal!.Outcome!.TargetRecordedDamage;
                if (before.SimulatedFirstCritical is int first && critical!.Gauge >= critical.MaxGauge &&
                    view.Panel.Critical > 0 && view.Panel.Critical < before.Calculation.ProbabilityDivisor)
                {
                    var branch = first == 0 ? hit.Critical : hit.NonCritical;
                    hit = new ClientDamagePrediction(branch, branch, branch.Mean);
                }
                estimate = (pending?.NormalActual ?? hit.Expected) + (skill?.DamageForStatus(statusHit).Expected ?? 0);
                next.Advance(lane, slot, view.Panel.BaseAttack, hit, normal?.Incoming ?? default, skill, rush,
                    view.Panel.Critical, normalDone, normal?.Outcome?.ExpectedTargetHpHealing ?? 0,
                    normal?.Outcome?.ExpectedAttackerHpDamage ?? 0, normal?.Outcome?.WeakGauge?.Remaining);
                foreach (int point in next.CriticalWindows) criticalWindows.Add((lane, point));
                int end = next.Battle.PlayerTeam.Rush;
                int delta = end - rush.Before;
                branches = Shift(branches, delta - (high ? 1 : 0), chance);
                if (end != rush.After)
                    rush = new RushPath(rush.Before, rush.AfterNormal, rush.SkillStart, rush.Step, rush.Groups, end, rush.Blocked);
                projection = next;
            }
            else
            {
                if (issue.Length == 0) issue = "普攻结算未确认";
                conflictLane = lane;
                notice = $"{actor.Unit.CharacterName} · {issue}";
                branches.Clear();
            }
            if (pending is { NormalActual: not null } started)
                rush = new RushPath(started.Rush.Before, started.Rush.AfterNormal, rush.SkillStart, rush.Step, rush.Groups, rush.After, rush.Blocked);
            var member = new MemberStep(actor, slot, startEx, price1, price2, rush, estimate, issue,
                next.Events.ToArray(), view)
            {
                BonusChance = estimate.HasValue ? chance : 0,
                HpAfter = estimate.HasValue && seed.BattleMode is >= 1 and <= 4 ? next.RemainingHp : null,
                ShieldAfter = next.ShieldLeft
            };
            if (estimate.HasValue && skill is { StatusDependent: false, ConditionalTotals.Count: > 0 })
            {
                var optionsByOrder = skill.ConditionalTotals;
                double basic = estimate.Value - skill.SkillTotal.Expected;
                member = member with { Lower = basic + optionsByOrder.Min(p => p.Expected),
                    Upper = basic + optionsByOrder.Max(p => p.Expected) };
            }
            steps.Add(pending == null ? member : member with
            {
                Actual = pending.Actual, RecordedDamage = pending.RecordedDamage,
                NormalActual = pending.NormalActual, Recorded = pending.Recorded,
                RushObserved = pending.RushObserved, Events = pending.Events
            });
            pending = null;
        }

        ClientDamageBranch? finisher = null, net = null;
        double reflected = 0;
        (long Low, long High)? weak = null;
        if (steps.Count > 1 && !conflictLane.HasValue && actualFinisher == null && projection.Limitation == null)
            finisher = Finisher(projection.Battle, lanes, out finishIssue, out net, out reflected, out weak);
        if (notice.Length == 0 && projection.Limitation is { } why) notice = $"后续为条件试算 · {why}";
        int focus = (running || selection.Preview) && plan.Inspect is int inspected && lanes.Contains(inspected)
            ? inspected : conflictLane ?? steps.FirstOrDefault(s => !s.Settled)?.Lane ?? steps[^1].Lane;
        return new UnisonDisplay(plan.Key, steps, focus, running, selection.Preview,
            branches, finisher, actualFinisher, afterFinisher, notice, finishIssue)
        {
            FinisherNet = net,
            FinisherEvents = new[] {
                net != null && net.Value.Mean != finisher?.Mean ? $"敌方净扣 HP 约 {net.Value.Mean:N0}" : "",
                reflected > 0 ? $"我方反伤约 {reflected:N0}" : "",
                weak is { } cut ? cut.Low == cut.High ? $"Weak 削减 {cut.Low:N0}" : $"Weak 削减 {cut.Low:N0}–{cut.High:N0}" : ""
            }.Where(s => s.Length != 0).ToArray(),
            GaugeMatters = projection.GaugeMatters, StunChoices = projection.StunChoices,
            StatusRoll = projection.StatusRoll, StatusHit = statusHit,
            CriticalWindows = criticalWindows, FirstCritical = firstCritical,
            ShieldBreaks = projection.ShieldBreaks is { } stages ? stages : Array.Empty<(int, int)>(), BreakAt = breakAt
        };
    }

    private static Dictionary<int, double> Shift(Dictionary<int, double> input, int delta, double extra)
    {
        var result = new Dictionary<int, double>();
        foreach (var (rush, p) in input)
        {
            int r = rush + delta;
            result[r] = result.GetValueOrDefault(r) + p * (1 - extra);
            if (extra > 0) result[r + 1] = result.GetValueOrDefault(r + 1) + p * extra;
        }
        return result;
    }

    private static ClientDamageBranch? Finisher(BattleSnapshot battle, int[] order, out string issue,
        out ClientDamageBranch? net, out double reflected, out (long Low, long High)? weak)
    {
        weak = null;
        net = null;
        reflected = 0;
        var actors = order.Select(l => battle.Players.First(p => p.Lane == l)).ToArray();
        long attack = 0;
        foreach (var actor in actors)
        {
            var panel = BattlePresentation.Panel(battle, actor, out issue);
            if (panel is null || issue.Length > 0) return null;
            attack += panel.Attack;
        }
        return ClientUnisonDamage.Estimate(battle, actors, attack, EffectCatalog.Names, out issue, out net, out reflected, out weak);
    }
}
