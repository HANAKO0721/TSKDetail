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
    private bool joinedAfterNormal;
    private bool joinedMidEx;
    private BattleSnapshot? lastBeforeEx;
    private bool beforeExPredicted;
    private long[]? raidPackets;
    private int? firstObservedSister;
    internal string RaidEx { get; private set; } = "";
    internal string RaidLock { get; private set; } = "";
    internal string RaidBreak { get; private set; } = "";
    private bool deferredOpen;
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

    internal static ManagedTurn? Begin(BattleSnapshot now, BattleSnapshot? command, BattleSnapshot? previous = null)
    {
        // UnisonAttackers can still describe the previous round on the command page.
        if (now.AttackTeam != 0 || now.Scene is not (10 or 11) ||
            now.ManagedAttack is not { Attackers: { Length: > 0 } queue, Target: { } enemy }
            || queue[0] == null || !now.Enemies.Any(e => e.Lane == enemy.Lane && e.Unit.Id == enemy.UnitId))
            return null;
        int[] remaining = queue.OfType<ManagedNoteReference>().Where(a =>
            now.Players.Any(p => p.Lane == a.Lane && p.Unit.Id == a.UnitId)).Select(a => a.Lane).ToArray();
        if (remaining.Length == 0 || remaining.Length != queue.Length) return null;

        int[] order = remaining;
        int prefixCount = 0;
        if (now.ManagedAttack.UnisonAttackers is { Length: > 0 } unisonQueue &&
            unisonQueue.Length > remaining.Length &&
            (now.ManagedAttack.AttackerCount == 0 || unisonQueue.Length == now.ManagedAttack.AttackerCount))
        {
            int[] unison = unisonQueue.OfType<ManagedNoteReference>().Where(a =>
                now.Players.Any(p => p.Lane == a.Lane && p.Unit.Id == a.UnitId)).Select(a => a.Lane).ToArray();
            if (unison.Length == unisonQueue.Length &&
                unison.AsSpan(unison.Length - remaining.Length).SequenceEqual(remaining))
            {
                order = unison;
                prefixCount = unison.Length - remaining.Length;
            }
        }

        int currentLane = order[prefixCount];
        bool matches = prefixCount == 0 && command != null && TurnKey.Of(command) == TurnKey.Of(now)
            && now.ManagedAttack.AttackerCount <= remaining.Length
            && command.Command.ArrivalLanes?.Contains(order[0]) == true
            && command.Enemies.Any(e => e.Lane == enemy.Lane && e.Unit.Id == enemy.UnitId)
            && queue.All(a => command.Players.Any(p => p.Lane == a!.Lane && p.Unit.Id == a.UnitId));
        bool blocked = now.EnemyTeam.Barrier is not null || now.EnemyTeam.WeakGauge is { IsWarning: true } ||
            now.EnemyTeam.WeakHpState is { DamageBlocked: true };
        // UseExSkill sets the chosen index before the normal damage callback.
        // An empty, versioned queue for the first attacker still precedes that hit.
        bool beforeFirst = prefixCount == 0 && now.ManagedAttack.AttackerCount <= remaining.Length && !blocked &&
            now.BattleMode != 5 && now.EnemyTeam.Damage is { AddedDamage.Length: 0, QueueVersion: not null, SkillHitCount: 0 };
        bool joinedLate = !matches && !beforeFirst;
        bool midEx = joinedLate && now.ManagedAttack.UsingEx;
        bool atExSelection = joinedLate && !midEx && (
            now.ManagedAttack is { SelectionLane: int sLane, VisibleSlots: > 0 } && sLane == currentLane
            || now.Scene == 11 && (previous is null || NewHit(previous, now) || now.EnemyTeam.Damage is { AddedDamage.Length: > 0 }));
        bool ambiguous = joinedLate && (prefixCount > 0 || now.ManagedAttack.AttackerCount > remaining.Length ||
            now.EnemyTeam.Damage is { AddedDamage.Length: > 0 } || atExSelection || midEx ||
            blocked && (previous is null || now.Scene == 11 || NewHit(previous, now)));

        var turn = new ManagedTurn(matches ? command! : now, order, enemy.Lane)
        {
            ambiguous = ambiguous,
            observedGap = prefixCount > 0
        };

        if (prefixCount > 0) turn.RecordSkippedMembers(now, prefixCount);

        if (midEx)
        {
            turn.used = true;
            turn.afterNormal = now;
            turn.joinedAfterNormal = true;
            turn.joinedMidEx = true;
            if (now.ManagedAttack.ExSkillIndex is >= 0 and < 4)
                turn.selected = 1 + now.ManagedAttack.ExSkillIndex % 2;
        }
        else if (atExSelection)
        {
            turn.afterNormal = now;
            turn.joinedAfterNormal = true;
        }

        return turn;
    }

    private void RecordSkippedMembers(BattleSnapshot now, int through)
    {
        int rushNow = now.PlayerTeam.Rush;
        var targetActor = now.Enemies.First(e => e.Lane == target);
        while (done.Count < through)
        {
            int prefixLane = lanes[done.Count];
            var prefixActor = now.Players.First(p => p.Lane == prefixLane);
            var prefixView = ComputedBattleView.Compute(now, new OverlaySelection(prefixLane, target, false, 0),
                null, includeEx: false) with
            {
                Forecast = new BattleForecast(prefixActor, targetActor, now,
                    null, "中途接入 · 该成员已完成行动", null, "已完成行动", null, "已完成行动"),
                Effects = EffectFormatting.BuildRows(now, prefixActor),
                TargetEffects = EffectFormatting.BuildRows(now, targetActor),
                FieldDetails = EffectFormatting.BuildFieldDetails(now, prefixActor)
            };
            var prefixSkills = ClientSkillSelection.SelectCurrentExSkills(prefixActor);
            int? PrefixCost(SkillSnapshot? s) => s is null ? null : ClientSkillSelection.Cost(now, prefixActor, s);
            done.Add(new MemberStep(
                prefixActor, 0, -1, PrefixCost(prefixSkills.Ex1), PrefixCost(prefixSkills.Ex2),
                new RushPath(rushNow, rushNow, rushNow, 0, 0, rushNow, 0),
                null, "中途接入 · 已完成行动", Array.Empty<string>(), prefixView)
            { Settled = true, Recorded = true, NormalDone = true });
        }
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

    private MemberStep Open(BattleSnapshot snapshot, int lane, OverlaySelection? selection, bool full)
    {
        var command = snapshot.ForAction(lanes, target);
        var view = ComputedBattleView.Compute(command, new OverlaySelection(lane, target, false, selection?.Revision ?? 0),
            null, includeEx: full);
        deferredOpen = !full;
        var actor = command.Players[view.ActorIndex];
        var choices = ClientSkillSelection.SelectCurrentExSkills(actor);
        int? Price(SkillSnapshot? s) => s is null ? null : ClientSkillSelection.Cost(command, actor, s);
        return new MemberStep(actor, 0, snapshot.PlayerTeam.EffectiveEx, Price(choices.Item1), Price(choices.Item2),
            ClientActionPrediction.TraceRush(command, actor, null, false), null, "", Array.Empty<string>(), view)
        { Recorded = true };
    }

    private MemberStep OpenAfterNormal(BattleSnapshot snapshot, int lane, OverlaySelection? selection, bool alreadyUsingEx)
    {
        var view = ComputedBattleView.Compute(snapshot, new OverlaySelection(lane, target, false, selection?.Revision ?? 0));
        var actor = snapshot.Players[view.ActorIndex];
        var victim = snapshot.Enemies.FirstOrDefault(e => e.Lane == target);
        var choices = ClientSkillSelection.SelectCurrentExSkills(actor);
        int? Price(SkillSnapshot? s) => s is null ? null : ClientSkillSelection.Cost(snapshot, actor, s);
        int rushNow = snapshot.PlayerTeam.Rush;
        string normalReason = alreadyUsingEx ? "中途接入 · EX 结算中" : "中途接入 · 普攻已完成";
        string exReason = alreadyUsingEx ? "中途接入 · 未取得施放前帧" : "";
        var forecast = new BattleForecast(actor, victim, snapshot, null, normalReason, null, exReason, null, exReason);
        return new MemberStep(actor, 0, snapshot.PlayerTeam.EffectiveEx, Price(choices.Item1), Price(choices.Item2),
            new RushPath(rushNow, rushNow, rushNow, 0, 0, rushNow, 0), null, "", Array.Empty<string>(),
            view with { Forecast = forecast })
        { Recorded = true, NormalDone = true };
    }

    private MemberStep ApplyBeforeEx(MemberStep step, BattleSnapshot snapshot, int lane)
    {
        var current = snapshot.Players.First(p => p.Lane == lane);
        var victim = snapshot.Enemies.First(e => e.Lane == target);
        var original = step.View.Forecast! with { Actor = current, Target = victim, Input = snapshot };
        ClientActionPrediction? Predict(int which, out string why)
        {
            int? price = which == 1 ? step.Cost1 : step.Cost2;
            why = which == 1 ? original.Ex1Issue : original.Ex2Issue;
            // A coalesced frame may be the first full evaluation of this member.
            // Use the retained selection window for both slots, including the unchosen one.
            if (selected != which && slotsAtSelection is int visible && (visible & which) == 0)
            {
                if (why.Length == 0) why = $"本次未开放 EX{which}";
                return null;
            }
            bool confirmed = selected == which || slotsAtSelection is int enabled && (enabled & which) != 0;
            if (!confirmed && (price > step.Ex || step.Actor.ActiveEffects.Any(e => e.Type is 502 or 504)
                || snapshot.ManagedAttack?.CanSkill == false && snapshot.ManagedAttack.Attackers?.FirstOrDefault()?.Lane == lane))
            {
                if (why.Length == 0) why = $"普攻开始时未开放 EX{which}";
                return null;
            }
            return ClientActionPrediction.PredictEx(snapshot, current, victim, which,
                EffectCatalog.Names, out why, ClientActionStart.BeforeEx);
        }
        var ex1 = Predict(1, out var why1);
        var ex2 = Predict(2, out var why2);
        var updated = original with { Ex1 = ex1, Ex1Issue = why1, Ex2 = ex2, Ex2Issue = why2 };
        var state = step.View with
        {
            Snapshot = snapshot, Forecast = updated,
            Panel = BattlePresentation.Panel(snapshot, current, out string panelIssue),
            PanelIssue = panelIssue,
            Effects = EffectFormatting.BuildRows(snapshot, current),
            TargetEffects = EffectFormatting.BuildRows(snapshot, victim),
            FieldDetails = EffectFormatting.BuildFieldDetails(snapshot, current)
        };
        beforeExPredicted = true;
        return step with { View = state };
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
            || next.Damage?.TotalReceivedDamage > prior.Damage?.TotalReceivedDamage
            || prior.Barrier is { } shield && (next.Barrier == null || next.Barrier.Value < shield.Value)
            || next.WeakGauge?.Value < prior.WeakGauge?.Value;
    }

    // AUTO can skip the command and open straight on scene 11. A blocked normal has
    // no HP packet, but it still has a distinct, actor-specific flat Weak debit.
    private bool ConfirmsOpeningNormal(BattleSnapshot now, ActorSnapshot actor)
    {
        if (done.Count != 0 || joinedMidEx || before.ManagedAttack?.AttackerCount != lanes.Length ||
            before.EnemyTeam.WeakGauge is not { IsWarning: true } weak ||
            !ClientWeakGauge.OnlyActionDebits(weak) ||
            before.EnemyTeam.Hp != now.EnemyTeam.Hp) return false;
        long debit = BattleSettlement.WeakDebit(before, now);
        return debit > 0 && ClientWeakGauge.TryProjectEvent(weak, actor, weak.Value, WeakGaugeAction.AttackAction,
            0, 0, before.Calculation.CorrectionDivisor, out var expected, out _) && debit == expected.Reduction;
    }

    private bool Activated(BattleSnapshot now, int slot) =>
        now.Sisters[slot].Unit.Id == before.Sisters[slot].Unit.Id &&
        now.Sisters[slot].SkillUses > before.Sisters[slot].SkillUses;

    private BattleSnapshot UpdateActive(BattleSnapshot now, OverlaySelection? selection, ComputedBattleView? live)
    {
        bool computeView = live != null;
        // Only a frame with one changed counter establishes order. Remember
        // this even when the view skips that frame and renders only the end.
        if (firstObservedSister == null && before.Sisters.Count == 2 && now.Sisters.Count == 2)
        {
            bool left = Activated(now, 0);
            if (left != Activated(now, 1)) firstObservedSister = left ? 0 : 1;
        }
        int lane = lanes[done.Count];
        var current = now.Players.First(p => p.Lane == lane);
        if (now.ManagedAttack!.Target is { } t && t.Lane != target &&
            now.Enemies.Any(e => e.Lane == t.Lane && e.Unit.Id == t.UnitId))
        {
            target = t.Lane;
            if (afterNormal == null) active = null;
        }
        var step = active ?? (joinedAfterNormal ? OpenAfterNormal(before, lane, selection, used) : Open(before, lane, selection, computeView));
        if (deferredOpen && computeView && afterNormal is null && !used)
            step = step with { View = Open(before, lane, selection, true).View };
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
        if (ambiguous && !used && ConfirmsOpeningNormal(now, step.Actor))
        {
            ambiguous = joinedAfterNormal = false;
            afterNormal = null;
            step = Open(before, lane, selection, computeView);
        }
        int slot = selected != 0 ? selected : selection?.Plan?.Key == Key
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
        else if (!used && !joinedAfterNormal && afterNormal != null && now.BattleMode != 5
            && Appended(before, afterNormal) is { Length: 0 } && Appended(before, now) is { Length: 1 } credit)
        {
            // HP, Weak and the damage queue need not update on the same frame.
            // The late normal belongs before, not inside, the EX packet list.
            afterNormal = now;
            step = step with { NormalActual = credit[0] };
        }
        else if (!used && joinedAfterNormal && afterNormal != null && !ReferenceEquals(afterNormal, now) && NewHit(afterNormal, now))
        {
            afterNormal = now;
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
            lastBeforeEx = now;
            beforeExPredicted = false;
            if (computeView)
                step = ApplyBeforeEx(step, now, lane);
        }
        else if (used && !beforeExPredicted && lastBeforeEx != null && !joinedMidEx)
        {
            step = ApplyBeforeEx(step, lastBeforeEx, lane);
        }
        var skill = slot == 1 ? step.View.Ex1 : slot == 2 ? step.View.Ex2 : null;
        var rush = ClientActionPrediction.TraceRush(before, step.Actor, skill, false, afterNormal: joinedAfterNormal);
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
            if (opening.Stage is { IsSoloRaid: true } && skill.SkillHitCount > 1 && groups == skill.SkillHitCount)
                raidPackets = queue;
        }
        if (live != null && (used || afterNormal == null))
        {
            // Keep the pre-hit forecast, but show the current Note's status and
            // buffs even during the normal cut-in, when a Sister can already fire.
            var actualState = now.Players[live.ActorIndex].Lane == lane && now.Enemies[live.TargetIndex].Lane == target
                ? live : ComputedBattleView.Compute(now, new OverlaySelection(lane, target, false, live.SelectionRevision));
            step = step with { View = actualState with { Forecast = step.View.Forecast, Round = null } };
        }
        var total = Damage(before, now);
        var recordedDamage = Recorded(before, now);
        active = step with
        {
            Rush = rush, Slot = slot, RushObserved = now.PlayerTeam.Rush,
            NormalDone = afterNormal != null,
            Actual = ambiguous ? null : total, RecordedDamage = ambiguous ? null : recordedDamage,
            Packets = packets, GroupCount = groups, LastGroup = last,
            Events = computeView ? ObservedEvents(now, rush, skill?.Skill) : step.Events,
            Estimate = used ? (ambiguous ? null : (recordedDamage > total ? recordedDamage : total))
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
            .Where(i => Activated(now, i))
            .OrderBy(i => afterNormal != null && afterNormal.Sisters[i].SkillUses == before.Sisters[i].SkillUses)
            .ThenByDescending(i => i == firstObservedSister)
            .ThenBy(i => now.Sisters[i].Unit.SisterActiveSkills.FirstOrDefault()?.Trigger?.Type switch
                { 36 => -1, 26 => 1, _ => 0 });
        int? dispatchedRush = null;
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
                // Only one Sister can take an integer RUSH event. A coalesced EX
                // may report both new use counts together at the end of the cast.
                bool onNormal = afterNormal != null && afterNormal.Sisters[i].SkillUses > original.SkillUses;
                int start = onNormal || afterNormal == null ? rush.Before : afterNormal.PlayerTeam.Rush;
                int end = onNormal ? afterNormal!.PlayerTeam.Rush : now.PlayerTeam.Rush;
                int interval = threshold.Values[0];
                int cross = start + interval - start % interval;
                if (cross == dispatchedRush) cross += interval;
                if (cross <= end) dispatchedRush = cross;
                if (cross <= end && cross > rush.SkillStart && rush.Step > 0)
                {
                    duringHits = true;
                    int hit = rush.Blocked + (cross - rush.SkillStart + rush.Step - 1) / rush.Step;
                    when = $"第 {hit} 段后 · R{cross} ";
                }
                else if (cross <= end) when = $"R{cross} ";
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

    private bool ReachedFloor(BattleSnapshot now) =>
        before.EnemyTeam.WeakHpState is { MinimumHp: > 0 } limit &&
        before.EnemyTeam.Hp > limit.MinimumHp && now.EnemyTeam.Hp == limit.MinimumHp;

    // Only the latest raid group is needed by the existing action detail. Keep the
    // accepted slot and settlement amounts, not a copy of the incoming battle frames.
    private void FinishRaidAction(MemberStep row, ClientActionPrediction? skill, BattleSnapshot now, string[] events)
    {
        if (ambiguous || joinedMidEx || opening.Stage is not { IsSoloRaid: true }) return;
        string member = $"CT{Key.Turn} · {row.Lane + 1}号 {row.Actor.Unit.CharacterName}";
        bool locked = ReachedFloor(now);
        string label = $"EX{selected}" + (skill?.Skill.Id > 0 ? "+" : "");
        if (before.EnemyTeam.WeakGauge is { IsWarning: true } &&
            now.EnemyTeam.WeakGauge is { IsBroken: true } && BattleSettlement.WeakDebit(before, now) > 0)
        {
            string phase = "行动";
            if (afterNormal?.EnemyTeam.WeakGauge is { IsBroken: true } or { IsBreaking: true, Value: 0 } || !used)
                phase = "普攻";
            else if (afterNormal?.EnemyTeam.WeakGauge is { IsWarning: true } warning)
            {
                bool tailOnly = ClientWeakGauge.OnlyActionDebits(warning);
                phase = tailOnly ? $"{label} 收尾" : $"{label} 期间";
            }
            RaidBreak = $"{member} · {phase} BREAK · Weak {before.EnemyTeam.WeakGauge.Value:N0}→0 · HP {now.EnemyTeam.Hp:N0}";
        }
        if (!used || selected == 0)
        {
            if (locked) RaidLock = $"{member} · 普攻 · HP {before.EnemyTeam.Hp:N0}→{now.EnemyTeam.Hp:N0}";
            return;
        }

        var details = new List<string> { $"{member} {label}" };
        if (afterNormal != null)
        {
            var start = afterNormal.EnemyTeam;
            var end = now.EnemyTeam;
            if (!joinedAfterNormal) details.Add($"普攻扣血 {before.EnemyTeam.Hp - start.Hp:N0}");
            details.Add($"EX 扣血 {start.Hp - end.Hp:N0}（{start.Hp:N0}→{end.Hp:N0}）");
            if (BattleSettlement.WeakDebit(before, now) > 0 && start.WeakGauge is { } mid &&
                mid.GaugeId == end.WeakGauge!.GaugeId && mid.WeakSkillId == end.WeakGauge.WeakSkillId)
                details.Add($"Weak {before.EnemyTeam.WeakGauge!.Value:N0}→{mid.Value:N0}→{end.WeakGauge.Value:N0}");
            details.Add($"RUSH {afterNormal.PlayerTeam.Rush}→{now.PlayerTeam.Rush}");
            if (skill is { SkillHitCount: > 1 } && skill.SkillTargets.Count is int targets && targets > 0)
            {
                details.Add($"技能 {skill.SkillHitCount} 段 × {targets} 个目标");
                if (raidPackets?.Length == skill.SkillHitCount * targets)
                {
                    var segments = raidPackets.Chunk(targets).Select(group => group.Sum().ToString("N0"));
                    details.Add($"各段合计 {string.Join(" / ", segments)}");
                }
            }
            if (skill is { SkillHasDamageEffect: true } && ReferenceEquals(row.View.Forecast?.Input, lastBeforeEx))
            {
                var predicted = skill.SkillTotal;
                var scope = skill.SkillHitCount > 1 || skill.SkillTargets.Count > 1 ? "全" : "";
                details.Add($"施放前试算 ATK {skill.AttackAtExHit:N0} · {scope}非暴 {predicted.NonCritical.Minimum:N0}～{predicted.NonCritical.Maximum:N0}" +
                    (skill.SkillCanCritical ? $" · {scope}暴击 {predicted.Critical.Minimum:N0}～{predicted.Critical.Maximum:N0}" : ""));
            }
        }
        else details.Add($"本次合计扣血 {before.EnemyTeam.Hp - now.EnemyTeam.Hp:N0}");
        details.AddRange(events.Where(e => e.EndsWith(" 发动", StringComparison.Ordinal)));
        string line = string.Join(" · ", details);
        if (locked) RaidLock = line;
        RaidEx = RaidEx.Length == 0 ? line : RaidEx + "\n" + line;
    }

    private void Complete(BattleSnapshot now)
    {
        var row = active!;
        // A normal-only member may have advanced entirely between two draws.
        // Preserve its own panel and offers before handing the queue to the next member.
        if (!beforeExPredicted && lastBeforeEx != null && !joinedMidEx)
            row = ApplyBeforeEx(row, lastBeforeEx, row.Lane);
        else if (deferredOpen && !beforeExPredicted)
            row = row with { View = Open(before, row.Lane, null, true).View };
        if (used && !ReferenceEquals(row.View.Snapshot, now))
        {
            var actualState = ComputedBattleView.Compute(now, new OverlaySelection(row.Lane, target, false, row.View.SelectionRevision));
            row = row with { View = actualState with { Forecast = row.View.Forecast } };
        }
        long? actual = ambiguous ? null : Damage(before, now);
        int end = now.PlayerTeam.Rush;
        int step = row.Rush.Step;
        int groups = used ? row.Rush.Groups : 0;
        var path = new RushPath(row.Rush.Before, afterNormal?.PlayerTeam.Rush ?? end,
            used ? row.Rush.SkillStart : end, step, groups, end, used ? row.Rush.Blocked : 0);
        var skill = used ? (selected == 1 ? row.View.Ex1 : selected == 2 ? row.View.Ex2 : null) : null;
        string[] events = ObservedEvents(now, path, skill?.Skill);
        FinishRaidAction(row, skill, now, events);
        raidPackets = null;
        firstObservedSister = null;
        done.Add(row with { Actual = actual, RecordedDamage = ambiguous ? null : Recorded(before, now),
            Estimate = null, Settled = true, NormalDone = true, Rush = path,
            Slot = used ? selected : 0, RushObserved = end, Events = events, Issue = actual.HasValue ? "" : "未取得独立结算" });
        before = now;
        active = null;
        afterNormal = null;
        lastBeforeEx = null;
        beforeExPredicted = false;
        deferredOpen = false;
        joinedAfterNormal = false;
        joinedMidEx = false;
        selected = 0;
        slotsAtSelection = null;
        observedGap |= ambiguous;
        ambiguous = false;
        used = false;
    }

    internal bool ContainsParticipants(BattleSnapshot now) =>
        now.Enemies.Any(e => e.Lane == target && opening.Enemies.Any(t => t.Lane == target && t.Unit.Id == e.Unit.Id)) &&
        lanes.All(lane => now.Players.Any(p => p.Lane == lane &&
            opening.Players.Any(atStart => atStart.Lane == lane && atStart.Unit.Id == p.Unit.Id)));

    internal BattleSnapshot Advance(BattleSnapshot now, BattleSnapshot prior, OverlaySelection? selection = null, ComputedBattleView? live = null)
    {
        var attackers = now.ManagedAttack?.Attackers;
        int? current = attackers?.FirstOrDefault()?.Lane;
        if (active != null && current != active.Lane && (attackers != null || now.Scene is 18 or 19))
        {
            // A debit arriving on removal belongs to the old head only with its exclusive unit credit.
            bool crossed = NewHit(prior, now);
            bool belongs = crossed && BattleSettlement.UnitDamage(prior, now, active.Lane) > 0 &&
                !prior.Players.Any(p => p.Lane != active.Lane && BattleSettlement.UnitDamage(prior, now, p.Lane) > 0);
            if (belongs)
            {
                var outgoing = now.Players.First(p => p.Lane == active.Lane);
                int cast = ChangedSlot(active.Actor, outgoing);
                if (cast > 0 && !used)
                {
                    used = true;
                    selected = cast;
                    beforeExPredicted = false;
                }
                if (used && afterNormal != null && opening.Stage is { IsSoloRaid: true })
                    raidPackets ??= Appended(afterNormal, now);
            }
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
        // The producer may cross several actors between two frames. Only trust
        // a suffix of this group's order. Never assign missing debits to a survivor.
        if (current is int head && done.Count < lanes.Length && head != lanes[done.Count] &&
            attackers is { Length: > 0 } && now.Scene is 10 or 11)
        {
            int next = lanes.Length - attackers.Length;
            if (next > done.Count && attackers.Select(a => a?.Lane).SequenceEqual(lanes.Skip(next).Select(i => (int?)i)))
            {
                RecordSkippedMembers(now, next);
                observedGap = true;
                before = now;
            }
        }
        if (done.Count < lanes.Length && current == lanes[done.Count] && now.Scene is 10 or 11)
            now = UpdateActive(now, selection, live);
        if (done.Count == lanes.Length && lanes.Length > 1 && finisher is null && !ambiguous &&
            (NewHit(before, now) || now.PlayerTeam.Rush > before.PlayerTeam.Rush))
        {
            finisher = Damage(before, now);
            recordedFinisher = Recorded(before, now);
            finisherEvents = ObservedEvents(now, null);
            if (opening.Stage is { IsSoloRaid: true })
            {
                if (ReachedFloor(now))
                    RaidLock = $"CT{Key.Turn} · 合击 · HP {before.EnemyTeam.Hp:N0}→{now.EnemyTeam.Hp:N0}（扣血 {finisher:N0}）";
                if (now.EnemyTeam.WeakGauge is { IsBroken: true } && BattleSettlement.WeakDebit(before, now) > 0)
                    RaidBreak = $"CT{Key.Turn} · 合击 BREAK · Weak {before.EnemyTeam.WeakGauge!.Value:N0}→0 · HP {now.EnemyTeam.Hp:N0}";
            }
            var leader = now.Players.First(p => p.Lane == lanes[0]);
            if (leader.Unit.SpecificGauge?.Increase?.Any(rule => rule.Type == 39) == true &&
                leader.Awakening is { } gauge && before.Players.First(p => p.Lane == leader.Lane).Awakening is { } start &&
                gauge.Gauge != start.Gauge)
                finisherEvents = finisherEvents.Append($"领队固有量表 {start.Gauge}→{gauge.Gauge}").ToArray();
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
        return now;
    }

    internal ComputedBattleView Render(ComputedBattleView live, OverlaySelection selection, BattleSnapshot now)
    {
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
        if (!selection.FollowGame && selection.Plan?.Key != Key) return view with { Group = group };
        var chosen = group.Selected;
        return view with
        {
            ActorIndex = Array.FindIndex(now.Players.ToArray(), a => a.Lane == chosen.Lane),
            TargetIndex = Array.FindIndex(now.Enemies.ToArray(), a => a.Lane == target),
            Forecast = chosen.View.Forecast, Group = group,
            Panel = chosen.View.Panel, PanelIssue = chosen.View.PanelIssue,
            Effects = chosen.View.Effects, TargetEffects = chosen.View.TargetEffects, FieldDetails = chosen.View.FieldDetails,
            Round = live.Round! with
            {
                Stage = finisher.HasValue ? "合击完成" :
                    active == null ? done.Count < lanes.Length ? "等待下一位" : lanes.Length > 1 ? "等待合击" : "行动完成" :
                    used ? $"EX{selected} 结算" : afterNormal != null ? "普攻已结算" : "行动中",
                Origin = joinedMidEx ? BattlePredictionOrigin.None :
                    afterNormal != null ? BattlePredictionOrigin.BeforeEx : BattlePredictionOrigin.Command
            }
        };
    }
}
