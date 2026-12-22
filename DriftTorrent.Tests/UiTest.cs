using DriftTorrent;
using Microsoft.Web.WebView2.Core;
using MonoTorrent;
using MonoTorrent.BEncoding;

static class UiTest
{
    const string Out = "artifacts";
    public static void Run()
    {
        Application.EnableVisualStyles();
        Application.SetHighDpiMode(HighDpiMode.PerMonitorV2);
        var temp = Directory.CreateTempSubdirectory("DriftTorrent-UI-").FullName;
        Directory.CreateDirectory(Out);
        string? picked = null;
        using var window = new MainWindow(temp, localOnly:true, pickFolder: _ => picked) { ShowInTaskbar = false };
        window.Shown += async (_,_) => {
            try {
                using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(20));
                while (window.Browser == null || (await window.Browser.ExecuteScriptAsync(
                    "!!document.querySelector('.empty')")) != "true")
                    await Task.Delay(100,timeout.Token);
                if (window.Browser.Source != "https://drift.localhost/")
                    throw new Exception("Unexpected local UI origin");
                var primary = Path.Combine(temp, "WebView");
                if (WebViewStorage.Select(temp) == primary)
                    throw new Exception("A rapid restart would block on the previous browser");
                Console.WriteLine("OK  Skip cache while its WebView2 browser is still active");
                async Task Click(string selector) {
                    var result = await window.Browser.ExecuteScriptAsync(
                        "(function(){document.querySelector('" + selector + "').click();return true;})()");
                    if (result != "true") throw new Exception("Missing: " + selector);
                    await Task.Delay(280);
                }
                async Task Shot(string name) {
                    await Task.Delay(350);
                    using var stream = File.Create(Path.Combine(Out, name+".png"));
                    await window.Browser.CapturePreviewAsync(CoreWebView2CapturePreviewImageFormat.Png,stream);
                    Console.WriteLine("OK  "+name);
                }
                async Task Check(string condition, string message) {
                    for (var i=0; i<40; i++) {
                        if (await window.Browser.ExecuteScriptAsync("!!("+condition+")") == "true") {
                            Console.WriteLine("OK  "+message);
                            return;
                        }
                        await Task.Delay(100);
                    }
                    throw new Exception(message);
                }
                await Shot("empty");
                await Click("[data-cmd=addMenu]");
                await Click("#menu [data-cmd=magnet]");
                await window.Browser.ExecuteScriptAsync("document.querySelector('#magnet').value='invalid'");
                await Click("[data-cmd=submit]");
                if (await window.Browser.ExecuteScriptAsync("!!document.querySelector('#problem').textContent") != "true")
                    throw new Exception("Missing error for invalid magnet");
                await Click("dialog [data-cmd=cancel]");
                var folder = Path.Combine(temp,"Files");
                var other = Path.Combine(temp, "Другая папка");
                await window.Library.ConfigureAsync(window.Library.Settings with {Folder=folder});
                if (Directory.Exists(folder) || DiskSpace.Read(folder) is not { Total: >0, Free: >0 })
                    throw new Exception("Disk of a missing directory");
                await Click("[data-cmd=addMenu]");
                await Click("#menu [data-cmd=magnet]");
                await window.Browser.ExecuteScriptAsync("document.querySelector('#magnet').value='magnet:?xt=urn:btih:1234567890123456789012345678901234567890&dn=Example'");
                await Click("[data-cmd=submit]");
                await Check("$('#space .remaining b')?.textContent==='—'", "Unknown magnet size");
                await Click("dialog [data-cmd=cancel]");
                // Metadata-only example. Never start or allocate an 18 GiB download.
                BEncodedDictionary FileInfo(string name, int gib) => new() {
                    ["length"] = new BEncodedNumber(gib * 1024L * 1024 * 1024), ["path"] = new BEncodedList { new BEncodedString(name) }
                };
                var example = new BEncodedDictionary {
                    ["info"] = new BEncodedDictionary {
                        ["name"] = new BEncodedString("Пример раздачи"), ["piece length"] = new BEncodedNumber(8 * 1024 * 1024),
                        ["pieces"] = new BEncodedString(new byte[18 * 128 * 20]),
                        ["files"] = new BEncodedList { FileInfo("Альбом 1.zip",16), FileInfo("Альбом 2.zip",2) }
                    }
                };
                var sample = Convert.ToBase64String(example.Encode());
                await window.Browser.ExecuteScriptAsync("rpc('drop',{bytes:'"+sample+"'}).then(preview);void 0");
                await Check("$('#space .remaining b')?.textContent===size(state.disk.free-18*1024**3)","Remaining space");
                await Shot("space");
                await Click("summary");
                await Click(".filelist input");
                await Check("$('#space .remaining b').textContent===size(state.disk.free-2*1024**3)","Partial selection recalculation");
                await Click("[data-cmd=otherFolder]");
                await Check("folder===state.settings.folder","Picker cancel preserves default");
                var second = DriveInfo.GetDrives().FirstOrDefault(d => d.DriveType == DriveType.Fixed && d.IsReady &&
                    d.Name != Path.GetPathRoot(folder));
                if (second != null) {
                    picked = second.Name;
                    await Click("[data-cmd=otherFolder]");
                    await Check("$('#space .space-header b').textContent==='Диск "+second.Name[0]+":' && $('#space .remaining b').textContent===size(state.alternateDisk.free-2*1024**3)", "Second volume and selection");
                    await Shot("other-disk");
                    await Click("[data-cmd=defaultFolder]");
                    await Check("folder===state.settings.folder && $('#space .remaining b').textContent===size(state.disk.free-2*1024**3)", "Return to default");
                }
                await window.Browser.ExecuteScriptAsync("pending.selectedBytes=state.disk.total+1234;renderSpace()");
                await Check("!!$('#space .short b')","Space shortage warning");
                await Click("dialog [data-cmd=cancel]");
                string[] names = ["DriftTorrent Test • Фотографии.zip", "Тестовый файл.mp4", "Пример.iso"];
                foreach (var name in names) {
                    var path = Path.Combine(temp,name);
                    await File.WriteAllBytesAsync(path, new byte[256000]);
                    var torrent = Path.Combine(temp,name+".torrent");
                    await new TorrentCreator(TorrentType.V1Only).CreateAsync(new TorrentFileSource(path),torrent);
                    var data = Convert.ToBase64String(await File.ReadAllBytesAsync(torrent));
                    await window.Browser.ExecuteScriptAsync("rpc('drop',{bytes:'"+data+"'}).then(preview);void 0");
                    await Task.Delay(450);
                    await Check("folder===state.settings.folder && $('#space .incoming b')?.textContent===size(256000)", "New source starts at default");
                    await Click("#start");
                    if (name == names[0]) {
                        picked = other;
                        await Click("[data-cmd=otherFolder]");
                        await Click("[data-cmd=defaultFolder]");
                        await Click("[data-cmd=otherFolder]");
                        await Click("summary");
                        await Click(".filelist input");
                        if (await window.Browser.ExecuteScriptAsync("document.querySelector('[type=submit]').disabled") != "true")
                            throw new Exception("Empty file selection can be submitted");
                        await Click(".filelist input");
                        await Shot("preview");
                    }
                    await Click("[data-cmd=submit]");
                }
                if (window.Library.Items.Count != 3 || window.Library.Items.Any(e => !e.Paused))
                    throw new Exception("Failed to add paused files");
                if (window.Library.Items.Last().Folder != other || window.Library.Items.First().Folder != folder
                    || window.Library.Settings.Folder != folder)
                    throw new Exception("Per-torrent folder or default not respected");
                await Task.Delay(3000);
                await Shot("queue");
                await window.Browser.ExecuteScriptAsync("document.querySelector('#search').value='zip';renderQueue()");
                if (await window.Browser.ExecuteScriptAsync("document.querySelectorAll('.row').length") != "1")
                    throw new Exception("Search did not find exactly one file");
                await Click("[data-cmd=clear]");
                await Click(".row [data-cmd=itemMenu]");
                await Click("#menu [data-cmd=details]");
                await Shot("details");
                await Click("dialog [data-cmd=remove]");
                await Click("[data-cmd=submit]");
                if (window.Library.Items.Count != 2) throw new Exception("Remove failed");
                await Click("[data-cmd=settings]");
                await Click("#light");
                await Click("#compact");
                await Shot("settings");
                await Click("[data-cmd=submit]");
                window.Size = window.MinimumSize;
                await Task.Delay(3200);
                await Shot("compact");
                if (!window.Library.Settings.Light || !window.Library.Settings.Compact)
                    throw new Exception("Settings not applied");
                var channel = "DriftTorrent.Tests."+Guid.NewGuid().ToString("N");
                using var stop = new CancellationTokenSource();
                var listen = LaunchChannel.ListenAsync(window.OpenRequest,stop.Token,channel);
                await Click("[data-cmd=close]");
                if (window.Visible || window.IsDisposed || !window.TrayIcon.Visible || window.TrayIcon.Icon == null)
                    throw new Exception("Close to tray failed");
                window.TrayIcon.ContextMenuStrip!.Items[0].PerformClick();
                if (!window.Visible) throw new Exception("Tray menu restore failed");
                Console.WriteLine("OK  Restore from tray menu");
                await Click("[data-cmd=close]");
                await Task.Run(() => LaunchChannel.Forward(null,channel));
                await Task.Delay(300);
                if (!window.Visible) throw new Exception("Second launch did not restore the window");
                await Click("[data-cmd=close]");
                foreach (var name in names.Take(2))
                    await Task.Run(() => LaunchChannel.Forward(Path.Combine(temp,name+".torrent"),channel));
                await Check("$('.source-name')?.textContent==='DriftTorrent Test • Фотографии.zip'", "Open file in hidden instance");
                if (!window.Visible) throw new Exception("File did not restore hidden window");
                await Shot("small-preview");
                await Click("dialog [data-cmd=cancel]");
                await Check("$('.source-name')?.textContent==='Тестовый файл.mp4'", "Second file queued");
                await Click("dialog [data-cmd=cancel]");
                stop.Cancel();
                await listen;
            } catch (Exception ex) {
                Console.WriteLine(ex);
                Environment.ExitCode = 1;
                if (window.Browser != null) Console.WriteLine(await window.Browser.ExecuteScriptAsync("document.body.innerText.slice(-300)"));
            } finally {
                window.Close();
                if (window.TrayIcon.ContextMenuStrip is { } menu) menu.Items[2].PerformClick();
                else window.Quit();
            }
        };
        Application.Run(window);
        Console.WriteLine("OK  Exit from tray while hidden");
        for (int i = 0; i < 30; ++i) {
            try { Directory.Delete(temp,true); break; }
            catch (IOException) { Thread.Sleep(200); }
            catch (UnauthorizedAccessException) { Thread.Sleep(200); }
        }
    }
}
