using System.Text;

namespace ZapretManager.Core;

public static class Logger
{
    private static readonly object Lock = new();
    private static readonly Encoding Utf8NoBom = new UTF8Encoding(false);

    /// <summary>Raised on any thread after a line is written.</summary>
    public static event Action<string>? LineAdded;

    public static void Info(string message) => Write("INFO", message);

    public static void Warn(string message) => Write("WARN", message);

    public static void Error(string message) => Write("ERROR", message);

    public static void Debug(string message)
    {
#if DEBUG
        Write("DEBUG", message);
#endif
    }

    private static void Write(string level, string message)
    {
        string line = $"[{DateTime.Now:HH:mm:ss}] {message}";
        lock (Lock)
        {
            try
            {
                Directory.CreateDirectory(AppPaths.LogDir);
                RotateIfNeeded();
                File.AppendAllText(AppPaths.LogFile,
                    $"{DateTime.Now:yyyy-MM-dd HH:mm:ss} [{level}] {message}{Environment.NewLine}", Utf8NoBom);
            }
            catch
            {
                // logging must never crash the app
            }
        }

        try { LineAdded?.Invoke(line); } catch { }
        try { Console.WriteLine(line); } catch { }
    }

    private static void RotateIfNeeded()
    {
        var fi = new FileInfo(AppPaths.LogFile);
        if (fi.Exists && fi.Length > 2 * 1024 * 1024)
        {
            string old = AppPaths.LogFile + ".old";
            try
            {
                if (File.Exists(old)) File.Delete(old);
                File.Move(AppPaths.LogFile, old);
            }
            catch { }
        }
    }

    public static string[] ReadTail(int maxLines = 120)
    {
        try
        {
            if (!File.Exists(AppPaths.LogFile)) return Array.Empty<string>();
            var lines = File.ReadAllLines(AppPaths.LogFile, Encoding.UTF8);
            if (lines.Length <= maxLines) return lines;
            return lines[^maxLines..];
        }
        catch
        {
            return Array.Empty<string>();
        }
    }
}
