namespace DriftTorrent;

internal static class Program
{
    [STAThread]
    private static void Main(string[] args)
    {
        ApplicationConfiguration.Initialize();
        var root = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Drift");
        try {
            if (args is ["--register"] or ["--unregister"]) {
                ExplorerIntegration.SetEnabled(args[0] == "--register");
                return;
            }
            string? source = args.FirstOrDefault();
            if (source != null && !source.StartsWith("magnet:", StringComparison.OrdinalIgnoreCase))
                source = Path.GetFullPath(source);
            using var single = new Mutex(true, @"Local\" + LaunchChannel.Name, out bool first);
            if (!first) {
                LaunchChannel.Forward(source);
                return;
            }
            // Keep the installer from replacing files while the client runs in the tray.
            using var installationGuard = new Mutex(false, @"Local\DriftTorrent.Desktop");
            using var window = new MainWindow(root, source);
            using var shutdown = new CancellationTokenSource();
            window.Shown += async (_,_) => {
                try { await LaunchChannel.ListenAsync(window.OpenRequest, shutdown.Token); }
                catch (Exception ex) { MessageBox.Show(window, ex.Message, "Ошибка открытия файлов из Проводника"); }
            };
            window.FormClosed += (_,_) => shutdown.Cancel();
            Application.Run(window);
        } catch (Exception ex) {
            MessageBox.Show(ex.Message, "Не удалось запустить DriftTorrent", MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
    }
}
