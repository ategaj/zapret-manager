using System.Diagnostics;
using System.Net;
using System.Net.Http;
using System.Security.Authentication;

namespace ZapretManager.Core;

public sealed record DiagTarget(
    string Id,
    string Name,
    string Description,
    string Url,
    int MinStatus,
    int MaxStatus,
    bool Critical,
    int Weight = 1,
    int TimeoutMs = 6000);

public sealed record DiagResult(
    DiagTarget Target,
    bool Success,
    int? StatusCode,
    long ElapsedMs,
    string? Error);

public static class Diagnostics
{
    private const string UserAgent =
        "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/131.0.0.0 Safari/537.36";

    public static readonly IReadOnlyList<DiagTarget> FullTargets = new List<DiagTarget>
    {
        new("youtube", "YouTube", "Сайт youtube.com", "https://www.youtube.com/", 200, 399, true, 3, 6500),
        new("ytimg", "YouTube CDN", "Картинки и превью видео", "https://i.ytimg.com/vi/dQw4w9WgXcQ/hqdefault.jpg", 200, 399, true, 2, 6500),
        new("discord", "Discord", "Сайт discord.com", "https://discord.com/", 200, 399, true, 2, 6500),
        new("discord-gw", "Discord Gateway", "Подключение к серверам Discord", "https://discord.com/api/v9/gateway", 200, 299, true, 2, 6500),
        new("google", "Google", "google.com", "https://www.google.com/generate_204", 200, 399, false, 1, 6500),
        new("twitch", "Twitch", "twitch.tv", "https://www.twitch.tv/", 200, 399, false, 1, 6500),
        new("steam", "Steam", "store.steampowered.com", "https://store.steampowered.com/", 200, 399, false, 1, 6500),
        new("rutube", "Rutube", "rutube.ru", "https://rutube.ru/", 200, 399, false, 1, 6500),
        new("yandex", "Яндекс", "ya.ru", "https://ya.ru/", 200, 499, false, 1, 6500),
    };

    public static readonly IReadOnlyList<DiagTarget> AutoTestTargets = new List<DiagTarget>
    {
        new("youtube", "YouTube", "youtube.com", "https://www.youtube.com/", 200, 399, true, 3, 5500),
        new("ytimg", "YouTube CDN", "i.ytimg.com", "https://i.ytimg.com/vi/dQw4w9WgXcQ/hqdefault.jpg", 200, 399, true, 2, 5500),
        new("discord", "Discord", "discord.com", "https://discord.com/", 200, 399, true, 2, 5500),
        new("discord-gw", "Discord Gateway", "API Discord", "https://discord.com/api/v9/gateway", 200, 299, true, 2, 5500),
        new("google", "Google", "google.com", "https://www.google.com/generate_204", 200, 399, false, 1, 5500),
        new("twitch", "Twitch", "twitch.tv", "https://www.twitch.tv/", 200, 399, false, 1, 5500),
        new("cloudflare", "Cloudflare", "cloudflare.com", "https://www.cloudflare.com/", 200, 399, false, 1, 5500),
        new("gstatic", "Gstatic", "gstatic.com", "https://www.gstatic.com/generate_204", 200, 399, false, 1, 5500),
    };

    public static async Task<DiagResult> CheckAsync(DiagTarget target, CancellationToken ct = default)
    {
        var sw = Stopwatch.StartNew();
        try
        {
            using var handler = new SocketsHttpHandler
            {
                UseProxy = false,
                AllowAutoRedirect = true,
                MaxAutomaticRedirections = 5,
                ConnectTimeout = TimeSpan.FromMilliseconds(Math.Min(3500, target.TimeoutMs)),
                PooledConnectionLifetime = TimeSpan.Zero,
                UseCookies = false,
                AutomaticDecompression = DecompressionMethods.None,
            };
            using var client = new HttpClient(handler)
            {
                Timeout = TimeSpan.FromMilliseconds(target.TimeoutMs),
            };
            using var request = new HttpRequestMessage(HttpMethod.Get, target.Url);
            request.Headers.TryAddWithoutValidation("User-Agent", UserAgent);
            request.Headers.TryAddWithoutValidation("Accept", "*/*");
            request.Headers.TryAddWithoutValidation("Accept-Language", "ru-RU,ru;q=0.9,en;q=0.8");
            request.Headers.CacheControl = new System.Net.Http.Headers.CacheControlHeaderValue { NoCache = true };

            using var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct)
                .ConfigureAwait(false);
            sw.Stop();
            int code = (int)response.StatusCode;
            bool ok = code >= target.MinStatus && code <= target.MaxStatus;
            return new DiagResult(target, ok, code, sw.ElapsedMilliseconds,
                ok ? null : $"HTTP {code}");
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (OperationCanceledException)
        {
            sw.Stop();
            return new DiagResult(target, false, null, sw.ElapsedMilliseconds, "таймаут");
        }
        catch (HttpRequestException ex)
        {
            sw.Stop();
            return new DiagResult(target, false, null, sw.ElapsedMilliseconds, DescribeError(ex));
        }
        catch (Exception ex)
        {
            sw.Stop();
            return new DiagResult(target, false, null, sw.ElapsedMilliseconds, DescribeError(ex));
        }
    }

    private static string DescribeError(Exception ex)
    {
        if (ex.InnerException is AuthenticationException || ex.Message.Contains("SSL", StringComparison.OrdinalIgnoreCase) ||
            ex.Message.Contains("certificate", StringComparison.OrdinalIgnoreCase))
            return "ошибка TLS";
        if (ex.InnerException is System.Net.Sockets.SocketException se)
        {
            return se.SocketErrorCode switch
            {
                System.Net.Sockets.SocketError.TimedOut => "таймаут",
                System.Net.Sockets.SocketError.ConnectionRefused => "соединение отклонено",
                System.Net.Sockets.SocketError.ConnectionReset => "сброс соединения",
                System.Net.Sockets.SocketError.HostNotFound => "DNS не найден",
                System.Net.Sockets.SocketError.NetworkUnreachable => "сеть недоступна",
                _ => "ошибка сети",
            };
        }

        return ex.Message.Contains("timed out", StringComparison.OrdinalIgnoreCase) ||
               ex.Message.Contains("timeout", StringComparison.OrdinalIgnoreCase)
            ? "таймаут"
            : "нет соединения";
    }

    public static Task<DiagResult[]> RunAsync(IEnumerable<DiagTarget> targets, CancellationToken ct = default)
    {
        return Task.WhenAll(targets.Select(t => CheckAsync(t, ct)));
    }

    public static Task<DiagResult[]> RunFullAsync(CancellationToken ct = default) => RunAsync(FullTargets, ct);

    public static bool AllCriticalPass(IEnumerable<DiagResult> results) =>
        results.Where(r => r.Target.Critical).All(r => r.Success);

    public static bool HasCriticalTargets(IEnumerable<DiagResult> results) =>
        results.Any(r => r.Target.Critical);
}
