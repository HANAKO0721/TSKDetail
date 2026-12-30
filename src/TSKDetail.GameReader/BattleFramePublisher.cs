using System.IO.Pipes;
using System.Text;
using System.Text.Json;
using System.Threading.Channels;
using TSKDetail.Core;

namespace TSKDetail.GameReader;

internal sealed class BattleFramePublisher : IDisposable
{
    private readonly string pipeName;
    private readonly CancellationTokenSource stop = new();
    private readonly Channel<PendingFrame> frames = Channel.CreateBounded<PendingFrame>(
        new BoundedChannelOptions(32) { FullMode = BoundedChannelFullMode.Wait, SingleReader = true, SingleWriter = false });
    private readonly Task worker;
    private int nextConnection;
    private int connection;

    internal BattleFramePublisher(int processId)
    {
        pipeName = LiveBattleFrame.PipeName(processId);
        worker = Task.Run(() => RunAsync(stop.Token));
    }

    internal int Connection => Volatile.Read(ref connection);

    private int timelineConnection;
    private int timelinePending;
    internal bool NeedsTimeline => timelineConnection != Connection;

    internal bool Publish(int capturedForConnection, LiveBattleFrame frame) =>
        capturedForConnection != 0 && capturedForConnection == Connection &&
        frames.Writer.TryWrite(new PendingFrame(capturedForConnection, frame));

    internal void PublishTimeline(int capturedFor, TimelineFrame timeline, string version, string? issue)
    {
        // Only one CT message may wait in the channel. If blocked, take fresh coordinates at next render.
        if (Interlocked.CompareExchange(ref timelinePending, 1, 0) != 0)
        {
            timelineConnection = 0;
            return;
        }
        if (Publish(capturedFor, new LiveBattleFrame
            {
                ProcessId = Environment.ProcessId, ClientVersion = version,
                CapturedAt = DateTimeOffset.UtcNow, Timeline = timeline, Issue = issue
            }))
            timelineConnection = issue is null ? capturedFor : 0;
        else
        {
            Volatile.Write(ref timelinePending, 0);
            timelineConnection = 0;
        }
    }

    private async Task RunAsync(CancellationToken cancellationToken)
    {
        CancellationTokenSource? writerStop = null;
        Task? writer = null;
        try
        {
            while (!cancellationToken.IsCancellationRequested)
            {
                NamedPipeServerStream pipe;
                try
                {
                    pipe = await AcceptAsync(cancellationToken).ConfigureAwait(false);
                }
                catch (Exception error) when (error is IOException or UnauthorizedAccessException)
                {
                    await Task.Delay(TimeSpan.FromSeconds(1), cancellationToken).ConfigureAwait(false);
                    continue;
                }

                // An output-only connection may disconnect while the game is idle.
                // Keep one listener open so a replacement client can connect without a heartbeat.
                if (writerStop is not null)
                {
                    writerStop.Cancel();
                    await writer!.ConfigureAwait(false);
                    writerStop.Dispose();
                }
                writerStop = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                int accepted = ++nextConnection;
                Volatile.Write(ref connection, accepted);
                writer = WriteFramesAsync(pipe, accepted, writerStop.Token);
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
        }
        finally
        {
            if (writerStop is not null)
            {
                writerStop.Cancel();
                await writer!.ConfigureAwait(false);
                writerStop.Dispose();
            }
        }
    }

    private async Task<NamedPipeServerStream> AcceptAsync(CancellationToken cancellationToken)
    {
        var pipe = new NamedPipeServerStream(pipeName, PipeDirection.Out, 2,
            PipeTransmissionMode.Byte, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
        try
        {
            await pipe.WaitForConnectionAsync(cancellationToken).ConfigureAwait(false);
            return pipe;
        }
        catch
        {
            pipe.Dispose();
            throw;
        }
    }

    private async Task WriteFramesAsync(NamedPipeServerStream pipe, int accepted, CancellationToken cancellationToken)
    {
        using (pipe)
        {
            bool sent = false;
            string? lastIssue = null;
            string? lastBattle = null;
            try
            {
                while (!cancellationToken.IsCancellationRequested)
                {
                    PendingFrame pending = await frames.Reader.ReadAsync(cancellationToken).ConfigureAwait(false);
                    if (pending.Frame.Timeline is not null) Volatile.Write(ref timelinePending, 0);
                    if (pending.Connection != accepted)
                        continue;

                    LiveBattleFrame frame = pending.Frame;
                    if (frame.Timeline is null)
                    {
                        string? battle = SerializeBattleState(frame.Battle);
                        if (!frame.Interrupted && sent && battle == lastBattle && frame.Issue == lastIssue)
                            continue;
                        sent = true;
                        lastIssue = frame.Issue;
                        lastBattle = battle;
                    }

                    byte[] message = Encoding.UTF8.GetBytes(JsonSerializer.Serialize(frame) + "\n");
                    await pipe.WriteAsync(message.AsMemory(), cancellationToken).ConfigureAwait(false);
                }
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
            }
            catch (IOException)
            {
                // A reader can close its endpoint while a write is pending.
            }
            finally
            {
                Interlocked.CompareExchange(ref connection, 0, accepted);
            }
        }
    }

    private static string? SerializeBattleState(BattleSnapshot? battle)
    {
        if (battle is null)
            return null;

        // The channel transfers ownership of this managed snapshot to the writer.
        // Observation time and the animation frame are not changes in battle data.
        DateTimeOffset capturedAt = battle.CapturedAt;
        int frame = battle.Frame;
        try
        {
            battle.CapturedAt = default;
            battle.Frame = 0;
            return JsonSerializer.Serialize(battle);
        }
        finally
        {
            battle.CapturedAt = capturedAt;
            battle.Frame = frame;
        }
    }

    public void Dispose()
    {
        stop.Cancel();
        _ = worker.ContinueWith(completed =>
        {
            _ = completed.Exception;
            stop.Dispose();
        }, CancellationToken.None, TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
    }

    private readonly record struct PendingFrame(int Connection, LiveBattleFrame Frame);
}
