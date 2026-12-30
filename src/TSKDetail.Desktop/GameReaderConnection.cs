using System.Collections.Concurrent;
using System.IO;
using System.IO.Pipes;
using System.Text;
using System.Text.Json;
using TSKDetail.Core;

namespace TSKDetail.Desktop;

internal sealed record ManagedBattleSampleStatus(string ClientVersion, BattleSampleStatus Status);

internal sealed class GameReaderConnection
{
    private readonly int processId;
    private readonly string? installedVersion;
    private readonly string? samplesPath;
    private BattleSampleStore? samples;
    private string? sampleVersion;
    private string? traceIssue;
    private long? sampleBattle;
    private DateTimeOffset? lastSampleAt;
    private ManagedBattleSampleStatus? sampleStatus;
    internal ManagedBattleSampleStatus? SampleStatus => Volatile.Read(ref sampleStatus);
    private TimelineFrame? timeline;
    private TimelineFrame? portraits;
    internal TimelineFrame? TakePortraits() => Interlocked.Exchange(ref portraits, null);
    internal TimelineFrame? Timeline => Volatile.Read(ref timeline);
    private LiveBattleFrame? latest;
    internal LiveBattleFrame? Latest => Volatile.Read(ref latest);
    private readonly ManagedBattleHistory? history;
    private readonly ConcurrentQueue<LiveBattleFrame?> pending = new();
    private readonly BattleViewSession session = new();
    private LiveBattleFrame? current;
    private ComputedBattleView? view;

    // Only rendering is coalesced. Intermediate queued frames advance lightweight session state,
    // while full forecast computation runs only on the latest frame using the freshest selection.
    internal (LiveBattleFrame? Frame, ComputedBattleView? View) ReadView(OverlaySelection selection) =>
        ReadView(() => selection);

    internal (LiveBattleFrame? Frame, ComputedBattleView? View) ReadView(Func<OverlaySelection> getSelection)
    {
        LiveBattleFrame? buffered = null;
        bool hasNew = false;
        // A burst ends at the reader's current watermark. New packets belong to
        // the next draw, otherwise incoming frames can keep input waiting forever.
        int available = pending.Count;
        while (available-- > 0 && pending.TryDequeue(out var frame))
        {
            if (hasNew)
            {
                if (buffered?.Battle is { } intermediate)
                    session.AdvanceOnly(intermediate);
                else
                    session.Clear();
            }
            buffered = frame;
            hasNew = true;
        }
        if (hasNew)
        {
            current = buffered;
            if (buffered?.Battle is { } battle)
                view = session.Observe(battle, getSelection());
            else
            {
                session.Clear();
                view = null;
            }
        }
        var selection = getSelection();
        if (view is not null && view.SelectionRevision != selection.Revision)
            view = session.Observe(view.Snapshot, selection);
        return (current, view);
    }

    private void Publish(LiveBattleFrame? frame, bool clearPortraits = true)
    {
        if (frame?.Battle is null)
        {
            Volatile.Write(ref timeline, null);
            if (clearPortraits) Volatile.Write(ref portraits, null);
        }
        pending.Enqueue(frame);
        Volatile.Write(ref latest, frame);
    }

    internal GameReaderConnection(int processId, string? installedVersion, string? samplesPath = null)
    {
        this.processId = processId;
        this.installedVersion = installedVersion;
        this.samplesPath = samplesPath;
        history = samplesPath is null ? null : new ManagedBattleHistory(samplesPath);
    }

    internal async Task ListenAsync(CancellationToken stop)
    {
        while (!stop.IsCancellationRequested)
        {
            using var pipe = new NamedPipeClientStream(".", LiveBattleFrame.PipeName(processId), PipeDirection.In, PipeOptions.Asynchronous);
            string closeReason = "Disconnected";
            string? closeIssue = null;
            FileStream? currentTarget = null;
            try
            {
                await pipe.ConnectAsync(700, stop).ConfigureAwait(false);
                Diagnostics.Write("game-reader-connected", $"pid={processId};version={installedVersion ?? "unknown"}");
                using var reader = new StreamReader(pipe, Encoding.UTF8);
                using var trace = samplesPath is null ? null : new ManagedBattleTrace(samplesPath);
                while (await reader.ReadLineAsync(stop).ConfigureAwait(false) is { } line)
                {
                    var frame = JsonSerializer.Deserialize<LiveBattleFrame>(line);
                    if (frame is null) continue;
                    string? rejection = frame.Validate(processId, installedVersion);
                    if (frame.Timeline is { } positions)
                    {
                        if (rejection is not null || frame.Issue is not null)
                            Diagnostics.Write("timeline", rejection ?? frame.Issue!);
                        if (rejection is null && positions.Portraits != null) Volatile.Write(ref portraits, positions);
                        Volatile.Write(ref timeline, rejection is null ? positions : null);
                        continue;
                    }
                    if (frame.Interrupted) Publish(null, clearPortraits: false);
                    currentTarget?.Dispose();
                    currentTarget = null;
                    trace?.Observe(frame, rejection);
                    traceIssue = trace?.Issue;
                    if (rejection is string issue)
                    {
                        frame.Battle = null;
                        frame.Issue = issue;
                    }
                    else if (frame.Battle is { } battle)
                    {
                        battle.ManagedCaptureSchema = frame.SchemaVersion;
                        if (string.IsNullOrEmpty(frame.Issue))
                        {
                            if (samplesPath is not null && battle is { Scene: 9, AttackTeam: 0, Command.Type: 2 })
                                currentTarget = OpenLiveTarget(samplesPath, battle);
                            history?.Observe(battle);
                            ObserveSamples(battle);
                        }
                    }
                    if (frame.Battle == null && !string.IsNullOrEmpty(frame.Issue)) history?.Clear("UnavailableFrame", frame.Issue);
                    else if (frame.Battle is null) history?.Clear("NoBattleFrame");
                    if (frame.Battle is null && string.IsNullOrEmpty(frame.Issue)) LeaveSampleBattle();
                    Publish(frame, clearPortraits: frame.Battle is null && string.IsNullOrEmpty(frame.Issue));
                }
            }
            catch (TimeoutException) { }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException)
            {
                closeIssue = error.GetType().Name;
                Diagnostics.Write("game-reader-disconnected", $"{closeIssue}: {error.Message}");
            }
            catch (OperationCanceledException) when (stop.IsCancellationRequested)
            {
                closeReason = "ReaderStopped";
                return;
            }
            finally
            {
                currentTarget?.Dispose();
                history?.Clear(closeReason, closeIssue);
                samples?.FlushAction();
                PublishSampleStatus();
                Publish(null);
            }

            await Task.Delay(400, stop).ConfigureAwait(false);
        }
    }

    // The timed selector needs the process ID validated by this connection. Keep it
    // only for the lifetime of this command. Durable battle archives still omit it.
    private static FileStream? OpenLiveTarget(string directory, BattleSnapshot battle)
    {
        FileStream? stream = null;
        try
        {
            Directory.CreateDirectory(directory);
            stream = new FileStream(Path.Combine(directory, "current-target.json"), FileMode.CreateNew,
                FileAccess.Write, FileShare.Read | FileShare.Delete, 4096, FileOptions.DeleteOnClose);
            JsonSerializer.Serialize(stream, battle, BattleSampleStore.LiveTargetJson);
            stream.Flush();
            return stream;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            stream?.Dispose();
            Diagnostics.Write("game-reader-target-write-failed", $"captured={battle.CapturedAt:O};error={error.HResult:X8}");
            return null;
        }
    }

    private void ObserveSamples(BattleSnapshot battle)
    {
        if (samplesPath is null || !Version.TryParse(battle.ClientVersion, out Version? release) || release.Build < 0
            || battle.BattleInstance <= 0 || battle.Wave <= 0 || battle.BattleMode is < 1 or > 7
            || battle.Scene is 0 or 1 or 2 or 20 or 21 or 26 or 27 or 28 or 31
            || battle.FieldEffects is null || battle.PlayerTeam.WeakHpState is null || battle.EnemyTeam.WeakHpState is null
            || battle.Players.Any(actor => actor.Unit.Id <= 0 || actor.Unit.Skills.Count == 0)
            || battle.Sisters.Any(sister => sister.Unit.Id <= 0 || sister.Unit.SisterActiveSkills.Count == 0))
            return;

        if (sampleVersion != battle.ClientVersion)
        {
            LeaveSampleBattle();
            sampleVersion = battle.ClientVersion;
            samples = new BattleSampleStore(Path.Combine(samplesPath, "managed", sampleVersion));
        }
        else if (sampleBattle != battle.BattleInstance)
            LeaveSampleBattle();

        if (lastSampleAt == battle.CapturedAt)
            return;
        sampleBattle = battle.BattleInstance;
        lastSampleAt = battle.CapturedAt;
        samples!.Observe(battle);
        PublishSampleStatus();
    }

    private void LeaveSampleBattle()
    {
        if (sampleBattle is null)
            return;
        samples?.LeaveBattle();
        sampleBattle = null;
        lastSampleAt = null;
        PublishSampleStatus();
    }

    private void PublishSampleStatus()
    {
        if (samples is not { } store || sampleVersion is not { } version)
            return;
        BattleSampleStatus status = store.Status;
        if (traceIssue is not null)
            status = status with { Issue = status.Issue is null ? traceIssue : $"{status.Issue} · {traceIssue}" };
        if (SampleStatus is not { } previous || previous.ClientVersion != version || previous.Status != status)
            Volatile.Write(ref sampleStatus, new ManagedBattleSampleStatus(version, status));
    }
}

