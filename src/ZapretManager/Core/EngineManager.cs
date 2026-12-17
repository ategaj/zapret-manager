using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;

namespace ZapretManager.Core;

public static class EngineManager
{
    private static readonly object Lock = new();

    private static readonly string[] PreservedUserFiles =
    {
        Path.Combine("lists", "list-general-user.txt"),
        Path.Combine("lists", "list-exclude-user.txt"),
        Path.Combine("lists", "ipset-exclude-user.txt"),
        Path.Combine("lists", "ipset-all.txt"),
    };

    /// <summary>Version of the engine bundled with the app (read from service.bat).</summary>
    public static string SourceEngineVersion => ReadEngineVersion(AppPaths.SourceEngineDir) ?? "?";

    public static string InstalledEngineVersion => ReadEngineVersion(AppPaths.EngineDir) ?? "—";

    public static string? ReadEngineVersion(string dir)
    {
        try
        {
            string serviceBat = Path.Combine(dir, "service.bat");
            if (!File.Exists(serviceBat)) return null;
            var m = Regex.Match(File.ReadAllText(serviceBat, Encoding.UTF8),
                @"(?im)^\s*@?set\s+""?LOCAL_VERSION=([^""\s]+)");
            return m.Success ? m.Groups[1].Value : null;
        }
        catch
        {
            return null;
        }
    }

    public static bool IsReady => File.Exists(AppPaths.EngineExePath) &&
                                  File.Exists(Path.Combine(AppPaths.EngineDir, "service.bat"));

    /// <summary>Copies the bundled engine to ProgramData if it is missing or outdated.</summary>
    public static void EnsureEngine(bool force = false)
    {
        lock (Lock)
        {
            string src = AppPaths.SourceEngineDir;
            string dst = AppPaths.EngineDir;
            if (!File.Exists(Path.Combine(src, "bin", "winws2.exe")))
                throw new InvalidOperationException(
                    $"Не найден движок рядом с приложением: {src}. Переустановите приложение.");

            string stamp = ComputeStamp(src);
            string marker = Path.Combine(dst, ".engine_stamp");
            bool upToDate = !force && IsReady && File.Exists(marker) &&
                            File.ReadAllText(marker).Trim() == stamp;
            if (upToDate) return;

            Logger.Info($"Установка движка zapret {SourceEngineVersion} в {dst}…");
            Directory.CreateDirectory(dst);

            foreach (string dir in Directory.GetDirectories(src, "*", SearchOption.AllDirectories))
            {
                string rel = Path.GetRelativePath(src, dir);
                Directory.CreateDirectory(Path.Combine(dst, rel));
            }

            foreach (string file in Directory.GetFiles(src, "*", SearchOption.AllDirectories))
            {
                string rel = Path.GetRelativePath(src, file);
                if (rel.StartsWith("utils" + Path.DirectorySeparatorChar + "test results", StringComparison.OrdinalIgnoreCase))
                    continue;

                string target = Path.Combine(dst, rel);
                Directory.CreateDirectory(Path.GetDirectoryName(target)!);

                if (PreservedUserFiles.Contains(rel, StringComparer.OrdinalIgnoreCase) && File.Exists(target))
                    continue;

                try
                {
                    File.Copy(file, target, overwrite: true);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException &&
                                           File.Exists(target) && new FileInfo(target).Length == new FileInfo(file).Length)
                {
                    // E.g. WinDivert64.sys is still loaded by the kernel driver — the existing copy is fine.
                    Logger.Warn($"Файл «{rel}» занят другим процессом, оставляем существующую копию.");
                }
            }

            File.WriteAllText(marker, stamp);
            Logger.Info("Движок установлен.");
        }
    }

    private static string ComputeStamp(string dir)
    {
        var sb = new StringBuilder();
        foreach (string file in Directory.GetFiles(dir, "*", SearchOption.AllDirectories)
                     .OrderBy(f => f, StringComparer.OrdinalIgnoreCase))
        {
            string rel = Path.GetRelativePath(dir, file);
            if (rel.StartsWith("utils" + Path.DirectorySeparatorChar + "test results", StringComparison.OrdinalIgnoreCase))
                continue;
            var fi = new FileInfo(file);
            sb.Append(rel).Append('|').Append(fi.Length).Append('|').Append(fi.LastWriteTimeUtc.Ticks).Append('\n');
        }

        byte[] hash = SHA256.HashData(Encoding.UTF8.GetBytes(sb.ToString()));
        return Convert.ToHexString(hash).ToLowerInvariant() + "|" + AppPaths.AppVersion;
    }

    public static bool IsStrategyFile(string engineDir, string strategyName)
    {
        string fileName = strategyName.EndsWith(".bat", StringComparison.OrdinalIgnoreCase)
            ? strategyName
            : strategyName + ".bat";
        return File.Exists(Path.Combine(engineDir, fileName));
    }

    public static string NormalizeStrategyName(string name) =>
        name.EndsWith(".bat", StringComparison.OrdinalIgnoreCase) ? name[..^4] : name;

    /// <summary>All strategy .bat files (without extension) in the natural sort order used by the bundle.</summary>
    public static List<string> ListStrategies(string? engineDir = null)
    {
        string dir = engineDir ?? AppPaths.EngineDir;
        if (!Directory.Exists(dir)) return new List<string>();

        return Directory.GetFiles(dir, "*.bat")
            .Select(Path.GetFileNameWithoutExtension)
            .Where(n => n != null && !n.StartsWith("service", StringComparison.OrdinalIgnoreCase))
            .Select(n => n!)
            .OrderBy(n => Regex.Replace(n, @"\d+", m => m.Value.PadLeft(8, '0')), StringComparer.OrdinalIgnoreCase)
            .ToList();
    }
}
