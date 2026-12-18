using System.Diagnostics;
using System.IO;
using System.Windows;

namespace LastTeacher.Desktop;

public partial class MainWindow
{
    private Version? launcherUpgrade;

    private void SetLauncherUpdateLabel()
    {
        LauncherUpdateButton.Content = T("Atualizar launcher", "Update launcher");
        LauncherUpdateButton.Visibility = launcherUpgrade is null ? Visibility.Collapsed : Visibility.Visible;
        AppVersionLabel.Visibility = launcherUpgrade is null ? Visibility.Visible : Visibility.Collapsed;
        LauncherUpdateButton.ToolTip = launcherUpgrade is { } latest ? $"Launcher {LauncherVersion} → {latest}" : null;
    }

    private async void LauncherUpdateClicked(object sender, RoutedEventArgs args)
    {
        if (operation is not null || asking || launcherUpgrade is not { } version)
            return;
        if (Ask(T("Atualizar launcher", "Update launcher"),
                T($"Launcher {LauncherVersion} → {version}\nO launcher vai fechar durante a instalação e abrir novamente.",
                  $"Launcher {LauncherVersion} → {version}\nThe launcher will close during installation and reopen."),
                T("Atualizar launcher", "Update launcher"), T("Agora não", "Not now")) != 0)
            return;

        string path = profile.LauncherInstallerPath;
        bool installerStarted = false;
        await RunAsync(T("Baixando a atualização do launcher…", "Downloading the launcher update…"), async token =>
        {
            TransferBar.IsIndeterminate = true;
            InstallPaths.NoLinks(path);
            File.Delete(path);
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
            timeout.CancelAfter(TimeSpan.FromMinutes(10));
            IProgress<(long Received, long Total)> progress = new Progress<(long Received, long Total)>(value =>
            {
                if (operation is null)
                    return;
                TransferBar.IsIndeterminate = false;
                TransferBar.Value = 100d * value.Received / value.Total;
                Status.Text = T($"Baixando launcher… {Megabytes(value.Received)} / {Megabytes(value.Total)} MB",
                    $"Downloading launcher… {Megabytes(value.Received)} / {Megabytes(value.Total)} MB");
            });
            try
            {
                await feed.DownloadLauncherInstallerAsync(version, path,
                    (received, total) => progress.Report((received, total)), timeout.Token);
                token.ThrowIfCancellationRequested();
                InstallPaths.NoLinks(path);
                StartLauncherInstaller(path);
                installerStarted = true;
            }
            finally
            {
                if (!installerStarted)
                    File.Delete(path);
            }
        }, error =>
        {
            profile.Log(error);
            if (!closing)
                ShowReportableError(T("Não foi possível atualizar o launcher", "The launcher could not be updated"),
                    T("O instalador não pôde ser baixado, verificado ou aberto. Confira a conexão e tente novamente.",
                      "The installer could not be downloaded, verified or opened. Check your connection and try again."),
                    NewSupportReport("launcher", "LAUNCHER_UPDATE_ERROR", error.HResult));
        });
        if (installerStarted && !closing)
            Close();
    }

    private void StartLauncherInstaller(string path)
    {
        var installer = new ProcessStartInfo(path) { UseShellExecute = true };
        installer.ArgumentList.Add("/SILENT");
        installer.ArgumentList.Add("/SP-");
        installer.ArgumentList.Add("/NORESTART");
        installer.ArgumentList.Add($"/LANG={(profile.IsEnglish ? "en" : "ptbr")}");
        installer.ArgumentList.Add($"/DIR={Path.TrimEndingDirectorySeparator(AppContext.BaseDirectory)}");
        installer.ArgumentList.Add($"/TLTUPDATE={Environment.ProcessId}");
        using Process process = Process.Start(installer) ?? throw new IOException("Could not start launcher setup.");
    }

    private async Task CleanLauncherInstallerAsync()
    {
        string path = profile.LauncherInstallerPath;
        for (int attempt = 0; attempt < 8 && operation is null && File.Exists(path); attempt++)
        {
            try
            {
                InstallPaths.NoLinks(path);
                File.Delete(path);
                return;
            }
            catch (IOException) when (attempt < 7)
            {
                // The new launcher can start before the installer process releases its executable.
                await Task.Delay(500);
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            {
                profile.Log(error);
                return;
            }
        }
    }
}
