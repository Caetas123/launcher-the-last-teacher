using System.Globalization;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text.Json;
using LastTeacher;

try
{
    switch (args)
    {
        case ["keygen", string publicPath, string privatePath]:
            using (RSA newKey = RSA.Create(3072))
            {
                WriteNew(privatePath, newKey.ExportPkcs8PrivateKeyPem());
                WriteNew(publicPath, newKey.ExportSubjectPublicKeyInfoPem());
            }
            break;
        case ["verify", string envelope, string verifyKey, string verifyChannel]:
            Release release = SignedRelease.Verify(File.ReadAllBytes(envelope), File.ReadAllText(verifyKey), verifyChannel);
            Console.WriteLine(JsonSerializer.Serialize(
                new { release.Number, release.Tag, release.Notes.Commit, release.GameVersion }, SignedRelease.Json));
            break;
        case ["restore-player", string publishedManifest, string restoreKey, string restorePath]:
            using (var feed = new ReleaseFeed())
            {
                var game = new GameInstallation(restorePath, File.ReadAllText(restoreKey), "stable");
                await game.ApplyAsync(File.ReadAllBytes(publishedManifest), feed, null, CancellationToken.None);
                Console.WriteLine((game.Read() ?? throw new InvalidOperationException("The restored player is missing.")).Directory);
            }
            break;
        case ["pack", string build, string output, string channel, string number, string commit,
                string notes, string key, string previous, .. var display]:
            if (display.Length is not (0 or 2 or 3))
                throw new ArgumentException("Specify GAME_VERSION and GAME_CHANGED together. LAUNCHER_NOTES is optional.");
            Pack(build, output, channel, long.Parse(number, CultureInfo.InvariantCulture), commit, notes, key, previous,
                display.Length >= 2 ? display[0] : null, display.Length >= 2 ? bool.Parse(display[1]) : null,
                display.Length == 3 ? display[2] : null);
            break;
        default:
            throw new ArgumentException("Commands: keygen PUBLIC PRIVATE | verify MANIFEST PUBLIC CHANNEL | restore-player MANIFEST PUBLIC DESTINATION | pack BUILD OUTPUT CHANNEL NUMBER COMMIT NOTES PUBLIC PREVIOUS_OR_DASH");
    }
}
catch (Exception error)
{
    Console.Error.WriteLine(error.Message);
    return 1;
}
return 0;

static void WriteNew(string path, string content)
{
    using var stream = new FileStream(path, FileMode.CreateNew);
    using var writer = new StreamWriter(stream);
    writer.WriteLine(content);
}

static void Pack(string build, string output, string channel, long number, string commit, string notesPath,
    string publicKeyPath, string previous, string? gameVersion, bool? gameChanged, string? launcherNotesPath)
{
    string privatePem = Environment.GetEnvironmentVariable("TLT_RELEASE_PRIVATE_KEY")
        ?? throw new InvalidOperationException("Release signing secret is missing.");
    using RSA key = RSA.Create();
    key.ImportFromPem(privatePem);
    string publicPem = File.ReadAllText(publicKeyPath);
    using RSA publicKey = RSA.Create();
    publicKey.ImportFromPem(publicPem);
    if (key.ExportSubjectPublicKeyInfoPem() != publicKey.ExportSubjectPublicKeyInfoPem())
        throw new InvalidOperationException("The release signing key does not match the publisher key.");

    build = Path.GetFullPath(build);
    if (!File.Exists(Path.Combine(build, Release.GameExecutable)))
        throw new DirectoryNotFoundException("The compiled Windows game is missing.");
    Directory.CreateDirectory(output);
    if (Directory.EnumerateFileSystemEntries(output).Any())
        throw new IOException("The package output directory must be empty.");

    using JsonDocument notes = JsonDocument.Parse(File.ReadAllText(notesPath));
    string[] ReadNotes(string language) => notes.RootElement.GetProperty(language).EnumerateArray()
        .Select(value => value.GetString() ?? "").ToArray();
    Patch current = new(commit, DateTimeOffset.UtcNow.ToString("O"), ReadNotes("pt-BR"), ReadNotes("en"),
        gameVersion, gameChanged);
    LauncherPatch[]? launcherNotes = launcherNotesPath is null ? null
        : JsonSerializer.Deserialize<LauncherPatch[]>(File.ReadAllText(launcherNotesPath), SignedRelease.Json)
          ?? throw new InvalidDataException("Missing launcher patch notes.");
    Patch[] history = [];
    if (previous != "-")
    {
        Release last = SignedRelease.Verify(File.ReadAllBytes(previous), publicPem, channel);
        if (last.Number >= number)
            throw new InvalidOperationException("The requested version would replace a newer or identical release.");
        history = new[] { last.Notes }.Concat(last.History).DistinctBy(patch => patch.Commit).Take(10).ToArray();
    }

    var known = new Dictionary<string, Block>(StringComparer.Ordinal);
    var gameFiles = new List<GameFile>();
    byte[] buffer = new byte[Release.BlockSize];
    foreach (string path in Directory.GetFiles(build, "*", SearchOption.AllDirectories).Order(StringComparer.Ordinal))
    {
        string relative = Path.GetRelativePath(build, path).Replace('\\', '/');
        if (relative.Contains("_DoNotShip", StringComparison.OrdinalIgnoreCase)
            || Path.GetExtension(relative).ToLowerInvariant() is ".pdb" or ".mdb" or ".log")
            continue;
        InstallPaths.NoLinks(path);
        using FileStream input = File.OpenRead(path);
        using IncrementalHash fullHash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        var blocks = new List<Block>();
        int count;
        while ((count = input.ReadAtLeast(buffer, buffer.Length, throwOnEndOfStream: false)) != 0)
        {
            ReadOnlySpan<byte> data = buffer.AsSpan(0, count);
            fullHash.AppendData(data);
            string hash = SignedRelease.Hash(data);
            if (!known.TryGetValue(hash, out Block? block))
            {
                string asset = Path.Combine(output, $"block-{hash}.br");
                using (var compressor = new BrotliStream(File.Create(asset), CompressionLevel.Fastest))
                    compressor.Write(data);
                block = new Block(hash, count, (int)new FileInfo(asset).Length);
                known.Add(hash, block);
            }
            blocks.Add(block);
        }
        gameFiles.Add(new GameFile(relative, input.Length, Convert.ToHexStringLower(fullHash.GetHashAndReset()), [.. blocks]));
    }

    Release manifest = new(1, channel, number, Release.GameExecutable, current, history, [.. gameFiles], launcherNotes);
    byte[] signed = SignedRelease.Sign(manifest, key);
    SignedRelease.Verify(signed, publicPem, channel);
    File.WriteAllBytes(Path.Combine(output, Release.ManifestAsset), signed);
    Console.WriteLine($"{manifest.Tag}: {gameFiles.Count} files, {known.Count} blocks, {known.Values.Sum(block => (long)block.CompressedSize)} compressed bytes");
}
