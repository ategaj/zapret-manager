using System.Runtime.InteropServices;

namespace ZapretManager.Core;

internal static class NativeMethods
{
    public const int AttachParentProcess = -1;

    [DllImport("kernel32.dll", SetLastError = true)]
    public static extern bool AttachConsole(int dwProcessId);
}
