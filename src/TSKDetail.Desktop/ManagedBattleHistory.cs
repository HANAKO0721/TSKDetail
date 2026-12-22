using System.IO;
using TSKDetail.Core;

namespace TSKDetail.Desktop;

internal sealed class ManagedBattleHistory
{
    private const int Capacity = 120;
    private readonly Queue<Observation> pending = new(Capacity);
    private readonly string? samplesPath;
    private Observation? latest;
    private BattleSnapshot? latestBattle;
    private bool omittedByCapacity;

    internal ManagedBattleHistory(string? samplesPath = null) => this.samplesPath = samplesPath;

    internal void Observe(BattleSnapshot battle)
    {
        if (battle.ManagedCaptureSchema != LiveBattleFrame.CurrentSchemaVersion || battle.CapturedAt == default
            || string.IsNullOrWhiteSpace(battle.ClientVersion) || battle.BattleInstance <= 0
            || battle.Players.Count == 0 || battle.Enemies.Count == 0)
            return;

        if (latest is { } previous)
        {
            if (!SameBattle(previous, battle))
                Clear(previous.ClientVersion == battle.ClientVersion ? "BattleInstanceChanged" : "ClientVersionChanged");
            else if (previous.CapturedAt == battle.CapturedAt)
                return;
        }

        if (pending.Count == Capacity)
        {
            pending.Dequeue();
            omittedByCapacity = true;
        }
        latest = new Observation(battle.CapturedAt, battle.ClientVersion, battle.ManagedReaderVersion, battle.BattleInstance,
            battle.BattleMode, battle.Wave, battle.Turn, battle.Scene, battle.Frame, SnapshotTeam(battle.PlayerTeam),
            SnapshotTeam(battle.EnemyTeam), battle.Players.Select(SnapshotActor).ToArray(),
            battle.Enemies.Select(SnapshotActor).ToArray(), battle.Sisters
            .Select(sister => new Sister(sister.Unit.Id, sister.Gauge, sister.MaxGauge, sister.SkillUses)).ToArray());
        latestBattle = battle;
        pending.Enqueue(latest);
    }

    internal void Clear(string reason, string? issue = null)
    {
        if (samplesPath is not null && latestBattle is { } observed
            && Version.TryParse(observed.ClientVersion, out Version? release) && release.Build >= 0)
        {
            string directory = Path.Combine(samplesPath, "managed", observed.ClientVersion);
            string? writeIssue = BattleSampleStore.SaveLastObservation(directory, new
            {
                Kind = "ManagedBattleLastObservation", HistorySchema = 1, Source = "GameReaderConnection",
                observed.ClientVersion, observed.ManagedReaderVersion, observed.ManagedCaptureSchema, observed.CapturedAt,
                Reason = reason, Issue = issue, ObservationLimit = Capacity,
                Scope = "最近收到的同场战斗观察。相邻记录可能有间隔。",
                TruncatedByCapacity = omittedByCapacity, LastObservation = observed, Observations = pending
            });
            if (writeIssue is not null)
                Diagnostics.Write("managed-last-observation-write-failed", writeIssue);
        }
        pending.Clear();
        latest = null;
        latestBattle = null;
        omittedByCapacity = false;
    }

    private static bool SameBattle(Observation observed, BattleSnapshot battle) =>
        observed.BattleInstance == battle.BattleInstance && observed.ClientVersion == battle.ClientVersion;

    private static Team SnapshotTeam(TeamSnapshot team) =>
        new(team.Hp, team.MaxHp, team.OverHealValue, team.Ex, team.EffectiveEx, team.Rush, team.Stun, team.MaxStun, team.IsStunned, team.ActionCount);

    private static Actor SnapshotActor(ActorSnapshot actor) =>
        new(actor.Lane, actor.Unit.Id, actor.RemainingNotes, actor.NoteStatus, actor.AttributeState?.AdditionalAttribute,
            actor.IsStunned, actor.StunWt, actor.SkillUseCounts.ToArray(),
            actor.Awakening is { } gauge ? new Gauge(gauge.Gauge, gauge.MaxGauge, gauge.IsAwakened, gauge.Uses) : null,
            actor.ActiveEffects.Where(effect => effect.Type is 363 or 393 || (effect.Time >= 0 && effect.TimeMaximum is > 0 and < 9999))
                .Select(effect => new ActiveEffect(effect.SourceUnitId, effect.SourceLane, effect.Type, effect.Values.ToArray(),
                    effect.SkillEffectValue, effect.TimeType, effect.Time, effect.TimeMaximum, effect.Suppressed, effect.IsUsed))
                .ToArray());

    private sealed record Observation(DateTimeOffset CapturedAt, string ClientVersion, string? ManagedReaderVersion, long BattleInstance,
        int BattleMode, int Wave, int Turn, int Scene, int Frame, Team PlayerTeam, Team EnemyTeam, Actor[] Players, Actor[] Enemies, Sister[] Sisters)
    {
        public string Kind => "BattleObservation";
    }

    private sealed record Team(long Hp, long MaxHp, long OverHealValue, int Ex, int EffectiveEx, int Rush,
        int Stun, int MaxStun, bool IsStunned, int ActionCount);
    private sealed record Actor(int Lane, int UnitId, int RemainingNotes, int NoteStatus, int? AdditionalAttribute, bool IsStunned, int StunWt,
        int[] SkillUseCounts, Gauge? SpecificGauge, ActiveEffect[] ActiveEffects);
    private sealed record Gauge(int GaugeValue, int MaxGauge, bool IsAwakened, int Uses);
    private sealed record ActiveEffect(int? SourceUnitId, int? SourceLane, int Type, int[] Values,
        int SkillEffectValue, int TimeType, int Time, int TimeMaximum, bool Suppressed, bool IsUsed);
    private sealed record Sister(int UnitId, int Gauge, int MaxGauge, int SkillUses);
}
