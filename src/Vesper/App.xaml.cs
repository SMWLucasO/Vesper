using System.IO;
using System.Windows;
using Vesper.Cast;
using Vesper.Dlna;

namespace Vesper;

public partial class App : Application
{
    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        var settings = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "Vesper", "receiver.txt");
        var window = new MainWindow([new DlnaProvider(), new CastProvider()], settings);
        window.Loaded += async (_, _) =>
        {
            if (e.Args is [var path]) window.OpenFile(path);
            await window.ScanAsync();
        };
        window.Show();
    }
}
