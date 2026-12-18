using System.Globalization;
using System.IO;
using System.Reflection;
using System.Text;

namespace LastTeacher.Desktop;

internal sealed record Preferences(string GamePath, string Language, bool Motion, bool TrailerMuted = false);

internal sealed class Profile
{
    private readonly string config;
    private readonly string publicKey;
    public string Channel { get; }
    public Preferences Settings { get; private set; }
    public GameInstallation Game => new(Settings.GamePath, publicKey, Channel);
    public string Cache => Path.Combine(config, "last-release.json");
    public string LauncherNotesCache => Path.Combine(config, "launcher-notes.json");
    public string LauncherInstallerPath => Path.Combine(config, "launcher-update.exe");
    public bool IsEnglish => Settings.Language == "en";

    public Profile(string config, string channel)
    {
        this.config = config;
        Channel = channel;
        using var key = new StreamReader(Assembly.GetExecutingAssembly()
            .GetManifestResourceStream("LastTeacher.ReleasePublicKey")!);
        publicKey = key.ReadToEnd();
        Directory.CreateDirectory(config);
        Preferences? saved = InstallPaths.ReadJson<Preferences>(Path.Combine(config, "settings.json"));
        string seedFile = Path.Combine(AppContext.BaseDirectory, "initial-settings.txt");
        string[] seed = File.Exists(seedFile) ? File.ReadAllLines(seedFile) : [];
        string gameDirectory = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "TheLastTeacher", "Game");
        string defaultLanguage = CultureInfo.CurrentUICulture.TwoLetterISOLanguageName == "pt" ? "pt-BR" : "en";
        Settings = saved ?? new Preferences(seed.FirstOrDefault() ?? gameDirectory,
            seed.ElementAtOrDefault(1) ?? defaultLanguage, System.Windows.SystemParameters.ClientAreaAnimation);
        if (saved is null)
            Save(Settings);
    }

    public void Save(Preferences settings)
    {
        InstallPaths.WriteJson(Path.Combine(config, "settings.json"), settings);
        Settings = settings;
    }

    public Release Verify(byte[] bytes) => SignedRelease.Verify(bytes, publicKey, Channel);
    public GameInstallation At(string path) => new(path, publicKey, Channel);

    public void Log(Exception error)
    {
        try
        {
            string path = Path.Combine(config, "launcher.log");
            if (File.Exists(path) && new FileInfo(path).Length > 1024 * 1024)
                File.Move(path, path + ".old", overwrite: true);
            File.AppendAllText(path, $"{DateTimeOffset.Now:O} {error}\n", Encoding.UTF8);
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }
}
