using System.IO;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Windows;

namespace LastTeacher.Desktop;

internal static class Program
{
    [STAThread]
    private static int Main(string[] args)
    {
        string config = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "TheLastTeacher", "Launcher");
        Uri? localFeed = null;
        string channel = "stable";
        bool english = !System.Globalization.CultureInfo.CurrentUICulture.TwoLetterISOLanguageName.Equals("pt",
            StringComparison.OrdinalIgnoreCase);
#if TLT_LOCAL_TEST
        string? localTestRoot = Environment.GetEnvironmentVariable("TLT_TEST_PROFILE");
        if (!string.IsNullOrWhiteSpace(localTestRoot))
            config = Path.GetFullPath(localTestRoot);
        if (Uri.TryCreate(Environment.GetEnvironmentVariable("TLT_TEST_FEED"), UriKind.Absolute, out Uri? endpoint))
        {
            localFeed = endpoint;
            channel = "test";
        }
#endif
        string suffix = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(config)))[..16];
        using var single = new Mutex(false, @"Local\TheLastTeacher-Launcher-" + suffix);
        string pipeName = $"TheLastTeacher-Activate-{System.Diagnostics.Process.GetCurrentProcess().SessionId}-{suffix}";
        if (!TryAcquire(single) && (LauncherActivation.Request(pipeName) || !TryAcquire(single)))
            return 0;

        try
        {
            var app = new Application();
            app.Resources.MergedDictionaries.Add(new ResourceDictionary
            {
                Source = new Uri("pack://application:,,,/PixelTheme.xaml")
            });
            var profile = new Profile(config, channel);
            english = profile.IsEnglish;
            using var feed = new ReleaseFeed(localFeed);
            var window = new MainWindow(profile, feed, args.Contains("--direct", StringComparer.Ordinal));
            app.ShutdownMode = ShutdownMode.OnExplicitShutdown;
            app.MainWindow = window;
            window.Closed += (_, _) => app.Shutdown();
            using var activationStop = new CancellationTokenSource();
            Task activation = LauncherActivation.ListenAsync(pipeName, window, profile, activationStop.Token);
            app.Startup += async (_, _) => await window.StartAsync();
            try { return app.Run(); }
            finally
            {
                activationStop.Cancel();
                activation.GetAwaiter().GetResult();
            }
        }
        catch (Exception error)
        {
            string details = english
                ? "The launcher could not open. Would you like to send the error code and launcher version to the team?"
                : "O launcher não conseguiu abrir. Quer enviar o código do erro e a versão do launcher à equipe?";
            if (MessageBox.Show(details, "The Last Teacher", MessageBoxButton.YesNo, MessageBoxImage.Error,
                    MessageBoxResult.No) == MessageBoxResult.Yes)
            {
                var report = new SupportReport(Guid.NewGuid(), "launcher", english ? "en" : "pt-br",
                    "LAUNCHER_STARTUP_ERROR", $"0x{error.HResult:X8}", null,
                    Assembly.GetExecutingAssembly().GetName().Version!.ToString(3));
                bool sent = report.SendAsync(CancellationToken.None).GetAwaiter().GetResult();
                MessageBox.Show(sent
                    ? english ? $"Report sent: {report.EventId}" : $"Erro enviado: {report.EventId}"
                    : english ? "We could not send the report." : "Não foi possível enviar o erro.",
                    "The Last Teacher", MessageBoxButton.OK);
            }
            return 1;
        }
        finally
        {
            single.ReleaseMutex();
        }
    }

    private static bool TryAcquire(Mutex mutex)
    {
        try { return mutex.WaitOne(0); }
        catch (AbandonedMutexException) { return true; }
    }
}
