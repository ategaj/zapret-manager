namespace ZapretManager.Core;

public static class AppPaths
{
    public const string ServiceName = "zapret";
    public const string AppVersion = "1.0.0";

    public static string AppDir => AppContext.BaseDirectory.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);

    public static string DataDir => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "ZapretManager");

    public static string EngineDir => Path.Combine(DataDir, "engine");

    /// <summary>Pristine engine unpacked from the embedded bundle (no external files needed).</summary>
    public static string SourceEngineDir => EngineBundle.SourceDir;

    public static string StatePath => Path.Combine(DataDir, "state.json");

    public static string LogDir => Path.Combine(DataDir, "logs");

    public static string LogFile => Path.Combine(LogDir, "app.log");

    public static string EngineExePath => Path.Combine(EngineDir, "bin", "winws2.exe");

    public static string UserDomainsPath => Path.Combine(EngineDir, "lists", "list-general-user.txt");
}
