using TSKDetail.Core;

namespace TSKDetail.Desktop;

internal enum BattlePredictionOrigin { None, Command, LockedNormal, BeforeEx }

internal sealed record BattleActionRecord(
    long NormalSequence, int Order, ActorSnapshot Actor, ActorSnapshot? Target, long NativeNormal, bool? Critical,
    BattleForecast? LockedForecast, int? ExSlot = null, bool ExBindingObserved = false, BattleForecast? BeforeExForecast = null);

internal sealed record BattleRoundLog(int Wave, int Turn, IReadOnlyList<BattleActionRecord> Actions);

internal sealed record BattleRoundDisplay(
    int Wave, int Turn, string Stage, bool IsSettling, BattlePredictionOrigin Origin, BattleActionRecord? SelectedAction,
    IReadOnlyList<BattleActionRecord> Actions, BattleRoundLog? PreviousRound, BattleForecast? CommandComparison = null)
{
    internal BattleSettlement? Settlement { get; init; }
    internal string Rumble { get; init; } = "";
    internal string WaveResult { get; init; } = "";
}

internal sealed class BattleViewSession
{
    private ManagedTurn? managed;
    private long battleInstance;
    private int roundWave;
    private int roundTurn;
    private bool inDecision;
    private long seenNormal;
    private long firstExSequence;
    private ComputedBattleView? decision;
    private (int Leader, int Target)? committedCommand;
    private BattleSnapshot? previousFrame;
    private BattleSettlement? settlement;
    private string rumble = "";
    private string waveResult = "";
    private readonly List<BattleActionRecord> actions = new();
    private readonly ActionEffectOrigins effectOrigins = new();
    private BattleRoundLog? previousRound;

    internal ComputedBattleView Observe(BattleSnapshot snapshot, OverlaySelection selection)
    {
        if (snapshot.BattleInstance != battleInstance)
        {
            Clear();
            battleInstance = snapshot.BattleInstance;
            if (snapshot.Stage is { IsSoloRaid: true } stageInfo)
                waveResult = BattleSettlement.StageSummary(stageInfo, null);
        }

        if (snapshot.FinalScore is { } final && snapshot.Stage is { } stageInfoAtEnd)
        {
            var end = ComputedBattleView.Compute(snapshot, selection, effectOrigins.Sources);
            string summary = BattleSettlement.StageSummary(stageInfoAtEnd, final);
            return end with
            {
                Forecast = end.Forecast is null ? null : end.Forecast with { NormalIssue = $"总伤害 {final.TotalDamage:N0}", Ex1Issue = "战斗结束", Ex2Issue = "战斗结束" },
                Round = new BattleRoundDisplay(snapshot.Wave, snapshot.Turn, "战斗结束", true, BattlePredictionOrigin.None,
                    null, actions.ToArray(), previousRound) { WaveResult = summary }
            };
        }

        if (snapshot.Action == null && (snapshot.ManagedCaptureSchema != null || snapshot.ManagedAttack != null))
        {
            if (snapshot.Wave != roundWave || snapshot.Turn != roundTurn)
                StartRound(snapshot);
            if (previousFrame?.Wave != snapshot.Wave) settlement = null;
            if (snapshot.Scene is 12 or 13 && rumble.Length == 0 &&
                !(snapshot.Scene == 13 && previousFrame?.Scene == 13 && previousFrame.Turn == snapshot.Turn))
                rumble = BattleSettlement.RumbleForecast(snapshot);
            var change = BattleSettlement.Observe(previousFrame, snapshot);
            if (change != null)
            {
                if (change is { Kind: "RUMBLE", Outcome.Length: 0 } && settlement is { Kind: "RUMBLE" } lastRumble
                    && lastRumble.Turn == change.Turn && lastRumble.Wave == change.Wave)
                    change = change with { Outcome = lastRumble.Outcome };
                settlement = change;
            }
            if (snapshot.Results is { Waves.Length: > 0 } results && results.Waves.Length > (previousFrame?.Results?.Waves.Length ?? 0))
            {
                var wave = results.Waves[^1];
                waveResult = $"第 {results.Waves.Length} 波结束 · CT {wave.Turn} · 记录伤害 {wave.TotalDamage:N0}";
            }
        }

        if (IsPlayerDecision(snapshot))
        {
            if (!inDecision || snapshot.Wave != roundWave || snapshot.Turn != roundTurn)
                StartRound(snapshot);
            inDecision = true;
            seenNormal = snapshot.Action?.NormalSequence ?? 0;
            firstExSequence = snapshot.Action?.ExSequence ?? 0;
            previousFrame = snapshot;
            effectOrigins.Observe(snapshot, null);
            decision = ComputedBattleView.Compute(snapshot, selection, effectOrigins.Sources);
            return UnisonPlanner.AtCommand(decision, selection) with
            {
                Round = Display("等待行动", false, BattlePredictionOrigin.Command, null)
            };
        }

        inDecision = false;
        BattleSnapshot previous = previousFrame ?? snapshot;
        ActionExecutionSnapshot? native = IsActorAction(snapshot) ? snapshot.Action : null;
        if (decision is null && actions.Count == 0)
        {
            roundWave = snapshot.Wave;
            roundTurn = snapshot.Turn;
        }
        else if (snapshot.Wave != roundWave || snapshot.Turn != roundTurn)
        {
            // AUTO skips the manual waiting scene. Only a new player callback starts this group.
            if (native is { CurrentActorLane: int lane, NormalIsPlayer: true, NormalRawDamage: not null } &&
                native.NormalActorLane == lane && native.NormalSequence != seenNormal)
            {
                StartRound(snapshot);
                firstExSequence = previousFrame?.Action?.ExSequence ?? 0;
            }
            else
            {
                native = null;
            }
        }
        if (native is not null)
            ObserveNative(snapshot, native);
        effectOrigins.Observe(snapshot, native);
        previousFrame = snapshot;

        // The managed reader can first see the final enemy selection during the action.
        // Take only the lanes from that observation. Stats and shields belong to the decision.
        if (decision is not null)
        {
            BattleSnapshot before = decision.Snapshot;
            if (committedCommand is null && snapshot.ManagedCaptureSchema == LiveBattleFrame.CurrentSchemaVersion
                && snapshot.Action is null && IsActorAction(snapshot) && snapshot.Wave == before.Wave && snapshot.Turn == before.Turn
                && snapshot.Command is { LeaderLane: int leader, TargetLane: int target }
                && before.Command.ArrivalLanes?.Contains(leader) == true && before.Enemies.Any(enemy => enemy.Lane == target))
                committedCommand = (leader, target);

            OverlaySelection query = selection.FollowGame && committedCommand is { } actual
                ? new OverlaySelection(actual.Leader, actual.Target, false, selection.Revision) : selection;
            if (decision.SelectionRevision != query.Revision || selection.FollowGame && committedCommand is { } chosen
                && (decision.Forecast?.Actor.Lane != chosen.Leader || decision.Forecast?.Target?.Lane != chosen.Target))
                decision = ComputedBattleView.Compute(before, query, effectOrigins.Sources);
        }

        BattleActionRecord? last = actions.LastOrDefault();
        int? actorLane = selection.FollowGame
            ? native?.CurrentActorLane ?? last?.Actor.Lane ?? decision?.Forecast?.Actor.Lane : selection.ActorLane;
        int? targetLane = selection.FollowGame
            ? native?.TargetLane ?? last?.BeforeExForecast?.Target?.Lane ?? last?.Target?.Lane ?? decision?.Forecast?.Target?.Lane
            : selection.TargetLane;
        var currentSelection = selection.FollowGame && (actorLane.HasValue || targetLane.HasValue)
            ? selection with { ActorLane = actorLane, TargetLane = targetLane, FollowGame = false } : selection;
        ComputedBattleView live = ComputedBattleView.Compute(snapshot, currentSelection, effectOrigins.Sources);
        actorLane ??= snapshot.Players.ElementAtOrDefault(live.ActorIndex)?.Lane;
        targetLane ??= snapshot.Enemies.ElementAtOrDefault(live.TargetIndex)?.Lane;
        BattleActionRecord? observed = actions.LastOrDefault(action => action.Actor.Lane == actorLane &&
            (selection.FollowGame || action.Target?.Lane == targetLane || action.BeforeExForecast?.Target?.Lane == targetLane));

        BattleForecast? command = ForSelection(decision?.Forecast, actorLane, targetLane);
        if (observed is { Order: > 1 } || (selection.FollowGame && native is { CurrentActorLane: not null } && ActorOrder(native) > 1))
            command = null;
        BattleForecast? beforeEx = ForSelection(observed?.BeforeExForecast, actorLane, targetLane);
        BattleForecast? locked = ForSelection(observed?.LockedForecast, actorLane, targetLane);
        BattlePredictionOrigin origin = beforeEx is not null ? BattlePredictionOrigin.BeforeEx :
            locked is not null ? BattlePredictionOrigin.LockedNormal :
            command is not null ? BattlePredictionOrigin.Command : BattlePredictionOrigin.None;
        BattleForecast? forecast = beforeEx ?? locked ?? command;
        if (forecast is null && live.Forecast is { } unavailable)
        {
            string reason = decision is null ? "本轮指令帧未取得 · 等待原生行动同步" : "等待所选角色的原生行动";
            forecast = unavailable with
            {
                NormalIssue = reason, Ex1Issue = "未取得原生施放前状态", Ex2Issue = "未取得原生施放前状态"
            };
        }

        BattleForecast? beforeNormal = command?.Normal is not null ? command : locked;
        if (forecast is not null && beforeNormal?.Normal is { } normal)
            forecast = forecast with { Normal = normal, NormalIssue = beforeNormal.NormalIssue };
        if (forecast is not null && observed?.ExSlot is int slot)
            forecast = slot == 1
                ? forecast with { Ex2 = null, Ex2Issue = "本次未选 EX2" }
                : forecast with { Ex1 = null, Ex1Issue = "本次未选 EX1" };

        string stage = snapshot.AttackTeam != 0 && snapshot.Scene is 10 or 11
            ? "敌方行动" : Stage(snapshot.Scene, native, actions.Count);
        bool separate = snapshot.Action == null && snapshot.ManagedCaptureSchema != null &&
            (snapshot.Scene is 12 or 13 or 14 or 15 or 16 or >= 20 and <= 25 or 27 or >= 32 and <= 38 ||
             snapshot.Scene is 17 or 18 or 19 && (snapshot.AttackTeam != 0 || decision == null && managed == null) ||
             snapshot.Scene is 3 or 4 or 5 or 6 or 7 or 8 && decision == null && managed == null ||
             snapshot.AttackTeam != 0 && snapshot.Scene is 10 or 11);
        if (separate && live.Forecast is { } current)
        {
            string message = stage;
            if (snapshot.Scene is 12 or 13 && rumble.Length > 0) message = rumble;
            if (settlement is { } settled && settled.Turn == snapshot.Turn && settled.Wave == snapshot.Wave &&
                settled.IsResolved(snapshot.Scene)) message = settled.Describe();
            if (snapshot.Scene is >= 20 and <= 25 or 27 && waveResult.Length > 0) message = waveResult;
            forecast = current with { NormalIssue = message, Ex1Issue = stage, Ex2Issue = stage };
            origin = BattlePredictionOrigin.None;
        }
        live = live with
        {
            Forecast = forecast,
            Round = Display(stage, true, origin, observed, beforeEx is null ? null : command)
        };
        if (!separate && snapshot.ManagedAttack != null && snapshot.Action is null && snapshot.AttackTeam == 0)
        {
            if (managed?.Key != TurnKey.Of(snapshot)) managed = ManagedTurn.Begin(snapshot, decision?.Snapshot);
            if (managed is not null && snapshot.Enemies.Count > 0) return managed.Observe(live, selection, previous);
            // The targeting transition precedes population of the game's attacker list.
            // Keep the current command on screen until the actual order arrives.
            if (snapshot.Scene == 10 && decision != null && TurnKey.Of(decision.Snapshot) == TurnKey.Of(snapshot)
                && UnisonPlanner.AtCommand(decision, selection).Group is { } issued)
                return live with { Group = issued with { IsLive = true } };
        }
        return live;
    }

    private void StartRound(BattleSnapshot snapshot)
    {
        if (actions.Count != 0)
            previousRound = new BattleRoundLog(roundWave, roundTurn, actions.ToArray());
        actions.Clear();
        roundWave = snapshot.Wave;
        roundTurn = snapshot.Turn;
        decision = null;
        committedCommand = null;
        managed = null;
        rumble = "";
    }

    private void ObserveNative(BattleSnapshot snapshot, ActionExecutionSnapshot native)
    {
        if (native.CurrentActorLane is not int lane ||
            snapshot.Players.FirstOrDefault(actor => actor.Lane == lane) is not { } actor ||
            native.NormalActorLane != lane || !native.NormalIsPlayer || native.NormalRawDamage is not long damage)
            return;

        if (seenNormal != native.NormalSequence)
        {
            seenNormal = native.NormalSequence;
            ActorSnapshot? target = snapshot.Enemies.FirstOrDefault(enemy => enemy.Lane == native.NormalTargetLane);
            BattleForecast? locked = null;
            if (target is not null && BeforeLockedNormal(snapshot, native, damage) is { } before)
            {
                locked = PredictNative(snapshot, actor, target, ClientActionStart.NativeBeforeNormalSettlement, damage, null);
                if (before.Players.FirstOrDefault(note => note.Lane == actor.Lane && note.Unit.Id == actor.Unit.Id) is { } priorActor &&
                    before.Enemies.FirstOrDefault(note => note.Lane == target.Lane && note.Unit.Id == target.Unit.Id) is { } priorTarget)
                {
                    PanelValues? panel = BattlePresentation.Panel(before, priorActor, out _);
                    NormalDamageView? normal = BattlePresentation.Normal(before, priorActor, priorTarget, panel, out string issue);
                    locked = locked with { Normal = normal, NormalIssue = issue };
                }
            }
            actions.Add(new BattleActionRecord(native.NormalSequence, ActorOrder(native), actor, target, damage, native.NormalCritical, locked));
        }

        if (actions.Count == 0 || actions[^1].NormalSequence != native.NormalSequence ||
            native.SelectedExSlot is not (1 or 2))
            return;
        bool bound = native.ExCutinBound && native.ExActorLane == lane && native.ExSequence != firstExSequence;
        if (!native.ExSelected && !bound) return;

        BattleActionRecord action = actions[^1];
        int slot = action.ExSlot ?? native.SelectedExSlot.Value;
        if (bound && !action.ExBindingObserved)
        {
            ActorSnapshot? target = snapshot.Enemies.FirstOrDefault(enemy => enemy.Lane == native.TargetLane);
            bool beforeUse = native.ExSelected && CanUseBeforeEx(snapshot, native, actor, slot);
            if (beforeUse) effectOrigins.Begin(snapshot, native, actor, slot);
            BattleForecast? beforeEx = target is not null && beforeUse
                ? PredictNative(snapshot, actor, target, ClientActionStart.BeforeEx, null, slot)
                : null;
            actions[^1] = action with { ExSlot = slot, ExBindingObserved = true, BeforeExForecast = beforeEx };
        }
        else if (action.ExSlot is null)
        {
            actions[^1] = action with { ExSlot = slot };
        }
    }

    private int ActorOrder(ActionExecutionSnapshot native) =>
        native.AttackerCount >= native.RemainingActorLanes.Count && native.RemainingActorLanes.Count > 0
            ? native.AttackerCount - native.RemainingActorLanes.Count + 1
            : actions.Count + (actions.LastOrDefault()?.NormalSequence == native.NormalSequence ? 0 : 1);

    private BattleSnapshot? BeforeLockedNormal(BattleSnapshot snapshot, ActionExecutionSnapshot native, long damage) =>
        damage > 0 && !native.ExSelected && previousFrame is { AttackTeam: 0, Action: { } before } previous &&
        previous.Wave == snapshot.Wave && previous.Turn == snapshot.Turn &&
        native.NormalSequence == before.NormalSequence + 1 && SameSettlement(previous, before, snapshot, native)
            ? previous : null;

    private bool CanUseBeforeEx(BattleSnapshot snapshot, ActionExecutionSnapshot native, ActorSnapshot actor, int slot)
    {
        if (previousFrame is not { Scene: 10 or 11, AttackTeam: 0, Action: { } before } previous ||
            previous.Wave != snapshot.Wave || previous.Turn != snapshot.Turn ||
            before.NormalSequence != native.NormalSequence || before.CurrentActorLane != actor.Lane ||
            !before.ExSelected || before.SelectedExSlot != slot ||
            (before.ExCutinBound && before.ExSequence == native.ExSequence) ||
            !SameSettlement(previous, before, snapshot, native))
            return false;

        ActorSnapshot? earlier = previous.Players.FirstOrDefault(note => note.Lane == actor.Lane && note.Unit.Id == actor.Unit.Id);
        return earlier is not null && actor.SkillUseCounts.Count > 0 &&
            earlier.SkillUseCounts.SequenceEqual(actor.SkillUseCounts) &&
            earlier.SkillCooldowns.SequenceEqual(actor.SkillCooldowns);
    }

    private static bool SameSettlement(BattleSnapshot before, ActionExecutionSnapshot earlier,
        BattleSnapshot now, ActionExecutionSnapshot later) =>
        TeamSettlement(before.PlayerTeam) == TeamSettlement(now.PlayerTeam) &&
        TeamSettlement(before.EnemyTeam) == TeamSettlement(now.EnemyTeam) &&
        (earlier.EnemyDamageCount, earlier.EnemyDamageVersion, earlier.EnemyRecordedDamage) ==
        (later.EnemyDamageCount, later.EnemyDamageVersion, later.EnemyRecordedDamage);

    private static (long Hp, int Stun, int Ex, int SkillSubEx, int FieldSubEx, int Rush,
        bool IsStunned, int? BarrierType, long? BarrierValue, long? Weak, bool? WeakBlocked) TeamSettlement(TeamSnapshot team) =>
        (team.Hp, team.Stun, team.Ex, team.SkillSubEx, team.FieldSubEx, team.Rush,
            team.IsStunned, team.Barrier?.Type, team.Barrier?.Value, team.WeakGauge?.Value, team.WeakHpState?.DamageBlocked);

    private static BattleForecast PredictNative(BattleSnapshot snapshot, ActorSnapshot actor, ActorSnapshot target,
        ClientActionStart start, long? lockedDamage, int? slot)
    {
        string ex1Issue = "本次未选 EX1", ex2Issue = "本次未选 EX2";
        ClientActionPrediction? ex1 = slot is null or 1
            ? ClientActionPrediction.PredictEx(snapshot, actor, target, 1, EffectCatalog.Names, out ex1Issue, start, lockedDamage) : null;
        ClientActionPrediction? ex2 = slot is null or 2
            ? ClientActionPrediction.PredictEx(snapshot, actor, target, 2, EffectCatalog.Names, out ex2Issue, start, lockedDamage) : null;
        return new BattleForecast(actor, target, snapshot,
            null, "已观察原生普攻", ex1, ex1Issue, ex2, ex2Issue);
    }

    private BattleRoundDisplay Display(string stage, bool settling, BattlePredictionOrigin origin,
        BattleActionRecord? selected, BattleForecast? comparison = null) =>
        new(roundWave, roundTurn, stage, settling, origin, selected, actions.ToArray(), previousRound, comparison)
        { Settlement = settlement, Rumble = rumble, WaveResult = waveResult };

    internal void Clear()
    {
        battleInstance = 0;
        roundWave = roundTurn = 0;
        inDecision = false;
        seenNormal = firstExSequence = 0;
        decision = null;
        committedCommand = null;
        managed = null;
        previousFrame = null;
        settlement = null;
        waveResult = "";
        rumble = "";
        previousRound = null;
        actions.Clear();
        effectOrigins.Clear();
    }

    private static BattleForecast? ForSelection(BattleForecast? forecast, int? actorLane, int? targetLane) =>
        forecast is not null && forecast.Actor.Lane == actorLane && forecast.Target?.Lane == targetLane ? forecast : null;

    private static bool IsPlayerDecision(BattleSnapshot snapshot) =>
        snapshot.Scene == 9 && snapshot.AttackTeam == 0 && snapshot.Command.ArrivalLanes is { Count: > 0 };

    private static bool IsActorAction(BattleSnapshot snapshot) => snapshot.AttackTeam == 0 && snapshot.Scene is 10 or 11;

    private static string Stage(int scene, ActionExecutionSnapshot? native, int recordedActors) => scene switch
    {
        10 or 11 when native is { RemainingActorLanes.Count: 0 } && recordedActors > 0 => "组尾结算",
        10 or 11 => "行动结算",
        12 or 13 => "RUMBLE 对决",
        14 => "联击等待",
        15 or 16 => "蓄力",
        17 => "行动收尾",
        18 or 19 => "击退动画",
        20 or 21 => "波次切换",
        22 or 23 => "Boss 效果",
        24 or 25 or 27 => "时间结束",
        32 or 33 => "Boss 特殊技能预警",
        >= 34 and <= 37 => "Boss 特殊技能",
        38 => "魔雾",
        3 or 4 => "战斗准备",
        5 or 6 or 7 => "时间线移动",
        8 => "等待行动",
        _ => "等待下一次玩家指令"
    };
}
