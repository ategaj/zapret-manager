using System.Globalization;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32;

namespace ZapretManager.Core;

public sealed record AdapterDnsInfo(int Index, string Guid, string Name, List<string> Servers);

public sealed record DnsStatusInfo(
    List<AdapterDnsInfo> Adapters,
    bool DohConfigured,
    bool Applied,
    bool YoutubeResolvesCorrectly,
    List<string> YoutubeIps,
    string? Error = null)
{
    public IReadOnlyList<string> ActiveServers =>
        Adapters.Count == 0 ? Array.Empty<string>() : Adapters[0].Servers;

    public string? ActiveAdapterName => Adapters.Count == 0 ? null : Adapters[0].Name;
}

public static class DnsManager
{
    public static readonly string[] DohServers = { "1.1.1.1", "8.8.8.8" };

    // Get-NetIPConfiguration (CIM) can take many seconds, so adapters are read directly via .NET
    // and iphlpapi; only the DoH templates are queried through PowerShell.
    private const string DohInfoScript = """
        $ErrorActionPreference = 'SilentlyContinue'
        $doh = @(Get-DnsClientDohServerAddress | Where-Object { ($_.ServerAddress -eq '1.1.1.1' -or $_.ServerAddress -eq '8.8.8.8') -and $_.AutoUpgrade })
        foreach ($d in $doh) {
          Write-Output ("DOH|{0}|{1}" -f $d.ServerAddress, $d.DohTemplate)
        }
        """;

    /// <summary>Active network adapters with an IPv4 default gateway (same set as Get-NetIPConfiguration).</summary>
    public static List<AdapterDnsInfo> GetActiveAdapters()
    {
        var result = new List<AdapterDnsInfo>();
        foreach (var ni in NetworkInterface.GetAllNetworkInterfaces())
        {
            if (ni.OperationalStatus != OperationalStatus.Up) continue;
            IPInterfaceProperties props;
            try { props = ni.GetIPProperties(); } catch { continue; }

            bool hasGateway = props.GatewayAddresses.Any(g =>
                g.Address.AddressFamily == AddressFamily.InterNetwork &&
                !g.Address.Equals(IPAddress.Any) && !g.Address.Equals(IPAddress.Loopback));
            if (!hasGateway) continue;

            int index = GetInterfaceIndex(ni.Id);
            if (index <= 0) continue;

            var servers = props.DnsAddresses
                .Where(a => a.AddressFamily == AddressFamily.InterNetwork)
                .Select(a => a.ToString())
                .Distinct()
                .ToList();
            result.Add(new AdapterDnsInfo(index, ni.Id, ni.Name, servers));
        }
        return result;
    }

    private static int GetInterfaceIndex(string guidString)
    {
        try
        {
            var guid = new Guid(guidString);
            if (ConvertInterfaceGuidToLuid(ref guid, out ulong luid) != 0) return -1;
            if (ConvertInterfaceLuidToIndex(ref luid, out uint index) != 0) return -1;
            return (int)index;
        }
        catch
        {
            return -1;
        }
    }

    [DllImport("iphlpapi.dll", ExactSpelling = true)]
    private static extern uint ConvertInterfaceGuidToLuid(ref Guid interfaceGuid, out ulong interfaceLuid);

    [DllImport("iphlpapi.dll", ExactSpelling = true)]
    private static extern uint ConvertInterfaceLuidToIndex(ref ulong interfaceLuid, out uint interfaceIndex);

    private static List<string> ResolveYoutubeIps()
    {
        try
        {
            return System.Net.Dns.GetHostAddresses("www.youtube.com")
                .Where(a => a.AddressFamily == AddressFamily.InterNetwork)
                .Select(a => a.ToString())
                .Distinct()
                .ToList();
        }
        catch
        {
            return new List<string>();
        }
    }

    public static DnsStatusInfo GetStatus()
    {
        try
        {
            var adapters = GetActiveAdapters();

            var dohServers = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            string? dohError = null;
            var r = ProcessRunner.RunPowerShell(DohInfoScript, 20000);
            if (r.ExitCode != 0)
            {
                dohError = r.Combined;
            }
            else
            {
                foreach (string raw in r.StdOut.Split('\n', StringSplitOptions.RemoveEmptyEntries))
                {
                    string line = raw.Trim();
                    if (!line.StartsWith("DOH|", StringComparison.Ordinal)) continue;
                    var parts = line.Split('|', 3);
                    if (parts.Length >= 3) dohServers.Add(parts[1]);
                }
            }

            var youtubeIps = ResolveYoutubeIps();
            bool dohConfigured = DohServers.All(dohServers.Contains);
            bool applied = adapters.Count > 0 && dohConfigured && adapters.All(a =>
                a.Servers.Contains("1.1.1.1") && a.Servers.Contains("8.8.8.8"));
            bool youtubeOk = youtubeIps.Count > 0 && youtubeIps.All(ip => !IsLoopbackOrInvalid(ip));
            return new DnsStatusInfo(adapters, dohConfigured, applied, youtubeOk, youtubeIps, dohError);
        }
        catch (Exception ex)
        {
            return new DnsStatusInfo(new(), false, false, false, new(), ex.Message);
        }
    }

    private static bool IsLoopbackOrInvalid(string ip)
    {
        if (!System.Net.IPAddress.TryParse(ip, out var addr)) return true;
        if (System.Net.IPAddress.IsLoopback(addr)) return true;
        if (addr.Equals(System.Net.IPAddress.Any) || addr.Equals(System.Net.IPAddress.IPv6Any)) return true;
        return false;
    }

    public static bool VerifyYoutubeResolution(out List<string> ips, out string? error)
    {
        ips = new List<string>();
        error = null;
        try
        {
            var r = ProcessRunner.RunPowerShell(
                "$ips = @(Resolve-DnsName 'www.youtube.com' -Type A -DnsOnly -QuickTimeout -ErrorAction SilentlyContinue | Where-Object { $_.IPAddress } | ForEach-Object { $_.IPAddress }); Write-Output ($ips -join ',')",
                15000);
            ips = r.StdOut.Split(new[] { '\r', '\n', ',' }, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToList();
            bool ok = ips.Count > 0 && ips.All(ip => !IsLoopbackOrInvalid(ip));
            if (!ok) error = "www.youtube.com определяется неправильно (" + (ips.Count > 0 ? string.Join(", ", ips) : "нет ответа") + ")";
            return ok;
        }
        catch (Exception ex)
        {
            error = ex.Message;
            return false;
        }
    }

    /// <summary>Captures the original adapter DNS settings before the first change.</summary>
    public static void CaptureBackupIfNeeded(AppState state)
    {
        if (state.DnsBackupCaptured) return;

        var status = GetStatus();
        var backup = new List<DnsBackupEntry>();
        foreach (var a in status.Adapters)
        {
            backup.Add(new DnsBackupEntry
            {
                Index = a.Index,
                Guid = a.Guid,
                Name = a.Name,
                Servers = a.Servers.ToList(),
                IsStatic = IsStaticDns(a.Guid),
            });
        }

        state.DnsBackup = backup;
        state.DnsBackupCaptured = true;
        StateStore.Save(state);
        Logger.Info($"Исходные настройки DNS сохранены ({backup.Count} адапт.).");
    }

    private static bool IsStaticDns(string guid)
    {
        try
        {
            if (string.IsNullOrWhiteSpace(guid)) return false;
            using var key = Registry.LocalMachine.OpenSubKey(
                @"SYSTEM\CurrentControlSet\Services\Tcpip\Parameters\Interfaces\" + guid);
            string? nameServer = key?.GetValue("NameServer") as string;
            return !string.IsNullOrWhiteSpace(nameServer);
        }
        catch
        {
            return false;
        }
    }

    /// <summary>Configures Cloudflare/Google DoH and points all active adapters to them.</summary>
    public static void ApplyDoH(AppState state)
    {
        CaptureBackupIfNeeded(state);

        var targets = GetActiveAdapters();
        if (targets.Count == 0)
            throw new InvalidOperationException("Не удалось настроить шифрованный DNS. Не найдено активных сетевых адаптеров с интернетом.");

        string targetIndexes = string.Join(",", targets.Select(t => t.Index));
        string script = $$"""
            $ErrorActionPreference = 'Stop'
            function Set-ZmDoh([string]$ip, [string]$tpl) {
              try {
                Set-DnsClientDohServerAddress -ServerAddress $ip -DohTemplate $tpl -AllowFallbackToUdp $true -AutoUpgrade $true -ErrorAction Stop
              } catch {
                Add-DnsClientDohServerAddress -ServerAddress $ip -DohTemplate $tpl -AllowFallbackToUdp $true -AutoUpgrade $true -ErrorAction Stop
              }
            }
            Set-ZmDoh '1.1.1.1' 'https://cloudflare-dns.com/dns-query'
            Set-ZmDoh '8.8.8.8' 'https://dns.google/dns-query'
            foreach ($idx in @({{targetIndexes}})) {
              Set-DnsClientServerAddress -InterfaceIndex $idx -ServerAddresses @('1.1.1.1','8.8.8.8') -ErrorAction Stop
            }
            Clear-DnsClientCache
            Write-Output 'OK'
            """;

        var r = ProcessRunner.RunPowerShell(script, 45000);
        if (r.ExitCode != 0 || !r.StdOut.Contains("OK"))
        {
            string err = r.Combined;
            Logger.Error("Ошибка настройки DoH: " + err);
            throw new InvalidOperationException("Не удалось настроить шифрованный DNS. " + Shorten(err));
        }

        Logger.Info("DNS переключён на 1.1.1.1 / 8.8.8.8 (DoH, Cloudflare + Google).");
        state.DnsEnabled = true;
        StateStore.Save(state);

        // Wait until the resolver actually returns a real YouTube address.
        bool verified = false;
        string? lastError = null;
        for (int i = 0; i < 10; i++)
        {
            ProcessRunner.Run("ipconfig.exe", "/flushdns", 8000);
            if (VerifyYoutubeResolution(out _, out lastError)) { verified = true; break; }
            Thread.Sleep(400);
        }

        if (!verified)
        {
            Logger.Warn("DNS применён, но проверка www.youtube.com не прошла: " + lastError);
        }
        else
        {
            Logger.Info("Проверка DNS пройдена: www.youtube.com определяется корректно.");
        }
    }

    /// <summary>Restores adapter DNS settings saved before the first change.</summary>
    public static void RestoreOriginal(AppState state)
    {
        var currentAdapters = GetStatus().Adapters;
        int FindIndex(DnsBackupEntry b)
        {
            if (!string.IsNullOrWhiteSpace(b.Guid))
            {
                var match = currentAdapters.FirstOrDefault(a =>
                    string.Equals(a.Guid, b.Guid, StringComparison.OrdinalIgnoreCase));
                if (match != null) return match.Index;
            }
            return b.Index;
        }

        var sb = new StringBuilder();
        sb.AppendLine("$ErrorActionPreference = 'SilentlyContinue'");
        if (state.DnsBackup.Count > 0)
        {
            foreach (var b in state.DnsBackup)
            {
                int idx = FindIndex(b);
                if (b.IsStatic && b.Servers.Count > 0)
                {
                    string list = string.Join(",", b.Servers.Select(s => "'" + s.Replace("'", "''") + "'"));
                    sb.AppendLine($"Set-DnsClientServerAddress -InterfaceIndex {idx} -ServerAddresses @({list})");
                }
                else
                {
                    sb.AppendLine($"Set-DnsClientServerAddress -InterfaceIndex {idx} -ResetServerAddresses");
                }
            }
        }
        else
        {
            foreach (var a in currentAdapters)
                sb.AppendLine($"Set-DnsClientServerAddress -InterfaceIndex {a.Index} -ResetServerAddresses");
        }

        // Return the built-in DoH templates to their default state (auto-upgrade off).
        sb.AppendLine("try { Set-DnsClientDohServerAddress -ServerAddress '1.1.1.1' -DohTemplate 'https://cloudflare-dns.com/dns-query' -AllowFallbackToUdp $false -AutoUpgrade $false -ErrorAction Stop } catch {}");
        sb.AppendLine("try { Set-DnsClientDohServerAddress -ServerAddress '8.8.8.8' -DohTemplate 'https://dns.google/dns-query' -AllowFallbackToUdp $false -AutoUpgrade $false -ErrorAction Stop } catch {}");
        sb.AppendLine("Clear-DnsClientCache");
        sb.AppendLine("Write-Output 'OK'");

        var r = ProcessRunner.RunPowerShell(sb.ToString(), 45000);
        ProcessRunner.Run("ipconfig.exe", "/flushdns", 8000);

        state.DnsEnabled = false;
        StateStore.Save(state);
        Logger.Info("Настройки DNS восстановлены" + (r.StdOut.Contains("OK") ? "." : " (с предупреждениями)."));
    }

    private static string Shorten(string text)
    {
        text = (text ?? "").Replace("\r", " ").Replace("\n", " ").Trim();
        return text.Length <= 300 ? text : text[..300] + "…";
    }
}
