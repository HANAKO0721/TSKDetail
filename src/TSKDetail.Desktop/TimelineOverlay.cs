using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using TSKDetail.Core;

namespace TSKDetail.Desktop;

// One pass-through surface. It follows the game's client rectangle, never the movable forecast panel.
internal sealed class TimelineOverlay : Window
{
    private readonly Canvas surface = new() { IsHitTestVisible = false, ClipToBounds = true };
    private readonly Dictionary<(bool, int), Border> labels = new();
    private readonly DispatcherTimer tick;
    private readonly int processId;
    private readonly GameReaderConnection feed;
    private nint game;
    private long nextResolveMs;
    private readonly nint overlay;
    private TimelineFrame? last;
    private (int Left, int Top, int Width, int Height, double Dpi) bounds;
    private static readonly Brush Ready = new SolidColorBrush(Color.FromRgb(255, 226, 90));
    private static readonly Brush Enemy = new SolidColorBrush(Color.FromRgb(255, 133, 139));
    private static readonly Brush Ally = new SolidColorBrush(Color.FromRgb(128, 241, 255));
    private static readonly Brush Backplate = new SolidColorBrush(Color.FromArgb(225, 9, 16, 40));

    internal TimelineOverlay(MainWindow owner, int pid, GameReaderConnection connection)
    {
        processId = pid;
        feed = connection;
        game = ResolveMainWindow(pid);
        WindowStyle = WindowStyle.None;
        AllowsTransparency = true;
        Background = Brushes.Transparent;
        Topmost = true;
        ShowInTaskbar = false;
        ShowActivated = false;
        Focusable = false;
        IsHitTestVisible = false;
        ResizeMode = ResizeMode.NoResize;
        Title = "未卜先知 · 时间线";
        Content = surface;
        Width = Height = 1;
        overlay = new WindowInteropHelper(this).EnsureHandle();
        const long transparentNoActivateTool = 0x20 | 0x08000000 | 0x80;
        SetWindowLongPtrW(overlay, -20, (nint)(GetWindowLongPtrW(overlay, -20).ToInt64() | transparentNoActivateTool));
        tick = new DispatcherTimer(DispatcherPriority.Render) { Interval = TimeSpan.FromMilliseconds(33) };
        tick.Tick += Reposition;
        owner.Closed += (_, _) => { tick.Stop(); Close(); };
        tick.Start();
    }

    private void Reposition(object? sender, EventArgs e)
    {
        var data = feed.Timeline;
        nint top = GetForegroundWindow();
        GetWindowThreadProcessId(top, out uint pid);
        if (pid == processId) game = top;
        else if ((game == 0 || !IsWindow(game)) && pid == Environment.ProcessId)
        {
            long now = Environment.TickCount64;
            if (now >= nextResolveMs)
            {
                nextResolveMs = now + 1000;
                game = ResolveMainWindow(processId);
            }
        }
        if (data is null || data.Notes.Length == 0 || feed.Latest?.Battle is not { } battle ||
            data.BattleInstance != battle.BattleInstance || data.Wave != battle.Wave ||
            (pid != processId && pid != Environment.ProcessId) || game == 0 || IsIconic(game) ||
            !GetClientRect(game, out var rect) || rect.Right == 0 || rect.Bottom == 0 ||
            !ClientToScreen(game, ref rect.Origin))
        {
            if (IsVisible) Hide();
            last = null;
            return;
        }

        if (!IsVisible) Show();
        double dpi = VisualTreeHelper.GetDpi(this).DpiScaleX;
        var next = (rect.Origin.X, rect.Origin.Y, rect.Right, rect.Bottom, dpi);
        if (bounds == next && ReferenceEquals(last, data)) return;
        if (bounds != next)
        {
            SetWindowPos(overlay, 0, rect.Origin.X, rect.Origin.Y, rect.Right, rect.Bottom, 0x0014);
            bounds = next;
        }
        last = data;
        Draw(data, rect.Right / dpi, rect.Bottom / dpi);
    }

    internal static string Caption(TimelineNote note) =>
        note.Stun > 0 ? $"CT{note.Remaining}+{note.Stun}" : $"CT{note.Remaining}";

    internal static Rect Placement(TimelineNote note, double width, double height, Size label)
    {
        double y = note.Ally ? note.Bottom * height + 1 : note.Top * height - label.Height - 1;
        double x = note.Center * width - label.Width * .5;
        return new Rect(Math.Clamp(x, 0, Math.Max(0, width - label.Width)),
            Math.Clamp(y, 0, Math.Max(0, height - label.Height)), label.Width, label.Height);
    }

    internal void Draw(TimelineFrame data, double width, double height)
    {
        double font = Math.Clamp(height / 45, 11, 24);
        foreach (var entry in labels)
            entry.Value.Visibility = Visibility.Collapsed;
        foreach (var note in data.Notes)
        {
            var key = (note.Ally, note.Lane);
            if (!labels.TryGetValue(key, out var tag))
            {
                tag = new Border
                {
                    Background = Backplate, CornerRadius = new CornerRadius(3), Padding = new Thickness(5, 0, 5, 1),
                    Child = new TextBlock { FontFamily = new FontFamily("Segoe UI"), FontWeight = FontWeights.Black }
                };
                labels.Add(key, tag);
                surface.Children.Add(tag);
            }
            var caption = (TextBlock)tag.Child;
            caption.Text = Caption(note);
            caption.Foreground = note.Remaining == 0 && note.Stun == 0 ? Ready : note.Ally ? Ally : Enemy;
            caption.FontSize = font;
            tag.Visibility = Visibility.Visible;
            tag.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
            var position = Placement(note, width, height, tag.DesiredSize);
            Canvas.SetLeft(tag, position.X);
            Canvas.SetTop(tag, position.Y);
        }
    }

    private static nint ResolveMainWindow(int pid)
    {
        try
        {
            using var process = Process.GetProcessById(pid);
            return process.MainWindowHandle;
        }
        catch (Exception error) when (error is ArgumentException or InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            return 0;
        }
    }

    [StructLayout(LayoutKind.Sequential)] private struct XY { public int X, Y; }
    [StructLayout(LayoutKind.Sequential)] private struct ClientRect { public XY Origin; public int Right, Bottom; }
    [DllImport("user32.dll")] private static extern nint GetForegroundWindow();
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(nint window, out uint process);
    [DllImport("user32.dll")][return: MarshalAs(UnmanagedType.Bool)] private static extern bool IsWindow(nint window);
    [DllImport("user32.dll")] private static extern bool IsIconic(nint window);
    [DllImport("user32.dll")] private static extern bool GetClientRect(nint window, out ClientRect rect);
    [DllImport("user32.dll")] private static extern bool ClientToScreen(nint window, ref XY point);
    [DllImport("user32.dll")] private static extern nint GetWindowLongPtrW(nint window, int index);
    [DllImport("user32.dll")] private static extern nint SetWindowLongPtrW(nint window, int index, nint value);
    [DllImport("user32.dll")] private static extern bool SetWindowPos(nint window, nint after, int x, int y, int w, int h, uint flags);
}
