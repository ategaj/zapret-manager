using System.IO.Compression;
using System.Reflection;
using System.Security.Cryptography;

namespace ZapretManager.Core;

/// <summary>
/// The zapret engine ships inside the executable as an embedded zip archive
/// (Resources\engine.zip). It is unpacked on demand to %ProgramData%\ZapretManager\bundle\engine,
/// so the program needs no files next to the exe.
/// </summary>
public static class EngineBundle
{
    private const string ResourceName = "ZapretManager.Resources.engine.zip";
    private static readonly object Lock = new();

    private static byte[]? _zipBytes;
    private static string? _stamp;

    public static string BundleRoot => Path.Combine(AppPaths.DataDir, "bundle");
    public static string BundleDir => Path.Combine(BundleRoot, "engine");
    private static string MarkerPath => Path.Combine(BundleRoot, ".bundle_stamp");

    /// <summary>Folder with the pristine engine extracted from the embedded bundle.</summary>
    public static string SourceDir
    {
        get
        {
            EnsureExtracted();
            return BundleDir;
        }
    }

    /// <summary>Unpacks the embedded engine if it is missing or belongs to another app build.</summary>
    public static void EnsureExtracted()
    {
        lock (Lock)
        {
            if (_stamp == null || _zipBytes == null)
            {
                _zipBytes = ReadEmbeddedZip();
                _stamp = Convert.ToHexString(SHA256.HashData(_zipBytes)).ToLowerInvariant() + "|" + AppPaths.AppVersion;
            }

            if (File.Exists(MarkerPath) &&
                File.Exists(Path.Combine(BundleDir, "bin", "winws2.exe")) &&
                File.Exists(Path.Combine(BundleDir, "service.bat")))
            {
                try
                {
                    if (File.ReadAllText(MarkerPath).Trim() == _stamp) return;
                }
                catch
                {
                    // marker is unreadable — unpack again
                }
            }

            Logger.Info("Распаковка встроенного движка zapret…");
            Directory.CreateDirectory(BundleRoot);
            string tmp = BundleDir + ".tmp";
            TryDelete(tmp);
            Extract(_zipBytes, tmp);
            try
            {
                TryDelete(BundleDir);
                Directory.Move(tmp, BundleDir);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                Logger.Warn("Не удалось заменить папку движка целиком, распаковываем поверх: " + ex.Message);
                Extract(_zipBytes, BundleDir);
                TryDelete(tmp);
            }

            File.WriteAllText(MarkerPath, _stamp);
            Logger.Info("Встроенный движок распакован.");
        }
    }

    private static byte[] ReadEmbeddedZip()
    {
        using var stream = Assembly.GetExecutingAssembly().GetManifestResourceStream(ResourceName)
            ?? throw new InvalidOperationException("В программе отсутствуют встроенные файлы движка (engine.zip).");
        using var ms = new MemoryStream();
        stream.CopyTo(ms);
        return ms.ToArray();
    }

    private static void Extract(byte[] zipBytes, string targetDir)
    {
        Directory.CreateDirectory(targetDir);
        string root = Path.GetFullPath(targetDir).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
        using var zip = new ZipArchive(new MemoryStream(zipBytes, writable: false), ZipArchiveMode.Read);
        foreach (var entry in zip.Entries)
        {
            string name = entry.FullName.Replace('\\', '/');
            if (name.EndsWith('/')) continue;
            string[] parts = name.Split('/', StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length == 0 || parts.Any(p => p == "." || p == "..")) continue;
            string path = Path.GetFullPath(Path.Combine(new[] { root }.Concat(parts).ToArray()));
            if (!path.StartsWith(root, StringComparison.OrdinalIgnoreCase)) continue;
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            entry.ExtractToFile(path, overwrite: true);
        }
    }

    private static void TryDelete(string dir)
    {
        try
        {
            if (Directory.Exists(dir)) Directory.Delete(dir, recursive: true);
        }
        catch (Exception ex)
        {
            Logger.Warn($"Не удалось удалить «{dir}»: {ex.Message}");
        }
    }
}
