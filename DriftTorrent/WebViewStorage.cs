using System.Diagnostics;

namespace DriftTorrent;

// A WebView2 browser can keep its data folder locked for several seconds after
// its owner exits. The UI is stateless. All torrent data lives outside this cache.
internal static class WebViewStorage
{
    const string Marker = "browser.pid";

    internal static string Select(string root)
    {
        var primary = Path.Combine(root, "WebView");
        // Reuse the primary directory as soon as possible and bound disk usage even
        // if the user repeatedly exits and immediately reopens the application.
        for (var i = 0; i < 6; i++) {
            var folder = i == 0 ? primary : primary + "-" + i;
            if (!StillRunning(folder)) return folder;
        }
        return primary;
    }

    static bool StillRunning(string folder)
    {
        try {
            var file = Path.Combine(folder, Marker);
            if (!File.Exists(file) || !int.TryParse(File.ReadAllText(file), out var id) || id <= 0)
                return false;
            using var process = Process.GetProcessById(id);
            return !process.HasExited && process.ProcessName.Equals("msedgewebview2", StringComparison.OrdinalIgnoreCase);
        } catch (Exception ex) when (ex is ArgumentException or InvalidOperationException
            or System.ComponentModel.Win32Exception or IOException or UnauthorizedAccessException) {
            return false;
        }
    }

    internal static void Remember(string folder, uint browserId)
    {
        try { File.WriteAllText(Path.Combine(folder, Marker), browserId.ToString()); }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }
}
