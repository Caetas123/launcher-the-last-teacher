using System.IO;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Threading;
using Microsoft.Win32.SafeHandles;

namespace LastTeacher.Desktop;

internal static class LauncherActivation
{
    private const byte Activate = 1;

    public static bool Request(string name)
    {
        try
        {
            using var client = new NamedPipeClientStream(".", name, PipeDirection.Out, PipeOptions.CurrentUserOnly);
            client.Connect(3500);
            if (GetNamedPipeServerProcessId(client.SafePipeHandle, out uint owner))
                AllowSetForegroundWindow(owner);
            client.WriteByte(Activate);
            return true;
        }
        catch (Exception error) when (error is IOException or TimeoutException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    public static async Task ListenAsync(string name, MainWindow window, Profile profile, CancellationToken token)
    {
        try
        {
            using var server = new NamedPipeServerStream(name, PipeDirection.In, 1,
                PipeTransmissionMode.Byte, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
            byte[] message = new byte[1];
            while (!token.IsCancellationRequested)
            {
                await server.WaitForConnectionAsync(token).ConfigureAwait(false);
                try
                {
                    using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token);
                    deadline.CancelAfter(TimeSpan.FromSeconds(3));
                    if (await server.ReadAsync(message, deadline.Token).ConfigureAwait(false) == 1 && message[0] == Activate)
                        _ = window.Dispatcher.BeginInvoke(DispatcherPriority.Normal, (Action)window.ShowExistingWindow);
                }
                catch (Exception error) when (error is IOException or OperationCanceledException)
                {
                    // A disconnected or incomplete request should not prevent the next launch from activating the window.
                }
                finally
                {
                    server.Disconnect();
                }
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            profile.Log(error);
        }
    }

    public static void BringToForeground(Window window)
    {
        if (window.WindowState == WindowState.Minimized)
            window.WindowState = WindowState.Normal;

        nint handle = new WindowInteropHelper(window).Handle;
        nint popup = GetLastActivePopup(handle);
        if (popup != handle && IsWindowVisible(popup))
            SetForegroundWindow(popup);
        else
            window.Activate();
    }

    [DllImport("kernel32.dll", ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetNamedPipeServerProcessId(SafePipeHandle pipe, out uint processId);

    [DllImport("user32.dll", ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool AllowSetForegroundWindow(uint processId);

    [DllImport("user32.dll", ExactSpelling = true)]
    private static extern nint GetLastActivePopup(nint window);

    [DllImport("user32.dll", ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool IsWindowVisible(nint window);

    [DllImport("user32.dll", ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetForegroundWindow(nint window);
}
