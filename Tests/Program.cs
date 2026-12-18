using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using LastTeacher;

const string Channel = "test";
string temp = Path.Combine(Path.GetTempPath(), "tlt-acceptance-" + Guid.NewGuid().ToString("N"));
Directory.CreateDirectory(temp);

try
{
    if (args is [string packageA, string packageB, string keyFile])
    {
        string key = File.ReadAllText(keyFile);
        byte[] first = File.ReadAllBytes(Path.Combine(packageA, Release.ManifestAsset));
        byte[] second = File.ReadAllBytes(Path.Combine(packageB, Release.ManifestAsset));
        var sourceA = new LocalSource(packageA);
        var sourceB = new LocalSource(packageB);
        await CompareAsync(first, second, key, sourceA, sourceB);
    }
    else
    {
        Release.ReadLauncherNotes(File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "launcher-notes.json")));
        Console.WriteLine("PASS embedded launcher notes can load at startup.");
        await ReleaseFeedTests.RunAsync(temp);

        using RSA signing = RSA.Create(2048);
        string key = signing.ExportSubjectPublicKeyInfoPem();
        string payloadA = Path.Combine(temp, "pack-a");
        string payloadB = Path.Combine(temp, "pack-b");
        byte[] exe = RandomNumberGenerator.GetBytes(60000);
        byte[] runtime = RandomNumberGenerator.GetBytes(90000);
        Release a = MakeRelease(1, payloadA,
            (Release.GameExecutable, exe), ("UnityPlayer.dll", runtime), ("The Last Teacher_Data/old", [123]));
        Release b = MakeRelease(2, payloadB,
            (Release.GameExecutable, exe), ("UnityPlayer.dll", runtime), ("The Last Teacher_Data/new", [42]));
        byte[] first = SignedRelease.Sign(a, signing);
        byte[] second = SignedRelease.Sign(b, signing);
        Need(a.GameVersion == "1.0.0" && b.OffersGameUpdateAfter(a), "legacy build version lost compatibility");
        LauncherPatch interfacePatch = new("1.1.0", "2026-12-12", ["Notas do launcher"], ["Launcher notes"]);
        Release launcherOnly = b with
        {
            Notes = b.Notes with { GameVersion = "1.0.0", GameChanged = false },
            History = [a.Notes],
            LauncherHistory = [interfacePatch]
        };
        Release roundTrip = SignedRelease.Verify(SignedRelease.Sign(launcherOnly, signing), key, Channel);
        Need(!roundTrip.OffersGameUpdateAfter(a), "launcher-only changes prompted a game update");
        Need(roundTrip.GamePatches().Single().Commit == a.Notes.Commit, "launcher notes appeared in the game history");
        LauncherPatch restoredPatch = roundTrip.LauncherHistory!.Single();
        Need(restoredPatch.Version == interfacePatch.Version, "launcher version was not preserved");
        Need(restoredPatch.Portuguese.SequenceEqual(interfacePatch.Portuguese)
            && restoredPatch.English.SequenceEqual(interfacePatch.English),
            "bilingual launcher notes changed when reading the signed manifest");
        Release newGame = launcherOnly with { Notes = b.Notes with { GameVersion = "1.0.1", GameChanged = true } };
        Need(newGame.OffersGameUpdateAfter(a), "new game version was not offered");
        Need(newGame.GamePatches().Count() == 2, "distinct game versions were merged");
        Patch repeatedVersion = a.Notes with
        {
            Commit = b.Notes.Commit,
            GameVersion = "1.0.0",
            GameChanged = true,
            Portuguese = [.. a.Notes.Portuguese, "Outra correção"],
            English = [.. a.Notes.English, "Another fix"]
        };
        Patch mergedVersion = (b with { Notes = repeatedVersion, History = [a.Notes] }).GamePatches().Single();
        Need(mergedVersion.Portuguese.SequenceEqual(repeatedVersion.Portuguese)
            && mergedVersion.English.SequenceEqual(repeatedVersion.English), "repeated game version duplicated or dropped notes");
        using RSA unrelated = RSA.Create(2048);
        await Throws<InvalidDataException>(() =>
        {
            SignedRelease.Verify(first, unrelated.ExportSubjectPublicKeyInfoPem(), Channel);
            return Task.CompletedTask;
        });

        foreach (string invalid in new[] { "../outside", "C:/test", "a/CON.txt", "/absolute", "a\\file", "a/..", "a/b. ", "a/a:alt" })
        {
            await Throws<InvalidDataException>(() =>
            {
                InstallPaths.ValidateRelative(invalid);
                return Task.CompletedTask;
            });
        }
        await Throws<InvalidDataException>(() =>
        {
            (a with { Files = [.. a.Files, a.Files[0] with { Path = a.Files[0].Path.ToUpperInvariant() }] }).Validate(Channel);
            return Task.CompletedTask;
        });

        var sourceA = new LocalSource(payloadA);
        var sourceB = new LocalSource(payloadB);
        GameInstallation installed = await CompareAsync(first, second, key, sourceA, sourceB);
        InstalledGame active = installed.Read()!;
        Need(!File.Exists(Path.Combine(active.Directory, "The Last Teacher_Data", "old")), "obsolete file still active");
        Need(File.Exists(Path.Combine(active.Directory, "The Last Teacher_Data", "new")), "new file missing");
        await Throws<InvalidDataException>(() => installed.ApplyAsync(first, sourceA, null, default));

        var moved = new GameInstallation(Path.Combine(temp, "Pasta com espaços e acentuação"), key, Channel);
        File.WriteAllText(Path.Combine(installed.Location, "player-data.txt"), "keep");
        await installed.MoveToAsync(moved, null, default);
        Need(await moved.VerifyAsync(moved.Read()!, default), "migrated game invalid");
        Need(File.ReadAllText(Path.Combine(installed.Location, "player-data.txt")) == "keep", "user data changed");
        Console.WriteLine("PASS versioned notes, launcher-only releases, signature, traversal, collisions, downgrade, obsolete file, migration");
    }
    Console.WriteLine("PASS update, repair, network failure, cancellation and recovery");
}
finally
{
    Directory.Delete(temp, recursive: true);
}

async Task<GameInstallation> CompareAsync(byte[] first, byte[] second, string key, LocalSource sourceA,
    LocalSource sourceB)
{
    var game = new GameInstallation(Path.Combine(temp, "game"), key, Channel);
    TransferResult clean = await game.ApplyAsync(first, sourceA, null, default);
    Need(clean.Transferred > 0 && await game.VerifyAsync(game.Read()!, default), "base game invalid");
    var cleanBLocation = new GameInstallation(Path.Combine(temp, "clean B"), key, Channel);
    TransferResult cleanB = await cleanBLocation.ApplyAsync(second, sourceB, null, default);

    var bad = new LocalSource(sourceB.Folder) { Broken = true };
    await Throws<InvalidDataException>(() => game.ApplyAsync(second, bad, null, default));
    Need(game.Read()!.Release.Number == 1 && await game.VerifyAsync(game.Read()!, default), "failed update changed active version");
    using (var canceled = new CancellationTokenSource())
    {
        var cancelSource = new LocalSource(sourceB.Folder) { Cancel = canceled };
        await Throws<OperationCanceledException>(() => game.ApplyAsync(second, cancelSource, null, canceled.Token));
        Need(game.Read()!.Release.Number == 1, "cancellation activated a new version");
    }

    using (FileStream mutex = File.Open(Path.Combine(game.Location, "TheLastTeacher-content", "operation.lock"),
               FileMode.Open, FileAccess.ReadWrite, FileShare.None))
        await Throws<IOException>(() => game.ApplyAsync(second, sourceB, null, default));

    TransferResult upgraded = await game.ApplyAsync(second, sourceB, null, default);
    InstalledGame active = game.Read()!;
    Need(active.Release.Number == 2 && await game.VerifyAsync(active, default), "updated game invalid");
    Need(upgraded.Transferred > 0 && upgraded.Transferred < cleanB.Transferred, "no incremental savings");

    File.WriteAllBytes(active.Executable, [1, 2, 3]);
    File.Delete(Path.Combine(active.Directory, "UnityPlayer.dll"));
    Need(!await game.VerifyAsync(active, default), "corruption was missed");
    await Throws<HttpRequestException>(() => game.ApplyAsync(second,
        new LocalSource(sourceB.Folder) { Offline = true }, null, default));
    Need(game.Read()!.Directory == active.Directory, "offline repair changed active slot");
    TransferResult repaired = await game.ApplyAsync(second, sourceB, null, default);
    Need(repaired.Transferred > 0 && await game.VerifyAsync(game.Read()!, default), "repair failed");
    Console.WriteLine($"PASS A install: {clean.Transferred:N0} bytes; B clean: {cleanB.Transferred:N0}; " +
        $"A to B: {upgraded.Transferred:N0} bytes; reused {upgraded.Reused:N0}; B repair: {repaired.Transferred:N0} bytes");
    return game;
}

static Release MakeRelease(int number, string folder, params (string Path, byte[] Bytes)[] fixtures)
{
    Directory.CreateDirectory(folder);
    var files = new List<GameFile>();
    foreach (var item in fixtures)
    {
        string hash = SignedRelease.Hash(item.Bytes);
        string path = Path.Combine(folder, $"block-{hash}.br");
        using (var output = new BrotliStream(File.Create(path), CompressionLevel.Fastest))
            output.Write(item.Bytes);
        files.Add(new GameFile(item.Path, item.Bytes.Length, hash, [new Block(hash, item.Bytes.Length, (int)new FileInfo(path).Length)]));
    }
    Patch notes = new(new string(number == 1 ? 'a' : 'b', 40), DateTimeOffset.UtcNow.ToString("O"), ["Notas"], ["Notes"]);
    return new Release(1, Channel, number, Release.GameExecutable, notes, [], [.. files]);
}

static async Task Throws<T>(Func<Task> operation) where T : Exception
{
    try { await operation(); }
    catch (T) { return; }
    throw new InvalidOperationException($"Expected {typeof(T).Name}.");
}

static void Need(bool condition, string message)
{
    if (!condition)
        throw new InvalidOperationException(message);
}

sealed class LocalSource(string folder) : IBlockSource
{
    public string Folder { get; } = folder;
    public bool Broken { get; init; }
    public bool Offline { get; init; }
    public CancellationTokenSource? Cancel { get; init; }

    public async Task DownloadAsync(Release release, Block block, string path, Action<int> transferred,
        CancellationToken token)
    {
        if (Offline)
            throw new HttpRequestException("Offline fixture.");
        Cancel?.Cancel();
        token.ThrowIfCancellationRequested();
        if (File.Exists(path))
            return;
        byte[] bytes = await File.ReadAllBytesAsync(Path.Combine(Folder, block.Asset), token);
        if (Broken)
            bytes = new byte[bytes.Length];
        await File.WriteAllBytesAsync(path, bytes, token);
        transferred(bytes.Length);
    }
}
