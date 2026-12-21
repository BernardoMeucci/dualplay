using System.Diagnostics;
using DualPlay.Setup.Checks;

namespace DualPlay.Setup.ServiceRegistration;

/// <summary>
/// Registra, inicia, para e remove o serviço Windows DualPlayService no SCM.
/// Copia os binários para %ProgramData%\DualPlay\Service para evitar bloqueio de acesso do LocalSystem em pastas do usuário/OneDrive.
/// </summary>
public sealed class WindowsServiceRegistrar
{
    public static string ProgramDataServiceDirectory => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData),
        "DualPlay",
        "Service");

    public async Task<bool> RegisterAndStartAsync(string serviceExePath, CancellationToken ct = default)
    {
        if (!File.Exists(serviceExePath))
        {
            throw new FileNotFoundException("Executável do DualPlay.Service não encontrado.", serviceExePath);
        }

        await RunScAsync($"stop {PrerequisiteChecker.ServiceName}", ct).ConfigureAwait(false);
        await Task.Delay(800, ct).ConfigureAwait(false);
        await RunScAsync($"delete {PrerequisiteChecker.ServiceName}", ct).ConfigureAwait(false);

        var targetExePath = StageServiceFilesIfNeeded(serviceExePath);

        var (createCode, createOut) = await RunScAsync(
            $"create {PrerequisiteChecker.ServiceName} binPath= \"\\\"{targetExePath}\\\"\" start= auto obj= LocalSystem DisplayName= \"DualPlay Multiseat Service\"",
            ct).ConfigureAwait(false);

        if (createCode != 0)
        {
            Console.Error.WriteLine($"sc create falhou ({createCode}): {createOut}");
            return false;
        }

        await RunScAsync(
            $"description {PrerequisiteChecker.ServiceName} \"Orquestrador de sessões isoladas, áudio HDMI e proteção Watchdog do DualPlay.\"",
            ct).ConfigureAwait(false);

        await RunScAsync(
            $"failure {PrerequisiteChecker.ServiceName} reset= 86400 actions= restart/3000/restart/5000/restart/10000",
            ct).ConfigureAwait(false);

        var (startCode, startOut) = await RunScAsync($"start {PrerequisiteChecker.ServiceName}", ct).ConfigureAwait(false);
        if (startCode != 0)
        {
            Console.Error.WriteLine($"sc start falhou ({startCode}): {startOut}");
        }

        return startCode == 0;
    }

    public async Task<bool> StopAndUnregisterAsync(CancellationToken ct = default)
    {
        await RunScAsync($"stop {PrerequisiteChecker.ServiceName}", ct).ConfigureAwait(false);
        var (deleteCode, deleteOut) = await RunScAsync($"delete {PrerequisiteChecker.ServiceName}", ct).ConfigureAwait(false);
        if (deleteCode != 0)
        {
            Console.Error.WriteLine($"sc delete falhou ({deleteCode}): {deleteOut}");
        }

        return deleteCode == 0;
    }

    private static string StageServiceFilesIfNeeded(string sourceServiceExePath)
    {
        var sourceDir = Path.GetDirectoryName(Path.GetFullPath(sourceServiceExePath));
        if (string.IsNullOrWhiteSpace(sourceDir))
        {
            return sourceServiceExePath;
        }

        var userProfile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        var isInsideUserProfile = !string.IsNullOrWhiteSpace(userProfile) &&
                                  sourceDir.StartsWith(userProfile, StringComparison.OrdinalIgnoreCase);

        if (!isInsideUserProfile)
        {
            return sourceServiceExePath;
        }

        var destDir = ProgramDataServiceDirectory;
        CopyDirectoryRecursive(sourceDir, destDir);
        return Path.Combine(destDir, Path.GetFileName(sourceServiceExePath));
    }

    private static void CopyDirectoryRecursive(string sourceDir, string destDir)
    {
        Directory.CreateDirectory(destDir);

        foreach (var file in Directory.GetFiles(sourceDir))
        {
            var fileName = Path.GetFileName(file);
            var destFile = Path.Combine(destDir, fileName);
            File.Copy(file, destFile, overwrite: true);
        }

        foreach (var subDir in Directory.GetDirectories(sourceDir))
        {
            var dirName = Path.GetFileName(subDir);
            CopyDirectoryRecursive(subDir, Path.Combine(destDir, dirName));
        }
    }

    private static async Task<(int ExitCode, string Output)> RunScAsync(string args, CancellationToken ct)
    {
        using var proc = new Process
        {
            StartInfo = new ProcessStartInfo
            {
                FileName = "sc.exe",
                Arguments = args,
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true
            }
        };

        proc.Start();
        var stdout = await proc.StandardOutput.ReadToEndAsync(ct).ConfigureAwait(false);
        var stderr = await proc.StandardError.ReadToEndAsync(ct).ConfigureAwait(false);
        await proc.WaitForExitAsync(ct).ConfigureAwait(false);
        return (proc.ExitCode, $"{stdout} {stderr}".Trim());
    }
}
