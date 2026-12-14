using System.Security.Cryptography;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace LastTeacher;

public sealed record Patch(string Commit, string Published, string[] Portuguese, string[] English,
    string? GameVersion = null, bool? GameChanged = null);
public sealed record LauncherPatch(string Version, string Published, string[] Portuguese, string[] English);
public sealed record Block(string Sha256, int Size, int CompressedSize)
{
    public string Asset => $"block-{Sha256}.br";
}
public sealed record GameFile(string Path, long Size, string Sha256, Block[] Blocks);
public sealed record Release(int Schema, string Channel, long Number, string EntryPoint, Patch Notes,
    Patch[] History, GameFile[] Files, LauncherPatch[]? LauncherHistory = null)
{
    public const int BlockSize = 4 * 1024 * 1024;
    public const int MaxLauncherNotesBytes = 64 * 1024;
    public const string ManifestAsset = "game-win-x64.json";
    public const string GameExecutable = "The Last Teacher.exe";

    public string Tag => $"game-{Channel}-{Number}-{Notes.Commit[..12]}";
    public const string InitialGameVersion = "1.0.0";
    private const string LegacyGameRelease = "86f2d6ae520e777465814c873a7e3a87178c9b5f";
    private const string LegacyLauncherRelease = "d34b4145c658f43bcd16541c97f3157b3733b439";

    public string GameVersion => Notes.GameVersion ?? InitialGameVersion;

    public bool OffersGameUpdateAfter(Release installed) =>
        Number > installed.Number && (Notes.GameVersion is null || GameVersion != installed.GameVersion);

    public IEnumerable<Patch> GamePatches()
    {
        return new[] { Notes }.Concat(History)
            .Where(patch => patch.GameChanged != false && patch.Commit != LegacyLauncherRelease)
            .Select(patch => patch.Commit == LegacyGameRelease && patch.Portuguese.Length > 1 && patch.English.Length > 1
                ? patch with { Portuguese = patch.Portuguese[1..], English = patch.English[1..] }
                : patch)
            .GroupBy(patch => patch.GameVersion ?? InitialGameVersion, StringComparer.Ordinal)
            .Select(version => version.First() with
            {
                Portuguese = version.SelectMany(patch => patch.Portuguese).Distinct(StringComparer.Ordinal).ToArray(),
                English = version.SelectMany(patch => patch.English).Distinct(StringComparer.Ordinal).ToArray()
            });
    }

    public void Validate(string channel)
    {
        if (Schema != 1 || Channel != channel || channel is not ("stable" or "preview" or "test")
            || Number < 1 || EntryPoint != GameExecutable || Files.Length is < 3 or > 1500
            || History.Length > 12)
            throw new InvalidDataException("Unsupported game manifest.");

        ValidatePatch(Notes);
        foreach (Patch patch in History)
            ValidatePatch(patch);
        if (LauncherHistory is not null)
            ValidateLauncherNotes(LauncherHistory);

        var files = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var directories = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var blocks = new Dictionary<string, Block>(StringComparer.Ordinal);
        foreach (GameFile file in Files)
        {
            InstallPaths.ValidateRelative(file.Path);
            if (!files.Add(file.Path) || !IsHash(file.Sha256, 64) || file.Size < 0)
                throw new InvalidDataException("Invalid or duplicate file in manifest.");

            int slash = file.Path.LastIndexOf('/');
            while (slash >= 0)
            {
                directories.Add(file.Path[..slash]);
                slash = file.Path.LastIndexOf('/', slash - 1);
            }

            long size = 0;
            for (int i = 0; i < file.Blocks.Length; i++)
            {
                Block block = file.Blocks[i];
                if (!IsHash(block.Sha256, 64) || block.Size is < 1 or > BlockSize
                    || block.CompressedSize < 1 || block.CompressedSize > block.Size + 1024
                    || (i < file.Blocks.Length - 1 && block.Size != BlockSize))
                    throw new InvalidDataException("Invalid file block.");
                if (blocks.TryGetValue(block.Sha256, out Block? seen) && seen != block)
                    throw new InvalidDataException("Inconsistent file block.");
                blocks[block.Sha256] = block;
                size += block.Size;
            }
            if (file.Size != size)
                throw new InvalidDataException("File size and block list disagree.");
        }

        if (files.Overlaps(directories) || !files.Contains(EntryPoint) || !files.Contains("UnityPlayer.dll")
            || !Files.Any(file => file.Path.StartsWith("The Last Teacher_Data/", StringComparison.Ordinal)))
            throw new InvalidDataException("The Unity player layout is incomplete.");
        if (blocks.Count > 990 || Files.Sum(file => file.Size) > 20L * 1024 * 1024 * 1024)
            throw new InvalidDataException("Release exceeds the package limits.");
    }

    private static void ValidatePatch(Patch patch)
    {
        if (!IsHash(patch.Commit, 40) || !DateTimeOffset.TryParse(patch.Published, out _)
            || !ValidNotes(patch.Portuguese) || !ValidNotes(patch.English)
            || (patch.GameVersion is not null && !IsVersion(patch.GameVersion)))
            throw new InvalidDataException("Invalid release notes.");
    }

    public static void ValidateLauncherNotes(LauncherPatch[] patches)
    {
        if (patches.Length > 12
            || patches.Any(patch => patch is null || patch.Version is null || !IsVersion(patch.Version)
                || !DateTimeOffset.TryParse(patch.Published, out _) || patch.Portuguese is null || patch.English is null
                || !ValidNotes(patch.Portuguese) || !ValidNotes(patch.English))
            || patches.Select(patch => patch.Version).Distinct().Count() != patches.Length)
            throw new InvalidDataException("Invalid launcher release notes.");
    }

    public static LauncherPatch[] ReadLauncherNotes(ReadOnlySpan<byte> bytes)
    {
        if (bytes.Length > MaxLauncherNotesBytes)
            throw new InvalidDataException("Launcher patch notes exceed their size limit.");
        try
        {
            LauncherPatch[] patches = JsonSerializer.Deserialize<LauncherPatch[]>(bytes, SignedRelease.Json)
                ?? throw new InvalidDataException("Launcher patch notes are missing.");
            ValidateLauncherNotes(patches);
            return patches;
        }
        catch (JsonException error)
        {
            throw new InvalidDataException("Invalid launcher patch notes.", error);
        }
    }

    internal static bool IsVersion(string value) =>
        value.Length <= 24 && Version.TryParse(value, out Version? version) && version.Build >= 0
        && version.Revision < 0 && version.ToString(3) == value;

    private static bool ValidNotes(string[] notes) =>
        notes.Length is > 0 and <= 30 && notes.All(note => !string.IsNullOrWhiteSpace(note) && note.Length <= 480);

    private static bool IsHash(string value, int length) =>
        value.Length == length && Regex.IsMatch(value, "^[a-f0-9]+$");
}

public sealed record SignedRelease(string Manifest, string Signature)
{
    public const int MaxBytes = 3 * 1024 * 1024;
    public static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    public static byte[] Sign(Release release, RSA privateKey)
    {
        release.Validate(release.Channel);
        byte[] data = JsonSerializer.SerializeToUtf8Bytes(release, Json);
        byte[] signature = privateKey.SignData(data, HashAlgorithmName.SHA256, RSASignaturePadding.Pss);
        byte[] envelope = JsonSerializer.SerializeToUtf8Bytes(
            new SignedRelease(Convert.ToBase64String(data), Convert.ToBase64String(signature)), Json);
        if (envelope.Length > MaxBytes)
            throw new InvalidDataException("Manifest exceeds the signed envelope limit.");
        return envelope;
    }

    public static Release Verify(byte[] envelope, string publicKey, string channel)
    {
        try
        {
            if (envelope.Length > MaxBytes)
                throw new InvalidDataException("Manifest exceeds the signed envelope limit.");
            SignedRelease signed = JsonSerializer.Deserialize<SignedRelease>(envelope, Json)
                ?? throw new InvalidDataException("Manifest is missing.");
            byte[] data = Convert.FromBase64String(signed.Manifest);
            using RSA rsa = RSA.Create();
            rsa.ImportFromPem(publicKey);
            if (!rsa.VerifyData(data, Convert.FromBase64String(signed.Signature),
                    HashAlgorithmName.SHA256, RSASignaturePadding.Pss))
                throw new InvalidDataException("The manifest signature is invalid.");
            Release release = JsonSerializer.Deserialize<Release>(data, Json)
                ?? throw new InvalidDataException("Manifest is missing.");
            release.Validate(channel);
            return release;
        }
        catch (Exception error) when (error is JsonException or FormatException or NullReferenceException
                                      or ArgumentException or CryptographicException or OverflowException)
        {
            throw new InvalidDataException("The release manifest is malformed.", error);
        }
    }

    public static string Hash(ReadOnlySpan<byte> data) => Convert.ToHexStringLower(SHA256.HashData(data));

    public static async Task<bool> MatchesAsync(string path, long size, string hash, CancellationToken token)
    {
        if (!File.Exists(path) || new FileInfo(path).Length != size)
            return false;
        await using FileStream stream = File.OpenRead(path);
        return Convert.ToHexStringLower(await SHA256.HashDataAsync(stream, token)) == hash;
    }
}
