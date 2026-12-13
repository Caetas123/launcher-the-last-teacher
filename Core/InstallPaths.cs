using System.Text.Json;
using System.Text.RegularExpressions;

namespace LastTeacher;

public static class InstallPaths
{
    private static readonly char[] InvalidCharacters = ['<', '>', ':', '"', '\\', '|', '?', '*'];

    public static void ValidateRelative(string path)
    {
        if (string.IsNullOrEmpty(path) || path.Length > 230 || path.Any(char.IsControl)
            || path.IndexOfAny(InvalidCharacters) >= 0)
            throw new InvalidDataException($"Invalid managed path: {path}");
        foreach (string segment in path.Split('/'))
        {
            string stem = segment.Split('.')[0].TrimEnd();
            if (segment.Length == 0 || segment.EndsWith('.') || segment.EndsWith(' ')
                || Regex.IsMatch(stem, "^(CON|PRN|AUX|NUL|COM[0-9¹²³]|LPT[0-9¹²³]|CONIN\\$|CONOUT\\$)$",
                    RegexOptions.IgnoreCase | RegexOptions.CultureInvariant))
                throw new InvalidDataException($"Invalid managed path: {path}");
        }
    }

    public static string Below(string root, string relative)
    {
        ValidateRelative(relative);
        return Path.Combine(root, relative.Replace('/', Path.DirectorySeparatorChar));
    }

    public static void NoLinks(string path)
    {
        string? current = Path.GetFullPath(path);
        while (current is not null)
        {
            try
            {
                if (File.GetAttributes(current).HasFlag(FileAttributes.ReparsePoint))
                    throw new InvalidDataException($"Links are not supported in the game path: {current}");
            }
            catch (FileNotFoundException) { }
            catch (DirectoryNotFoundException) { }
            current = Path.GetDirectoryName(current);
        }
    }

    public static void WriteAtomic(string path, byte[] data)
    {
        string temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            using (var stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None,
                       4096, FileOptions.WriteThrough))
            {
                stream.Write(data);
                stream.Flush(flushToDisk: true);
            }
            File.Move(temporary, path, overwrite: true);
        }
        finally
        {
            File.Delete(temporary);
        }
    }

    public static void WriteJson<T>(string path, T value) =>
        WriteAtomic(path, JsonSerializer.SerializeToUtf8Bytes(value, SignedRelease.Json));

    public static T? ReadJson<T>(string path)
    {
        NoLinks(path);
        if (!File.Exists(path))
            return default;
        return JsonSerializer.Deserialize<T>(File.ReadAllBytes(path), SignedRelease.Json);
    }

    public static bool SamePath(string left, string right) =>
        string.Equals(Path.TrimEndingDirectorySeparator(Path.GetFullPath(left)),
            Path.TrimEndingDirectorySeparator(Path.GetFullPath(right)),
            OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal);
}
