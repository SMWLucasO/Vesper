using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;

namespace Vesper;

public partial class SetupGuide : Window
{
    private sealed record Shortcut(string Action, string Keys);

    public SetupGuide()
    {
        InitializeComponent();
        MaxHeight = SystemParameters.WorkArea.Height;
        // Keep each command together with its keys in the UI Automation reading order.
        Shortcuts.ItemsSource = new Shortcut[]
        {
            new("Open a file", "Ctrl + O"),
            new("Paste a video link", "Ctrl + V"),
            new("Choose a screen or window", "Ctrl + S"),
            new("Set a start time for a local file", "Ctrl + G"),
            new("Sound controls when available", "Ctrl + M"),
            new("Pause or resume", "Space"),
            new("Stop playback or sharing", "Esc"),
            new("Open help", "F1")
        };
        Television.IsChecked = true;
        Loaded += (_, _) => Television.Focus();
    }

    private void ChangePage(object sender, RoutedEventArgs e) => Pages.ScrollToTop();

    protected override void OnPreviewKeyDown(KeyEventArgs e)
    {
        base.OnPreviewKeyDown(e);
        if (e.Handled || e.Key != Key.Tab || !Keyboard.Modifiers.HasFlag(ModifierKeys.Control)) return;
        var tabs = Topics.Children.OfType<RadioButton>().ToArray();
        int index = Array.FindIndex(tabs, t => t.IsChecked == true);
        int direction = Keyboard.Modifiers.HasFlag(ModifierKeys.Shift) ? -1 : 1;
        var tab = tabs[(index + direction + tabs.Length) % tabs.Length];
        tab.IsChecked = true;
        tab.Focus();
        e.Handled = true;
    }

    private void Move(object sender, MouseButtonEventArgs e)
    {
        if (e.LeftButton == MouseButtonState.Pressed) DragMove();
    }
}
