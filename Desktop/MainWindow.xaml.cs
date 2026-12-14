using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Net.Http;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Microsoft.Win32;

namespace LastTeacher.Desktop;

public partial class MainWindow : Window
{
    private enum PlayResult { Interrupted, NeedsRepair, StartupFailed, Started }
    private enum StartupFailureKind { GameExited, Windows, Launcher }
    private sealed record StartupFailure(StartupFailureKind Kind, int Code);

    private readonly Profile profile;
    private readonly ReleaseFeed feed;
    private bool direct;
    private readonly LauncherPatch[] bundledLauncherNotes = ReadLauncherNotes();
    private LauncherPatch[] publishedLauncherNotes = [];
    private static readonly string LauncherVersion = Assembly.GetExecutingAssembly().GetName().Version!.ToString(3);
    private readonly DispatcherTimer animation = new() { Interval = TimeSpan.FromMilliseconds(126) };
    private readonly List<BitmapImage> frames = [];
    private InstalledGame? current;
    private Release? available;
    private byte[]? availableEnvelope;
    private CancellationTokenSource? operation;
    private bool offline;
    private bool corrupted;
    private bool closing;
    private bool asking;
    private int frame;

    internal MainWindow(Profile profile, ReleaseFeed feed, bool direct)
    {
        this.profile = profile;
        this.feed = feed;
        this.direct = direct;
        InitializeComponent();
        StateChanged += (_, _) => RefreshMaximizeButton();
        for (int index = 0; index < 14; index++)
            frames.Add(new BitmapImage(new Uri($"pack://application:,,,/Media/combat-{index:00}.png")));
        Combat.Source = frames[0];
        animation.Tick += (_, _) => Combat.Source = frames[frame = (frame + 1) % frames.Count];
        IsVisibleChanged += (_, _) => RefreshMotion();
    }

    internal async Task StartAsync()
    {
        try
        {
            if (!direct)
                Show();
            SetLabels();
            ReadInstalled();
            LoadCachedFeed();
            LoadCachedLauncherNotes();
            RenderNotes();
            await CheckAsync();
            if (!direct || closing)
                return;

            if (current is null)
            {
                ShowLauncher();
                if (offline)
                    AskAboutConnection("OK");
                return;
            }

            if (offline)
            {
                if (AskAboutConnection(T("Jogar", "Play"), T("Cancelar", "Cancel")) == 0)
                    await PlayAsync(closeOnSuccess: true);
                else
                    Close();
            }
            else if (UpdateAvailable)
            {
                int choice = Ask(T("Atualização do jogo", "Game update"),
                    T($"Jogo instalado {current.Release.GameVersion}   →   Nova versão {available!.GameVersion}",
                        $"Installed game {current.Release.GameVersion}   →   New version {available!.GameVersion}"),
                    T("Atualizar e jogar", "Update and play"), T("Jogar sem atualizar", "Play without updating"),
                    T("Cancelar", "Cancel"));
                if (choice == 0)
                {
                    ShowLauncher();
                    await UpdateAsync(playWhenReady: true);
                }
                else if (choice == 1)
                {
                    await PlayAsync(closeOnSuccess: true);
                }
                else
                {
                    Close();
                }
            }
            else
            {
                await PlayAsync(closeOnSuccess: true);
            }
        }
        catch (Exception error)
        {
            profile.Log(error);
            ShowLauncher();
            DisplayError(error);
        }
    }

    private string T(string portuguese, string english) => profile.IsEnglish ? english : portuguese;

    internal void ShowExistingWindow()
    {
        if (closing)
            return;
        if (WindowState == WindowState.Minimized)
            WindowState = WindowState.Normal;

        Window? dialog = Application.Current.Windows.OfType<Window>()
            .LastOrDefault(window => window != this && window.IsVisible);
        if (dialog is null && !IsVisible)
        {
            direct = false;
            ShowLauncher();
        }
        LauncherActivation.BringToForeground(dialog ?? this);
    }

    private void ShowLauncher()
    {
        if (!IsVisible)
            Show();
        SetLabels();
        RenderNotes();
        RenderStatus();
    }

    private void SetLabels()
    {
        AppVersionLabel.Text = $"Launcher {LauncherVersion}";
        SettingsButton.Content = T("Configurações", "Settings");
        MinimizeButton.ToolTip = T("Minimizar", "Minimize");
        CloseButton.ToolTip = T("Fechar", "Close");
        RefreshMaximizeButton();
        NotesHeading.Text = T("Notas de atualização", "Patch notes");
        GameTab.Header = T("Jogo", "Game");
        LauncherTab.Header = "Launcher";
        PlayButton.Content = UpdateAvailable
            ? T("Jogar sem atualizar", "Play without updating")
            : corrupted ? T("Reparar para jogar", "Repair to play") : T("Jogar", "Play");
        UpdateButton.Content = current is null ? T("Instalar jogo", "Install game") : T("Atualizar", "Update");
        bool showBothActions = current is not null && UpdateAvailable;
        PlayButton.Style = (Style)FindResource(showBothActions ? "QuietButton" : "PrimaryButton");
        PlayButton.MinWidth = 124;
        PlayButton.Width = UpdateButton.Width = showBothActions ? 228 : double.NaN;
        CancelButton.Content = T("Cancelar operação", "Cancel operation");
        RefreshMotion();
    }

    private void RefreshMaximizeButton()
    {
        bool maximized = WindowState == WindowState.Maximized;
        MaximizeButton.Content = maximized ? "\uE923" : "\uE922";
        MaximizeButton.ToolTip = maximized ? T("Restaurar", "Restore") : T("Maximizar", "Maximize");
    }

    private bool UpdateAvailable => available is not null &&
        (current is null || available.OffersGameUpdateAfter(current.Release));

    private void RenderStatus(string? message = null)
    {
        SetLabels();
        bool busy = operation is not null;
        bool canUpdate = UpdateAvailable;
        SettingsButton.IsEnabled = !busy;
        PlayButton.Visibility = current is null ? Visibility.Collapsed : Visibility.Visible;
        PlayButton.IsEnabled = !busy && current is not null;
        UpdateButton.Visibility = canUpdate ? Visibility.Visible : Visibility.Collapsed;
        UpdateButton.IsEnabled = !busy && canUpdate;
        CancelButton.Visibility = busy ? Visibility.Visible : Visibility.Collapsed;
        TransferBar.Visibility = busy ? Visibility.Visible : Visibility.Collapsed;

        GameVersionLabel.Text = current is null ? ""
            : T($"Versão do jogo {current.Release.GameVersion}", $"Game version {current.Release.GameVersion}");
        GameVersionLabel.Visibility = current is null ? Visibility.Collapsed : Visibility.Visible;
        Status.Text = message ?? "";
        Status.Visibility = message is null ? Visibility.Collapsed : Visibility.Visible;
        GameActions.Visibility = busy || current is not null || canUpdate || message is not null
            ? Visibility.Visible : Visibility.Collapsed;
    }

    private void RenderNotes()
    {
        GameNotes.Children.Clear();
        LauncherNotes.Children.Clear();
        Release? release = available ?? current?.Release;
        IEnumerable<Patch> gamePatches = release?.GamePatches() ?? [];
        foreach (Patch patch in gamePatches)
            AddPatch(GameNotes, patch.GameVersion ?? Release.InitialGameVersion, patch.Published,
                profile.IsEnglish ? patch.English : patch.Portuguese);
        if (GameNotes.Children.Count == 0)
        {
            GameNotes.Children.Add(new TextBlock
            {
                Text = release is null ? T("As notas do jogo aparecem após a consulta.",
                    "Game patch notes appear after checking for updates.")
                    : T("Nenhuma alteração do jogo foi publicada nesta versão.", "No game changes were published in this release."),
                Style = (Style)FindResource("SmallText")
            });
        }

        var launcherPatches = publishedLauncherNotes.Concat(release?.LauncherHistory ?? []).Concat(bundledLauncherNotes)
            .DistinctBy(patch => patch.Version).OrderByDescending(patch => Version.Parse(patch.Version));
        foreach (LauncherPatch patch in launcherPatches)
            AddPatch(LauncherNotes, patch.Version, patch.Published, profile.IsEnglish ? patch.English : patch.Portuguese);
    }

    private void AddPatch(StackPanel target, string version, string date, string[] notes)
    {
        var culture = CultureInfo.GetCultureInfo(profile.Settings.Language);
        string displayDate = DateOnly.TryParseExact(date, "yyyy-MM-dd", CultureInfo.InvariantCulture,
            DateTimeStyles.None, out DateOnly day)
            ? day.ToString("d MMM yyyy", culture)
            : DateTimeOffset.Parse(date, CultureInfo.InvariantCulture).ToLocalTime().ToString("d MMM yyyy", culture);
        var card = new StackPanel();
        card.Children.Add(new TextBlock
        {
            Text = T($"Versão {version}", $"Version {version}"),
            Style = (Style)FindResource("PixelLabel")
        });
        card.Children.Add(new TextBlock
        {
            Text = displayDate, Style = (Style)FindResource("SmallText"), Margin = new Thickness(0, 4, 0, 11)
        });
        foreach (string text in notes)
        {
            var row = new DockPanel { Margin = new Thickness(0, 0, 0, 9) };
            var dot = new Border { Width = 4, Height = 4, Background = (Brush)FindResource("Accent"),
                VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(0, 8, 9, 0) };
            DockPanel.SetDock(dot, Dock.Left);
            row.Children.Add(dot);
            row.Children.Add(new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap, LineHeight = 20,
                FontFamily = FontFamily, FontSize = 14, Foreground = (Brush)FindResource("Ink") });
            card.Children.Add(row);
        }
        target.Children.Add(new Border
        {
            Background = (Brush)FindResource("Inset"), BorderBrush = (Brush)FindResource("Edge"),
            BorderThickness = new Thickness(2), Padding = new Thickness(11, 10, 11, 3),
            Margin = new Thickness(0, 0, 0, 8), Child = card
        });
    }

    private static LauncherPatch[] ReadLauncherNotes()
    {
        using Stream source = Assembly.GetExecutingAssembly().GetManifestResourceStream("LastTeacher.LauncherNotes")!;
        LauncherPatch[] patches = JsonSerializer.Deserialize<LauncherPatch[]>(source, SignedRelease.Json)!;
        Release.ValidateLauncherNotes(patches);
        return patches;
    }

    private void LoadCachedFeed()
    {
        try
        {
            InstallPaths.NoLinks(profile.Cache);
            if (File.Exists(profile.Cache) && new FileInfo(profile.Cache).Length <= SignedRelease.MaxBytes)
            {
                byte[] cached = File.ReadAllBytes(profile.Cache);
                available = profile.Verify(cached);
                availableEnvelope = cached;
            }
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            profile.Log(error);
        }
    }

    private void LoadCachedLauncherNotes()
    {
        try
        {
            string path = profile.LauncherNotesCache;
            InstallPaths.NoLinks(path);
            if (File.Exists(path) && new FileInfo(path).Length <= Release.MaxLauncherNotesBytes)
                publishedLauncherNotes = Release.ReadLauncherNotes(File.ReadAllBytes(path));
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            profile.Log(error);
        }
    }

    private async Task RefreshLauncherNotesAsync(CancellationToken token)
    {
        try
        {
            LauncherPatch[] notes = await feed.ReadLauncherNotesAsync(token);
            if (notes.Length == 0)
                return;
            publishedLauncherNotes = notes;
            InstallPaths.WriteJson(profile.LauncherNotesCache, notes);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidDataException
            or HttpRequestException or OperationCanceledException)
        {
            if (!token.IsCancellationRequested)
                profile.Log(error);
        }
    }

    private void ReadInstalled()
    {
        current = null;
        try
        {
            current = profile.Game.Read();
            corrupted = current is not null && !File.Exists(current.Executable);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException
                                      or System.Text.Json.JsonException or ArgumentException)
        {
            corrupted = true;
            profile.Log(error);
        }
    }

    private async Task CheckAsync()
    {
        bool showConnectionWarning = false;
        await RunAsync(T("Consultando atualizações…", "Checking for updates…"), async token =>
        {
            TransferBar.IsIndeterminate = true;
            using var limit = CancellationTokenSource.CreateLinkedTokenSource(token);
            limit.CancelAfter(TimeSpan.FromSeconds(direct && !IsVisible ? 4 : 12));
            Task launcherNotes = IsVisible ? RefreshLauncherNotesAsync(limit.Token) : Task.CompletedTask;
            try
            {
                byte[] signed = await feed.ReadAsync(limit.Token);
                Release release = profile.Verify(signed);
                Release? previous = new[] { current?.Release, available }.OfType<Release>()
                    .MaxBy(item => item.Number);
                if (previous is not null && (release.Number < previous.Number
                    || release.Number == previous.Number && release.Notes.Commit != previous.Notes.Commit))
                    throw new InvalidDataException("The update feed would roll back the current release.");
                InstallPaths.WriteAtomic(profile.Cache, signed);
                available = release;
                availableEnvelope = signed;
                offline = false;
            }
            catch (Exception error) when (!token.IsCancellationRequested && (error is IOException or InvalidDataException
                or HttpRequestException or UnauthorizedAccessException or OperationCanceledException))
            {
                offline = true;
                showConnectionWarning = true;
                profile.Log(error);
            }
            await launcherNotes;
            RenderNotes();
        });
        if (showConnectionWarning && !closing && IsVisible)
            AskAboutConnection("OK");
    }

    private int AskAboutConnection(params string[] buttons) => Ask(T("Verifique sua conexão", "Check your connection"),
        current is null
            ? T("Confira sua conexão com a internet e tente novamente para instalar o jogo.",
                "Check your internet connection and try again to install the game.")
            : T("Não foi possível buscar atualizações. Confira sua conexão com a internet. Você pode jogar a versão instalada.",
                "Couldn't check for updates. Check your internet connection. You can play the installed version."),
        buttons);

    private async Task UpdateAsync(bool playWhenReady)
    {
        if (operation is not null || asking)
            return;
        if (GameRunning())
        {
            ShowGameRunning();
            return;
        }
        if (availableEnvelope is null)
            return;
        if (current is null && !playWhenReady && Ask(T("Instalar The Last Teacher", "Install The Last Teacher"),
                T($"Pasta do jogo:\n{profile.Settings.GamePath}", $"Game folder:\n{profile.Settings.GamePath}"),
                T("Instalar", "Install"), T("Cancelar", "Cancel")) != 0)
            return;
        byte[] envelope = availableEnvelope;
        bool completed = false;
        await RunAsync(T("Preparando instalação…", "Preparing installation…"), async token =>
        {
            IProgress<TransferProgress> progress = Transfer();
            await Task.Run(() => profile.Game.ApplyAsync(envelope, feed, progress, token), token);
            ReadInstalled();
            RenderNotes();
            completed = true;
        });
        if (completed && playWhenReady && !closing)
            await PlayAsync(closeOnSuccess: true, verifyInstallation: false);
    }

    private async Task<bool> RepairAsync()
    {
        InstalledGame? installed = current;
        if (installed is null || operation is not null)
            return false;
        if (GameRunning())
        {
            ShowGameRunning();
            return false;
        }
        (string Title, string Detail)? outcome = null;
        await RunAsync(T("Verificando arquivos…", "Verifying files…"), async token =>
        {
            TransferBar.IsIndeterminate = true;
            GameInstallation game = profile.Game;
            if (await Task.Run(() => game.VerifyAsync(installed, token), token))
            {
                corrupted = false;
                outcome = (T("Arquivos verificados", "Files verified"),
                    T("Todos os arquivos passaram na verificação.", "All files passed verification."));
                return;
            }
            corrupted = true;
            IProgress<TransferProgress> progress = Transfer();
            await Task.Run(() => game.ApplyAsync(installed.Envelope, feed, progress, token), token);
            ReadInstalled();
            outcome = (T("Reparo concluído", "Repair complete"),
                T("Os arquivos do jogo foram restaurados.", "The game files have been restored."));
        });
        if (outcome is not { } result || current is null || closing)
            return false;
        Ask(result.Title, result.Detail, "OK");
        return true;
    }

    private IProgress<TransferProgress> Transfer() => new Progress<TransferProgress>(value =>
    {
        if (operation is null)
            return;
        TransferBar.IsIndeterminate = false;
        TransferBar.Value = value.Total == 0 ? 0 : 100d * value.Processed / value.Total;
        string checkedSize = $"{Megabytes(value.Processed)} / {Megabytes(value.Total)} MB";
        string transferred = $"{Megabytes(value.Transferred)} MB";
        RenderStatus(T($"Validados {checkedSize}  ·  Baixados {transferred}",
            $"Verified {checkedSize}  ·  Downloaded {transferred}"));
    });

    private string Megabytes(long bytes) => (bytes / 1_000_000d).ToString("N1", CultureInfo.GetCultureInfo(profile.Settings.Language));

    private async Task RunAsync(string message, Func<CancellationToken, Task> action)
    {
        if (operation is not null)
            return;
        using var cancellation = new CancellationTokenSource();
        operation = cancellation;
        TransferBar.Value = 0;
        RenderStatus(message);
        string? result = null;
        try
        {
            await action(cancellation.Token);
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested)
        {
            result = T("Operação cancelada. A instalação anterior foi preservada.",
                "Operation canceled. The previous installation was preserved.");
        }
        catch (Exception error)
        {
            DisplayError(error);
            result = T("Operação interrompida.", "Operation interrupted.");
        }
        finally
        {
            operation = null;
            TransferBar.IsIndeterminate = false;
            RenderStatus(result);
            if (closing)
                Close();
        }
    }

    private void DisplayError(Exception error)
    {
        profile.Log(error);
        if (!IsVisible)
            ShowLauncher();
        string detail = error switch
        {
            UnauthorizedAccessException => T("A pasta escolhida não permite a gravação.",
                "The selected folder is not writable."),
            HttpRequestException or OperationCanceledException => T("A conexão com os arquivos de atualização falhou. Verifique sua rede e tente novamente.",
                "The connection to the update files failed. Check your network and try again."),
            InvalidDataException => T("A integridade dos dados ou a pasta de destino não pôde ser validada.",
                "The integrity of the data or destination folder could not be verified."),
            IOException io when io.Message.Contains("not enough free space", StringComparison.Ordinal) =>
                T("Espaço insuficiente para preparar a instalação.", "Not enough free space to prepare the installation."),
            IOException => T("Não foi possível acessar os arquivos. Verifique a pasta, a conexão e se o jogo está fechado.",
                "Could not access the files. Check the folder, connection, and whether the game is closed."),
            _ => T("Feche e abra este aplicativo novamente. Depois, tente repetir a operação.",
                "Close and reopen this app, then try again.")
        };
        Ask(T("Verifique a instalação", "Check the installation"), detail, "OK");
    }

    private static bool GameRunning()
    {
        Process[] processes = Process.GetProcessesByName(Path.GetFileNameWithoutExtension(Release.GameExecutable));
        try { return processes.Length != 0; }
        finally { foreach (Process process in processes) process.Dispose(); }
    }

    private void ShowGameRunning() => Ask(T("Jogo em execução", "Game is running"),
        T("Feche o jogo antes de continuar.", "Close the game before continuing."), "OK");

    private async Task PlayAsync(bool closeOnSuccess, bool verifyInstallation = true)
    {
        if (current is null || operation is not null || asking)
            return;
        if (GameRunning())
        {
            if (closeOnSuccess)
                Close();
            else
                ShowGameRunning();
            return;
        }

        (PlayResult result, _) = await TryPlayAsync(verifyInstallation);
        if (closing)
            return;
        if (result is PlayResult.NeedsRepair or PlayResult.StartupFailed)
        {
            ShowLauncher();
            string detail = result == PlayResult.NeedsRepair
                ? T("Há arquivos do jogo faltando ou danificados. Quer reparar a instalação e tentar jogar?",
                    "Some game files are missing or damaged. Repair the installation and try playing?")
                : T("O jogo não conseguiu abrir. Quer verificar os arquivos e tentar novamente?",
                    "The game could not open. Verify the files and try again?");
            int choice = Ask(T("Problema ao abrir o jogo", "Could not open the game"), detail,
                T("Verificar e reparar", "Verify and repair"), T("Agora não", "Not now"));
            if (choice != 0 || !await RepairAsync())
                return;
            if (GameRunning())
            {
                ShowGameRunning();
                return;
            }

            var retry = await TryPlayAsync(verifyInstallation: false);
            result = retry.Result;
            if (retry.Failure is { } failure && !closing && current is { } installed)
            {
                Ask(T("O jogo não abriu", "The game did not open"),
                    T("Verificamos os arquivos e o jogo ainda não abriu. Reinicie o computador e tente jogar novamente. Se o problema continuar, copie os detalhes e envie à equipe do jogo.",
                        "We checked the files and the game still could not open. Restart your computer and try again. If the problem continues, copy the details and send them to the game team."),
                    FormatStartupReport(installed.Release.GameVersion, failure),
                    [T("Copiar detalhes do erro", "Copy error details"), "OK"]);
            }
        }

        if (result == PlayResult.Started && closeOnSuccess && !closing)
            Close();
    }

    private string FormatStartupReport(string gameVersion, StartupFailure failure)
    {
        (string code, string summary) = failure.Kind switch
        {
            StartupFailureKind.GameExited => ("GAME_EXITED",
                T("O jogo fechou antes de abrir a janela.", "The game closed before opening its window.")),
            StartupFailureKind.Windows => ("WINDOWS_START_ERROR",
                T("O Windows não conseguiu iniciar o jogo.", "Windows could not start the game.")),
            _ => ("GAME_START_ERROR",
                T("Falha ao iniciar o jogo.", "The game could not start."))
        };
        return string.Join(Environment.NewLine,
            T("The Last Teacher — Falha ao abrir o jogo", "The Last Teacher — Game startup failure"),
            T($"Versão do jogo: {gameVersion}", $"Game version: {gameVersion}"),
            T($"Versão do launcher: {LauncherVersion}", $"Launcher version: {LauncherVersion}"),
            T($"Falha: {summary}", $"Failure: {summary}"),
            T($"Código: {code} (0x{failure.Code:X8})", $"Code: {code} (0x{failure.Code:X8})"));
    }

    private async Task<(PlayResult Result, StartupFailure? Failure)> TryPlayAsync(bool verifyInstallation)
    {
        InstalledGame? installed = current;
        if (installed is null)
            return (PlayResult.Interrupted, null);
        PlayResult result = PlayResult.Interrupted;
        StartupFailure? failure = null;
        await RunAsync(T("Abrindo o jogo…", "Starting the game…"), async token =>
        {
            TransferBar.IsIndeterminate = true;
            if (verifyInstallation && !await Task.Run(() => profile.Game.VerifyAsync(installed, token), token))
            {
                corrupted = true;
                result = PlayResult.NeedsRepair;
                return;
            }
            corrupted = false;
            token.ThrowIfCancellationRequested();
            try
            {
                using Process game = Process.Start(new ProcessStartInfo(installed.Executable)
                {
                    WorkingDirectory = installed.Directory,
                    UseShellExecute = false
                }) ?? throw new IOException("The game process failed to start.");

                var startup = Stopwatch.StartNew();
                string title = Path.GetFileNameWithoutExtension(Release.GameExecutable);
                do
                {
                    game.Refresh();
                    if (game.HasExited)
                    {
                        int exitCode = game.ExitCode;
                        failure = new StartupFailure(StartupFailureKind.GameExited, exitCode);
                        throw new IOException($"The game exited before opening its window (exit code {exitCode}).");
                    }
                    if (game.MainWindowHandle != IntPtr.Zero
                        && string.Equals(game.MainWindowTitle, title, StringComparison.OrdinalIgnoreCase))
                        break;
                    await Task.Delay(150, token);
                } while (startup.Elapsed < TimeSpan.FromSeconds(12));
                result = PlayResult.Started;
            }
            catch (Exception error) when (error is IOException or Win32Exception or InvalidOperationException
                                          or UnauthorizedAccessException)
            {
                profile.Log(error);
                failure ??= error is Win32Exception native
                    ? new StartupFailure(StartupFailureKind.Windows, native.NativeErrorCode)
                    : new StartupFailure(StartupFailureKind.Launcher, error.HResult);
                result = PlayResult.StartupFailed;
            }
        });
        return (result, failure);
    }

    private void RefreshMotion()
    {
        MotionButton.Content = profile.Settings.Motion ? T("Pausar cena", "Pause scene") : T("Animar cena", "Animate scene");
        if (profile.Settings.Motion && IsVisible)
            animation.Start();
        else
            animation.Stop();
    }

    private int Ask(string title, string content, params string[] buttons) =>
        Ask(title, content, null, buttons);

    private int Ask(string title, string content, string? report, string[] buttons)
    {
        bool canCopy = report is not null;
        PixelDialog dialog = NewDialog(title, buttons.Length == 3 ? 760 : canCopy ? 570 : 485);
        StackPanel panel = dialog.DialogBody;
        if (buttons.Length == 3)
        {
            var icon = new System.Windows.Shapes.Path
            {
                Data = Geometry.Parse("M12,1 H19 V7 H25 V13 H31 V19 H21 V31 H10 V19 H0 V13 H6 V7 H12 Z"),
                Fill = (Brush)FindResource("Accent"), Width = 27, Height = 27, Stretch = Stretch.Uniform,
                HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 0, 0, 13)
            };
            panel.Children.Add(icon);
        }
        var heading = PixelHeading(title);
        heading.TextAlignment = TextAlignment.Center;
        panel.Children.Add(heading);
        panel.Children.Add(new TextBlock
        {
            Text = content, TextAlignment = TextAlignment.Center, TextWrapping = TextWrapping.Wrap,
            Foreground = (Brush)FindResource("MutedInk"), Margin = new Thickness(0, 11, 0, 18)
        });
        var actions = new UniformGrid { Columns = buttons.Length, HorizontalAlignment = HorizontalAlignment.Center };
        TextBlock? feedback = canCopy ? new TextBlock
        {
            Style = (Style)FindResource("SmallText"),
            TextAlignment = TextAlignment.Center,
            Margin = new Thickness(0, 10, 0, 0),
            Visibility = Visibility.Collapsed
        } : null;
        if (feedback is not null)
            System.Windows.Automation.AutomationProperties.SetLiveSetting(feedback,
                System.Windows.Automation.AutomationLiveSetting.Polite);

        int choice = -1;
        for (int i = 0; i < buttons.Length; i++)
        {
            int result = i;
            bool copyButton = canCopy && i == 0;
            bool primary = canCopy ? !copyButton : i == 0;
            var button = new Button
            {
                Content = new TextBlock { Text = buttons[i], TextAlignment = TextAlignment.Center, TextWrapping = TextWrapping.Wrap },
                Style = (Style)FindResource(primary ? "PrimaryButton" : "QuietButton"),
                IsDefault = primary, IsCancel = buttons.Length > 1 && i == buttons.Length - 1,
                Margin = new Thickness(4, 3, 4, 0),
                Width = canCopy ? 244 : buttons.Length == 3 ? 224 : 147, MinHeight = 50,
                Padding = new Thickness(8)
            };
            System.Windows.Automation.AutomationProperties.SetName(button, buttons[i]);
            if (copyButton && report is not null && feedback is not null)
                button.Click += (_, _) => CopyStartupReport(report, feedback);
            else
                button.Click += (_, _) => { choice = result; dialog.DialogResult = true; };
            actions.Children.Add(button);
        }
        panel.Children.Add(actions);
        if (feedback is not null)
            panel.Children.Add(feedback);
        asking = true;
        try { dialog.ShowDialog(); }
        finally { asking = false; }
        return choice;
    }

    private void CopyStartupReport(string report, TextBlock feedback)
    {
        try
        {
            Clipboard.SetText(report);
            feedback.Text = T("Detalhes copiados. Cole a mensagem no canal de suporte da equipe.",
                "Details copied. Paste the message when contacting the game team.");
        }
        catch (ExternalException error)
        {
            profile.Log(error);
            feedback.Text = T("Não foi possível copiar. Tente novamente.",
                "Could not copy. Please try again.");
        }
        feedback.Visibility = Visibility.Visible;
    }

    private TextBlock PixelHeading(string text) => new()
    {
        Text = text, Style = (Style)FindResource("PixelHeading")
    };

    private TextBlock PixelLabel(string text) => new()
    {
        Text = text, Style = (Style)FindResource("PixelLabel"), Margin = new Thickness(0, 0, 0, 6)
    };

    private PixelDialog NewDialog(string title, double width)
    {
        var dialog = new PixelDialog
        {
            Title = title, Width = width, ShowInTaskbar = !IsVisible,
            WindowStartupLocation = IsVisible ? WindowStartupLocation.CenterOwner : WindowStartupLocation.CenterScreen
        };
        System.Windows.Automation.AutomationProperties.SetName(dialog.PixelClose, T("Fechar", "Close"));
        if (IsVisible)
            dialog.Owner = this;
        return dialog;
    }

    private async void SettingsClicked(object sender, RoutedEventArgs args)
    {
        PixelDialog dialog = NewDialog(T("Configurações", "Settings"), 570);
        StackPanel panel = dialog.DialogBody;
        var heading = PixelHeading(dialog.Title);
        heading.Margin = new Thickness(0, 0, 0, 16);
        panel.Children.Add(heading);

        var language = new ComboBox { ItemsSource = new[] { "Português (Brasil)", "English" },
            SelectedIndex = profile.IsEnglish ? 1 : 0, Margin = new Thickness(0, 0, 0, 15) };
        var folder = new TextBox { Text = profile.Settings.GamePath, VerticalContentAlignment = VerticalAlignment.Center };
        var choose = new Button { Content = T("Procurar", "Browse"), Style = (Style)FindResource("QuietButton"),
            Margin = new Thickness(9, 0, 0, 0) };
        choose.Click += (_, _) =>
        {
            var picker = new OpenFolderDialog { Title = T("Escolha a pasta do jogo", "Choose the game folder") };
            if (Directory.Exists(folder.Text))
                picker.InitialDirectory = folder.Text;
            if (picker.ShowDialog(dialog) == true)
                folder.Text = picker.FolderName;
        };
        var motion = new CheckBox { Content = T("Animar a cena de combate", "Animate the fight scene"),
            IsChecked = profile.Settings.Motion };
        var save = new Button { Content = T("Salvar", "Save"), IsDefault = true,
            Style = (Style)FindResource("PrimaryButton"), MinWidth = 116, Margin = new Thickness(0, 0, 7, 0) };
        var cancel = new Button { Content = T("Cancelar", "Cancel"), IsCancel = true,
            Style = (Style)FindResource("QuietButton"), MinWidth = 116 };
        Func<Task>? maintenance = null;
        var check = new Button
        {
            Content = T("Verificar atualizações", "Check for updates"),
            Style = (Style)FindResource("QuietButton"),
            Margin = new Thickness(0, 0, 7, 5)
        };
        var repair = new Button
        {
            Content = T("Verificar e reparar arquivos", "Verify and repair files"),
            Style = (Style)FindResource("QuietButton"),
            IsEnabled = current is not null,
            Margin = new Thickness(0, 0, 0, 5)
        };
        check.Click += (_, _) =>
        {
            maintenance = CheckAsync;
            dialog.DialogResult = true;
        };
        repair.Click += (_, _) =>
        {
            maintenance = RepairAsync;
            dialog.DialogResult = true;
        };
        save.Click += (_, _) => dialog.DialogResult = true;
        var actions = new WrapPanel { HorizontalAlignment = HorizontalAlignment.Right };
        actions.Children.Add(save);
        actions.Children.Add(cancel);
        var languageLabel = PixelLabel(T("Idioma", "Language"));
        System.Windows.Automation.AutomationProperties.SetLabeledBy(language, languageLabel);
        panel.Children.Add(languageLabel);
        panel.Children.Add(language);
        var folderLabel = PixelLabel(T("Pasta do jogo", "Game folder"));
        System.Windows.Automation.AutomationProperties.SetLabeledBy(folder, folderLabel);
        panel.Children.Add(folderLabel);
        var folderRow = new DockPanel();
        DockPanel.SetDock(choose, Dock.Right);
        folderRow.Children.Add(choose);
        folderRow.Children.Add(folder);
        panel.Children.Add(folderRow);
        panel.Children.Add(new Border
        {
            Child = motion, Padding = new Thickness(11), Margin = new Thickness(0, 16, 0, 17),
            Background = (Brush)FindResource("Inset"), BorderBrush = (Brush)FindResource("Edge"),
            BorderThickness = new Thickness(2)
        });
        panel.Children.Add(PixelLabel(T("Manutenção", "Maintenance")));
        var maintenanceActions = new WrapPanel { Margin = new Thickness(0, 0, 0, 12) };
        maintenanceActions.Children.Add(check);
        maintenanceActions.Children.Add(repair);
        panel.Children.Add(maintenanceActions);
        panel.Children.Add(actions);
        if (dialog.ShowDialog() != true)
            return;
        if (maintenance is not null)
        {
            await maintenance();
            return;
        }

        await RunAsync(T("Salvando configurações…", "Saving settings…"), async token =>
        {
            string requested = folder.Text.Trim();
            if (!Path.IsPathFullyQualified(requested))
                throw new InvalidDataException("Choose an absolute game folder.");
            string newPath = Path.GetFullPath(requested);
            if (newPath.StartsWith(@"\\", StringComparison.Ordinal) || newPath.Split(Path.DirectorySeparatorChar)
                    .Contains("TheLastTeacher-content", StringComparer.OrdinalIgnoreCase))
                throw new InvalidDataException("Choose a local folder outside the managed game content.");
            InstallPaths.NoLinks(newPath);
            if (!InstallPaths.SamePath(newPath, profile.Settings.GamePath) && current is not null)
            {
                if (GameRunning())
                {
                    ShowGameRunning();
                    return;
                }
                IProgress<TransferProgress> progress = Transfer();
                await Task.Run(() => profile.Game.MoveToAsync(profile.At(newPath), progress, token), token);
            }
            profile.Save(new Preferences(newPath, language.SelectedIndex == 1 ? "en" : "pt-BR", motion.IsChecked == true));
            ReadInstalled();
            RenderNotes();
        });
    }

    private void MotionClicked(object sender, RoutedEventArgs args)
    {
        try
        {
            profile.Save(profile.Settings with { Motion = !profile.Settings.Motion });
            RefreshMotion();
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidDataException) { DisplayError(error); }
    }

    private void MinimizeClicked(object sender, RoutedEventArgs args) => SystemCommands.MinimizeWindow(this);

    private void MaximizeClicked(object sender, RoutedEventArgs args)
    {
        if (WindowState == WindowState.Maximized)
            SystemCommands.RestoreWindow(this);
        else
            SystemCommands.MaximizeWindow(this);
    }

    private void CloseClicked(object sender, RoutedEventArgs args) => Close();

    private async void PlayClicked(object sender, RoutedEventArgs args) => await PlayAsync(closeOnSuccess: false);
    private async void UpdateClicked(object sender, RoutedEventArgs args) => await UpdateAsync(playWhenReady: false);
    private void CancelClicked(object sender, RoutedEventArgs args) => operation?.Cancel();

    protected override void OnClosing(CancelEventArgs args)
    {
        if (operation is not null)
        {
            closing = true;
            operation.Cancel();
            args.Cancel = true;
        }
        else
        {
            animation.Stop();
        }
        base.OnClosing(args);
    }
}
