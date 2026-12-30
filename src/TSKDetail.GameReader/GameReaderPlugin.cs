using BepInEx;
using BepInEx.Unity.IL2CPP;
using TSKDetail.Core;
using UnityEngine;

namespace TSKDetail.GameReader;

[BepInPlugin("TSKDetail.GameReader", "TSKDetail Game Reader", GameReaderPlugin.PluginVersion)]
public sealed class GameReaderPlugin : BasePlugin
{
    internal const string PluginVersion = "1.5.3";

    private GameReaderBehaviour? behaviour;

    public override void Load()
    {
        foreach (var change in BattleRuleCatalog.Changes)
            Log.LogWarning($"Battle enum {change.Group} {change.Number} {change.Previous} -> {change.Name}");
        behaviour = AddComponent<GameReaderBehaviour>();
        string? version = !string.IsNullOrWhiteSpace(Application.version)
            ? Application.version
            : ClientReleaseVersion.ReadInstalled(Environment.ProcessPath);
        behaviour.StartReader(string.IsNullOrWhiteSpace(version) ? null : version);
    }

    public override bool Unload()
    {
        if (behaviour)
        {
            behaviour!.StopReader();
            UnityEngine.Object.Destroy(behaviour);
        }
        return true;
    }
}

public sealed class GameReaderBehaviour : MonoBehaviour
{
    private const float CaptureIntervalSeconds = 0.15f;

    private BattleFrameCapture? capture;
    private BattleFramePublisher? publisher;
    private string? clientVersion;
    private float nextCapture;
    private int lastConnection;
    private float nextTimeline;
    private bool timelineError;
    private bool missed;

    internal void StartReader(string? installedVersion)
    {
        // Unity creates the component through AddComponent. Initialize managed state on the returned wrapper.
        clientVersion = installedVersion;
        capture = new BattleFrameCapture();
        publisher = new BattleFramePublisher(Environment.ProcessId);
    }

    internal void StopReader()
    {
        publisher?.Dispose();
        publisher = null;
        capture = null;
    }

    public void OnDestroy() => StopReader();

    public void Update()
    {
        BattleFramePublisher? writer = publisher;
        if (writer is null || capture is null)
            return;

        int connection = writer.Connection;
        if (connection == 0)
        {
            try { capture.ObserveIdle(); }
            catch (Exception error) when (error is MissingReferenceException or Il2CppInterop.Runtime.Il2CppException)
            {
                Debug.LogWarning($"TSKDetail 编成界面已切换，等待下一次读取 ({error.GetType().Name})");
            }
            return;
        }

        float now = Time.unscaledTime;
        bool refresh = connection != lastConnection || missed;
        BattleSnapshot? snapshot = null;
        string? issue = null;
        var capturedAt = DateTimeOffset.UtcNow;
        try
        {
            if (!refresh && now < nextCapture && (clientVersion == null || !capture.HasActionChange())) return;
            lastConnection = connection;
            nextCapture = now + CaptureIntervalSeconds;
            if (clientVersion == null) issue = "无法确认当前游戏发行版本";
            else
            {
                snapshot = capture.Read(clientVersion, capturedAt, refresh, out bool unchanged, out issue);
                if (unchanged) return;
            }
        }
        catch (Exception error)
        {
            // Unity can destroy objects while switching scenes. Report that boundary failure to the panel.
            issue = $"{error.GetType().Name}: {error.Message}";
        }
        missed = !writer.Publish(connection, new LiveBattleFrame
        {
            ProcessId = Environment.ProcessId, ClientVersion = clientVersion ?? "", CapturedAt = capturedAt,
            Battle = snapshot, Issue = issue, Interrupted = missed
        });
    }

    public void LateUpdate()
    {
        var writer = publisher;
        if (writer is null || capture is null || clientVersion is null) return;
        int connection = writer.Connection;
        float now = Time.unscaledTime;
        if (connection == 0 || now < nextTimeline) return;
        nextTimeline = now + 1f / 30;
        try
        {
            var timeline = capture.ReadTimeline(writer.NeedsTimeline);
            if (timeline is not null)
            {
                writer.PublishTimeline(connection, timeline, clientVersion, null);
                timelineError = false;
            }
        }
        catch (Exception error)
        {
            // Scene teardown or changed Unity layout should only suspend position updates.
            if (!timelineError) writer.PublishTimeline(connection, new TimelineFrame(), clientVersion,
                $"CT 定位中断 · {error.GetType().Name}: {error.Message}");
            timelineError = true;
            nextTimeline = now + 1f;
        }
    }
}
