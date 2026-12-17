using System.IO;
using System.Windows;
using System.Windows.Threading;
using Vesper;

internal static class Program
{
    [STAThread]
    public static int Main(string[] args)
    {
        TvAudioChecks.Run();
        var app = new App { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        app.InitializeComponent();
        if (args is ["--verify", var path]) return CheckPlayer(path);

        DesignChecks.Palette();
        var output = Directory.CreateDirectory(args.FirstOrDefault() ?? "artifacts/ui");
        var previews = new PreviewFixture(output,
            args.Length > 1 ? int.Parse(args[1]) : null,
            args.Length > 2 ? int.Parse(args[2]) : null);
        var local = LibraryChecks.Verify(previews, args.ElementAtOrDefault(3));
        new PlaybackChecks(previews).Verify(local);
        SoundChecks.Verify(local, previews.Render);
        Console.WriteLine(output.FullName);
        return 0;
    }

    private static int CheckPlayer(string path)
    {
        int exitCode = 1;
        var dispatcher = Dispatcher.CurrentDispatcher;
        SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(dispatcher));
        dispatcher.InvokeAsync(async () =>
        {
            try
            {
                await PlayerCheck.VerifyAsync(Path.GetFullPath(path));
                exitCode = 0;
            }
            catch (Exception ex) { Console.Error.WriteLine(ex); }
            finally { dispatcher.BeginInvokeShutdown(DispatcherPriority.Background); }
        });
        Dispatcher.Run();
        return exitCode;
    }
}
