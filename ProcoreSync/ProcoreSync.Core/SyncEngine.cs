using System.Collections.Concurrent;
using System.Text.Json;

namespace ProcoreSync;

/// <summary>What we last downloaded for one Procore file.</summary>
public sealed class ManifestEntry
{
    public string Path { get; set; } = "";          // relative to the pair's local folder
    public long VersionId { get; set; }
    public long Size { get; set; }                  // local size right after download
    public DateTime LocalWriteUtc { get; set; }     // local last-write time right after download
}

public sealed class Manifest
{
    public Dictionary<long, ManifestEntry> Files { get; set; } = new();

    static readonly JsonSerializerOptions Json = new() { WriteIndented = false };

    public static Manifest Load(string path)
    {
        if (!File.Exists(path)) return new Manifest();
        try { return JsonSerializer.Deserialize<Manifest>(File.ReadAllText(path)) ?? new Manifest(); }
        catch (JsonException) { return new Manifest(); }
    }

    public void Save(string path)
    {
        Directory.CreateDirectory(System.IO.Path.GetDirectoryName(path)!);
        FileUtil.WriteAllTextAtomic(path, JsonSerializer.Serialize(this, Json));
    }
}

public sealed class SyncResult
{
    public int Downloaded;      // new files
    public int Updated;         // new versions of files we already had
    public int Moved;           // renamed or moved in Procore
    public int Unchanged;
    public int Conflicts;       // local edits kept as "(local edit …)" copies
    public int KeptLocalEdits;  // edited locally, unchanged in Procore: left alone
    public int Removed;         // gone from Procore
    public long Bytes;
    public List<string> Errors { get; } = new();
    public bool ListingComplete = true;

    public string Summary =>
        $"{Downloaded} new, {Updated} updated, {Moved} moved, {Unchanged} unchanged" +
        (Conflicts > 0 ? $", {Conflicts} conflicts" : "") +
        (KeptLocalEdits > 0 ? $", {KeptLocalEdits} local edits kept" : "") +
        (Removed > 0 ? $", {Removed} gone from Procore" : "") +
        (Errors.Count > 0 ? $", {Errors.Count} errors" : "") +
        $" ({FormatBytes(Bytes)} downloaded)";

    public static string FormatBytes(long b) =>
        b < 1024 ? $"{b} B" : b < 1 << 20 ? $"{b / 1024.0:0.#} KB" : b < 1 << 30 ? $"{b / 1048576.0:0.#} MB" : $"{b / 1073741824.0:0.##} GB";
}

public sealed class SyncOptions
{
    public bool DeleteRemoved { get; init; }
    public int MaxParallel { get; init; } = 4;
    /// <summary>Deletes a local file. The Windows app sends it to the Recycle Bin.</summary>
    public Action<string> DeleteFile { get; init; } = File.Delete;
    public Func<DateTime> Now { get; init; } = () => DateTime.Now;
}

/// <summary>
/// One-way sync, Procore → this computer. Only files that are new or have a new version in
/// Procore are downloaded. A file edited on this computer is never overwritten: if Procore has
/// a newer version too, the local copy is renamed "name (local edit yyyy-MM-dd HHmm).ext" first.
/// </summary>
public sealed class SyncEngine
{
    public const string PartSuffix = ".procoresync.part";

    readonly ProcoreClient _api;
    readonly SyncOptions _opt;
    readonly Action<string> _log;

    public SyncEngine(ProcoreClient api, SyncOptions opt, Action<string> log)
    {
        _api = api;
        _opt = opt;
        _log = log;
    }

    sealed record Item(RemoteFile File, string RelPath);

    public async Task<SyncResult> SyncAsync(SyncPair pair, string manifestPath, CancellationToken ct = default)
    {
        var result = new SyncResult();
        if (string.IsNullOrWhiteSpace(pair.LocalPath))
            throw new InvalidOperationException("No local folder is set.");
        var root = Path.GetFullPath(pair.LocalPath);
        Directory.CreateDirectory(root);

        var manifest = Manifest.Load(manifestPath);
        _log($"Listing Procore: {pair.ProjectName} / {pair.ProcoreDisplay}");
        var items = await ListAsync(pair, result, ct);
        _log($"Found {items.Count} files in Procore.");

        var seen = new HashSet<long>(items.Select(i => i.File.Id));
        ApplyRenames(root, items, manifest, result);
        var manifestLock = new object();
        var sinceSave = 0;

        using var gate = new SemaphoreSlim(Math.Max(1, _opt.MaxParallel));
        var tasks = items.Select(async item =>
        {
            await gate.WaitAsync(ct);
            try
            {
                ManifestEntry? entry;
                lock (manifestLock) manifest.Files.TryGetValue(item.File.Id, out entry);
                var newEntry = await SyncFileAsync(pair.CompanyId, root, item, entry, result, ct);
                lock (manifestLock)
                {
                    if (newEntry != null) manifest.Files[item.File.Id] = newEntry;
                    // Save now and then so a cancelled or crashed run doesn't redo everything.
                    if (++sinceSave >= 50) { sinceSave = 0; manifest.Save(manifestPath); }
                }
            }
            catch (OperationCanceledException) { throw; }
            catch (Exception ex)
            {
                lock (result.Errors) result.Errors.Add($"{item.RelPath}: {ex.Message}");
                _log($"  ERROR {item.RelPath}: {ex.Message}");
            }
            finally { gate.Release(); }
        }).ToList();

        try { await Task.WhenAll(tasks); }
        finally { lock (manifestLock) manifest.Save(manifestPath); }

        // Only act on removals when we saw the whole tree; a failed listing isn't a deletion.
        if (result.ListingComplete)
        {
            foreach (var (id, entry) in manifest.Files.Where(kv => !seen.Contains(kv.Key)).ToList())
            {
                var local = Path.Combine(root, entry.Path);
                if (_opt.DeleteRemoved && File.Exists(local) && Unchanged(local, entry))
                {
                    try { _opt.DeleteFile(local); _log($"  removed  {entry.Path} (deleted in Procore)"); }
                    catch (Exception ex) { result.Errors.Add($"{entry.Path}: couldn't delete: {ex.Message}"); continue; }
                }
                else
                {
                    _log($"  gone from Procore, local copy kept: {entry.Path}");
                }
                manifest.Files.Remove(id);
                result.Removed++;
            }
            manifest.Save(manifestPath);
        }
        else
        {
            _log("Some Procore folders couldn't be listed, so nothing is treated as deleted this time.");
        }

        _log($"Done: {result.Summary}");
        return result;
    }

    // ---------- listing ----------

    async Task<List<Item>> ListAsync(SyncPair pair, SyncResult result, CancellationToken ct)
    {
        var bag = new ConcurrentBag<(RemoteFile File, string RelDir)>();
        using var gate = new SemaphoreSlim(Math.Max(1, _opt.MaxParallel));

        async Task Walk(long? folderId, string relDir, int depth)
        {
            RemoteFolder folder;
            await gate.WaitAsync(ct);
            try { folder = await _api.GetFolderAsync(pair.CompanyId, pair.ProjectId, folderId, ct); }
            catch (OperationCanceledException) { throw; }
            catch (Exception ex)
            {
                result.ListingComplete = false;
                var where = relDir.Length == 0 ? "(top folder)" : relDir;
                lock (result.Errors) result.Errors.Add($"Listing {where}: {ex.Message}");
                _log($"  ERROR listing {where}: {ex.Message}");
                return;
            }
            finally { gate.Release(); }

            foreach (var f in folder.Files) bag.Add((f, relDir));
            if (depth > 64) return;

            // Sibling folders with the same Windows name get the folder id appended.
            var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var children = new List<Task>();
            foreach (var sub in folder.Folders.OrderBy(s => s.Id))
            {
                var name = FileUtil.SanitizeName(sub.Name);
                if (!names.Add(name)) { name = $"{name} ({sub.Id})"; names.Add(name); }
                children.Add(Walk(sub.Id, relDir.Length == 0 ? name : Path.Combine(relDir, name), depth + 1));
            }
            await Task.WhenAll(children);
        }

        await Walk(pair.FolderId, "", 0);

        // Assign file names; duplicates in one folder get the Procore file id appended.
        var items = new List<Item>();
        foreach (var group in bag.GroupBy(x => x.RelDir, StringComparer.OrdinalIgnoreCase))
        {
            var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var (file, dir) in group.OrderBy(x => x.File.Id))
            {
                var name = FileUtil.SanitizeName(file.Name);
                if (name.EndsWith(PartSuffix, StringComparison.OrdinalIgnoreCase)) name += "_";
                if (!names.Add(name)) { name = FileUtil.WithSuffix(name, file.Id.ToString()); names.Add(name); }
                items.Add(new Item(file, dir.Length == 0 ? name : Path.Combine(dir, name)));
            }
        }
        return items;
    }

    // ---------- renames / moves ----------

    /// <summary>
    /// Moves files that were renamed or moved in Procore before anything is downloaded.
    /// Done in two steps (old name -> temp name -> new name) so that swaps, and names freed by
    /// another rename, work, including names that differ only in letter case on Windows.
    /// </summary>
    void ApplyRenames(string root, List<Item> items, Manifest manifest, SyncResult result)
    {
        var staged = new List<(Item Item, ManifestEntry Entry, string Old, string Temp)>();
        foreach (var item in items)
        {
            if (!manifest.Files.TryGetValue(item.File.Id, out var entry)) continue;
            if (string.Equals(entry.Path, item.RelPath, StringComparison.Ordinal)) continue;
            var old = Path.Combine(root, entry.Path);
            if (!File.Exists(old) || !Unchanged(old, entry)) continue;
            var temp = old + $".{item.File.Id}.procoresync-move";
            try { File.Move(old, temp); staged.Add((item, entry, old, temp)); }
            catch (Exception ex) { _log($"  couldn't move {entry.Path}: {ex.Message}"); }
        }

        foreach (var (item, entry, old, temp) in staged)
        {
            var target = Path.Combine(root, item.RelPath);
            try
            {
                if (File.Exists(target)) throw new IOException("a different file already has that name");
                Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                File.Move(temp, target);
                _log($"  moved    {entry.Path} -> {item.RelPath}");
                entry.Path = item.RelPath;
                result.Moved++;
                TryRemoveEmptyDirs(root, Path.GetDirectoryName(old)!);
            }
            catch (Exception ex)
            {
                // Put it back; the file will be downloaded fresh at its new location.
                try { File.Move(temp, old); } catch { /* leave temp; better than losing it */ }
                _log($"  couldn't move {entry.Path} -> {item.RelPath}: {ex.Message}");
            }
        }
    }

    // ---------- one file ----------

    static bool Unchanged(string path, ManifestEntry e)
    {
        var fi = new FileInfo(path);
        return fi.Exists && fi.Length == e.Size && FileUtil.SameTime(fi.LastWriteTimeUtc, e.LocalWriteUtc);
    }

    async Task<ManifestEntry?> SyncFileAsync(long companyId, string root, Item item, ManifestEntry? entry, SyncResult result, CancellationToken ct)
    {
        var file = item.File;
        var target = Path.Combine(root, item.RelPath);

        // Path still differs after ApplyRenames (old copy edited or missing): treat as a new file.
        if (entry != null && !string.Equals(entry.Path, item.RelPath, StringComparison.Ordinal))
            entry = null;

        var exists = File.Exists(target);

        if (entry != null && exists)
        {
            var unchanged = Unchanged(target, entry);
            if (entry.VersionId == file.VersionId)
            {
                if (unchanged) Interlocked.Increment(ref result.Unchanged);
                else
                {
                    Interlocked.Increment(ref result.KeptLocalEdits);
                    _log($"  kept local edit {item.RelPath}");
                }
                return entry;
            }
            if (!unchanged) KeepLocalCopy(target, item.RelPath, result);
            var updated = await DownloadAsync(companyId, target, item, ct, result);
            Interlocked.Increment(ref result.Updated);
            _log($"  updated  {item.RelPath}");
            return updated;
        }

        if (exists)
        {
            // A file is already here that we didn't download (e.g. first sync into a used folder).
            if (file.Size is { } size && new FileInfo(target).Length == size)
            {
                Interlocked.Increment(ref result.Unchanged);
                var fi = new FileInfo(target);
                return new ManifestEntry { Path = item.RelPath, VersionId = file.VersionId, Size = fi.Length, LocalWriteUtc = fi.LastWriteTimeUtc };
            }
            KeepLocalCopy(target, item.RelPath, result);
        }

        var created = await DownloadAsync(companyId, target, item, ct, result);
        Interlocked.Increment(ref result.Downloaded);
        _log($"  new      {item.RelPath}");
        return created;
    }

    void KeepLocalCopy(string target, string rel, SyncResult result)
    {
        var copy = FileUtil.ConflictPath(target, _opt.Now());
        File.Move(target, copy);
        Interlocked.Increment(ref result.Conflicts);
        _log($"  CONFLICT {rel}: your local changes were saved as \"{Path.GetFileName(copy)}\"");
    }

    async Task<ManifestEntry> DownloadAsync(long companyId, string target, Item item, CancellationToken ct, SyncResult result)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(target)!);
        var part = target + PartSuffix;
        try
        {
            await using (var fs = new FileStream(part, FileMode.Create, FileAccess.Write, FileShare.None, 1 << 16, useAsync: true))
                await _api.DownloadAsync(companyId, item.File.DownloadUrl!, fs, ct);

            var len = new FileInfo(part).Length;
            if (item.File.Size is { } expected && expected > 0 && len != expected)
                throw new IOException($"download was incomplete ({len} of {expected} bytes)");

            if (item.File.ModifiedUtc is { } m) File.SetLastWriteTimeUtc(part, m);
            try { File.Move(part, target, overwrite: true); }
            catch (UnauthorizedAccessException) { throw new IOException("the file is open in another program or read-only; will retry next sync"); }
            catch (IOException) { throw new IOException("the file is open in another program; will retry next sync"); }

            Interlocked.Add(ref result.Bytes, len);
            var fi = new FileInfo(target);
            return new ManifestEntry { Path = item.RelPath, VersionId = item.File.VersionId, Size = fi.Length, LocalWriteUtc = fi.LastWriteTimeUtc };
        }
        finally
        {
            try { if (File.Exists(part)) File.Delete(part); } catch { /* best effort */ }
        }
    }

    static void TryRemoveEmptyDirs(string root, string dir)
    {
        try
        {
            var full = Path.GetFullPath(root).TrimEnd(Path.DirectorySeparatorChar);
            while (dir.Length > full.Length && Directory.Exists(dir) && !Directory.EnumerateFileSystemEntries(dir).Any())
            {
                Directory.Delete(dir);
                dir = Path.GetDirectoryName(dir)!;
            }
        }
        catch { /* best effort */ }
    }
}
