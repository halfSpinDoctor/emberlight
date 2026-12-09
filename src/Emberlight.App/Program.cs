using Emberlight.App.Upscaling;

namespace Emberlight.App;

/// <summary>Entry point. The same exe is also the upscaling worker (see <see cref="TileWorkerProcess"/>), which must not start WPF.</summary>
public static class Program
{
    [STAThread]
    public static int Main(string[] args)
    {
        if (args.Length == 1 && args[0] == TileWorkerProcess.WorkerArgument) return TileWorkerProcess.RunWorker();
        var app = new App();
        app.InitializeComponent();
        return app.Run();
    }
}
