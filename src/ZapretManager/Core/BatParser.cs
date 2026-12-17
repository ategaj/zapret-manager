using System.Text;
using System.Text.RegularExpressions;

namespace ZapretManager.Core;

/// <summary>
/// Builds the winws2.exe command line from a Flowseal zapret-discord-youtube strategy .bat file.
/// Mirrors the parsing logic of service.bat (service_install section).
/// </summary>
public static class BatParser
{
    public static string BuildArguments(string engineDir, string strategyName)
    {
        string fileName = strategyName.EndsWith(".bat", StringComparison.OrdinalIgnoreCase)
            ? strategyName
            : strategyName + ".bat";
        string batPath = Path.Combine(engineDir, fileName);
        if (!File.Exists(batPath))
            throw new FileNotFoundException($"Файл стратегии не найден: {batPath}", batPath);

        var lines = File.ReadAllLines(batPath, Encoding.UTF8);
        var captured = new List<string>();
        bool started = false;
        bool finished = false;

        foreach (string rawLine in lines)
        {
            if (!started)
            {
                string trimmedStart = rawLine.TrimStart();
                if (!trimmedStart.StartsWith("start ", StringComparison.OrdinalIgnoreCase)) continue;

                int idx = rawLine.IndexOf("winws2.exe", StringComparison.OrdinalIgnoreCase);
                if (idx < 0) continue;

                int tailStart = idx + "winws2.exe".Length;
                if (tailStart < rawLine.Length && rawLine[tailStart] == '"') tailStart++;
                string tail = rawLine[tailStart..];

                started = true;
                bool cont = tail.TrimEnd().EndsWith('^');
                if (cont) tail = tail.TrimEnd()[..^1];
                captured.Add(tail.Trim());
                if (!cont) { finished = true; break; }
            }
            else
            {
                // service.bat reads the file with `for /f`, which skips empty lines and lines starting with ';'.
                // The strategy .bat files contain blank lines between '^' continuations, so they must be ignored here too.
                string trimmed = rawLine.Trim();
                if (trimmed.Length == 0 || trimmed.StartsWith(';')) continue;

                string t = rawLine.TrimEnd();
                bool cont = t.EndsWith('^');
                if (cont) t = t[..^1];
                captured.Add(t.Trim());
                if (!cont) { finished = true; break; }
            }
        }

        if (!started || !finished || captured.Count == 0)
            throw new InvalidOperationException($"Не удалось разобрать команду запуска в файле {fileName}");

        string joined = string.Join(" ", captured.Where(s => s.Length > 0));

        var (wsOptions, wsProfile) = GetYoutubeWs(engineDir);

        joined = joined
            .Replace("%BIN%", ".\\")
            .Replace("%LISTS%", "..\\lists\\")
            .Replace("%LUA%", "..\\lua\\")
            .Replace("%GameFilterTCP%", "12")
            .Replace("%GameFilterUDP%", "12")
            .Replace("%GameFilter%", "12")
            .Replace("%YoutubeWSOptions%", wsOptions)
            .Replace("%YoutubeWSProfile%", wsProfile);

        return ("--chdir " + joined.Trim()).Trim();
    }

    private static (string Options, string Profile) GetYoutubeWs(string engineDir)
    {
        string file = Path.Combine(engineDir, "utils", "youtube_ws.enabled");
        string mode = "ws-disorder";
        if (File.Exists(file))
        {
            string text = File.ReadAllText(file);
            var m = Regex.Match(text, @"(?im)^\s*mode\s*=\s*([a-z][a-z0-9-]*)\s*$");
            if (m.Success) mode = m.Groups[1].Value.ToLowerInvariant();
        }

        if (mode == "disabled") return ("", "");

        string actions;
        string extra;
        switch (mode)
        {
            case "ws-fake":
                actions = "--lua-desync=fake:blob=gz:tcp_seq=-10000:tcp_ack=-66000:ip_id=zero:repeats=5 --lua-desync=multidisorder:pos=1,midsld:ip_id=zero";
                extra = " --blob=gz:0x00000000";
                break;
            case "ws-disorder2":
                actions = "--lua-desync=multidisorder:pos=1,sld+2,midsld+2,endhost-3:ip_id=zero";
                extra = "";
                break;
            case "ws-disorder":
            default:
                actions = "--lua-desync=multidisorder:pos=1,midsld-1:ip_id=zero";
                extra = "";
                break;
        }

        string options =
            "--wf-tcp-empty=1 --ipcache-hostname=1 " +
            "--lua-init=@\"..\\lua\\wssize-compensate.lua\" --lua-init=@\"..\\lua\\wssize-retry.lua\"" + extra;

        string profile =
            "--name=GooglevideoWS --filter-tcp=443 --hostlist-domains=googlevideo.com --payload=all " +
            "--in-range=-s1 --lua-desync=wssize_first_retry --lua-desync=wssize_compensate " +
            "--in-range=x --lua-desync=wssize:wsize=1:scale=1 --payload=tls_client_hello " +
            actions + " --new";

        return (options, profile);
    }
}
