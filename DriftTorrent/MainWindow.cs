using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text.Json;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.WinForms;

namespace DriftTorrent;

internal sealed class MainWindow : Form
{
    // .localhost avoids network resolution when WebView2 navigates to our embedded UI.
    const string Origin = "https://drift.localhost/";
    readonly string root;
    readonly Queue<string> incoming = new();
    readonly ContextMenuStrip trayMenu = new();
    readonly NotifyIcon tray = new();
    readonly Library library;
    readonly WebView2 web = new() { Dock = DockStyle.Fill };
    readonly System.Windows.Forms.Timer timer = new() { Interval = 1000 };
    readonly SemaphoreSlim gate = new(1);
    bool ready, closing, stopped, exitRequested;
    bool explorerEnabled;
    Source? pending;
    string? alternateFolder;
    readonly Func<string, string?> pickFolder;
    internal CoreWebView2 Browser => web.CoreWebView2;
    internal Library Library => library;
    internal NotifyIcon TrayIcon => tray;

    public MainWindow(string root, string? initialSource = null, bool localOnly = false,
        Func<string, string?>? pickFolder = null)
    {
        this.root = root;
        if (!string.IsNullOrWhiteSpace(initialSource)) incoming.Enqueue(initialSource);
        explorerEnabled = ExplorerIntegration.Enabled;
        this.pickFolder = pickFolder ?? ShowFolderPicker;
        Text = "DriftTorrent";
        Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath);
        AutoScaleMode = AutoScaleMode.Dpi;
        AutoScaleDimensions = new SizeF(96, 96);
        StartPosition = FormStartPosition.CenterScreen;
        MinimumSize = new Size(850, 550);
        Size = new Size(1220, 776);
        library = new Library(root, localOnly);
        ApplyTheme();
        Controls.Add(web);
        Resize += (_, _) => {
            SetBorders();
            if (ready && !closing) Send(new { kind = "window", maximized = WindowState == FormWindowState.Maximized });
        };
        SetBorders();
        trayMenu.Items.Add("Открыть DriftTorrent", null, (_, _) => RestoreWindow());
        trayMenu.Items.Add(new ToolStripSeparator());
        trayMenu.Items.Add("Выйти из DriftTorrent", null, (_, _) => Quit());
        tray.Text = "DriftTorrent";
        tray.Icon = Icon ?? SystemIcons.Application;
        tray.ContextMenuStrip = trayMenu;
        tray.MouseClick += (_, e) => { if (e.Button == MouseButtons.Left) RestoreWindow(); };
        tray.Visible = true;
        Shown += OnShown;
        FormClosing += OnClosing;
        timer.Tick += Tick;
    }

    internal void OpenRequest(string source)
    {
        if (closing) return;
        if (!string.IsNullOrWhiteSpace(source)) incoming.Enqueue(source);
        RestoreWindow();
    }

    void RestoreWindow()
    {
        if (closing) return;
        Show();
        if (WindowState == FormWindowState.Minimized) WindowState = FormWindowState.Normal;
        Activate();
        if (ready) RefreshUi();
    }

    internal void Quit()
    {
        exitRequested = true;
        Close();
    }

    void ApplyTheme()
    {
        BackColor = library.Settings.Light ? Color.FromArgb(247, 248, 252) : Color.FromArgb(18, 20, 28);
        web.DefaultBackgroundColor = BackColor;
    }

    // Keep the native resizable window, taskbar and Snap behavior with a custom caption.
    void SetBorders()
    {
        int border = WindowState == FormWindowState.Maximized ? 0 : LogicalToDeviceUnits(4);
        if (Padding.Left != border) Padding = new Padding(border);
    }

    [StructLayout(LayoutKind.Sequential)]
    struct Rect { public int Left, Top, Right, Bottom; }

    protected override void WndProc(ref Message msg)
    {
        const int CalcSize = 0x83, HitTest = 0x84;
        if (msg.Msg == CalcSize && msg.WParam != IntPtr.Zero) {
            if (IsZoomed(msg.HWnd)) {
                var rect = Marshal.PtrToStructure<Rect>(msg.LParam);
                var area = Screen.FromHandle(msg.HWnd).WorkingArea;
                rect.Left = area.Left; rect.Top = area.Top; rect.Right = area.Right; rect.Bottom = area.Bottom;
                Marshal.StructureToPtr(rect, msg.LParam, false);
            }
            msg.Result = IntPtr.Zero;
            return;
        }
        if (msg.Msg == HitTest && WindowState == FormWindowState.Normal) {
            var p = PointToClient(new Point((short)(long)msg.LParam, (short)((long)msg.LParam >> 16)));
            int n = Padding.Left;
            bool l = p.X < n, r = p.X >= Width - n, t = p.Y < n, b = p.Y >= Height - n;
            msg.Result = (IntPtr)(t ? l ? 13 : r ? 14 : 12 : b ? l ? 16 : r ? 17 : 15 : l ? 10 : r ? 11 : 1);
            return;
        }
        base.WndProc(ref msg);
    }

    [DllImport("user32.dll")]
    static extern bool IsZoomed(IntPtr handle);

    async void OnShown(object? sender, EventArgs e)
    {
        await gate.WaitAsync();
        try {
            var webFolder = WebViewStorage.Select(root);
            var env = await CoreWebView2Environment.CreateAsync(null, webFolder);
            await web.EnsureCoreWebView2Async(env);
            WebViewStorage.Remember(webFolder, Browser.BrowserProcessId);
            var options = Browser.Settings;
            options.AreDevToolsEnabled = false;
            options.AreDefaultContextMenusEnabled = false;
            options.IsStatusBarEnabled = false;
            options.IsZoomControlEnabled = false;
            options.IsPinchZoomEnabled = false;
            options.IsNonClientRegionSupportEnabled = true;
            options.AreBrowserAcceleratorKeysEnabled = false;
            Browser.NavigationStarting += (_, a) => a.Cancel = a.Uri != Origin;
            Browser.NewWindowRequested += (_, a) => a.Handled = true;
            Browser.PermissionRequested += (_, a) => a.State = CoreWebView2PermissionState.Deny;
            Browser.AddWebResourceRequestedFilter("*", CoreWebView2WebResourceContext.All);
            Browser.WebResourceRequested += (_, a) => {
                var name = a.Request.Uri.StartsWith(Origin, StringComparison.Ordinal)
                    ? a.Request.Uri[Origin.Length..] : "denied";
                if (name == "") name = "index.html";
                string mime = Path.GetExtension(name) switch {
                    ".html" => "text/html", ".js" => "text/javascript",
                    ".css" => "text/css", ".svg" => "image/svg+xml", _ => "text/plain"
                };
                var stream = typeof(MainWindow).Assembly.GetManifestResourceStream("DriftTorrent.UI." + name);
                a.Response = stream == null
                    ? env.CreateWebResourceResponse(null, 404, "Not Found", "")
                    : env.CreateWebResourceResponse(stream, 200, "OK", $"Content-Type: {mime}; charset=utf-8\r\nCache-Control: no-store");
            };
            Browser.WebMessageReceived += (_, a) => {
                if (a.Source != Origin || closing) return;
                string json = a.WebMessageAsJson;
                // Show native pickers outside of WebView's event callback.
                BeginInvoke(() => Receive(json));
            };
            Browser.Navigate(Origin);
        } catch (Exception ex) {
            MessageBox.Show(this, "Проверьте установку Microsoft Edge WebView2.\n" + ex.Message, "Ошибка запуска");
            Quit();
        } finally { gate.Release(); }
    }

    // Start with the saved catalog. Between entries let user commands run, including
    // pausing or removing a torrent that hasn't been attached to MonoTorrent yet.
    async Task RestoreQueueAsync()
    {
        foreach (var item in library.Items.ToArray()) {
            await gate.WaitAsync();
            try {
                if (closing) return;
                await library.RestoreEntryAsync(item);
            } finally { gate.Release(); }
            await Task.Yield();
        }
        if (!closing && Visible) RefreshUi();
    }

    void Send(object message)
    {
        if (!closing && web.CoreWebView2 != null)
            Browser.PostWebMessageAsJson(JsonSerializer.Serialize(message, Library.Json));
    }

    string? ShowFolderPicker(string path)
    {
        using var dialog = new FolderBrowserDialog {
            Description = "Папка загрузки", UseDescriptionForTitle = true,
            InitialDirectory = path, ShowNewFolderButton = true
        };
        return dialog.ShowDialog(this) == DialogResult.OK ? dialog.SelectedPath : null;
    }

    void RefreshUi()
    {
        var rows = library.Items.Select(i => i.Snapshot()).ToArray();
        Send(new { kind = "state", rows, settings = library.Settings, categories = library.Categories,
            hasIncoming = incoming.Count > 0 && pending == null, explorerEnabled,
            disk = DiskSpace.Read(library.Settings.Folder),
            alternateDisk = alternateFolder != null ? DiskSpace.Read(alternateFolder) : null,
            down = library.Engine.TotalDownloadRate, up = library.Engine.TotalUploadRate,
            maximized = WindowState == FormWindowState.Maximized });
    }

    async void Tick(object? sender, EventArgs e)
    {
        if (closing || !gate.Wait(0)) return;
        try {
            await library.StopCompletedAsync();
            if (Visible && WindowState != FormWindowState.Minimized) RefreshUi();
        } catch (Exception ex) { Send(new { kind = "error", error = ex.Message }); }
        finally { gate.Release(); }
    }

    async void Receive(string json)
    {
        if (closing) return;
        await gate.WaitAsync();
        int seq = 0;
        try {
            if (closing) return;
            using var doc = JsonDocument.Parse(json);
            var data = doc.RootElement;
            seq = data.GetProperty("seq").GetInt32();
            var command = data.GetProperty("command").GetString()!;
            object? result = await Dispatch(command, data);
            if (closing) return;
            if (command != "files" && command != "window") RefreshUi();
            Send(new { kind = "reply", seq, result });
        } catch (Exception ex) {
            Send(new { kind = "reply", seq, error = ex.Message });
        } finally { gate.Release(); }
    }

    async Task<object?> Dispatch(string command, JsonElement data)
    {
        string TextOf(string field) => data.GetProperty(field).GetString()!;
        Entry Selected() => library.Get(TextOf("id"));
        async Task<object> Preview(string value) {
            pending = value.StartsWith("magnet:", StringComparison.OrdinalIgnoreCase)
                ? Source.FromMagnet(value) : await Source.ReadAsync(value);
            return pending.Preview();
        }
        switch (command) {
            case "ready":
                if (!ready && library.Items.Count > 0) _ = RestoreQueueAsync();
                ready = true;
                timer.Start();
                break;
            case "next":
                if (pending == null && incoming.TryDequeue(out var source)) return await Preview(source);
                break;
            case "window":
                switch (TextOf("action")) {
                    case "min": WindowState = FormWindowState.Minimized; break;
                    case "max": WindowState = WindowState == FormWindowState.Maximized
                        ? FormWindowState.Normal : FormWindowState.Maximized; break;
                    case "close": Close(); break;
                }
                break;
            case "pick":
                using (var dialog = new OpenFileDialog { Title = "Открыть торрент", Filter = "Торрент-файлы (*.torrent)|*.torrent" }) {
                    if (dialog.ShowDialog(this) == DialogResult.OK) return await Preview(dialog.FileName);
                }
                break;
            case "magnet":
                pending = Source.FromMagnet(TextOf("value"));
                return pending.Preview();
            case "drop":
                pending = await Source.ReadAsync(Convert.FromBase64String(TextOf("bytes")));
                return pending.Preview();
            case "folder":
                var path = pickFolder(TextOf("folder"));
                if (pending != null && path != null) alternateFolder = path;
                return path;
            case "add":
                if (pending == null || pending.Id != TextOf("id")) throw new InvalidOperationException("Выберите торрент заново.");
                var added = await library.AddAsync(pending, TextOf("folder"), TextOf("category"),
                    data.GetProperty("paused").GetBoolean(), data.GetProperty("excluded").Deserialize<int[]>()!);
                pending = null;
                alternateFolder = null;
                return added.Id;
            case "cancel": pending = null; alternateFolder = null; break;
            case "pause": case "resume":
                await library.SetPausedAsync(Selected(), command == "pause");
                break;
            case "pauseAll": case "resumeAll":
                foreach (var item in library.Items.Where(x => command == "pauseAll" ? !x.Paused : x.Paused))
                    await library.SetPausedAsync(item, command == "pauseAll");
                break;
            case "remove":
                await library.RemoveAsync(Selected());
                break;
            case "open":
                var entry = Selected();
                var dir = entry.Manager?.ContainingDirectory;
                if (!Directory.Exists(dir)) dir = entry.Folder;
                if (!Directory.Exists(dir)) throw new DirectoryNotFoundException("Папка загрузки не найдена.");
                Process.Start(new ProcessStartInfo("explorer.exe") { ArgumentList = { dir } });
                break;
            case "files":
                var selected = Selected();
                await library.RestoreEntryAsync(selected);
                return selected.Manager?.Files.Select(f => new {
                    name = f.Path, size = f.Length, progress = f.BitField.PercentComplete,
                    skipped = f.Priority == MonoTorrent.Priority.DoNotDownload
                }).ToArray();
            case "category":
                library.ChangeCategory(TextOf("oldName"), TextOf("newName"));
                break;
            case "move":
                Selected().Category = TextOf("category");
                library.Save();
                break;
            case "settings":
                await library.ConfigureAsync(data.GetProperty("settings").Deserialize<Preferences>(Library.Json)!);
                ApplyTheme();
                if (data.TryGetProperty("explorerEnabled", out var integration) && integration.GetBoolean() != explorerEnabled) {
                    ExplorerIntegration.SetEnabled(integration.GetBoolean());
                    explorerEnabled = ExplorerIntegration.Enabled;
                }
                break;
            default: throw new ArgumentException("Неизвестная команда.");
        }
        return null;
    }

    async void OnClosing(object? sender, FormClosingEventArgs e)
    {
        if (stopped) return;
        e.Cancel = true;
        if (closing) return;
        if (!exitRequested && e.CloseReason == CloseReason.UserClosing) {
            Hide();
            return;
        }
        closing = true;
        timer.Stop();
        tray.Visible = false;
        tray.Dispose();
        trayMenu.Dispose();
        Hide();
        await gate.WaitAsync();
        try { await library.DisposeAsync(); }
        catch (Exception ex) { MessageBox.Show(ex.Message, "Ошибка сохранения DriftTorrent"); }
        finally {
            gate.Release();
            stopped = true;
            timer.Dispose();
            BeginInvoke(Close);
        }
    }
}
