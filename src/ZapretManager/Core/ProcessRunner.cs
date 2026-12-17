using System.Diagnostics;
using System.Text;

namespace ZapretManager.Core;

public static class ProcessRunner
{
    public sealed record ProcResult(int ExitCode, string StdOut, string StdErr)
    {
        public string Combined => (StdOut + " " + StdErr).Trim();
    }

    public static ProcResult Run(string fileName, string arguments, int timeoutMs = 30000, string? workingDirectory = null)
    {
        var psi = new ProcessStartInfo
        {
            FileName = fileName,
            Arguments = arguments,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8,
        };
        if (!string.IsNullOrEmpty(workingDirectory)) psi.WorkingDirectory = workingDirectory;

        using var proc = new Process { StartInfo = psi };
        var outBuf = new StringBuilder();
        var errBuf = new StringBuilder();
        using var outDone = new ManualResetEventSlim(false);
        using var errDone = new ManualResetEventSlim(false);

        proc.OutputDataReceived += (_, e) =>
        {
            if (e.Data == null) outDone.Set();
            else outBuf.AppendLine(e.Data);
        };
        proc.ErrorDataReceived += (_, e) =>
        {
            if (e.Data == null) errDone.Set();
            else errBuf.AppendLine(e.Data);
        };

        proc.Start();
        proc.BeginOutputReadLine();
        proc.BeginErrorReadLine();

        bool exited = proc.WaitForExit(timeoutMs);
        if (!exited)
        {
            try { proc.Kill(true); } catch { }
            return new ProcResult(-1, outBuf.ToString(), errBuf.ToString() + " timeout");
        }

        outDone.Wait(1500);
        errDone.Wait(1500);
        return new ProcResult(proc.ExitCode, outBuf.ToString(), errBuf.ToString());
    }

    public static ProcResult RunSc(string arguments, int timeoutMs = 20000) =>
        Run("sc.exe", arguments, timeoutMs);

    public static ProcResult RunPowerShell(string script, int timeoutMs = 60000)
    {
        string full = "[Console]::OutputEncoding=[System.Text.Encoding]::UTF8; $ProgressPreference='SilentlyContinue'; " + script;
        string encoded = Convert.ToBase64String(Encoding.Unicode.GetBytes(full));
        return Run("powershell.exe",
            "-NoProfile -NonInteractive -ExecutionPolicy Bypass -EncodedCommand " + encoded, timeoutMs);
    }
}
