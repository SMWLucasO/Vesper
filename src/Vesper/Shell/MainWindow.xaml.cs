using System.ComponentModel;
using System.Windows;
using System.Windows.Automation.Peers;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using Vesper.Core;
using Vesper.Player;

namespace Vesper;

public partial class MainWindow : Window
{
    private readonly IReadOnlyList<IReceiverProvider> providers;
    private readonly CancellationTokenSource lifetime = new();
    private bool closing;
    private bool Busy => playbackToken != null;

    internal MainWindow(IReadOnlyList<IReceiverProvider> providers, string? preferencePath = null,
        TvAudioController? audio = null)
    {
        this.providers = providers;
        discovery = new ReceiverDiscovery(providers);
        preference = new ReceiverPreference(preferencePath);
        tvAudio = audio ?? new TvAudioController();
        InitializeComponent();
        tvAudio.Changed += RefreshAudio;
        Closed += (_, _) => preview?.Close();
        PreviewMouseDown += DismissSound;
        Deactivated += (_, _) => CloseSound();
        UpdateMode();
        StateChanged += (_, _) =>
        {
            var maximized = WindowState == WindowState.Maximized;
            Surface.Margin = new Thickness(maximized ? 8 : 0);
            WindowGlyph.Data = (Geometry)FindResource(maximized ? "RestoreOutline" : "MaximizeOutline");
        };
        MaxHeight = SystemParameters.WorkArea.Height;
    }

    private void Minimize(object sender, RoutedEventArgs e) => WindowState = WindowState.Minimized;
    private void Maximize(object sender, RoutedEventArgs e) =>
        WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;
    private void Exit(object sender, RoutedEventArgs e) => Close();

    private void FrameCover(object sender, SizeChangedEventArgs e)
    {
        var (width, height) = (e.NewSize.Width, e.NewSize.Height);
        if (width < 1 || height < 1) return;
        // Crop around the sun at (79%, 40%). Leave room for the swift just
        // above it and the wordmark on the left when the window is narrow.
        double ratio = width * Landscape.ImageSource.Height / (height * Landscape.ImageSource.Width);
        double w = Math.Min(1, ratio), h = Math.Min(1, 1 / ratio);
        double left = Math.Clamp(Math.Max(.723 - .66 * w, .868 - .93 * w), 0, 1 - w);
        Landscape.Viewbox = new Rect(left, .37 * (1 - h), w, h);
        Masthead.Width = Math.Clamp(Math.Min(width * .32, height * .53), 118, 250);
        Masthead.Height = Masthead.Width * .32;
    }

    private async void OnClosing(object? sender, CancelEventArgs e)
    {
        if (closing) { e.Cancel = Busy; return; }
        closing = true;
        CloseSound();
        lifetime.Cancel();
        if (running != null)
        {
            e.Cancel = true;
            IsEnabled = false;
            playbackToken?.Cancel();
            await running;
            await Dispatcher.InvokeAsync(Close, System.Windows.Threading.DispatcherPriority.Background);
        }
    }

    // Let modal input fields own all editing shortcuts, including paste in Ctrl+G.
    internal bool OwnsShortcut(DependencyObject? source) =>
        source is not TextBoxBase && source != null && Window.GetWindow(source) == this &&
        !OwnedWindows.OfType<Window>().Any(dialog => dialog.IsVisible);

    private void OnKey(object sender, KeyEventArgs e)
    {
        if (e.Handled || !IsActive || !OwnsShortcut(e.OriginalSource as DependencyObject)) return;
        if ((e.Key == Key.M && Keyboard.Modifiers == ModifierKeys.Control && SoundButton.Visibility == Visibility.Visible)
            || (e.Key == Key.Escape && SoundOpen))
        {
            e.Handled = true;
            if (!e.IsRepeat) ToggleSound(this, e);
            return;
        }
        if (SoundOpen || (e.Key == Key.Space && SoundButton.IsKeyboardFocused)) return;
        if (!Busy && e.Key == Key.F1 && !e.IsRepeat)
        {
            e.Handled = true;
            ShowHelp(this, e);
            return;
        }
        if (Keyboard.Modifiers == ModifierKeys.Control && !Busy)
        {
            if (e.IsRepeat) return;
            if (e.Key == Key.O) { e.Handled = true; Browse(this, e); }
            if (e.Key == Key.S) { e.Handled = true; ChooseScreen(this, e); }
            if (e.Key == Key.V) { e.Handled = true; Link(this, e); }
            if (e.Key == Key.G && video?.FilePath != null)
            {
                e.Handled = true;
                var input = new Prompt(this, "Start at",
                    "Enter minutes and seconds or hours, minutes and seconds. Use 0:00 to start over.",
                    "Set time", PlaybackText.Time(resumePosition ?? TimeSpan.Zero)).Ask();
                if (input != null) SetStartTime(input);
            }
        }
        else if (e.Key == Key.Space && Busy && Transport.IsEnabled)
        {
            e.Handled = true;
            if (!e.IsRepeat) PauseClicked(this, e);
        }
        else if (e.Key == Key.Escape && Busy) { e.Handled = true; StopClicked(this, e); }
    }

    private void Warn(string message)
    {
        NoticeText.ToolTip = NoticeText.Text = message;
        Notice.Visibility = Visibility.Visible;
        FrameworkElementAutomationPeer.FromElement(NoticeText)?.RaiseAutomationEvent(AutomationEvents.LiveRegionChanged);
    }
    private void ClearNotice() => Notice.Visibility = Visibility.Collapsed;
    private void Dismiss(object sender, RoutedEventArgs e) => ClearNotice();

    private void ShowHelp(object sender, RoutedEventArgs e) => new SetupGuide { Owner = this }.ShowDialog();
}
