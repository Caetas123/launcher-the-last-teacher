using System.IO;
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
            MessageBox.Show(error.Message, "The Last Teacher Launcher", MessageBoxButton.OK, MessageBoxImage.Error);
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
