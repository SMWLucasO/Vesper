using System.IO;
using System.Net;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media.Imaging;
using Vesper;
using Vesper.Core;
using Vesper.Player;

internal static class LibraryChecks
{
    private const string TvName = "Hisense 50A72NQ";

    public static Video Verify(PreviewFixture previews, string? thumbnail)
    {
        CheckSearch(previews);
        CheckDialogs(previews);
        CheckReceivers(previews);

        var window = previews.Window;
        var local = previews.Sample();
        PreviewFixture.SelectFilm(window, local, showBitrate: true);
        if (thumbnail != null) window.VideoFrame.Source = new BitmapImage(new Uri(Path.GetFullPath(thumbnail)));
        previews.Render("selected");
        if (!window.Play.IsEnabled || window.OpenText.Text != "Change file" ||
            window.Masthead.Visibility == Visibility.Visible || window.CaptionBrand.Visibility != Visibility.Visible)
            throw new InvalidOperationException("The selected video did not switch to the compact caption and play action.");
        window.PlayingOn.Text = TvName;
        CheckShortcuts(previews);
        return local;
    }

    private static void CheckSearch(PreviewFixture previews)
    {
        var window = previews.Window;
        // Show the native searching state without invoking network discovery.
        window.ScanText.Text = "Scanning…";
        window.ScanButton.IsEnabled = window.ManualButton.IsEnabled = false;
        previews.Render("scanning");
        window.ScanButton.IsEnabled = window.ManualButton.IsEnabled = true;
        window.ScanText.Text = "Rescan";
        window.EmptyTitle.Text = "No TVs found";
        window.EmptyDetail.Text = "Enable Content Sharing on your TV, then select Rescan.";
        previews.Render("empty");
        if (window.Title != "Vesper" || window.Masthead.Visibility != Visibility.Visible ||
            window.Landscape.ImageSource.Width < 1000)
            throw new InvalidOperationException("Vesper artwork is missing.");
    }

    private static void CheckReceivers(PreviewFixture previews)
    {
        var window = previews.Window;
        window.Empty.Visibility = Visibility.Collapsed;
        window.Devices.Items.Add(new Receiver(TvName, IPAddress.Parse("192.168.1.34"), ReceiverKind.Dlna,
            new Uri("http://192.168.1.34")));
        window.Devices.Items.Add(new Receiver("Living Room", IPAddress.Parse("192.168.1.18"), ReceiverKind.Cast,
            new Uri("cast://192.168.1.18:8009")));
        window.Devices.SelectedIndex = 0;
        previews.SaveImage(window.Surface, 694, 414, "ready-compact");
        DesignChecks.Ready(window);
        previews.Render("ready");
        DesignChecks.Ready(window);
    }

    private static void CheckDialogs(PreviewFixture previews)
    {
        var guide = new SetupGuide();
        foreach (var page in new[] { guide.Television, guide.Films, guide.Sharing, guide.Keys })
        {
            page.IsChecked = true;
            previews.SaveImage((UIElement)guide.Content, (int)guide.Width, (int)guide.Height, "help-" + page.Name);
            DesignChecks.Tab(page);
        }
        CheckPrompt(previews, "prompt", "Add a receiver", "Enter the local IPv4 address shown in your TV or Chromecast network settings.",
            "Find TV", "192.168.1.25");
        CheckPrompt(previews, "prompt-link", "Paste a video link",
            "The TV opens direct video URLs. For supported web pages, yt-dlp saves one public video temporarily on this PC before playback. Use links you trust and have permission to play.",
            "Use link", "https://example.org/film.mp4");
        CheckPrompt(previews, "prompt-time", "Start at a time",
            "Enter minutes and seconds or hours, minutes and seconds. Use 0:00 to start over.", "Set time", "1:02:13");
    }

    private static void CheckPrompt(PreviewFixture previews, string name, string title,
        string detail, string action, string input)
    {
        var prompt = new Prompt(null, title, detail, action, input);
        previews.SaveAtDesiredHeight((UIElement)prompt.Content, (int)prompt.Width, name);
        if (prompt.Input.Text != input || prompt.InputBox.ActualHeight is < 36 or > 40 ||
            !prompt.Confirm.IsDefault || !prompt.Cancel.IsCancel)
            throw new InvalidOperationException($"Unexpected field or keyboard actions in {name}.");
    }

    private static void CheckShortcuts(PreviewFixture previews)
    {
        var window = previews.Window;
        var editor = new TextBox();
        window.Surface.Children.Add(editor);
        if (window.OwnsShortcut(editor) || !window.OwnsShortcut(window.Play))
            throw new InvalidOperationException("Window shortcuts must not intercept text editing.");
        window.Surface.Children.Remove(editor);
        window.SetStartTime("1:99");
        previews.Render("warning");
        DesignChecks.DismissWarning(window);
        window.SetStartTime("1:02:13");
        if (window.PlayLabel.Text != "Resume from 1:02:13")
            throw new InvalidOperationException($"Expected a resume action at 1:02:13. Found ‘{window.PlayLabel.Text}’.");
        window.SetStartTime("0:00");
    }
}
