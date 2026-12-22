using System.Net;
using System.Net.Sockets;
using DriftTorrent;
using MonoTorrent;
using MonoTorrent.Client;

if (args.Contains("--ui")) {
    var thread = new Thread(UiTest.Run);
    thread.SetApartmentState(ApartmentState.STA);
    thread.Start();
    thread.Join();
    return;
}

static void Assert(bool ok, string message)
{
    if (!ok) throw new Exception(message);
    Console.WriteLine("OK  " + message);
}
static async Task WaitFor(Func<bool> condition, string description, int seconds = 25)
{
    using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(seconds));
    try { while (!condition()) await Task.Delay(100, timeout.Token); }
    catch (OperationCanceledException) { throw new TimeoutException(description); }
    Assert(true, description);
}

var temp = Directory.CreateTempSubdirectory("DriftTorrent-Test-").FullName;
try {
    var seed = Directory.CreateDirectory(Path.Combine(temp, "seed")).FullName;
    var dest = Path.Combine(temp, "data");
    var root = Path.Combine(temp, "profile");
    var bytes = new byte[1024 * 1024];
    new Random(10).NextBytes(bytes);
    var path = Path.Combine(seed, "DriftTorrent-test.bin");
    await File.WriteAllBytesAsync(path, bytes);
    var torrent = Path.Combine(temp, "sample.torrent");
    await new TorrentCreator(TorrentType.V1Only).CreateAsync(new TorrentFileSource(path), torrent);
    var source = await Source.ReadAsync(torrent);
    Assert(source.Name == "DriftTorrent-test.bin" && source.Size == bytes.Length, "Torrent metadata");
    var magnet = Source.FromMagnet($"magnet:?xt=urn:btih:{source.Id}&dn=DriftTorrent-test.bin");
    Assert(magnet.Id == source.Id, "Magnet info hash");
    try { Source.FromMagnet("magnet:?garbage"); throw new Exception("Invalid magnet accepted"); }
    catch (InvalidDataException) { Console.WriteLine("OK  Invalid magnet rejected"); }

    using var probe = new TcpListener(IPAddress.Loopback, 0);
    probe.Start();
    int port = ((IPEndPoint)probe.LocalEndpoint).Port;
    probe.Stop();
    using var sender = new ClientEngine(new EngineSettingsBuilder {
        CacheDirectory = Path.Combine(temp, "sender"), DhtEndPoint = null,
        ListenEndPoints = new() { ["ipv4"] = new IPEndPoint(IPAddress.Loopback, port) },
        AllowPortForwarding = false, AllowLocalPeerDiscovery = false
    }.ToSettings());
    var seeder = await sender.AddAsync(torrent, seed);
    await seeder.StartAsync();
    await WaitFor(() => seeder.State == TorrentState.Seeding, "Seeder ready");
    await using (var lib = new Library(root, true)) {
        await lib.ConfigureAsync(lib.Settings with { Folder = dest, Download = 400 });
        var entry = await lib.AddAsync(source, dest, "Игры", true, []);
        Assert(entry.Status == "paused", "Add paused");
        try { await lib.AddAsync(magnet, dest, "", true, []); throw new Exception("Duplicate accepted"); }
        catch (InvalidOperationException) { Console.WriteLine("OK  Duplicate rejected"); }
        await lib.SetPausedAsync(entry, false);
        await WaitFor(() => entry.Status == "downloading", "Resume");
        await entry.Manager!.AddPeerAsync(new PeerInfo(new Uri($"ipv4://127.0.0.1:{port}")));
        await WaitFor(() => entry.Status == "seeding", "Loopback download and seed");
        Assert(File.ReadAllBytes(Path.Combine(dest, source.Name)).SequenceEqual(bytes), "Identical payload");
        await lib.SetPausedAsync(entry, true);
        lib.ChangeCategory("Игры", "Тест");
    }
    File.Delete(torrent);
    await using (var lib = new Library(root, true)) {
        await lib.RestoreAsync();
        var entry = lib.Items.Single();
        Assert(entry.Status == "paused" && entry.Category == "Тест" &&
            lib.Engine.Settings.MaximumDownloadRate == 409600, "Offline restore and preferences");
        await lib.SetPausedAsync(entry, false);
        await WaitFor(() => entry.Status == "seeding", "Resume after restart");
        await lib.ConfigureAsync(lib.Settings with { Seed = false });
        await lib.StopCompletedAsync();
        Assert(entry.Paused, "Stop after completion");
        await lib.RemoveAsync(entry);
        Assert(lib.Items.Count == 0 && File.Exists(Path.Combine(dest, source.Name)), "Safe removal");
        var link = await lib.AddAsync(magnet, Path.Combine(temp, "magnet"), "", false, []);
        await WaitFor(() => link.Status == "metadata", "Magnet metadata request");
        await link.Manager!.AddPeerAsync(new PeerInfo(new Uri($"ipv4://127.0.0.1:{port}")));
        await WaitFor(() => link.Done, "Download via magnet");
        await lib.RemoveAsync(link);

        var parts = Directory.CreateDirectory(Path.Combine(seed, "Parts")).FullName;
        foreach (var name in new[] { "A.bin", "B.bin" })
            await File.WriteAllBytesAsync(Path.Combine(parts, name), bytes);
        await new TorrentCreator(TorrentType.V1Only).CreateAsync(new TorrentFileSource(parts), torrent);
        var multi = await Source.ReadAsync(torrent);
        var sender2 = await sender.AddAsync(torrent, seed);
        await sender2.StartAsync();
        await WaitFor(() => sender2.State == TorrentState.Seeding, "Multi-file seeder ready");
        var selected = await lib.AddAsync(multi,dest,"",false,[1]);
        await WaitFor(() => selected.Status == "downloading", "Start selected files");
        await selected.Manager!.AddPeerAsync(new PeerInfo(new Uri($"ipv4://127.0.0.1:{port}")));
        await WaitFor(() => selected.Done, "Complete selected files");
        Assert(selected.SelectedSize == bytes.Length, "Selected size");
        await lib.StopCompletedAsync();
        Assert(selected.Paused && !selected.Manager.Complete && selected.Manager.Files[1].Priority == Priority.DoNotDownload,
            "Pause after selective download");
        Assert(File.ReadAllBytes(selected.Manager.Files[0].FullPath).SequenceEqual(bytes), "Selected file matches");
    }
    await using (var lib = new Library(root, true)) {
        await lib.RestoreAsync();
        var selected = lib.Items.Single();
        Assert(selected.Manager?.Files[1].Priority == Priority.DoNotDownload && selected.SelectedSize == bytes.Length,
            "Restore file selection");
        var manager = selected.Manager;
        await lib.RestoreEntryAsync(selected);
        Assert(selected.Manager == manager && selected.Problem == null, "Do not attach a restored entry twice");
    }
    await using (var lib = new Library(root, true)) {
        var removed = lib.Items.Single();
        await lib.RemoveAsync(removed);
        await lib.RestoreEntryAsync(removed);
        Assert(removed.Manager == null && removed.Problem == null && lib.Engine.Torrents.Count == 0,
            "Skip entries removed during startup");
    }
    await sender.StopAllAsync();
} finally {
    Directory.Delete(temp, true);
}
