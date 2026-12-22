using TSKDetail.Core;

namespace TSKDetail.Desktop;

public sealed record OverlaySelection(int? ActorLane, int? TargetLane, bool FollowGame, long Revision)
{
    internal bool Preview { get; init; }
    internal UnisonPlan? Plan { get; init; }
}
internal sealed record BattleForecast(
    ActorSnapshot Actor, ActorSnapshot? Target, BattleSnapshot Input,
    NormalDamageView? Normal, string NormalIssue,
    ClientActionPrediction? Ex1, string Ex1Issue,
    ClientActionPrediction? Ex2, string Ex2Issue);

public sealed record ComputedBattleView
{
    public BattleSnapshot Snapshot { get; init; } = new();
    internal bool IsDamageChallenge => Snapshot.BattleMode is 6 or 7;
    internal bool IsDefeatAttack => Snapshot.BattleMode == 5;
    public long SelectionRevision { get; init; }
    public int ActorIndex { get; init; }
    public int TargetIndex { get; init; }
    internal PanelValues? Panel { get; init; }
    public string PanelIssue { get; init; } = "";
    internal BattleForecast? Forecast { get; init; }
    internal UnisonDisplay? Group { get; init; }
    internal BattleRoundDisplay? Round { get; init; }
    internal NormalDamageView? Normal => Forecast?.Normal;
    public string NormalIssue => Forecast?.NormalIssue ?? "没有可用角色";
    public ClientActionPrediction? Ex1 => Forecast?.Ex1;
    public ClientActionPrediction? Ex2 => Forecast?.Ex2;
    public string Ex1Issue => Forecast?.Ex1Issue ?? "";
    public string Ex2Issue => Forecast?.Ex2Issue ?? "";
    internal EffectDisplayRow[] Effects { get; init; } = Array.Empty<EffectDisplayRow>();
    internal EffectDisplayRow[] TargetEffects { get; init; } = Array.Empty<EffectDisplayRow>();
    internal string[] FieldDetails { get; init; } = Array.Empty<string>();

    public static ComputedBattleView Compute(BattleSnapshot snapshot, OverlaySelection selection) =>
        Compute(snapshot, selection, null);

    internal static ComputedBattleView Compute(BattleSnapshot snapshot, OverlaySelection selection,
        IReadOnlyDictionary<ulong, ObservedExEffectSource>? observedExSources)
    {
        int actorIndex = ResolveActor(snapshot, selection);
        int targetIndex = ResolveTarget(snapshot, selection);
        if (actorIndex < 0)
            return new ComputedBattleView
            {
                Snapshot = snapshot, SelectionRevision = selection.Revision, ActorIndex = -1, TargetIndex = targetIndex
            };
        ActorSnapshot actor = snapshot.Players[actorIndex];
        PanelValues? panel = BattlePresentation.Panel(snapshot, actor, out string panelIssue);
        NormalDamageView? normal = null;
        ClientActionPrediction? ex1 = null, ex2 = null;
        string normalIssue = "", ex1Issue = "", ex2Issue = "";
        ActorSnapshot? target = snapshot.Enemies.ElementAtOrDefault(targetIndex);
        if (snapshot.Scene != 9 || snapshot.AttackTeam != 0) normalIssue = "等待玩家下一次行动";
        else if (target is null) normalIssue = "没有有效预测目标";
        else if (HasRetired(actor) || HasRetired(target)) normalIssue = "所选角色或目标已退场";
        else if (snapshot.Command.ArrivalLanes is null) normalIssue = "当前行动候选尚未取得";
        else if (!snapshot.Command.ArrivalLanes.Contains(actor.Lane)) normalIssue = "所选角色尚未到达行动点";
        else
        {
            if (panel is null) normalIssue = panelIssue;
            else normal = BattlePresentation.Normal(snapshot, actor, target, panel, out normalIssue);
            ex1 = ClientActionPrediction.PredictEx(snapshot, actor, target, 1, EffectCatalog.Names, out ex1Issue);
            ex2 = ClientActionPrediction.PredictEx(snapshot, actor, target, 2, EffectCatalog.Names, out ex2Issue);
        }
        return new ComputedBattleView
        {
            Snapshot = snapshot, SelectionRevision = selection.Revision, ActorIndex = actorIndex, TargetIndex = targetIndex,
            Panel = panel, PanelIssue = panelIssue,
            Forecast = new BattleForecast(actor, target, snapshot,
                normal, normalIssue, ex1, ex1Issue, ex2, ex2Issue),
            Effects = EffectFormatting.BuildRows(snapshot, actor, observedExSources),
            TargetEffects = target is null ? Array.Empty<EffectDisplayRow>() :
                EffectFormatting.BuildRows(snapshot, target, observedExSources),
            FieldDetails = EffectFormatting.BuildFieldDetails(snapshot, actor)
        };
    }

    private static int ResolveActor(BattleSnapshot snapshot, OverlaySelection selection)
    {
        int? lane = selection.FollowGame ? snapshot.Command.LeaderLane : selection.ActorLane;
        int selected = FindLane(snapshot.Players, lane, selection.FollowGame);
        if (selected >= 0) return selected;

        if (selection.FollowGame && snapshot.Command.ArrivalLanes is { } arrivals)
        {
            foreach (int arrival in arrivals)
            {
                int match = FindLane(snapshot.Players, arrival, true);
                if (match >= 0) return match;
            }
        }
        return FirstLiving(snapshot.Players);
    }

    internal static int ResolveTarget(BattleSnapshot snapshot, OverlaySelection selection)
    {
        int? lane = selection.FollowGame ? snapshot.Command.TargetLane : selection.TargetLane;
        int selected = FindLane(snapshot.Enemies, lane, selection.FollowGame);
        if (selected >= 0) return selected;
        for (int i = 0; i < snapshot.Enemies.Count; i++)
        {
            var candidate = snapshot.Enemies[i];
            if (!HasRetired(candidate) && !candidate.ActiveEffects.Any(e => e.Type == 331)) return i;
        }
        return FirstLiving(snapshot.Enemies);
    }

    private static int FindLane(IReadOnlyList<ActorSnapshot> actors, int? lane, bool livingOnly)
    {
        if (!lane.HasValue) return -1;
        for (int index = 0; index < actors.Count; index++)
            if (actors[index].Lane == lane.Value && (!livingOnly || !HasRetired(actors[index])))
                return index;
        return -1;
    }

    private static int FirstLiving(IReadOnlyList<ActorSnapshot> actors)
    {
        for (int index = 0; index < actors.Count; index++)
            if (!HasRetired(actors[index])) return index;
        return actors.Count > 0 ? 0 : -1;
    }

    private static bool HasRetired(ActorSnapshot actor) => actor.IsDead || actor.IsDefeated;
}
