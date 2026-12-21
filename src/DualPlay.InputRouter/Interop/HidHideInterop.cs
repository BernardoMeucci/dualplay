using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace DualPlay.InputRouter.Interop;

internal static class HidHideInterop
{
    public const string DevicePath = @"\\.\HidHide";
    public static readonly string DefaultCliPath = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
        "Nefarius Software Solutions",
        "HidHide",
        "x64",
        "HidHideCLI.exe");

    private const uint FILE_SHARE_READ = 0x00000001;
    private const uint FILE_SHARE_WRITE = 0x00000002;
    private const uint OPEN_EXISTING = 3;
    private const uint GENERIC_READ = 0x80000000;
    private const uint GENERIC_WRITE = 0x40000000;

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern SafeFileHandle CreateFile(
        string lpFileName,
        uint dwDesiredAccess,
        uint dwShareMode,
        IntPtr lpSecurityAttributes,
        uint dwCreationDisposition,
        uint dwFlagsAndAttributes,
        IntPtr hTemplateFile);

    public static bool IsDriverPresent()
    {
        try
        {
            using var handle = CreateFile(
                DevicePath,
                GENERIC_READ | GENERIC_WRITE,
                FILE_SHARE_READ | FILE_SHARE_WRITE,
                IntPtr.Zero,
                OPEN_EXISTING,
                0,
                IntPtr.Zero);

            return !handle.IsInvalid || File.Exists(DefaultCliPath);
        }
        catch
        {
            return File.Exists(DefaultCliPath);
        }
    }
}
