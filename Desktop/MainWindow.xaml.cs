using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Net.Http;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Microsoft.Win32;

namespace LastTeacher.Desktop;

public partial class MainWindow : Window
{
    private readonly Profile profile;
    private readonly ReleaseFeed feed;
    private readonly bool direct;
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
            RenderNotes();
            await CheckAsync();
            if (!direct)
                return;

            if (current is null || !await IsPlayableAsync())
            {
                ShowLauncher();
                return;
            }

            if (UpdateAvailable)
            {
                int choice = Ask(T("Atualização disponível", "Update available"),
                    T($"A versão {available!.DisplayVersion} está disponível. O que deseja fazer?",
                        $"Version {available!.DisplayVersion} is available. What would you like to do?"),
                    T("Atualizar e jogar", "Update and play"), T("Jogar sem atualizar", "Play without updating"),
                    T("Cancelar", "Cancel"));
                if (choice == 0)
                {
                    ShowLauncher();
                    await UpdateAsync(playWhenReady: true);
                }
                else if (choice == 1)
                {
                    Launch(close: true);
                }
                else
                {
                    Close();
                }
            }
            else if (offline)
            {
                if (Ask(T("Consulta indisponível", "Update check unavailable"),
                    T("Não foi possível consultar o servidor. Você pode jogar a versão instalada.",
                    "The server could not be reached. You can play the installed version."),
                    T("Jogar", "Play"), T("Cancelar", "Cancel")) == 0)
                    Launch(close: true);
                else
                    Close();
            }
            else
            {
                Launch(close: true);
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
        SettingsButton.Content = T("Configurações", "Settings");
        NotesHeading.Text = T("Notas da versão", "Patch notes");
        PlayButton.Content = current is not null && UpdateAvailable
            ? T("Jogar sem atualizar", "Play without updating") : T("Jogar", "Play");
        UpdateButton.Content = current is null ? T("Instalar jogo", "Install game") : T("Atualizar", "Update");
        CheckButton.Content = T("Verificar atualizações", "Check for updates");
        RepairButton.Content = T("Verificar e reparar", "Verify and repair");
        CancelButton.Content = T("Cancelar operação", "Cancel operation");
        RefreshMotion();
    }

    private bool UpdateAvailable => available is not null && (current is null || available.Number > current.Release.Number);

    private void RenderStatus(string? message = null)
    {
        SetLabels();
        bool busy = operation is not null;
        SettingsButton.IsEnabled = !busy;
        CheckButton.IsEnabled = !busy;
        PlayButton.IsEnabled = !busy && current is not null && !corrupted;
        UpdateButton.IsEnabled = !busy && UpdateAvailable;
        RepairButton.IsEnabled = !busy && current is not null;
        CancelButton.Visibility = busy ? Visibility.Visible : Visibility.Collapsed;
        TransferBar.Visibility = busy ? Visibility.Visible : Visibility.Collapsed;

        string installed = T("Instalada", "Installed") + " " + (current?.Release.DisplayVersion ?? "—");
        string published = T("Disponível", "Available") + " " + (available?.DisplayVersion ?? "—");
        string summary = message ?? (corrupted ? T("A instalação precisa de reparo.", "The installation needs repair.")
            : offline ? T("Sem consulta ao servidor. Exibindo dados em cache, se houver.",
                "Update check unavailable. Showing any cached release information.")
            : UpdateAvailable ? T("Versão disponível para download.", "A release is ready to download.")
            : current is not null ? T("O jogo está atualizado.", "The game is up to date.")
            : T("Selecione uma pasta para instalar o jogo.", "Choose a folder to install the game."));
        Status.Text = $"{installed}   |   {published}\n{summary}";
    }

    private void RenderNotes()
    {
        Notes.Children.Clear();
        if ((available ?? current?.Release) is not Release release)
        {
            AddNote(T("As notas aparecem após consultar uma versão disponível.", "Patch notes appear after a release is found."), false);
            return;
        }

        foreach (Patch patch in new[] { release.Notes }.Concat(release.History))
        {
            DateTimeOffset published = DateTimeOffset.Parse(patch.Published, CultureInfo.InvariantCulture);
            var culture = CultureInfo.GetCultureInfo(profile.Settings.Language);
            string version = published.ToLocalTime().ToString("d MMM yyyy", culture) + "  ·  " + patch.Commit[..8];
            AddNote(version, true);
            foreach (string text in profile.IsEnglish ? patch.English : patch.Portuguese)
                AddNote("•  " + text, false);
        }
    }

    private void AddNote(string text, bool heading)
    {
        Notes.Children.Add(new TextBlock
        {
            Text = text, TextWrapping = TextWrapping.Wrap,
            Foreground = new SolidColorBrush(heading ? Color.FromRgb(255, 211, 128) : Color.FromRgb(218, 222, 239)),
            FontWeight = heading ? FontWeights.SemiBold : FontWeights.Normal,
            Margin = heading ? new Thickness(0, 5, 0, 8) : new Thickness(0, 0, 0, 11),
            LineHeight = 21
        });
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
        await RunAsync(T("Consultando atualizações…", "Checking for updates…"), async token =>
        {
            TransferBar.IsIndeterminate = true;
            using var limit = CancellationTokenSource.CreateLinkedTokenSource(token);
            limit.CancelAfter(TimeSpan.FromSeconds(direct && !IsVisible ? 4 : 12));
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
                profile.Log(error);
            }
            RenderNotes();
        });
    }

    private async Task<bool> IsPlayableAsync()
    {
        InstalledGame? installed = current;
        if (installed is null)
            return false;
        bool valid = false;
        await RunAsync(T("Verificando a instalação…", "Checking the installation…"), async token =>
        {
            TransferBar.IsIndeterminate = true;
            valid = await Task.Run(() => profile.Game.VerifyAsync(installed, token), token);
            corrupted = !valid;
        });
        return valid;
    }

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
        if (completed && playWhenReady)
            Launch(close: true);
    }

    private async Task RepairAsync()
    {
        if (current is null || GameRunning())
        {
            if (GameRunning())
                ShowGameRunning();
            return;
        }
        byte[] envelope = current.Envelope;
        string? outcome = null;
        await RunAsync(T("Verificando arquivos…", "Verifying files…"), async token =>
        {
            GameInstallation game = profile.Game;
            if (await Task.Run(() => game.VerifyAsync(current, token), token))
            {
                corrupted = false;
                outcome = T("Todos os arquivos passaram na verificação.", "All files passed verification.");
                return;
            }
            corrupted = true;
            IProgress<TransferProgress> progress = Transfer();
            await Task.Run(() => game.ApplyAsync(envelope, feed, progress, token), token);
            ReadInstalled();
            outcome = T("Reparo concluído.", "Repair complete.");
        });
        if (outcome is not null)
            RenderStatus(outcome);
    }

    private IProgress<TransferProgress> Transfer() => new Progress<TransferProgress>(value =>
    {
        if (operation is null)
            return;
        TransferBar.IsIndeterminate = false;
        TransferBar.Value = value.Total == 0 ? 0 : 100d * value.Processed / value.Total;
        string checkedSize = $"{MiB(value.Processed)} / {MiB(value.Total)} MiB";
        string transferred = $"{MiB(value.Transferred)} MiB";
        RenderStatus(T($"Validados {checkedSize}  ·  Baixados {transferred}",
            $"Verified {checkedSize}  ·  Downloaded {transferred}"));
    });

    private string MiB(long bytes) => (bytes / 1048576d).ToString("N1", CultureInfo.GetCultureInfo(profile.Settings.Language));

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
            result = T("Operação interrompida. Consulte o log do launcher para detalhes.",
                "Operation interrupted. See the launcher log for details.");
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
            _ => T("Não foi possível concluir a operação. Veja os detalhes no log do launcher.",
                "Could not finish the operation. See the launcher log for details.")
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

    private void Launch(bool close)
    {
        if (current is null || GameRunning())
        {
            if (close)
                Close();
            else
                ShowGameRunning();
            return;
        }
        try
        {
            using Process? game = Process.Start(new ProcessStartInfo(current.Executable)
            {
                WorkingDirectory = current.Directory,
                UseShellExecute = false
            });
            if (game is null)
                throw new IOException("The game process failed to start.");
            if (close)
                Close();
        }
        catch (Exception error) when (error is IOException or Win32Exception or InvalidOperationException)
        {
            DisplayError(error);
        }
    }

    private void RefreshMotion()
    {
        MotionButton.Content = profile.Settings.Motion ? T("Pausar cena", "Pause scene") : T("Animar cena", "Animate scene");
        if (profile.Settings.Motion && IsVisible)
            animation.Start();
        else
            animation.Stop();
    }

    private int Ask(string title, string content, params string[] buttons)
    {
        Window dialog = NewDialog(title, 465);
        var panel = new StackPanel { Margin = new Thickness(20) };
        panel.Children.Add(new TextBlock { Text = content, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 19) });
        var actions = new WrapPanel { HorizontalAlignment = HorizontalAlignment.Right };
        int choice = -1;
        for (int i = 0; i < buttons.Length; i++)
        {
            int result = i;
            var button = new Button { Content = buttons[i], IsDefault = i == 0, Margin = new Thickness(5, 2, 0, 2), Padding = new Thickness(13, 7, 13, 7) };
            button.Click += (_, _) => { choice = result; dialog.Close(); };
            actions.Children.Add(button);
        }
        panel.Children.Add(actions);
        dialog.Content = panel;
        asking = true;
        try { dialog.ShowDialog(); }
        finally { asking = false; }
        return choice;
    }

    private Window NewDialog(string title, double width)
    {
        var dialog = new Window
        {
            Title = title, Width = width, SizeToContent = SizeToContent.Height, ResizeMode = ResizeMode.NoResize,
            Background = new SolidColorBrush(Color.FromRgb(23, 30, 48)), Foreground = Brushes.White,
            FontFamily = FontFamily, FontSize = 14, ShowInTaskbar = !IsVisible,
            WindowStartupLocation = IsVisible ? WindowStartupLocation.CenterOwner : WindowStartupLocation.CenterScreen
        };
        if (IsVisible)
            dialog.Owner = this;
        return dialog;
    }

    private async void SettingsClicked(object sender, RoutedEventArgs args)
    {
        Window dialog = NewDialog(T("Configurações", "Settings"), 525);
        var panel = new StackPanel { Margin = new Thickness(20) };
        var language = new ComboBox { ItemsSource = new[] { "Português (Brasil)", "English" },
            SelectedIndex = profile.IsEnglish ? 1 : 0, Margin = new Thickness(0, 5, 0, 12) };
        var folder = new TextBox { Text = profile.Settings.GamePath, Margin = new Thickness(0, 5, 0, 9) };
        var choose = new Button { Content = T("Procurar…", "Browse…"), Padding = new Thickness(12, 5, 12, 5) };
        choose.Click += (_, _) =>
        {
            var picker = new OpenFolderDialog { Title = T("Escolha a pasta do jogo", "Choose the game folder") };
            if (Directory.Exists(folder.Text))
                picker.InitialDirectory = folder.Text;
            if (picker.ShowDialog(dialog) == true)
                folder.Text = picker.FolderName;
        };
        var motion = new CheckBox { Content = T("Animar a cena de combate", "Animate the fight scene"),
            IsChecked = profile.Settings.Motion, Foreground = Brushes.White, Margin = new Thickness(0, 14, 0, 13) };
        var save = new Button { Content = T("Salvar", "Save"), IsDefault = true, Margin = new Thickness(0, 0, 6, 0), Padding = new Thickness(12, 5, 12, 5) };
        var cancel = new Button { Content = T("Cancelar", "Cancel"), IsCancel = true, Padding = new Thickness(12, 5, 12, 5) };
        save.Click += (_, _) => dialog.DialogResult = true;
        var actions = new WrapPanel { HorizontalAlignment = HorizontalAlignment.Right };
        actions.Children.Add(save);
        actions.Children.Add(cancel);
        panel.Children.Add(new TextBlock { Text = T("Idioma", "Language") });
        panel.Children.Add(language);
        panel.Children.Add(new TextBlock { Text = T("Pasta do jogo", "Game folder") });
        panel.Children.Add(folder);
        panel.Children.Add(choose);
        panel.Children.Add(motion);
        panel.Children.Add(actions);
        dialog.Content = panel;
        if (dialog.ShowDialog() != true)
            return;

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

    private async void PlayClicked(object sender, RoutedEventArgs args)
    {
        if (await IsPlayableAsync())
            Launch(close: false);
    }

    private async void UpdateClicked(object sender, RoutedEventArgs args) => await UpdateAsync(playWhenReady: false);
    private async void CheckClicked(object sender, RoutedEventArgs args) => await CheckAsync();
    private async void RepairClicked(object sender, RoutedEventArgs args) => await RepairAsync();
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
