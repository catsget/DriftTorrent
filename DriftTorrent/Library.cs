using System.Net;
using System.Text.Json;
using System.Text.Json.Serialization;
using MonoTorrent;
using MonoTorrent.Client;

namespace DriftTorrent;

internal record Preferences(string Folder, int Download = 0, int Upload = 0, bool Light = false,
    bool Compact = false, bool Seed = true)
{
    public static string DefaultFolder()
    {
        const string key = @"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Explorer\User Shell Folders";
        var downloads = Microsoft.Win32.Registry.GetValue(key, "{374DE290-123F-4565-9164-39C4925E467B}", null) as string;
        return Path.Combine(downloads ?? Path.Combine(Environment.GetFolderPath(
            Environment.SpecialFolder.UserProfile), "Downloads"), "DriftTorrent");
    }
}

internal sealed class Entry
{
    public required string Id { get; init; }
    public required string Name { get; set; }
    public required string Folder { get; init; }
    public string? Magnet { get; init; }
    public string Category { get; set; } = "";
    public bool Paused { get; set; }
    public int[] Excluded { get; init; } = [];
    public DateTime Added { get; init; } = DateTime.Now;
    public long Uploaded { get; set; }
    [JsonIgnore] public TorrentManager? Manager { get; set; }
    [JsonIgnore] public string? Problem { get; set; }
    [JsonIgnore] public long PreviousUpload { get; set; }
    [JsonIgnore] public long? SelectedSize { get; set; }

    public bool Done => Manager is { HasMetadata: true } m &&
        (m.Complete || (Excluded.Length > 0 && m.PartialProgress >= 100));

    public string Status => (Problem, Manager?.State) switch {
        (not null, _) or (_, TorrentState.Error) => "error",
        _ when Paused => "paused",
        (_, TorrentState.Hashing or TorrentState.HashingPaused) => "checking",
        (_, TorrentState.Metadata or TorrentState.FetchingHashes) => "metadata",
        (_, TorrentState.Seeding) => "seeding",
        (_, TorrentState.Downloading) when Done => "seeding",
        (_, TorrentState.Downloading) => "downloading",
        _ => "starting"
    };

    public object Snapshot()
    {
        var m = Manager;
        var progress = m is null ? 0 : Excluded.Length > 0 ? m.PartialProgress : m.Progress;
        if (m != null) {
            var sent = m.Monitor.DataBytesSent;
            Uploaded += sent < PreviousUpload ? sent : sent - PreviousUpload;
            PreviousUpload = sent;
            if (m.HasMetadata) Name = m.Torrent!.Name;
        }
        var active = !Paused && Status != "error";
        return new {
            Id, Name, Folder, Category, Added, Status, Done, Uploaded,
            error = Problem ?? m?.Error?.Exception?.Message,
            progress = double.IsFinite(progress) ? progress : 0,
            size = SelectedSize ?? m?.Torrent?.Size ?? m?.MagnetLink.Size ?? 0,
            down = active ? m?.Monitor.DownloadRate ?? 0 : 0,
            up = active ? m?.Monitor.UploadRate ?? 0 : 0,
            peers = active ? m?.OpenConnections ?? 0 : 0,
            seeds = active ? m?.Peers.Seeds ?? 0 : 0,
            count = m?.Files.Count ?? 0
        };
    }
}

internal record Catalog(Preferences Settings, List<string> Categories, List<Entry> Items);
internal record Source(string Id, string Name, long Size, byte[]? Bytes, Torrent? Torrent, string? Magnet)
{
    public const int MaxSize = 16 * 1024 * 1024;
    public static async Task<Source> ReadAsync(string path)
    {
        if (!path.EndsWith(".torrent", StringComparison.OrdinalIgnoreCase) || new FileInfo(path).Length > MaxSize)
            throw new InvalidDataException("Выберите файл .torrent размером до 16 МБ.");
        return await ReadAsync(await File.ReadAllBytesAsync(path));
    }

    public static async Task<Source> ReadAsync(byte[] bytes)
    {
        if (bytes.Length > MaxSize) throw new InvalidDataException("Файл .torrent больше 16 МБ.");
        Torrent t;
        try { t = await Torrent.LoadAsync(bytes.AsMemory()); }
        catch (Exception ex) { throw new InvalidDataException("Не удалось прочитать .torrent. Проверьте файл.", ex); }
        if (t.Files.Count == 0 || !SafePath(t.Name) || t.Files.Any(f => !SafePath(f.Path)))
            throw new InvalidDataException("Недопустимое имя или путь в торренте.");
        return new(t.InfoHashes.V1OrV2.ToHex(), t.Name, t.Size, bytes, t, null);
    }

    private static bool SafePath(string path) =>
        !Path.IsPathRooted(path) && !path.Contains(':') &&
        path.Split('/', '\\').All(s => s.TrimEnd() is not ("" or "." or ".."));

    public static Source FromMagnet(string value)
    {
        value = value.Trim();
        if (value.Length > 65536 || !value.StartsWith("magnet:?", StringComparison.OrdinalIgnoreCase)
            || !MagnetLink.TryParse(value, out var link))
            throw new InvalidDataException("Введите корректную magnet-ссылку с идентификатором торрента.");
        var id = link.InfoHashes.V1OrV2.ToHex();
        return new(id, string.IsNullOrWhiteSpace(link.Name) ? id : link.Name, link.Size ?? 0, null, null, value);
    }

    public object Preview() => new {
        Id, Name, Size, magnet = Magnet != null,
        files = Torrent?.Files.Select(f => new { name = f.Path, size = f.Length }).ToArray()
    };
}

// Mutations are serialized by the window. MonoTorrent runs its own network and disk workers.
internal sealed class Library : IAsyncDisposable
{
    internal static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    private readonly string file;
    private readonly string sources;
    private readonly bool localOnly;
    private readonly Catalog catalog;
    internal ClientEngine Engine { get; }
    internal Preferences Settings { get; private set; }
    internal IReadOnlyList<Entry> Items => catalog.Items;
    internal IReadOnlyList<string> Categories => catalog.Categories;

    internal Library(string root, bool localOnly = false)
    {
        this.localOnly = localOnly;
        sources = Path.Combine(root, "Sources");
        Directory.CreateDirectory(sources);
        file = Path.Combine(root, "library.json");
        catalog = File.Exists(file)
            ? JsonSerializer.Deserialize<Catalog>(File.ReadAllBytes(file), Json)
                ?? throw new InvalidDataException("Не удалось прочитать список торрентов.")
            : new(new(Preferences.DefaultFolder()), ["Видео", "Музыка", "Игры", "Программы"], []);
        Settings = catalog.Settings;
        var builder = new EngineSettingsBuilder {
            CacheDirectory = Path.Combine(root, "Cache"),
            AllowPortForwarding = false,
            AllowLocalPeerDiscovery = !localOnly,
            MaximumDownloadRate = Settings.Download * 1024,
            MaximumUploadRate = Settings.Upload * 1024
        };
        if (localOnly) {
            builder.DhtEndPoint = null;
            builder.ListenEndPoints = new() { ["ipv4"] = new(IPAddress.Loopback, 0) };
        }
        Engine = new ClientEngine(builder.ToSettings());
    }

    private string SourcePath(Entry e) => Path.Combine(sources, e.Id + ".torrent");

    internal void Save()
    {
        var data = JsonSerializer.SerializeToUtf8Bytes(catalog with { Settings = Settings }, Json);
        File.WriteAllBytes(file + ".tmp", data);
        File.Move(file + ".tmp", file, true);
    }

    public async Task RestoreAsync()
    {
        foreach (var e in Items) await RestoreEntryAsync(e);
    }

    internal async Task RestoreEntryAsync(Entry entry)
    {
        if (entry.Manager != null || entry.Problem != null || !catalog.Items.Contains(entry)) return;
        try { await AttachAsync(entry); }
        catch (Exception ex) { entry.Problem = ex.Message; }
    }

    private async Task AttachAsync(Entry e, Torrent? parsed = null)
    {
        if (!e.Id.All(Uri.IsHexDigit) || e.Id.Length is not (40 or 64))
            throw new InvalidDataException("Ошибка идентификатора торрента.");
        var prefs = new TorrentSettingsBuilder { AllowDht = !localOnly }.ToSettings();
        if (e.Manager == null) {
            e.Manager = e.Magnet != null
                ? await Engine.AddAsync(MagnetLink.Parse(e.Magnet), e.Folder, prefs)
                : await Engine.AddAsync(parsed ?? await Torrent.LoadAsync(SourcePath(e)), e.Folder, prefs);
            foreach (int index in e.Excluded)
                await e.Manager.SetFilePriorityAsync(e.Manager.Files[index], Priority.DoNotDownload);
            if (e.Excluded.Length > 0)
                e.SelectedSize = e.Manager.Files.Where(f => f.Priority != Priority.DoNotDownload).Sum(f => f.Length);
        }
        if (!e.Paused) await e.Manager.StartAsync();
    }

    internal async Task<Entry> AddAsync(Source source, string folder, string category, bool paused, int[] excluded)
    {
        if (Items.Any(e => e.Id == source.Id)) throw new InvalidOperationException("Этот торрент уже в списке.");
        if (!Path.IsPathFullyQualified(folder)) throw new InvalidOperationException("Выберите папку загрузки.");
        if (excluded.Length > 0 && (source.Torrent == null || excluded.Length >= source.Torrent.Files.Count ||
            excluded.Any(i => i < 0 || i >= source.Torrent.Files.Count)))
            throw new InvalidOperationException("Выберите хотя бы один файл.");
        Directory.CreateDirectory(folder);
        var e = new Entry {
            Id = source.Id, Name = source.Name, Folder = folder, Category = category,
            Magnet = source.Magnet, Paused = paused, Excluded = excluded
        };
        if (source.Bytes != null) await File.WriteAllBytesAsync(SourcePath(e), source.Bytes);
        try {
            await AttachAsync(e, source.Torrent);
            catalog.Items.Insert(0, e);
            Save();
            return e;
        } catch {
            catalog.Items.Remove(e);
            await DetachAsync(e);
            throw;
        }
    }

    internal Entry Get(string id) => Items.FirstOrDefault(e => e.Id == id)
        ?? throw new InvalidOperationException("Торрент не найден.");

    private async Task DetachAsync(Entry e)
    {
        if (e.Manager is not { } m) return;
        await m.StopAsync(TimeSpan.FromSeconds(2));
        await Engine.RemoveAsync(m, RemoveMode.CacheDataOnly);
        e.Manager = null;
    }

    public async Task RemoveAsync(Entry e)
    {
        await DetachAsync(e);
        catalog.Items.Remove(e);
        Save();
        if (e.Id.All(Uri.IsHexDigit)) File.Delete(SourcePath(e));
    }

    internal async Task SetPausedAsync(Entry e, bool paused)
    {
        if (e.Paused == paused && e.Status != "error") return;
        e.Problem = null;
        e.Paused = paused;
        try {
            if (e.Manager != null && (paused || e.Manager.State == TorrentState.Error))
                await e.Manager.StopAsync(TimeSpan.FromSeconds(2));
            if (!paused) await AttachAsync(e);
        } catch (Exception ex) {
            e.Problem = ex.Message;
            throw;
        } finally { Save(); }
    }

    internal async Task StopCompletedAsync()
    {
        if (Settings.Seed) return;
        foreach (var e in Items.Where(e => e.Status == "seeding" && !e.Paused))
            await SetPausedAsync(e, true);
    }

    internal async Task ConfigureAsync(Preferences prefs)
    {
        if (prefs.Download is < 0 or > 2000000 || prefs.Upload is < 0 or > 2000000)
            throw new ArgumentException("Лимит должен быть от 0 до 2 000 000 КиБ/с.");
        if (!Path.IsPathFullyQualified(prefs.Folder)) throw new ArgumentException("Выберите папку загрузки.");
        var options = new EngineSettingsBuilder(Engine.Settings) {
            MaximumDownloadRate = prefs.Download * 1024,
            MaximumUploadRate = prefs.Upload * 1024
        };
        await Engine.UpdateSettingsAsync(options.ToSettings());
        Settings = prefs;
        Save();
    }

    internal void ChangeCategory(string oldName, string newName)
    {
        newName = newName.Trim();
        if (newName.Length > 32 || (newName == "" && oldName == ""))
            throw new ArgumentException("Укажите название от 1 до 32 символов.");
        if (Categories.Any(c => c != oldName && c.Equals(newName, StringComparison.OrdinalIgnoreCase)))
            throw new ArgumentException("Такая категория уже есть.");
        if (oldName == "") catalog.Categories.Add(newName);
        else {
            int n = catalog.Categories.IndexOf(oldName);
            if (n < 0) throw new ArgumentException("Категория не найдена.");
            if (newName == "") catalog.Categories.RemoveAt(n);
            else catalog.Categories[n] = newName;
            foreach (var e in Items.Where(e => e.Category == oldName)) e.Category = newName;
        }
        Save();
    }

    public async ValueTask DisposeAsync()
    {
        try {
            foreach (var item in Items) item.Snapshot();
            Save();
        } finally {
            try { await Engine.StopAllAsync(TimeSpan.FromSeconds(3)); }
            finally { Engine.Dispose(); }
        }
    }
}
