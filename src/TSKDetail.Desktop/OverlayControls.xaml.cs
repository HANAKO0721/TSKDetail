using System.Windows;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;

namespace TSKDetail.Desktop;

public partial class OverlayControls : Window
{
    private readonly MainWindow _panel;
    private ButtonBase? _capturedButton;

    internal OverlayControls(MainWindow panel)
    {
        _panel = panel;
        InitializeComponent();
        SourceInitialized += (_, _) =>
            HwndSource.FromHwnd(new WindowInteropHelper(this).Handle).AddHook(KeepForeground);
    }

    internal void SetInteractive(bool interactive)
    {
        InteractionButton.IsChecked = !interactive;
        InteractionButton.ToolTip = interactive ? "开启点击穿透" : "关闭点击穿透，恢复悬浮窗交互";
    }

    internal bool HandleCapturedPress(Point screenPoint)
    {
        if (!IsVisible) return false;
        ButtonBase? button = Hits(InteractionButton) ? InteractionButton :
            Hits(ThemeButton) ? ThemeButton : Hits(CloseButton) ? CloseButton : null;
        if (button is null || !CaptureMouse()) return false;
        _capturedButton = button;
        return true;

        bool Hits(FrameworkElement button) => new Rect(button.RenderSize).Contains(button.PointFromScreen(screenPoint));
    }

    protected override void OnPreviewMouseLeftButtonUp(MouseButtonEventArgs e)
    {
        base.OnPreviewMouseLeftButtonUp(e);
        if (_capturedButton is not { } button) return;
        _capturedButton = null;
        e.Handled = true;
        ReleaseMouseCapture();
        if (!new Rect(button.RenderSize).Contains(e.GetPosition(button))) return;
        if (button == InteractionButton) _panel.ChangeInteraction("controls-captured");
        else if (button == ThemeButton)
        {
            ThemeButton.IsChecked = ThemeButton.IsChecked != true;
            _panel.SetLightTheme(ThemeButton.IsChecked == true);
        }
        else if (button == CloseButton) _panel.RequestClose("controls-captured");
    }

    protected override void OnLostMouseCapture(MouseEventArgs e)
    {
        base.OnLostMouseCapture(e);
        if (e.Source == this) _capturedButton = null;
    }

    private void ToggleInteraction(object sender, RoutedEventArgs e) => _panel.ChangeInteraction("controls");

    private void ToggleTheme(object sender, RoutedEventArgs e) => _panel.SetLightTheme(ThemeButton.IsChecked == true);

    private void CloseOverlay(object sender, RoutedEventArgs e) => _panel.RequestClose("controls");

    private void DragPanel(object sender, MouseButtonEventArgs e)
    {
        if (e.ButtonState == MouseButtonState.Pressed)
            _panel.DragMove();
    }

    private static nint KeepForeground(nint window, int message, nint wParam, nint lParam, ref bool handled)
    {
        const int mouseActivate = 0x0021;
        const int noActivate = 3;
        if (message != mouseActivate) return 0;

        // MA_NOACTIVATE keeps the mouse click and leaves keyboard focus with the current app.
        handled = true;
        return noActivate;
    }
}
