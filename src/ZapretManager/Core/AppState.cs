using System.Text.Encodings.Web;
using System.Text.Json;

namespace ZapretManager.Core;

public sealed class DnsBackupEntry
{
    public int Index { get; set; }
    public string Guid { get; set; } = "";
    public string Name { get; set; } = "";
    public List<string> Servers { get; set; } = new();
    public bool IsStatic { get; set; }
}

public sealed class AppState
{
    /// <summary>Strategy name without ".bat" extension, e.g. "general (ALT11)".</summary>
    public string? Strategy { get; set; }

    /// <summary>True when the last checked strategy passed the YouTube + Discord checks.</summary>
    public bool HasWorkingStrategy { get; set; }

    public bool DnsEnabled { get; set; }

    public bool DnsBackupCaptured { get; set; }

    public List<DnsBackupEntry> DnsBackup { get; set; } = new();

    public string? LastTestSummary { get; set; }

    public DateTime? LastTestUtc { get; set; }
}

public static class StateStore
{
    private static readonly object Lock = new();

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    public static AppState Load()
    {
        lock (Lock)
        {
            try
            {
                if (File.Exists(AppPaths.StatePath))
                {
                    string json = File.ReadAllText(AppPaths.StatePath);
                    var state = JsonSerializer.Deserialize<AppState>(json, JsonOptions);
                    if (state != null)
                    {
                        state.DnsBackup ??= new List<DnsBackupEntry>();
                        return state;
                    }
                }
            }
            catch (Exception ex)
            {
                Logger.Warn("Не удалось прочитать state.json: " + ex.Message);
            }

            return new AppState();
        }
    }

    public static void Save(AppState state)
    {
        lock (Lock)
        {
            try
            {
                Directory.CreateDirectory(AppPaths.DataDir);
                string json = JsonSerializer.Serialize(state, JsonOptions);
                string tmp = AppPaths.StatePath + ".tmp";
                File.WriteAllText(tmp, json);
                File.Move(tmp, AppPaths.StatePath, overwrite: true);
            }
            catch (Exception ex)
            {
                Logger.Warn("Не удалось сохранить state.json: " + ex.Message);
            }
        }
    }
}
