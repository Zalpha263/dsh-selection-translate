using System.IO;
using System.Text;

namespace DshSelectionHelper.Core;

/// <summary>
/// Deliberately tiny stderr + local-file logger. Callers must only pass
/// operational messages, exception type names, window class/process names and
/// counts -- never selected text, translated text, tokens or clipboard data.
/// </summary>
internal static class Diagnostics
{
    private static readonly object Gate = new();
    private static readonly string LogDirectory = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "dsh-selection-translate");
    private static readonly string LogFile = Path.Combine(LogDirectory, "helper.log");
    private static readonly string TempLogFile = Path.Combine(Path.GetTempPath(), "dsh-selection-translate-helper.log");
    private static readonly string AppLogFile = Path.Combine(AppContext.BaseDirectory, "helper.log");

    public static void Log(string message)
    {
        try
        {
            lock (Gate)
            {
                AppendFile(message);
                try
                {
                    Console.Error.WriteLine($"[DSHSelectionHelper] {DateTime.Now:HH:mm:ss.fff} {message}");
                }
                catch
                {
                    // A closed or blocked stderr pipe must not discard the file log.
                }
            }
        }
        catch
        {
            // A WinExe may not own a console; diagnostics are optional.
        }
    }

    private static void AppendFile(string message)
    {
        var line = $"{DateTime.Now:yyyy-MM-dd HH:mm:ss.fff} {message}{Environment.NewLine}";
        try
        {
            File.AppendAllText(AppLogFile, line, Encoding.UTF8);
            return;
        }
        catch
        {
            // A packaged install can be read-only; try the per-user locations below.
        }

        try
        {
            Directory.CreateDirectory(LogDirectory);
            var info = new FileInfo(LogFile);
            if (info.Exists && info.Length > 2 * 1024 * 1024)
            {
                var previous = LogFile + ".old";
                File.Delete(previous);
                File.Move(LogFile, previous);
            }

            File.AppendAllText(LogFile, line, Encoding.UTF8);
        }
        catch (Exception exception)
        {
            // Diagnostics must never interfere with selection or translation.
            _ = exception;
        }

        try
        {
            File.AppendAllText(TempLogFile, line, Encoding.UTF8);
        }
        catch (Exception exception)
        {
            _ = exception;
        }
    }

    public static void LogException(string context, Exception exception)
    {
        var trace = exception.StackTrace ?? string.Empty;
        var firstFrame = trace.Split('\n', StringSplitOptions.RemoveEmptyEntries).FirstOrDefault()?.Trim() ?? string.Empty;
        Log($"{context}: {exception.GetType().Name}{(firstFrame.Length > 0 ? " | " + firstFrame : string.Empty)}");
    }
}
