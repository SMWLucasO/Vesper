using System.IO;
using System.Windows;
using Vesper.Cast;
using Vesper.Dlna;
using Vesper.Player;

namespace Vesper;

public partial class App : Application
{
    private readonly CancellationTokenSource shutdown = new();

    protected override void OnExit(ExitEventArgs e)
    {
        shutdown.Cancel();
        shutdown.Dispose();
        base.OnExit(e);
    }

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
        var token = shutdown.Token;
        _ = Task.Run(() => TvAudioOutput.RecoverAsync(token), token);
        window.Show();
    }
}
