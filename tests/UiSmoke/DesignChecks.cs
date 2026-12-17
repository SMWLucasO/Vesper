using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Shapes;
using Vesper;

// Inspect the laid-out native controls. Comparing exact text pixels would also
// compare the machine's font version and antialiasing settings.
internal static class DesignChecks
{
    public static void Palette()
    {
        // docs/design/Style.md, including the interaction states.
        foreach (var (role, hex) in new (string, string)[]
        {
            ("Paper", "0A1121"), ("Panel", "121D34"), ("Raised", "1C2A46"), ("Hover", "253756"),
            ("Selected", "2B4063"), ("Line", "354666"), ("Rail", "8299BF"), ("Accent", "FFA16E"),
            ("AccentHover", "FFB78C"), ("AccentPressed", "F18B58"), ("White", "FFF7E8"), ("Muted", "BCCBE0"),
            ("Disabled", "95A4BA"), ("OnAccent", "21172A"), ("Focus", "A9D9FF"), ("Alert", "FF8D82")
        })
            if (Application.Current.TryFindResource(role) is not SolidColorBrush { Opacity: 1 } brush ||
                brush.Color != (Color)ColorConverter.ConvertFromString("#" + hex))
                throw new InvalidOperationException($"Expected an opaque {role} brush of #{hex}.");
    }

    private static T Part<T>(Control control, string name) where T : FrameworkElement =>
        control.Template.FindName(name, control) as T ??
        throw new InvalidOperationException($"Missing {name} in the {control.GetType().Name} template.");

    private static void Ink(Brush? paint, string role)
    {
        if (paint is not SolidColorBrush { Opacity: 1 } brush ||
            brush.Color != ((SolidColorBrush)Application.Current.FindResource(role)).Color)
            throw new InvalidOperationException($"Expected {role} but found {paint}.");
    }

    public static void DismissWarning(MainWindow main)
    {
        if (main.Notice.Visibility != Visibility.Visible || string.IsNullOrWhiteSpace(main.NoticeText.Text) ||
            main.Notice.Child is not Grid panel || panel.Children.OfType<Button>().SingleOrDefault() is not { } dismiss)
            throw new InvalidOperationException("The warning is missing its message or dismissal action.");
        Ink(main.Notice.BorderBrush, "Alert");
        dismiss.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        if (main.Notice.Visibility != Visibility.Collapsed)
            throw new InvalidOperationException("The dismissed warning still occupies space.");
    }

    public static void Playback(MainWindow main, string state)
    {
        bool warning = state is "Playback stalled" or "Playback unconfirmed" or "TV status unavailable";
        bool waiting = state is "Waiting for TV…" or "Loading video…" or "Buffering…";
        Ink(main.StatusDot.Fill, warning ? "Alert" : "Accent");
        if ((main.StatusProgress.Visibility == Visibility.Visible) != (waiting && SystemParameters.ClientAreaAnimation))
            throw new InvalidOperationException($"Unexpected progress indicator for {state}.");
    }

    public static void Ready(MainWindow main)
    {
        var root = main.Surface;
        double Bottom(FrameworkElement element) =>
            root.ActualHeight - element.TranslatePoint(new Point(0, element.ActualHeight), root).Y;
        if (Math.Abs(Bottom(main.OpenButton) - 20) > 1 || Math.Abs(Bottom(main.Play) - 20) > 1 ||
            main.OpenButton.ActualHeight is < 36 or > 40 || main.Play.ActualHeight is < 36 or > 40 ||
            main.ScreenButton.TranslatePoint(new Point(main.ScreenButton.ActualWidth, 0), root).X > main.Picture.ActualWidth ||
            root.ActualWidth == 896 && Math.Abs(main.Picture.ActualWidth / root.ActualWidth - .64) > .02)
            throw new InvalidOperationException($"The source and receiver actions do not fit at {root.RenderSize}.");
        if (main.Play.IsEnabled || Part<Border>(main.Play, "Base").CornerRadius != new CornerRadius(6) ||
            Part<Border>(main.Play, "Focus").BorderThickness != new Thickness(2))
            throw new InvalidOperationException("The initial play button is enabled or lacks its rounded focus outline.");
        Ink(Part<Border>(main.OpenButton, "Base").Background, "White");
        Ink(Part<Border>(main.Play, "Base").Background, "Raised");
        Selection(main.Devices);
    }

    private static void Selection(ListBox list)
    {
        if (list.ItemContainerGenerator.ContainerFromIndex(list.SelectedIndex) is not ListBoxItem row)
            throw new InvalidOperationException("The selected item was not rendered.");
        var tile = Part<Border>(row, "Tile");
        if (tile.ActualHeight != 56 || tile.CornerRadius != new CornerRadius(6) ||
            Part<FrameworkElement>(row, "Check").Visibility != Visibility.Visible)
            throw new InvalidOperationException("A selected row lost its shape or check mark.");
        Ink(tile.Background, "Selected");
    }

    public static void Tab(RadioButton tab)
    {
        var line = Part<Border>(tab, "Line");
        if (tab.ActualHeight != 36 || line.ActualHeight != 3 || tab.IsChecked != true)
            throw new InvalidOperationException("The active tab or its underline has the wrong dimensions.");
        Ink(line.Background, "Accent");
    }

    public static void Picker(CapturePicker picker, bool audio)
    {
        Tab(picker.Windows.IsChecked == true ? picker.Windows : picker.Screens);
        Selection(picker.Sources);
        var track = Part<Border>(picker.Audio, "Base");
        var knob = Part<Ellipse>(picker.Audio, "Thumb");
        if (track.RenderSize != new Size(40, 22) || knob.RenderSize != new Size(14, 14) ||
            (knob.TranslatePoint(new Point(7, 7), track).X > 20) != audio)
            throw new InvalidOperationException("The audio switch has inconsistent geometry or position.");
        Ink(knob.Fill, audio ? "OnAccent" : "White");
        if (audio) Ink(track.Background, "Accent");
    }

    public static void SliderPosition(Slider slider, int maximum)
    {
        var track = Part<Track>(slider, "PART_Track");
        var thumb = track.Thumb;
        var expected = (track.ActualWidth - thumb.ActualWidth) * slider.Value / maximum;
        if (slider.Minimum != 0 || slider.Maximum != maximum || thumb.ActualWidth is < 14 or > 16 ||
            track.ActualWidth <= thumb.ActualWidth || Math.Abs(thumb.TranslatePoint(default, track).X - expected) > 1.5)
            throw new InvalidOperationException($"Incorrect travel or thumb size for {slider.Name} at {slider.Value}.");
    }
}
