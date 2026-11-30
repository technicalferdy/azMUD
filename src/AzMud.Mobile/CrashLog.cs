using System.Globalization;
using Avalonia.Threading;

namespace AzMud.Mobile;

/// <summary>
/// Errors nothing else caught: written to <c>crash/errors-&lt;time&gt;.log</c> in the app's data folder and to the
/// console (the Mac preview's terminal), and those on the UI thread are survived rather than ending the app, as the
/// desktop app's CrashReporter does.
/// </summary>
public static class CrashLog
{
    public static string Folder => Path.Combine(MobilePaths.Home, "crash");

    /// <summary>The last error written (shown to the user once), or null.</summary>
    public static event Action<string>? Logged;

    public static void Install()
    {
        Dispatcher.UIThread.UnhandledException += (_, e) =>
        {
            Write("Unhandled exception on the UI thread", e.Exception);
            e.Handled = true;
        };
        AppDomain.CurrentDomain.UnhandledException += (_, e) =>
            Write("Unhandled exception", e.ExceptionObject as Exception);
        TaskScheduler.UnobservedTaskException += (_, e) =>
        {
            Write("Unobserved task exception", e.Exception);
            e.SetObserved();
        };
    }

    public static void Write(string what, Exception? exception)
    {
        var text = $"azMUD {DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture)}: {what}{Environment.NewLine}{exception}";
        Console.Error.WriteLine(text);
        System.Diagnostics.Trace.WriteLine(text);
        string? path = null;
        try
        {
            Directory.CreateDirectory(Folder);
            path = Path.Combine(Folder, $"errors-{DateTime.Now.ToString("yyyyMMdd-HHmmss-fff", CultureInfo.InvariantCulture)}.log");
            File.WriteAllText(path, text + Environment.NewLine);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        try
        {
            Logged?.Invoke($"azMUD internal error: {exception?.Message ?? what}" + (path is null ? "" : $" (logged to {path})"));
        }
        catch (Exception) { }
    }
}
