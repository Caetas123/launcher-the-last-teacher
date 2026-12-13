using System.IO.Compression;
using System.Text.RegularExpressions;

namespace LastTeacher;

public sealed record InstalledGame(string Directory, Release Release, byte[] Envelope)
{
    public string Executable => InstallPaths.Below(Directory, Release.EntryPoint);
}

public sealed record TransferProgress(long Processed, long Total, long Transferred);
public sealed record TransferResult(long Transferred, long Reused);
internal sealed record InstallationState(string Current, string? Previous);
internal sealed record BlockLocation(string File, long Offset);

public sealed class GameInstallation(string location, string publicKey, string channel)
{
    public string Location { get; } = Path.GetFullPath(location);
    private string Root => Path.Combine(Location, "TheLastTeacher-content");
    private string StatePath => Path.Combine(Root, "active.json");
    private string JournalPath => Path.Combine(Root, "pending.json");
    private string Cache => Path.Combine(Root, "downloads");
    private string Owner => Path.Combine(Root, "owner");
    private const string ProductMarker = "The Last Teacher managed content v1";

    public InstalledGame? Read()
    {
        if (!Directory.Exists(Root))
            return null;
        EnsureOwner();
        InstallationState? state = InstallPaths.ReadJson<InstallationState>(StatePath);
        return state is null ? null : OpenSlot(state.Current);
    }

    public async Task<bool> VerifyAsync(InstalledGame installed, CancellationToken token)
    {
        foreach (GameFile file in installed.Release.Files)
        {
            string path = InstallPaths.Below(installed.Directory, file.Path);
            InstallPaths.NoLinks(path);
            if (!await SignedRelease.MatchesAsync(path, file.Size, file.Sha256, token))
                return false;
        }
        return true;
    }

    public async Task<TransferResult> ApplyAsync(byte[] envelope, IBlockSource source,
        IProgress<TransferProgress>? progress, CancellationToken token)
    {
        Release target = SignedRelease.Verify(envelope, publicKey, channel);
        using FileStream lease = Acquire();
        InstalledGame? current = Read();
        if (current is not null && (current.Release.Number > target.Number
            || current.Release.Number == target.Number && current.Release.Notes.Commit != target.Notes.Commit))
            throw new InvalidDataException("The proposed release is older than or conflicts with the installed version.");
        return await WriteVersionAsync(target, envelope, source, current, progress, token);
    }

    public async Task MoveToAsync(GameInstallation destination, IProgress<TransferProgress>? progress,
        CancellationToken token)
    {
        if (InstallPaths.SamePath(Location, destination.Location))
            return;
        using FileStream sourceLock = Acquire();
        InstalledGame current = Read() ?? throw new InvalidOperationException("The game is not installed.");
        using FileStream destinationLock = destination.Acquire();
        if (destination.Read() is not null)
            throw new InvalidOperationException("A game installation already exists at the destination.");
        Release release = SignedRelease.Verify(current.Envelope, destination.publicKeyValue, destination.channelValue);
        await destination.WriteVersionAsync(release, current.Envelope, new NoDownload(), current, progress, token);
    }

    private string publicKeyValue => publicKey;
    private string channelValue => channel;

    private FileStream Acquire()
    {
        InstallPaths.NoLinks(Root);
        if (!Directory.Exists(Root))
        {
            Directory.CreateDirectory(Root);
            try
            {
                using var stream = new FileStream(Owner, FileMode.CreateNew);
                using var writer = new StreamWriter(stream);
                writer.Write(ProductMarker);
            }
            catch (IOException) when (File.Exists(Owner)) { }
        }
        EnsureOwner();
        string lockPath = Path.Combine(Root, "operation.lock");
        InstallPaths.NoLinks(lockPath);
        return new FileStream(lockPath, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
    }

    private void EnsureOwner()
    {
        InstallPaths.NoLinks(Owner);
        if (!File.Exists(Owner) || new FileInfo(Owner).Length > 128 || File.ReadAllText(Owner) != ProductMarker)
            throw new InvalidDataException("The destination contains a folder reserved for game content.");
    }

    private async Task<TransferResult> WriteVersionAsync(Release release, byte[] envelope, IBlockSource source,
        InstalledGame? reference, IProgress<TransferProgress>? progress, CancellationToken token)
    {
        InstallationState? state = InstallPaths.ReadJson<InstallationState>(StatePath);
        string? pending = InstallPaths.ReadJson<string>(JournalPath);
        if (pending is not null && pending != state?.Current && pending != state?.Previous)
            ClearSlot(pending);

        long total = release.Files.Sum(file => file.Size);
        string rootDrive = Path.GetPathRoot(Location) ?? throw new IOException("The game path has no drive.");
        long available = new DriveInfo(rootDrive).AvailableFreeSpace;
        if (available < total + Math.Min(total, 128L * 1024 * 1024) + 16L * 1024 * 1024)
            throw new IOException("There is not enough free space for a safe update.");

        string id = Guid.NewGuid().ToString("N");
        string slot = Slot(id);
        string files = Path.Combine(slot, "files");
        Directory.CreateDirectory(files);
        Directory.CreateDirectory(Cache);
        InstallPaths.NoLinks(Cache);
        InstallPaths.WriteAtomic(Path.Combine(slot, Release.ManifestAsset), envelope);
        InstallPaths.WriteJson(JournalPath, id);

        Dictionary<string, List<BlockLocation>> reusable = Index(reference);
        long checkedBytes = 0;
        long reusedBytes = 0;
        long downloaded = 0;
        var cacheEntries = new HashSet<string>(StringComparer.Ordinal);
        progress?.Report(new TransferProgress(0, total, 0));

        foreach (GameFile file in release.Files)
        {
            token.ThrowIfCancellationRequested();
            string path = InstallPaths.Below(files, file.Path);
            InstallPaths.NoLinks(path);
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            await using (var output = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None,
                             65536, useAsync: true))
            {
                foreach (Block block in file.Blocks)
                {
                    byte[]? data = await ReuseAsync(reusable, block, token);
                    if (data is not null)
                    {
                        reusedBytes += data.LongLength;
                    }
                    else
                    {
                        string cached = Path.Combine(Cache, block.Asset + ".part");
                        cacheEntries.Add(cached);
                        data = await LoadBlockAsync(source, release, block, cached, bytes =>
                        {
                            downloaded += bytes;
                            progress?.Report(new TransferProgress(checkedBytes, total, downloaded));
                        }, token);
                    }
                    await output.WriteAsync(data, token);
                    checkedBytes += data.LongLength;
                    progress?.Report(new TransferProgress(checkedBytes, total, downloaded));
                }
                await output.FlushAsync(token);
                output.Flush(flushToDisk: true);
            }

            if (!await SignedRelease.MatchesAsync(path, file.Size, file.Sha256, token))
                throw new InvalidDataException($"The installed file did not pass verification: {file.Path}");
        }
        token.ThrowIfCancellationRequested();
        InstallPaths.WriteJson(StatePath, new InstallationState(id, state?.Current));
        TryCleanup(() => File.Delete(JournalPath));
        foreach (string path in cacheEntries)
            TryCleanup(() => File.Delete(path));
        if (state?.Previous is not null && state.Previous != state.Current)
            TryCleanup(() => ClearSlot(state.Previous));
        return new TransferResult(downloaded, reusedBytes);
    }

    private static void TryCleanup(Action cleanup)
    {
        try { cleanup(); }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }

    private static Dictionary<string, List<BlockLocation>> Index(InstalledGame? reference)
    {
        var index = new Dictionary<string, List<BlockLocation>>(StringComparer.Ordinal);
        if (reference is null)
            return index;
        foreach (GameFile file in reference.Release.Files)
        {
            long offset = 0;
            string path = InstallPaths.Below(reference.Directory, file.Path);
            foreach (Block block in file.Blocks)
            {
                if (!index.TryGetValue(block.Sha256, out List<BlockLocation>? locations))
                    index[block.Sha256] = locations = [];
                locations.Add(new BlockLocation(path, offset));
                offset += block.Size;
            }
        }
        return index;
    }

    private static async Task<byte[]?> ReuseAsync(Dictionary<string, List<BlockLocation>> index, Block block,
        CancellationToken token)
    {
        if (!index.TryGetValue(block.Sha256, out var locations))
            return null;
        foreach (BlockLocation location in locations)
        {
            InstallPaths.NoLinks(location.File);
            if (!File.Exists(location.File) || new FileInfo(location.File).Length < location.Offset + block.Size)
                continue;
            byte[] data = new byte[block.Size];
            try
            {
                await using FileStream existing = File.OpenRead(location.File);
                existing.Position = location.Offset;
                await existing.ReadExactlyAsync(data, token);
                if (SignedRelease.Hash(data) == block.Sha256)
                    return data;
            }
            catch (EndOfStreamException) { }
            catch (FileNotFoundException) { }
        }
        return null;
    }

    private static async Task<byte[]> LoadBlockAsync(IBlockSource source, Release release, Block block, string path,
        Action<int> transferred, CancellationToken token)
    {
        InstallPaths.NoLinks(path);
        for (int attempt = 0; attempt < 2; attempt++)
        {
            await source.DownloadAsync(release, block, path, transferred, token);
            if (new FileInfo(path).Length == block.CompressedSize)
            {
                byte[] compressed = await File.ReadAllBytesAsync(path, token);
                byte[] data = new byte[block.Size];
                using var decoder = new BrotliDecoder();
                if (decoder.Decompress(compressed, data, out int consumed, out int written) == System.Buffers.OperationStatus.Done
                    && consumed == compressed.Length && written == data.Length && SignedRelease.Hash(data) == block.Sha256)
                    return data;
            }

            File.Delete(path);
        }
        throw new InvalidDataException($"Downloaded block failed SHA-256 validation: {block.Sha256[..12]}");
    }

    private string Slot(string id)
    {
        if (!Regex.IsMatch(id, "^[a-f0-9]{32}$"))
            throw new InvalidDataException("Invalid installation slot.");
        string path = Path.Combine(Root, "version-" + id);
        InstallPaths.NoLinks(path);
        return path;
    }

    private InstalledGame OpenSlot(string id)
    {
        string path = Slot(id);
        string manifest = Path.Combine(path, Release.ManifestAsset);
        InstallPaths.NoLinks(manifest);
        if (new FileInfo(manifest).Length > SignedRelease.MaxBytes)
            throw new InvalidDataException("The installed manifest is too large.");
        byte[] bytes = File.ReadAllBytes(manifest);
        return new InstalledGame(Path.Combine(path, "files"), SignedRelease.Verify(bytes, publicKey, channel), bytes);
    }

    private void ClearSlot(string id)
    {
        string slot = Slot(id);
        if (!Directory.Exists(slot))
            return;
        InstalledGame installed = OpenSlot(id);
        var dirs = new HashSet<string>(StringComparer.Ordinal);
        foreach (GameFile file in installed.Release.Files)
        {
            string path = InstallPaths.Below(installed.Directory, file.Path);
            InstallPaths.NoLinks(path);
            if (File.Exists(path))
                File.Delete(path);
            for (string? dir = Path.GetDirectoryName(path); dir is not null && dir != slot; dir = Path.GetDirectoryName(dir))
                dirs.Add(dir);
        }
        foreach (string dir in dirs.OrderByDescending(path => path.Length))
            DeleteIfEmpty(dir);
        File.Delete(Path.Combine(slot, Release.ManifestAsset));
        DeleteIfEmpty(slot);
    }

    private static void DeleteIfEmpty(string path)
    {
        if (Directory.Exists(path) && !Directory.EnumerateFileSystemEntries(path).Any())
            Directory.Delete(path);
    }

    private sealed class NoDownload : IBlockSource
    {
        public Task DownloadAsync(Release release, Block block, string path, Action<int> transferred,
            CancellationToken token) => throw new IOException("Repair the source installation before moving it.");
    }
}
