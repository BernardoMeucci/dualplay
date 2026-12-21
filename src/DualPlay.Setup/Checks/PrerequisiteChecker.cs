using System.ServiceProcess;
using DualPlay.Core.Contracts;
using Microsoft.Win32;

namespace DualPlay.Setup.Checks;

/// <summary>
/// Verifica silenciosamente se os drivers e serviços necessários para o DualPlay estão instalados.
/// </summary>
public sealed class PrerequisiteChecker
{
    public const string ServiceName = "DualPlayService";

    public PrerequisiteReport CheckAll()
    {
        var items = new List<PrerequisiteItem>
        {
            CheckDotNetDesktopRuntime(),
            CheckViGEmBus(),
            CheckHidHide(),
            CheckInterception(),
            CheckVirtualDisplayDriver(),
            CheckDualPlayWindowsService()
        };

        return new PrerequisiteReport(
            DateTimeOffset.UtcNow,
            items.Where(i => i.IsRequired).All(i => i.IsInstalled),
            false,
            items);
    }

    private static PrerequisiteItem CheckDotNetDesktopRuntime()
    {
        var version = Environment.Version.ToString();
        var ok = Environment.Version.Major >= 8;
        return new PrerequisiteItem(
            "dotnet8",
            ".NET 8 Desktop Runtime",
            ok,
            true,
            false,
            version,
            ok ? $"Runtime ativo ({version})" : "Instalar Microsoft.DotNet.DesktopRuntime.8",
            "Microsoft.DotNet.DesktopRuntime.8");
    }

    private static PrerequisiteItem CheckViGEmBus()
    {
        var installed = IsWindowsServicePresent("ViGEmBus") ||
                        File.Exists(Path.Combine(Environment.SystemDirectory, "drivers", "ViGEmBus.sys"));

        return new PrerequisiteItem(
            "vigembus",
            "ViGEmBus Virtual Gamepad Driver",
            installed,
            true,
            false,
            null,
            installed ? "Driver ViGEmBus detectado." : "Necessário para emular controles Xbox/DS4 na sessão da TV.",
            "ViGEm.ViGEmBus");
    }

    private static PrerequisiteItem CheckHidHide()
    {
        var cliPath = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
            "Nefarius Software Solutions",
            "HidHide",
            "x64",
            "HidHideCLI.exe");

        var installed = IsWindowsServicePresent("HidHide") || File.Exists(cliPath);
        return new PrerequisiteItem(
            "hidhide",
            "HidHide Input Cloaking Driver",
            installed,
            true,
            false,
            null,
            installed ? "Driver HidHide detectado." : "Necessário para ocultar o controle físico da tela principal.",
            "Nefarius.HidHide");
    }

    private static PrerequisiteItem CheckInterception()
    {
        var installed = false;
        try
        {
            using var key = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Services\keyboard");
            using var mouseKey = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Services\mouse");
            installed = key != null && mouseKey != null;
        }
        catch
        {
            installed = false;
        }

        return new PrerequisiteItem(
            "interception",
            "Interception Driver (2º Mouse/Teclado - Opcional)",
            installed,
            false,
            true,
            null,
            installed
                ? "Driver Interception ativo."
                : "Opcional: necessário apenas para isolar um segundo mouse/teclado na TV (requer reinicialização).",
            null);
    }

    private static PrerequisiteItem CheckVirtualDisplayDriver()
    {
        var installed = IsWindowsServicePresent("IddSampleDriver") || IsWindowsServicePresent("SudoVDA");
        return new PrerequisiteItem(
            "virtualdisplay",
            "Virtual Display Driver (IddSampleDriver / SudoVDA - Opcional)",
            installed,
            false,
            false,
            null,
            installed
                ? "Driver de display virtual detectado."
                : "Opcional: útil se desejar criar um monitor virtual dedicado.",
            null);
    }

    private static PrerequisiteItem CheckDualPlayWindowsService()
    {
        var installed = IsWindowsServicePresent(ServiceName);
        return new PrerequisiteItem(
            "dualplay-service",
            "Serviço Windows DualPlay (LocalSystem)",
            installed,
            false,
            false,
            null,
            installed
                ? "Serviço DualPlayService registrado no SCM."
                : "Ainda não registrado como serviço Windows (pode ser executado em modo console para testes).",
            null);
    }

    private static bool IsWindowsServicePresent(string serviceName)
    {
        if (!OperatingSystem.IsWindows())
        {
            return false;
        }

        try
        {
            using var key = Registry.LocalMachine.OpenSubKey($@"SYSTEM\CurrentControlSet\Services\{serviceName}");
            return key != null;
        }
        catch
        {
            return false;
        }
    }
}
