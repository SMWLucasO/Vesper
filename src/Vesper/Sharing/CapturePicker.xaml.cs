using System.Windows;
using System.Windows.Automation;
using System.Windows.Automation.Peers;
using System.Windows.Controls;
using System.Windows.Input;
using Vesper.Player;

namespace Vesper;

public partial class CapturePicker : Window
{
    private readonly Func<CaptureKind, IReadOnlyList<CaptureChoice>> list;
    private CaptureTarget? accepted;

    internal CapturePicker(Func<CaptureKind, IReadOnlyList<CaptureChoice>> list, CaptureKind kind = CaptureKind.Monitor,
        Func<DesktopLayout>? inspect = null)
    {
        this.list = list;
        this.inspect = inspect ?? DesktopLayout.Read;
        viaVesper = kind == CaptureKind.ExtendedDesktop;
        refreshDesktop.Tick += (_, _) => InspectDesktop();
        InitializeComponent();
        MaxHeight = SystemParameters.WorkArea.Height;
        var tab = kind switch
        {
            CaptureKind.ExtendedDesktop => Extend,
            CaptureKind.Window => Windows,
            _ => Screens
        };
        tab.IsChecked = true;
        Loaded += (_, _) =>
        {
            tab.Focus();
            if (Extend.IsChecked == true) refreshDesktop.Start();
        };
        Closed += (_, _) =>
        {
            refreshDesktop.Stop();
            Sources.ItemsSource = null;
        };
    }

    internal CaptureTarget? Ask(Window owner)
    {
        Owner = owner;
        return ShowDialog() == true ? accepted : null;
    }

    private void Move(object sender, MouseButtonEventArgs e)
    {
        if (e.LeftButton == MouseButtonState.Pressed) DragMove();
    }

    private void KindChanged(object sender, RoutedEventArgs e) => LoadSources();
    private void Refresh(object sender, RoutedEventArgs e) => LoadSources();

    protected override void OnPreviewKeyDown(KeyEventArgs e)
    {
        base.OnPreviewKeyDown(e);
        if (e.Handled) return;
        if (e.Key == Key.Tab && Keyboard.Modifiers.HasFlag(ModifierKeys.Control))
        {
            RadioButton[] tabs = [Screens, Windows, Extend];
            int current = Array.FindIndex(tabs, t => t.IsChecked == true);
            int step = Keyboard.Modifiers.HasFlag(ModifierKeys.Shift) ? -1 : 1;
            var tab = tabs[(current + step + tabs.Length) % tabs.Length];
            tab.IsChecked = true;
            tab.Focus();
            e.Handled = true;
        }
        else if (e.Key == Key.F5 && Keyboard.Modifiers == ModifierKeys.None)
        {
            if (!e.IsRepeat) LoadSources();
            e.Handled = true;
        }
    }

    private void LoadSources()
    {
        refreshDesktop.Stop();
        bool extending = Extend.IsChecked == true;
        SourceList.Visibility = Audio.Visibility = extending ? Visibility.Collapsed : Visibility.Visible;
        Extension.Visibility = extending ? Visibility.Visible : Visibility.Collapsed;
        Dismiss.Content = extending ? "Close" : "Cancel";
        Confirm.ToolTip = extending ? null : "Sharing starts only when you choose Start sharing.";
        if (extending)
        {
            Sources.ItemsSource = null;
            Audio.IsChecked = false;
            InspectDesktop(force: true);
            if (IsLoaded) refreshDesktop.Start();
            return;
        }

        previewWhenConnected = false;
        bool window = Windows.IsChecked == true;
        var items = list(window ? CaptureKind.Window : CaptureKind.Monitor);
        Confirm.IsEnabled = false;
        Sources.SelectedIndex = -1;
        Sources.ItemsSource = items;
        Sources.IsTabStop = items.Count > 0;
        if (items.Count > 0) Sources.ScrollIntoView(items[0]);
        AutomationProperties.SetName(Sources, window ? "Open windows" : "Connected displays");
        Missing.Text = window ? "Open or restore an app window, then choose Refresh." : "No displays found. Connect a display and refresh.";
        Missing.Visibility = items.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        if (items.Count == 0)
            FrameworkElementAutomationPeer.FromElement(Missing)?.RaiseAutomationEvent(AutomationEvents.LiveRegionChanged);
        Confirm.Content = window ? "Select window" : "Select screen";
        Audio.IsChecked = false;
        AudioTitle.Text = window ? "Include app audio" : "Include PC audio";
        AudioScope.Text = window ? "Shares sound from this app, including its other windows." : "Shares all sound from this PC, including notifications.";
    }

    private void SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        Confirm.IsEnabled = Sources.SelectedItem != null;
        if (e.RemovedItems.Count > 0) Audio.IsChecked = false;
    }

    internal CaptureTarget? Selection
    {
        get
        {
            if (Extend.IsChecked == true) return ExtensionSelection;
            if (Sources.SelectedItem is not CaptureChoice choice) return null;
            return choice.Target with { IncludeAudio = Audio.IsChecked == true };
        }
    }

    private void Accept(object sender, RoutedEventArgs e)
    {
        if (Extend.IsChecked == true && !AcceptExtension()) return;
        if (Selection is not { } target) return;
        accepted = target;
        DialogResult = true;
    }
}
