using System.IO;
using System.Text.Json;
using TSKDetail.Core;

namespace TSKDetail.Desktop;

internal sealed class ManagedBattleTrace : IDisposable
{
    private const int RetainedSegments = 12;
    private readonly string samplesPath;
    private (string Release, long Instance)? current;
    private StreamWriter? writer;
    internal string? Issue { get; private set; }

    internal ManagedBattleTrace(string samplesPath) => this.samplesPath = samplesPath;

    internal void Observe(LiveBattleFrame frame, string? rejection)
    {
        string? issue = rejection ?? frame.Issue;
        try
        {
            if (frame.Battle is { BattleInstance: > 0 } battle &&
                Version.TryParse(frame.ClientVersion, out Version? release) && release.Build >= 0)
            {
                if (current != (frame.ClientVersion, battle.BattleInstance))
                {
                    CloseWriter();
                    current = (frame.ClientVersion, battle.BattleInstance);
                    Issue = null;
                }
                writer ??= Open(frame.ClientVersion, battle.BattleInstance);
            }
            writer?.WriteLine(JsonSerializer.Serialize(new
            {
                frame.SchemaVersion, frame.ClientVersion, frame.CapturedAt, frame.Interrupted, frame.Battle, Issue = issue
            }, BattleSampleStore.Json));
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            ReportFailure(error, frame.CapturedAt);
            CloseWriter();
        }

        if (frame.Battle is null && string.IsNullOrEmpty(issue))
        {
            CloseWriter();
            current = null;
        }
    }

    private StreamWriter Open(string release, long instance)
    {
        string directory = Path.Combine(samplesPath, "managed", release, "battles");
        Directory.CreateDirectory(directory);
        string path = Path.Combine(directory, $"battle-{DateTime.UtcNow:yyyyMMdd-HHmmss-fffffff}-{instance}.jsonl");
        // Keep the write handle for the segment. A concurrent reader must share writes,
        // so it cannot lock the journal between appends and silently drop the next frame.
        var stream = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.Read);
        var output = new StreamWriter(stream) { AutoFlush = true };
        try
        {
            foreach (string old in Directory.EnumerateFiles(directory, "battle-????????-??????-???????-*.jsonl")
                .OrderDescending(StringComparer.Ordinal).Skip(RetainedSegments))
                File.Delete(old);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            Diagnostics.Write("game-reader-trace-rotation-failed", $"error={error.HResult:X8}");
        }
        return output;
    }

    private void ReportFailure(Exception error, DateTimeOffset? at)
    {
        if (Issue is not null) return;
        Issue = "本场连续战况写入中断，部分记录可能缺失";
        Diagnostics.Write("game-reader-trace-write-failed",
            $"captured={at:O};version={current?.Release};instance={current?.Instance};error={error.HResult:X8}");
    }

    private void CloseWriter()
    {
        try { writer?.Dispose(); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { ReportFailure(error, null); }
        writer = null;
    }

    public void Dispose() => CloseWriter();
}
