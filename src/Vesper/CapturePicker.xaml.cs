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

    internal CapturePicker(Func<CaptureKind, IReadOnlyList<CaptureChoice>> list, CaptureKind kind = CaptureKind.Monitor)
    {
        this.list = list;
        InitializeComponent();
        MaxHeight = SystemParameters.WorkArea.Height;
        var tab = kind == CaptureKind.Window ? Windows : Screens;
        tab.IsChecked = true;
        Loaded += (_, _) => tab.Focus();
        Closed += (_, _) => Sources.ItemsSource = null;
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
            var tab = Windows.IsChecked == true ? Screens : Windows;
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
        bool window = Windows.IsChecked == true;
        var items = list(window ? CaptureKind.Window : CaptureKind.Monitor);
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

    internal CaptureTarget? Selection => Sources.SelectedItem is CaptureChoice choice
        ? choice.Target with { IncludeAudio = Audio.IsChecked == true } : null;

    private void Accept(object sender, RoutedEventArgs e)
    {
        if (Selection is not { } target) return;
        accepted = target;
        DialogResult = true;
    }
}
