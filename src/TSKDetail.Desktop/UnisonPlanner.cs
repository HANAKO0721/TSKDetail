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
    internal bool NormalDone { get; init; }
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
    internal (long Low, long High)? FinisherWeak { get; init; }
    internal double FinisherReflection { get; init; }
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
    internal (long Low, long High)? HpAfterFinisher { get; init; }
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
                    baseline.Members.All(m => m.Settled || m.Slot == 0 && m.Issue.Length == 0) &&
                    (baseline.Members.Any(m => !m.Settled && m.BonusChance > 0) ||
                     seed.Sisters.Any(s => s.MaxGauge > 0 &&
                         (s.Gauge >= s.MaxGauge || s.NormalAttackGaugeGainMinimum is int gain &&
                             s.Gauge + gain * (lanes.Length - 1) >= s.MaxGauge) &&
                         s.Unit.SisterActiveSkills.Any(ClientSisterTriggers.IsFirstCriticalGrant))))
                {
                    var paths = new List<(UnisonDisplay Path, double Weight)>();
                    // Only preceding rolls affect a member's starting state. The current
                    // normal forecast already contains both critical branches. Keep this
                    // table local to one seed, target and set of conditional choices.
                    var normals = new Dictionary<(int Lane, int BonusPrefix, int CriticalPrefix), ComputedBattleView>();
                    var bonus = baseline.Members.Where(m => !m.Settled && m.BonusChance > 0).ToArray();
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
                        // The same party can have two ready critical Sisters. A first
                        // proc changes which subsequent normals can spend the other one.
                        void AddPaths(int criticalLanes, int start, double mass)
                        {
                            var path = RenderPath(live, selection, seed, lanes, target,
                                done, actualFinisher, afterFinisher, running, pending, executing, roll, hit, at, null,
                                normals, criticalLanes);
                            for (int i = start; i < path.CriticalWindows.Count; i++)
                            {
                                var lane = path.CriticalWindows[i].Lane;
                                var member = path.Members.First(m => m.Lane == lane);
                                double probability = member.View.Panel!.Critical / (double)seed.Calculation.ProbabilityDivisor;
                                AddPaths(criticalLanes | (1 << lane), i + 1, mass * probability);
                                mass *= 1 - probability;
                            }
                            paths.Add((path, mass));
                        }
                        AddPaths(0, 0, weight);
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
        // Joining at EX selection can leave one already-paid normal unknown.
        // This does not affect the HP and the gauge seen after it.
        static bool MissingNormal(MemberStep step) => step.NormalDone && step.NormalActual == null && step.Slot == 0;
        if (paths.Any(p => !p.Path.Finisher.HasValue ||
            p.Path.Members.Any(m => !m.Settled && !MissingNormal(m) && !m.Estimate.HasValue)))
            return live with { Finisher = null, HpAfterFinisher = live.Members[^1].HpAfter, FinishIssue = paths.Select(p => p.Path.FinishIssue.Length == 0
                ? p.Path.Notice : p.Path.FinishIssue).FirstOrDefault(s => s.Length > 0) ?? "合击结果取决于未确认的后续状态" };
        (long Low, long High)? Range(Func<UnisonDisplay, (long Low, long High)?> range) =>
            paths.All(p => range(p.Path).HasValue)
                ? (paths.Min(p => range(p.Path)!.Value.Low), paths.Max(p => range(p.Path)!.Value.High)) : null;
        var members = live.Members.ToArray();
        for (int i = 0; i < members.Length; i++)
        {
            if (members[i].Settled || MissingNormal(members[i])) continue;
            // Keep the per-member KO point on the same set of rolls as the
            // finisher. A broken durability shield has zero left on that path.
            (long Low, long High)? shield = paths.Any(p => p.Path.Members[i].ShieldAfter.HasValue)
                ? (paths.Min(p => p.Path.Members[i].ShieldAfter.GetValueOrDefault().Low),
                   paths.Max(p => p.Path.Members[i].ShieldAfter.GetValueOrDefault().High)) : null;
            members[i] = members[i] with
            {
                Estimate = paths.Sum(p => p.Path.Members[i].Estimate!.Value * p.Weight),
                HpAfter = Range(d => d.Members[i].HpAfter), ShieldAfter = shield
            };
        }
        ClientDamageBranch Combine(Func<UnisonDisplay, ClientDamageBranch> get) =>
            new(paths.Min(p => get(p.Path).Minimum), paths.Max(p => get(p.Path).Maximum),
                paths.Sum(p => get(p.Path).Mean * p.Weight));
        return live with
        {
            Members = members, Notice = paths.Select(p => p.Path.Notice).FirstOrDefault(n => n.Length != 0) ?? "",
            Finisher = Combine(d => d.Finisher!.Value),
            FinisherNet = paths.All(p => p.Path.FinisherNet.HasValue) ? Combine(d => d.FinisherNet!.Value) : null,
            FinisherWeak = Range(d => d.FinisherWeak),
            FinisherReflection = paths.Sum(p => p.Path.FinisherReflection * p.Weight),
            HpAfterFinisher = Range(d => d.HpAfterFinisher),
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
        (int Lane, int Slot)? breakAt, (int Lane, int Hit)? firstCritical,
        Dictionary<(int Lane, int BonusPrefix, int CriticalPrefix), ComputedBattleView>? branchNormals = null,
        int criticalLanes = 0)
    {
        int priorBonuses = 0;
        int priorCriticals = 0;
        bool branchRolls = branchNormals != null;
        var steps = new List<MemberStep>(done);
        var criticalWindows = new List<(int Lane, int Hit)>();
        var branches = new Dictionary<int, double> { [seed.PlayerTeam.Rush] = 1 };
        string notice = "";
        string finishIssue = "";
        var projection = new ClientActionPrediction.Projection(seed, lanes, target, EffectCatalog.Names, plan.HighGauge, statusHit)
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
                bool needWaitingDetails = !branchRolls && (selection.Preview || running && plan.Inspect == lane);
                var available = ComputedBattleView.Compute(seed, new OverlaySelection(lane, target, false, selection.Revision),
                    null, includeEx: needWaitingDetails);
                var skills = ClientSkillSelection.SelectCurrentExSkills(waiting);
                int? CostNow(SkillSnapshot? sk) => sk == null ? null : ClientSkillSelection.Cost(seed, waiting, sk);
                const string waitingForPrevious = "前一位行动未定 · 显示当前面板和费用";
                var waitingView = available with { Forecast = available.Forecast! with
                {
                    Normal = null, NormalIssue = waitingForPrevious,
                    Ex1 = null, Ex1Issue = waitingForPrevious, Ex2 = null, Ex2Issue = waitingForPrevious
                } };
                steps.Add(new MemberStep(waiting, plan.Choices.GetValueOrDefault(lane), -1, CostNow(skills.Ex1), CostNow(skills.Ex2),
                    default, null, waitingForPrevious, Array.Empty<string>(), waitingView));
                continue;
            }
            var before = projection.Battle;
            var actor = before.Players.First(a => a.Lane == lane);
            int slot = pending?.Slot ?? plan.Choices.GetValueOrDefault(lane);
            bool normalDone = pending is { NormalActual: not null } or { NormalDone: true };
            int? normalRate = before.Enemies.Any(e => e.ActiveEffects.Any(s => s.Type == 931))
                ? BattlePresentation.Panel(before, actor, out _)?.Critical : null;
            double chance = !normalDone && ClientActionPrediction.NormalGrowth(before, actor, normalRate)
                is { BonusProbability: > 0 and < 1 } growth ? growth.BonusProbability : 0;
            bool chooseBonus = chance > 0 && (selection.Preview || branchRolls || running && pending == null);
            bool high = chooseBonus && plan.BonusLanes.Contains(lane);
            before.SimulatedRushBonus = chooseBonus ? high : null;
            if (before.EnemyTeam.Barrier is { Type: 318 or 354 })
                before.SimulatedNormalBreak = breakAt == (lane, 0);
            if (selection.Preview)
                foreach (var sister in before.Sisters) sister.SimulatedHighGain = plan.HighGauge;
            var critical = branchRolls || selection.Preview && !running ? before.Sisters.FirstOrDefault(s =>
                s.MaxGauge > 0 && s.Gauge >= s.MaxGauge && s.Unit.SisterActiveSkills.Any(k => k.Trigger?.Type == 17)) : null;
            if (critical == null && selection.Preview && !running && slot != 0)
                critical = before.Sisters.FirstOrDefault(s => ClientSisterTriggers.CanActivateBeforeEx(s, true) == true &&
                    s.Unit.SisterActiveSkills.Any(k => k.Trigger?.Type == 17));
            bool rolledCritical = (criticalLanes & (1 << lane)) != 0;
            before.SimulatedFirstCritical = critical is { Unit.SisterActiveSkills.Count: 1 } &&
                ClientSisterTriggers.IsFirstCriticalGrant(critical.Unit.SisterActiveSkills[0])
                ? rolledCritical ? 0 : firstCritical is { } chosen && chosen.Lane == lane ? chosen.Hit : -1 : null;
            bool needFocusDetails = running && !selection.Preview &&
                (plan.Inspect == lane || plan.Inspect == null && pending == null && executing == null && steps.Count == done.Count);
            ComputedBattleView view;
            if (pending != null) view = pending.View;
            else if (branchNormals != null)
            {
                var prefix = (lane, priorBonuses, priorCriticals);
                if (!branchNormals.TryGetValue(prefix, out var normalView))
                {
                    normalView = ComputedBattleView.Compute(before,
                        new OverlaySelection(lane, target, false, selection.Revision), null, includeEx: false);
                    branchNormals.Add(prefix, normalView);
                }
                view = normalView;
            }
            else if (!running && steps.Count == 0 && !selection.Preview) view = live;
            else view = ComputedBattleView.Compute(before, new OverlaySelection(lane, target, false, selection.Revision),
                null, includeEx: selection.Preview || slot != 0 || needFocusDetails);
            priorBonuses = (priorBonuses << 1) | (high ? 1 : 0);
            if (rolledCritical) priorCriticals |= 1 << lane;
            var skill = slot == 1 ? view.Ex1 : slot == 2 ? view.Ex2 : null;
            var options = ClientSkillSelection.SelectCurrentExSkills(actor);
            int? Price(SkillSnapshot? s) => s == null ? null : ClientSkillSelection.Cost(before, actor, s);
            int? price1 = pending?.Cost1 ?? Price(options.Ex1);
            int? price2 = pending?.Cost2 ?? Price(options.Ex2);
            int startEx = pending?.Ex ?? before.PlayerTeam.EffectiveEx;
            var normal = view.Normal;
            // Roll-only projections contribute numbers, never a visible snapshot.
            // The visible plan keeps independent frames for inspecting earlier members.
            var next = branchRolls ? projection : projection.Fork();
            var rush = ClientActionPrediction.TraceRush(before, actor, skill, high, normalDone, normalRate);
            string issue = slot == 0 ? (normalDone ? "" : view.NormalIssue) : slot == 1 ? view.Ex1Issue : view.Ex2Issue;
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
                var incoming = normal?.Incoming ?? default;
                var weakRemaining = normal?.Outcome?.WeakGauge?.Remaining;
                if (before.SimulatedFirstCritical is int first && critical!.Gauge >= critical.MaxGauge &&
                    view.Panel.Critical > 0 && view.Panel.Critical < before.Calculation.ProbabilityDivisor)
                {
                    // One normal roll determines HP, barrier pressure and Weak together.
                    // An explicit first critical cannot leave the other two on a mixed roll.
                    ClientDamagePrediction Pick(ClientDamagePrediction value)
                    {
                        var branch = first == 0 ? value.Critical : value.NonCritical;
                        return new(branch, branch, branch.Mean);
                    }
                    hit = Pick(hit);
                    incoming = Pick(incoming);
                    if (weakRemaining.HasValue) weakRemaining = Pick(weakRemaining.Value);
                }
                double hpBefore = projection.ExpectedHp;
                estimate = (pending?.NormalActual ?? hit.Expected) + (skill?.DamageForStatus(statusHit).Expected ?? 0);
                next.Advance(lane, slot, view.Panel.BaseAttack, hit, incoming, skill, rush,
                    view.Panel.Critical, normalDone, normal?.Outcome?.ExpectedTargetHpHealing ?? 0,
                    normal?.Outcome?.ExpectedAttackerHpDamage ?? 0, weakRemaining);
                if (next.Battle.EnemyTeam.WeakHpState is { MinimumHp: > 0 } hp && next.RemainingHp.Low == hp.MinimumHp &&
                    normal?.Outcome is not { ExpectedTargetHpHealing: > 0 } && skill?.SkillHitOutcome == null)
                    estimate = (pending?.NormalActual ?? 0) + hpBefore - next.ExpectedHp;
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
            var member = new MemberStep(actor, slot, startEx, price1, price2, rush,
                pending is { NormalDone: true, NormalActual: null } ? null : estimate, issue,
                next.Events.ToArray(), view)
            {
                BonusChance = estimate.HasValue ? chance : 0,
                HpAfter = estimate.HasValue && seed.BattleMode is >= 1 and <= 4 ? next.RemainingHp : null,
                ShieldAfter = next.ShieldLeft
            };
            if (member.Estimate.HasValue && skill is { StatusDependent: false, ConditionalTotals.Count: > 0 })
            {
                var optionsByOrder = skill.ConditionalTotals;
                double basic = member.Estimate.Value - skill.SkillTotal.Expected;
                member = member with { Lower = basic + optionsByOrder.Min(p => p.Expected),
                    Upper = basic + optionsByOrder.Max(p => p.Expected) };
            }
            steps.Add(pending == null ? member : member with
            {
                Actual = pending.Actual, RecordedDamage = pending.RecordedDamage,
                NormalActual = pending.NormalActual, NormalDone = pending.NormalDone, Recorded = pending.Recorded,
                RushObserved = pending.RushObserved, Events = pending.Events
            });
            pending = null;
        }

        ClientDamageBranch? finisher = null, net = null;
        double reflected = 0;
        (long Low, long High)? weak = null, hpAtFloor = null;
        if (steps.Count > 1 && !conflictLane.HasValue && actualFinisher == null && projection.Limitation == null)
            finisher = Finisher(projection, lanes, out finishIssue, out net, out reflected, out weak, out hpAtFloor);
        var hpAfter = steps[^1].HpAfter;
        if (hpAfter is { } remaining && (net ?? finisher) is { } packet)
            hpAfter = hpAtFloor ?? (Math.Max(0, remaining.Low - packet.Maximum), Math.Max(0, remaining.High - packet.Minimum));
        if (notice.Length == 0 && projection.Limitation is { } why) notice = $"后续为条件试算 · {why}";
        int focus = (running || selection.Preview) && plan.Inspect is int inspected && lanes.Contains(inspected)
            ? inspected
            : selection.Preview ? conflictLane ?? steps.FirstOrDefault(s => !s.Settled)?.Lane ?? steps[^1].Lane
            : running ? steps.FirstOrDefault(s => !s.Settled)?.Lane ?? steps[^1].Lane
            : steps[0].Lane;
        return new UnisonDisplay(plan.Key, steps, focus, running, selection.Preview,
            branches, finisher, actualFinisher, afterFinisher, notice, finishIssue)
        {
            FinisherNet = net,
            HpAfterFinisher = hpAfter,
            FinisherWeak = weak, FinisherReflection = reflected,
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

    private static ClientDamageBranch? Finisher(ClientActionPrediction.Projection projection, int[] order, out string issue,
        out ClientDamageBranch? net, out double reflected, out (long Low, long High)? weak, out (long Low, long High)? hpAtFloor)
    {
        weak = null;
        hpAtFloor = null;
        var battle = projection.Battle;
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
        var hp = projection.RemainingHp;
        return ClientUnisonDamage.Estimate(battle, actors, attack, EffectCatalog.Names, out issue, out net, out reflected, out weak,
            out hpAtFloor, new ClientDamageBranch(hp.Low, hp.High, projection.ExpectedHp));
    }
}
