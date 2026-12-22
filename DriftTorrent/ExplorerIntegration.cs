using System.Runtime.InteropServices;
using Microsoft.Win32;

namespace DriftTorrent;

internal static class ExplorerIntegration
{
    const string Classes = @"Software\Classes\";
    const string App = Classes + @"Applications\DriftTorrent.exe";
    const string Type = "Drift.Torrent";
    const string ProgId = Classes + Type;
    const string OpenWith = Classes + @".torrent\OpenWithProgids";
    const string Verb = Classes + @"SystemFileAssociations\.torrent\shell\Drift";
    const string Open = @"\shell\open\command";
    static readonly string Exe = Application.ExecutablePath;
    static readonly string Command = $"\"{Exe}\" \"%1\"";

    [DllImport("shell32.dll")]
    static extern void SHChangeNotify(uint eventId, uint flags, IntPtr item1, IntPtr item2);

    static bool IsOurCommand(string key)
    {
        using var value = Registry.CurrentUser.OpenSubKey(key);
        return string.Equals(value?.GetValue("") as string, Command, StringComparison.OrdinalIgnoreCase);
    }

    public static bool Enabled => IsOurCommand(Verb + @"\command") && IsOurCommand(App + Open);

    public static void SetEnabled(bool enabled)
    {
        if (!Path.GetFileName(Exe).Equals("DriftTorrent.exe", StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("Настройте интеграцию из приложения DriftTorrent.exe.");
        static void Write(string path, string key, string value) {
            using var entry = Registry.CurrentUser.CreateSubKey(path);
            entry.SetValue(key, value, RegistryValueKind.String);
        }
        if (enabled) {
            // Register as an option, leaving the default handler and UserChoice untouched.
            Write(App, "FriendlyAppName", "DriftTorrent");
            Write(App + Open, "", Command);
            Write(App + @"\SupportedTypes", ".torrent", "");
            Write(ProgId, "", "Торрент-файл DriftTorrent");
            Write(ProgId + @"\DefaultIcon", "", $"\"{Exe}\",0");
            Write(ProgId + Open, "", Command);
            Write(OpenWith, Type, "");
            Write(Verb, "", "Открыть в DriftTorrent");
            Write(Verb, "Icon", $"\"{Exe}\",0");
            Write(Verb, "MultiSelectModel", "Document");
            Write(Verb + @"\command", "", Command);
        } else {
            if (IsOurCommand(Verb + @"\command")) Registry.CurrentUser.DeleteSubKeyTree(Verb, false);
            if (IsOurCommand(App + Open)) Registry.CurrentUser.DeleteSubKeyTree(App, false);
            if (IsOurCommand(ProgId + Open)) {
                using var options = Registry.CurrentUser.OpenSubKey(OpenWith, writable:true);
                options?.DeleteValue(Type, false);
                Registry.CurrentUser.DeleteSubKeyTree(ProgId, false);
            }
        }
        SHChangeNotify(0x08000000, 0, IntPtr.Zero, IntPtr.Zero); // SHCNE_ASSOCCHANGED
    }
}
