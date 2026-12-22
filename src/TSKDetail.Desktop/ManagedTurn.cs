using TSKDetail.Core;

namespace TSKDetail.Desktop;

// One observed group, keyed by the battle, wave and CT, not just the character ID.
// The native selection bit is transient. Keep the choice until a usage delta or a change of actor.
internal sealed class ManagedTurn
{
    private readonly int[] lanes;
    private readonly List<MemberStep> done = new();
    private int target;
    private BattleSnapshot before;
    private MemberStep? active;
    private int selected;
    private bool used;
    private BattleSnapshot? afterNormal;
    private long? finisher;
    private long? recordedFinisher;
    private string[] finisherEvents = Array.Empty<string>();
    private int? endRush;
    private bool ambiguous;
    private bool observedGap;
    private readonly BattleSnapshot opening;
    private int? slotsAtSelection;
    internal TurnKey Key { get; }

    private ManagedTurn(BattleSnapshot first, int[] order, int enemy)
    {
        opening = before = first;
        Key = TurnKey.Of(first);
        lanes = order;
        target = enemy;
    }

    internal static ManagedTurn? Begin(BattleSnapshot now, BattleSnapshot? command)
    {
        // UnisonAttackers can still describe the previous round on the command page.
        if (now.AttackTeam != 0 || now.Scene is not (10 or 11) ||
            now.ManagedAttack is not { Attackers: { Length: > 0 } queue, Target: { } enemy }
            || queue[0] == null || !now.Enemies.Any(e => e.Lane == enemy.Lane && e.Unit.Id == enemy.UnitId))
            return null;
        int[] order = queue.OfType<ManagedNoteReference>().Where(a =>
            now.Players.Any(p => p.Lane == a.Lane && p.Unit.Id == a.UnitId)).Select(a => a.Lane).ToArray();
        if (order.Length == 0 || order.Length != queue.Length) return null;
        bool matches = command != null && TurnKey.Of(command) == TurnKey.Of(now)
            && command.Command.ArrivalLanes?.Contains(order[0]) == true;
        return new ManagedTurn(matches ? command! : now, order, enemy.Lane)
        {
            ambiguous = !matches && (now.ManagedAttack.AttackerCount > order.Length ||
                now.EnemyTeam.Damage?.AddedDamage is { Length: > 0 })
        };
    }

    private static long[]? Appended(BattleSnapshot from, BattleSnapshot to) =>
        BattleSettlement.Appended(from.EnemyTeam, to.EnemyTeam);

    private static long? Damage(BattleSnapshot from, BattleSnapshot to) => to.BattleMode switch
    {
        5 => BattleSettlement.PersonalDamage(from, to),
        6 or 7 => BattleSettlement.Recorded(from.EnemyTeam, to.EnemyTeam),
        _ => from.EnemyTeam.Hp - to.EnemyTeam.Hp
    };

    private static long? Recorded(BattleSnapshot from, BattleSnapshot to) => to.BattleMode == 5
        ? BattleSettlement.PersonalDamage(from, to) : BattleSettlement.Recorded(from.EnemyTeam, to.EnemyTeam);

    private MemberStep Open(BattleSnapshot snapshot, int lane, OverlaySelection selection)
    {
        var command = new ClientActionPrediction.Projection(snapshot, lanes, target).Battle;
        var view = ComputedBattleView.Compute(command, new OverlaySelection(lane, target, false, selection.Revision));
        var actor = command.Players[view.ActorIndex];
        var choices = ClientSkillSelection.SelectCurrentExSkills(actor);
        int? Price(SkillSnapshot? s) => s is null ? null : ClientSkillSelection.Cost(command, actor, s);
        return new MemberStep(actor, 0, snapshot.PlayerTeam.EffectiveEx, Price(choices.Item1), Price(choices.Item2),
            ClientActionPrediction.TraceRush(command, actor, null, false), null, "", Array.Empty<string>(), view)
        { Recorded = true };
    }

    private static int ChangedSlot(ActorSnapshot original, ActorSnapshot current)
    {
        for (int i = 0; i < Math.Min(original.SkillUseCounts.Count, current.SkillUseCounts.Count); i++)
            if (current.SkillUseCounts[i] > original.SkillUseCounts[i]) return 1 + i % 2;
        return 0;
    }

    private static bool NewHit(BattleSnapshot previous, BattleSnapshot current)
    {
        var prior = previous.EnemyTeam;
        var next = current.EnemyTeam;
        return current.BattleMode == 5 && BattleSettlement.PersonalDamage(previous, current) > 0
            || next.Hp < prior.Hp || next.Damage?.AddedDamage?.Length > prior.Damage?.AddedDamage?.Length
            || prior.Barrier is { } shield && (next.Barrier == null || next.Barrier.Value < shield.Value)
            || next.WeakGauge?.Value < prior.WeakGauge?.Value;
    }

    private BattleSnapshot UpdateActive(BattleSnapshot now, OverlaySelection selection)
    {
        int lane = lanes[done.Count];
        var current = now.Players.First(p => p.Lane == lane);
        if (now.ManagedAttack!.Target is { } t && t.Lane != target &&
            now.Enemies.Any(e => e.Lane == t.Lane && e.Unit.Id == t.UnitId))
        {
            target = t.Lane;
            if (afterNormal == null) active = null;
        }
        var step = active ?? Open(before, lane, selection);
        if (now.ManagedAttack is { SelectionLane: int owner, VisibleSlots: int visible } && owner == lane && visible != 0)
            slotsAtSelection = visible;
        if (now.ManagedAttack is { UsingEx: true, ExSkillIndex: >= 0 and < 4 } atk &&
            (atk.SelectionLane == null || atk.SelectionLane == lane))
            selected = 1 + atk.ExSkillIndex % 2;
        int cast = ChangedSlot(step.Actor, current);
        if (cast > 0) { selected = cast; used = true; }
        if (selected > 0 && now.PlayerTeam.UsedEx is > 0 &&
            (cast > 0 || now.PlayerTeam.BeforeSkillEx != before.PlayerTeam.BeforeSkillEx &&
             now.PlayerTeam.EffectiveEx < before.PlayerTeam.EffectiveEx))
        {
            used = true;
            step = step with { Paid = now.PlayerTeam.UsedEx };
        }
        int slot = selected != 0 ? selected : selection.Plan?.Key == Key
            ? selection.Plan.Choices.GetValueOrDefault(lane) : 0;
        if (!used && afterNormal is null && NewHit(before, now))
        {
            afterNormal = now;
            // EX was not committed on this frame. One new queue entry identifies
            // the normal hit even if there was no HP left to deduct.
            long? normal = now.BattleMode != 5 && Appended(before, now) is { Length: 1 } packetsNow
                ? packetsNow[0] : Damage(before, now);
            step = step with { NormalActual = normal };
        }
        // An observed normal stun has already dispatched its Sister check. The event
        // flag can outlive the hit until EX selection. Keep the actual stun and gauge.
        var victim = now.Enemies.First(e => e.Lane == target);
        if (!used && afterNormal != null && victim.IsStunned &&
            before.Enemies.Any(e => e.Lane == target && e.NormalStunCount < victim.NormalStunCount))
        {
            victim = victim.WithActiveEffects(victim.ActiveEffects, victim.AttributeState);
            victim.IsStunned = false;
            now = now.Fork();
            now.Enemies = now.Enemies.Select(e => e.Lane == target ? victim : e).ToArray();
        }
        // Eligibility was locked at the start of this member's normal, even if that hit restored EX.
        if (!used && afterNormal != null)
        {
            var original = step.View.Forecast! with { Actor = current, Target = victim, Input = now };
            ClientActionPrediction? Predict(int which, out string why)
            {
                int? price = which == 1 ? step.Cost1 : step.Cost2;
                why = which == 1 ? original.Ex1Issue : original.Ex2Issue;
                if (selected != 0 && selected != which) return which == 1 ? original.Ex1 : original.Ex2;
                if (selected == 0 && slotsAtSelection is int visible && (visible & which) == 0)
                {
                    if (why.Length == 0) why = $"本次未开放 EX{which}";
                    return null;
                }
                bool confirmed = selected == which || slotsAtSelection is int enabled && (enabled & which) != 0;
                if (!confirmed && (price > step.Ex || step.Actor.ActiveEffects.Any(e => e.Type is 502 or 504)
                    || now.ManagedAttack!.CanSkill == false && now.ManagedAttack.Attackers?[0]?.Lane == lane))
                {
                    if (why.Length == 0) why = $"普攻开始时未开放 EX{which}";
                    return null;
                }
                return ClientActionPrediction.PredictEx(now, current, victim, which,
                    EffectCatalog.Names, out why, ClientActionStart.BeforeEx);
            }
            var ex1 = Predict(1, out var why1);
            var ex2 = Predict(2, out var why2);
            var updated = original with { Ex1 = ex1, Ex1Issue = why1, Ex2 = ex2, Ex2Issue = why2 };
            var state = step.View with
            {
                Snapshot = now, Forecast = updated,
                Panel = BattlePresentation.Panel(now, current, out string panelIssue),
                PanelIssue = panelIssue
            };
            step = step with { View = state };
        }
        var skill = slot == 1 ? step.View.Ex1 : slot == 2 ? step.View.Ex2 : null;
        var rush = ClientActionPrediction.TraceRush(before, step.Actor, skill, false);
        if (afterNormal != null)
        {
            int next = afterNormal.PlayerTeam.Rush;
            int start = skill?.FirstSkillRush ?? next;
            rush = new RushPath(rush.Before, next, start, rush.Step, rush.Groups, start + rush.Step * (rush.Groups - rush.Blocked), rush.Blocked);
        }
        long[]? queue = used && afterNormal != null ? Appended(afterNormal, now) : null;
        int? packets = null, groups = null;
        long? last = null;
        if (queue is { Length: > 0 } && skill is { SkillHitCount: > 0 } &&
            skill.SkillTargets.Count is int targets && targets > 0 && queue.Length % targets == 0 &&
            queue.Length <= skill.SkillHitCount * targets &&
            (skill.SkillHitCount == 1 || queue.Length > 1 || now.EnemyTeam.Damage?.SkillHitCount == 1))
        {
            // A merged HP debit must not be reinterpreted as a list of individual hits.
            packets = queue.Length;
            groups = queue.Length / targets;
            last = queue.Skip(queue.Length - targets).Sum();
        }
        if (used)
        {
            var actualState = ComputedBattleView.Compute(now, new OverlaySelection(lane, target, false, selection.Revision));
            step = step with { View = actualState with { Forecast = step.View.Forecast } };
        }
        var total = Damage(before, now);
        var recordedDamage = Recorded(before, now);
        active = step with
        {
            Rush = rush, Slot = slot, RushObserved = now.PlayerTeam.Rush,
            Actual = ambiguous ? null : total, RecordedDamage = ambiguous ? null : recordedDamage,
            Packets = packets, GroupCount = groups, LastGroup = last, Events = ObservedEvents(now, rush, skill?.Skill),
            Estimate = used ? (recordedDamage > total ? recordedDamage : total)
                : step.NormalActual + (skill?.SkillTotal.Expected ?? 0)
        };
        return now;
    }

    private string[] ObservedEvents(BattleSnapshot now, RushPath? path, SkillSnapshot? skill = null)
    {
        var events = new List<string>();
        int beforeHit = -1;
        // The normal is observed separately. Within a single capture, the gauge
        // breaks before the Note stuns, and event 26 follows a 16 or 25 registration.
        int? stunAt = null;
        SkillEffectDefinition? enhancement = null;
        var triggered = Enumerable.Range(0, Math.Min(before.Sisters.Count, now.Sisters.Count))
            .Where(i => now.Sisters[i].Unit.Id == before.Sisters[i].Unit.Id &&
                        now.Sisters[i].SkillUses > before.Sisters[i].SkillUses)
            .OrderBy(i => afterNormal != null && afterNormal.Sisters[i].SkillUses == before.Sisters[i].SkillUses)
            .ThenBy(i => now.Sisters[i].Unit.SisterActiveSkills.FirstOrDefault()?.Trigger?.Type switch
                { 36 => -1, 26 => 1, _ => 0 });
        foreach (int i in triggered)
        {
            var sister = now.Sisters[i];
            var original = before.Sisters[i];
            string when = "";
            var skillUsed = sister.Unit.SisterActiveSkills.FirstOrDefault();
            if (skillUsed != null && ClientSisterTriggers.IsAttackEnhancement(skillUsed))
                enhancement = skillUsed.Effects[0];
            if (skillUsed?.Trigger?.Type == 11) stunAt = events.Count;
            bool duringHits = afterNormal != null && afterNormal.Sisters[i].SkillUses == original.SkillUses &&
                skillUsed?.Trigger?.Type is 11 or 16 or 25 or 26 or 36;
            if (path is { } rush && skillUsed?.Trigger is { Type: 12, Values.Length: > 0 } threshold && threshold.Values[0] > 0)
            {
                int cross = rush.Before + threshold.Values[0] - rush.Before % threshold.Values[0];
                if (cross <= now.PlayerTeam.Rush && cross > rush.SkillStart && rush.Step > 0)
                {
                    duringHits = true;
                    int hit = rush.Blocked + (cross - rush.SkillStart + rush.Step - 1) / rush.Step;
                    when = $"第 {hit} 段后 · R{cross} ";
                }
                else if (cross <= now.PlayerTeam.Rush) when = $"R{cross} ";
            }
            if (duringHits && beforeHit < 0) beforeHit = events.Count;
            string name = ClientSisterTriggers.SisterName(sister);
            events.Add($"{when}{name} 发动");
        }
        int position = stunAt ?? events.Count;
        foreach (var enemy in now.Enemies.Where(e => e.StunWt > 0))
            if (before.Enemies.Any(prior => prior.Lane == enemy.Lane && prior.Unit.Id == enemy.Unit.Id && prior.StunWt == 0))
                events.Insert(position++, $"敌方 {enemy.Lane + 1} 号位眩晕");
        AddGrants(before.Players, now.Players, false);
        AddGrants(before.Enemies, now.Enemies, true);
        // A blocked damage packet may leave the HP queue empty. Keep actual
        // Weak debits in the same event rows as the forecast, including the tail.
        long weak = BattleSettlement.WeakDebit(before, now);
        if (weak > 0)
        {
            long normal = afterNormal == null ? 0 : BattleSettlement.WeakDebit(before, afterNormal);
            events.Add(normal > 0 && weak > normal
                ? $"Weak 削减 {weak:N0}（普攻 {normal:N0}、EX {weak - normal:N0}）" : $"Weak 削减 {weak:N0}");
            if (now.EnemyTeam.WeakGauge!.IsBroken) events.Add("Weak 击破");
        }
        return events.ToArray();

        void AddGrants(IReadOnlyList<ActorSnapshot> previous, IReadOnlyList<ActorSnapshot> current, bool hostile)
        {
            // Managed captures have no instance addresses. Count matching registrations
            // per recipient so existing stacks and CT changes do not become new grants.
            static int Amount(EffectSnapshot e) => e.Type switch
            {
                338 or 339 or 400 or 401 or 402 or 403 or 414 => e.Values[0],
                413 or 417 => e.TimeMaximum,
                _ => e.SkillEffectValue
            };
            static bool Active(EffectSnapshot e) => Amount(e) > 0 && !e.Suppressed && !e.IsProhibited;
            static (int Type, int Target, int Value, int? Unit, int? Lane, int StunFactor) Key(EffectSnapshot e) =>
                (e.Type, e.Target, Amount(e), e.SourceUnitId, e.SourceLane, e.Type == 414 ? e.Values[1] : 0);
            // 723 changes a layer in place. Match its new value before counting
            // the additional layers registered by this EX.
            (int, int, int, int?, int?, int) PriorKey(EffectSnapshot e)
            {
                var key = Key(e);
                if (!hostile && enhancement != null && e.CanEnhanceAttack() == true)
                    key.Value += enhancement.Values[0];
                return key;
            }
            var added = from unit in current
                        join prior in previous on (unit.Lane, unit.Unit.Id) equals (prior.Lane, prior.Unit.Id)
                        from grant in unit.ActiveEffects.Where(Active).GroupBy(Key)
                        let existing = prior.ActiveEffects.Count(e => Active(e) && PriorKey(e) == grant.Key)
                        from layer in grant.Skip(existing).Select((_, i) => i)
                        group unit.Lane + 1 by (Effect: grant.Key, layer);
            foreach (var gain in added)
            {
                var key = gain.Key.Effect;
                if (ClientActionPrediction.Projection.DescribeGrant(now, hostile, key.Type, key.Value,
                    gain.ToArray(), key.StunFactor) is not { } message) continue;
                // One frame may contain both the caster's own prefix and a mid-hit
                // Sister grant. Source lane and the skill's effect order distinguish them.
                if (beforeHit >= 0 && skill != null && key.Lane == lanes[done.Count] &&
                    skill.Effects.TakeWhile(e => e.Type is not (>= 100 and < 200 or 405)).Any(e => e.Type == key.Type && e.Target == key.Target))
                    events.Insert(beforeHit++, message);
                else events.Add(message);
            }
        }
    }

    private void Complete(BattleSnapshot now)
    {
        var row = active!;
        long? actual = ambiguous ? null : Damage(before, now);
        int end = now.PlayerTeam.Rush;
        int step = row.Rush.Step;
        int groups = used ? row.Rush.Groups : 0;
        var path = new RushPath(row.Rush.Before, afterNormal?.PlayerTeam.Rush ?? end,
            used ? row.Rush.SkillStart : end, step, groups, end, used ? row.Rush.Blocked : 0);
        done.Add(row with { Actual = actual, RecordedDamage = ambiguous ? null : Recorded(before, now),
            Estimate = null, Settled = true, Rush = path,
            Slot = used ? selected : 0, RushObserved = end, Issue = actual.HasValue ? "" : "未取得独立结算" });
        before = now;
        active = null;
        afterNormal = null;
        selected = 0;
        slotsAtSelection = null;
        observedGap |= ambiguous;
        ambiguous = false;
        used = false;
    }

    internal ComputedBattleView Observe(ComputedBattleView live, OverlaySelection selection, BattleSnapshot prior)
    {
        var now = live.Snapshot;
        if (!now.Enemies.Any(e => e.Lane == target) ||
            lanes.Skip(done.Count).Any(lane => !now.Players.Any(p => p.Lane == lane)))
            return live;
        var attackers = now.ManagedAttack?.Attackers;
        int? current = attackers?.FirstOrDefault()?.Lane;
        if (active != null && current != active.Lane && (attackers != null || now.Scene is 18 or 19))
        {
            // A new packet in the same observation as a change of actor has no reliable owner.
            bool crossed = NewHit(prior, now);
            bool belongs = crossed && BattleSettlement.UnitDamage(prior, now, active.Lane) > 0 &&
                !prior.Players.Any(p => p.Lane != active.Lane && BattleSettlement.UnitDamage(prior, now, p.Lane) > 0);
            Complete(belongs ? now : prior);
            if (crossed && !belongs)
            {
                observedGap = true;
                // Only the unobserved interval is ambiguous. Earlier debits remain
                // confirmed, and the next member starts from this new endpoint.
                if (done.Count < lanes.Length && now.Players.Any(p => p.Lane == current &&
                    prior.Players.Any(old => old.Lane == p.Lane && ChangedSlot(old, p) > 0))) ambiguous = true;
            }
            before = now;
        }
        if (done.Count < lanes.Length && current == lanes[done.Count] && now.Scene is 10 or 11)
            now = UpdateActive(now, selection);
        if (done.Count == lanes.Length && lanes.Length > 1 && finisher is null && !ambiguous &&
            (NewHit(before, now) || now.PlayerTeam.Rush > before.PlayerTeam.Rush))
        {
            finisher = Damage(before, now);
            recordedFinisher = Recorded(before, now);
            finisherEvents = ObservedEvents(now, null);
            endRush = now.PlayerTeam.Rush;
        }
        else if (finisher.HasValue && now.Scene == 7 && now.Results?.SisterUses > prior.Results?.SisterUses)
        {
            // CheckTurnStart may apply an awakening ATK grant after the finisher
            // has filled the Sister gauge. Do not credit it to an earlier hit.
            foreach (var sister in now.Sisters.Where(s => s.Unit.SisterActiveSkills.Any(ClientSisterTriggers.IsAttackEnhancement)
                && prior.Sisters.Any(old => old.Unit.Id == s.Unit.Id && old.SkillUses < s.SkillUses)))
            {
                var awakenings = now.Players.Where(p => p.Awakening is { IsAwakened: true } currentAwake &&
                    prior.Players.Any(old => old.Lane == p.Lane && old.Unit.Id == p.Unit.Id && old.Awakening?.Uses < currentAwake.Uses) &&
                    p.ActiveEffects.Any(e => e.IsApplyAttackBuffUp && e.Type is 378 or 386))
                    .Select(p => p.Unit.CharacterName + " 觉醒").ToArray();
                var message = ClientSisterTriggers.SisterName(sister) + " 发动";
                if (awakenings.Length > 0) message = string.Join("、", awakenings) + " · " + message;
                finisherEvents = finisherEvents.Append("行动后 " + message).ToArray();
            }
        }

        // Real observations always supersede the planned prefix. Never simulate a committed skill again.
        var completed = used && active != null ? done.Append(active with { Settled = true }).ToArray() : done.ToArray();
        var view = UnisonPlanner.Render(live, selection, now, lanes, target, completed, finisher, endRush, true, used ? null : active, used ? active : null);
        var group = view.Group!;
        if (finisherEvents.Length != 0) group = group with { FinisherEvents = finisherEvents };
        if (used && active != null)
        {
            var steps = group.Members.ToArray();
            steps[done.Count] = active;
            group = group with { Members = steps, Focus = selection.Plan?.Key == Key && selection.Plan.Inspect.HasValue ? group.Focus : active.Lane };
        }
        if (finisher.HasValue && (selection.Plan?.Key != Key || selection.Plan.Inspect == null))
            group = group with { Focus = group.Members.FirstOrDefault(m => m.Slot > 0)?.Lane ?? lanes[0] };
        if (!ambiguous && group.Members.All(s => !s.Recorded || s.RecordedDamage.HasValue))
            group = group with
            {
                RecordedFinisher = recordedFinisher,
                RecordedTotal = finisher.HasValue && !recordedFinisher.HasValue ? null :
                    group.Members.Where(s => s.Recorded).Sum(s => s.RecordedDamage!.Value) + recordedFinisher.GetValueOrDefault()
            };
        if (ambiguous || observedGap)
        {
            long? groupAmount = Recorded(opening, now);
            group = group with { RecordedTotal = groupAmount, Notice = "观察间隔跨过结算 · 未归属的实伤不计入个人" };
        }
        if (!selection.FollowGame && selection.Plan == null) return view with { Group = group };
        var chosen = group.Selected;
        return view with
        {
            ActorIndex = Array.FindIndex(now.Players.ToArray(), a => a.Lane == chosen.Lane),
            TargetIndex = Array.FindIndex(now.Enemies.ToArray(), a => a.Lane == target),
            Forecast = chosen.View.Forecast, Group = group,
            Round = live.Round! with
            {
                Stage = finisher.HasValue ? "合击完成" :
                    active == null ? done.Count < lanes.Length ? "等待下一位" : lanes.Length > 1 ? "等待合击" : "行动完成" :
                    used ? $"EX{selected} 结算" : afterNormal != null ? "普攻已结算" : "行动中",
                Origin = afterNormal != null ? BattlePredictionOrigin.BeforeEx : BattlePredictionOrigin.Command
            }
        };
    }
}
