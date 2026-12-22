using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Threading;
using TSKDetail.Core;

namespace TSKDetail.Desktop;

public partial class App : Application
{
    private readonly CancellationTokenSource _shutdown = new();
    private Process? _game;
    private Mutex? _singleInstance;
    private bool _ownsInstance;

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        // One overlay process per Windows session; a repeated launch exits immediately.
        // https://learn.microsoft.com/en-us/dotnet/api/system.threading.mutex.-ctor
        _singleInstance = new Mutex(true, @"Local\TSKDetail", out _ownsInstance);
        if (!_ownsInstance) { Shutdown(); return; }
        bool recordSamples = ShouldRecordSamples(e.Args);
        Diagnostics.Write("started", $"recordSamples={recordSamples}");
        var window = new MainWindow();
        MainWindow = window;
        window.Show();
        _game = FindGame();
        if (_game != null)
        {
            Connect(window, _game, recordSamples);
            return;
        }

        window.ShowState("等待启动クルスタX · 检测到游戏后自动连接");
        var wait = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        wait.Tick += (_, _) =>
        {
            _game = FindGame();
            if (_game is null) return;
            wait.Stop();
            Connect(window, _game, recordSamples);
        };
        window.Closed += (_, _) => wait.Stop();
        wait.Start();
    }

    private void Connect(MainWindow window, Process game, bool recordSamples)
    {
        game.Exited += GameExited;
        game.EnableRaisingEvents = true;
        _ = CollectAsync(window, game, recordSamples, _shutdown.Token);
    }

    private static bool ShouldRecordSamples(string[] args) =>
        args.Any(arg => arg.Equals("--record-samples", StringComparison.OrdinalIgnoreCase)
            || arg.Equals("--debug-record", StringComparison.OrdinalIgnoreCase))
        || string.Equals(Environment.GetEnvironmentVariable("TSKDETAIL_RECORD_SAMPLES"), "1", StringComparison.Ordinal);

    private static Process? FindGame()
    {
        Process? chosen = null;
        foreach (Process process in Process.GetProcessesByName("twinkle_starknightsX"))
        {
            if (chosen is null && !process.HasExited) chosen = process;
            else process.Dispose();
        }
        return chosen;
    }

    private Task CollectAsync(MainWindow window, Process game, bool recordSamples, CancellationToken stop) => Task.Run(async () =>
    {
        const int pollIntervalMs = 40;
        string? samplesPath = recordSamples
            ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "TSKDetail", "samples")
            : null;
        string? path = ReadGamePath(game);
        string? installedVersion = ClientReleaseVersion.ReadInstalled(path);
        if (path != null) TSKDetail.Desktop.MainWindow.LoadNames(Path.GetDirectoryName(path)!);
        Diagnostics.Write("client-version", $"installed={installedVersion ?? "unknown"}");

        var connection = new GameReaderConnection(game.Id, installedVersion, samplesPath);
        using var feedStop = CancellationTokenSource.CreateLinkedTokenSource(stop);
        Task listener = connection.ListenAsync(feedStop.Token);

        ComputedBattleView? currentView = null;
        string? lastIssue = null;
        string? lastLoggedForecast = null;
        bool? lastConnected = null;
        try
        {
            await Dispatcher.InvokeAsync(() =>
            {
                _ = new TimelineOverlay(window, game.Id, connection);
                window.ClearBattle("等待连接游戏读取组件");
                window.ShowGameReaderState(connected: false, issue: null);
            }, DispatcherPriority.Background, stop);

            while (!stop.IsCancellationRequested && !game.HasExited)
            {
                var (packet, view) = connection.ReadView(window.RequestedSelection);
                bool connected = packet is not null;
                string? issue = packet?.Issue;
                bool stateChanged = lastConnected != connected || issue != lastIssue;
                lastConnected = connected;
                if (issue != lastIssue)
                {
                    if (issue is not null) Diagnostics.Write("game-reader-frame", issue);
                    lastIssue = issue;
                }

                if (view is not null)
                {
                    if (connection.TakePortraits() is { } faces && faces.BattleInstance == view.Snapshot.BattleInstance)
                        await Dispatcher.InvokeAsync(() => window.ApplyPortraits(faces), DispatcherPriority.Background, stop);
                    if (!ReferenceEquals(currentView, view))
                    {
                        BattleSnapshot battle = view.Snapshot;
                        BattleSampleStatus? sampleStatus = recordSamples && connection.SampleStatus is { } archived
                            && archived.ClientVersion == battle.ClientVersion
                            ? archived.Status : null;
                        string? rows = await Dispatcher.InvokeAsync(() => window.RenderManaged(view, issue, sampleStatus)
                            ? (recordSamples ? window.DisplayedForecasts() : "") : null, DispatcherPriority.Background, stop);
                        if (rows is not null)
                        {
                            if (recordSamples)
                            {
                                var actor = battle.Players.ElementAtOrDefault(view.ActorIndex);
                                var target = battle.Enemies.ElementAtOrDefault(view.TargetIndex);
                                string detail = $"version={battle.ClientVersion};instance={battle.BattleInstance};mode={battle.BattleMode};wave={battle.Wave};" +
                                    $"ct={battle.Turn};scene={battle.Scene};actor={actor?.Unit.Id}@{actor?.Lane};target={target?.Unit.Id}@{target?.Lane};" +
                                    $"origin={view.Round?.Origin};{rows}";
                                if (detail != lastLoggedForecast)
                                {
                                    Diagnostics.Write("game-reader-forecast", $"captured={battle.CapturedAt:O};{detail}");
                                    lastLoggedForecast = detail;
                                }
                            }
                            if (recordSamples && (currentView is null || currentView.Snapshot.BattleInstance != battle.BattleInstance || currentView.Snapshot.Turn != battle.Turn))
                                Diagnostics.Write("game-reader-battle", $"version={battle.ClientVersion};wave={battle.Wave};turn={battle.Turn};players={battle.Players.Count};enemies={battle.Enemies.Count}");
                            currentView = view;
                        }
                    }
                }
                else
                {
                    if (currentView is not null)
                    {
                        currentView = null;
                        lastLoggedForecast = null;
                        stateChanged = true;
                    }
                    if (stateChanged)
                    {
                        string status = !connected
                            ? "等待游戏内读取组件（请确认已安装 TSKDetail.GameReader）"
                            : issue ?? "等待进入战斗";
                        await Dispatcher.InvokeAsync(() =>
                        {
                            window.ClearBattle(status);
                            window.ShowGameReaderState(connected, issue);
                        }, DispatcherPriority.Background, stop);
                    }
                }

                await Task.Delay(pollIntervalMs, stop);
            }
        }
        catch (OperationCanceledException) when (stop.IsCancellationRequested) { }
        catch (InvalidOperationException) when (stop.IsCancellationRequested || game.HasExited) { }
        catch (Exception error)
        {
            Diagnostics.Write("reader-stopped", $"{error.GetType().Name}: {error.Message}");
            if (!stop.IsCancellationRequested)
                await Dispatcher.InvokeAsync(() => window.ClearBattle("数据处理出现错误，已停止刷新"), DispatcherPriority.Background, stop);
        }
        finally
        {
            feedStop.Cancel();
            try { await listener; }
            catch (OperationCanceledException) when (feedStop.IsCancellationRequested) { }
        }
    }, stop);

    private static string? ReadGamePath(Process game)
    {
        try
        {
            return game.MainModule?.FileName;
        }
        catch (Exception error) when (error is System.ComponentModel.Win32Exception or InvalidOperationException or UnauthorizedAccessException)
        {
            Diagnostics.Write("client-version-unavailable", $"{error.GetType().Name}: {error.Message}");
            return null;
        }
    }

    private void GameExited(object? sender, EventArgs e)
    {
        _shutdown.Cancel();
        if (!Dispatcher.HasShutdownStarted) Dispatcher.BeginInvoke(() => Shutdown());
    }

    protected override void OnExit(ExitEventArgs e)
    {
        _shutdown.Cancel();
        if (_game is not null)
        {
            _game.Exited -= GameExited;
            _game.Dispose();
        }
        if (_ownsInstance)
        {
            Diagnostics.Write("exited");
            _singleInstance?.ReleaseMutex();
        }
        _singleInstance?.Dispose();
        base.OnExit(e);
    }
}
