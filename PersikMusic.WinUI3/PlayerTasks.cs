using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;

namespace PersikMusic.WinUI3;

internal static class PlayerTasks
{
    private delegate void Click(int command);
    private delegate int Install(nint window, Click handler);
    private delegate int Publish();
    private static readonly Click Callback = QueueCommand;
    private static readonly List<(EventWaitHandle Signal, RegisteredWaitHandle Wait)> Signals = [];
    private static MainWindow? _window;
    private static readonly NamedWaitHandleOptions Options = new() { CurrentUserOnly = true, CurrentSessionOnly = true };
    private static readonly string Prefix = "PersikMusic." + Convert.ToHexString(
        SHA256.HashData(Encoding.UTF8.GetBytes(AppContext.BaseDirectory.ToUpperInvariant())));

    internal static int CommandIndex(string arg) => arg switch
    {
        "--previous" => 0, "--play-pause" => 1, "--next" => 2, _ => -1
    };

    internal static bool ForwardCommand(string[] args)
    {
        if (args.Length != 2 || CommandIndex(args[1]) is not (>= 0 and <= 2)) return false;
        try
        {
            if (!EventWaitHandle.TryOpenExisting(Prefix + CommandIndex(args[1]), Options, out var signal)) return false;
            using (signal) return signal.Set();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return false; }
    }

    private static void QueueCommand(int command)
    {
        try
        {
            var window = _window;
            window?.DispatcherQueue.TryEnqueue(() => window.PlayerCommand(command));
        }
        catch (Exception ex) { System.Diagnostics.Trace.TraceWarning(ex.GetType().Name); }
    }

    internal static void Attach(MainWindow window)
    {
        _window = window;
        try
        {
            // The window subclass and managed callback live until process exit.
            if (!NativeLibrary.TryLoad(Path.Combine(AppContext.BaseDirectory, "PersikPeaks.dll"), out var dll) ||
                !NativeLibrary.TryGetExport(dll, "AttachPlayerControls", out var attach) ||
                !NativeLibrary.TryGetExport(dll, "PublishPlayerTasks", out var publish)) return;

            Marshal.GetDelegateForFunctionPointer<Install>(attach)(WinRT.Interop.WindowNative.GetWindowHandle(window), Callback);
            for (int i = 0; i < 3; i++)
            {
                var signal = new EventWaitHandle(false, EventResetMode.AutoReset, Prefix + i, Options);
                var wait = ThreadPool.RegisterWaitForSingleObject(signal, static (value, _) => QueueCommand((int)value!), i, Timeout.Infinite, false);
                Signals.Add((signal, wait));
            }
            _ = Task.Run(() => Marshal.GetDelegateForFunctionPointer<Publish>(publish)());
        }
        catch (Exception ex) { System.Diagnostics.Trace.TraceWarning(ex.GetType().Name); }
    }

    internal static void Detach()
    {
        _window = null;
        foreach (var (signal, wait) in Signals)
        {
            wait.Unregister(null);
            signal.Dispose();
        }
        Signals.Clear();
    }
}
