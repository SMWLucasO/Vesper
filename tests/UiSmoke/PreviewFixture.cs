using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Vesper;
using Vesper.Player;

// All windows stay disconnected. Rendering uses only their WPF visual trees.
internal sealed class PreviewFixture(DirectoryInfo output, int? requestedWidth, int? requestedHeight)
{
    public MainWindow Window { get; } = new([]);

    public void Render(string name) => Render(Window, name);

    public void Render(MainWindow source, string name)
    {
        source.Surface.Background = source.Background;
        SaveImage(source.Surface, requestedWidth ?? (int)Window.Width, requestedHeight ?? (int)Window.Height, name);
    }

    public void SaveAtDesiredHeight(UIElement content, int panelWidth, string name)
    {
        content.Measure(new Size(panelWidth, double.PositiveInfinity));
        SaveImage(content, panelWidth, (int)Math.Ceiling(content.DesiredSize.Height), name);
    }

    public void SaveImage(UIElement surface, int width, int height, string name)
    {
        surface.Measure(new Size(width, height));
        surface.Arrange(new Rect(0, 0, width, height));
        surface.UpdateLayout();
        var bmp = new RenderTargetBitmap(width, height, 96, 96, PixelFormats.Pbgra32);
        bmp.Render(surface);
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(bmp));
        using var file = File.Create(Path.Combine(output.FullName, name + ".png"));
        encoder.Save(file);
    }

    public Video Sample()
    {
        // Only metadata is needed by these disconnected UI checks.
        string path = Path.Combine(output.FullName, $"{Guid.NewGuid():N}.mp4");
        using var file = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.Read, 1, FileOptions.DeleteOnClose);
        file.SetLength(1);
        return Video.Open(path);
    }

    public static void SelectFilm(MainWindow source, Video local, bool showBitrate)
    {
        source.SelectVideo(local);
        source.VideoTitle.Text = "Midnight in Iceland.mkv";
        source.VideoDetail.Text = "MKV   ·   2160p   ·   1:52:15   ·   34.2 GB" + (showBitrate ? "   ·   40.6 Mbps" : "");
    }
}
