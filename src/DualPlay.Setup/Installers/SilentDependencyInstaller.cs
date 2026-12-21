using System.Diagnostics;
using System.IO.Compression;
using DualPlay.Core.Contracts;

namespace DualPlay.Setup.Installers;

public sealed record InstallStepResult(string Id, bool Success, bool RequiresReboot, string Message);

/// <summary>
/// Instala silenciosamente pré-requisitos pendentes via winget ou instaladores oficiais.
/// </summary>
public sealed class SilentDependencyInstaller
{
    private const string ViGEmBusReleaseUrl =
        "https://github.com/nefarius/ViGEmBus/releases/download/v1.22.0/ViGEmBus_1.22.0_x64_x86_arm64.exe";

    public async Task<IReadOnlyList<InstallStepResult>> InstallMissingAsync(
        PrerequisiteReport report,
        bool includeOptionalInterception = false,
        CancellationToken ct = default)
    {
        var results = new List<InstallStepResult>();

        foreach (var item in report.Items)
        {
            if (item.IsInstalled)
            {
                continue;
            }

            if (!string.IsNullOrWhiteSpace(item.WingetPackageId))
            {
                var ok = await RunWingetInstallAsync(item.WingetPackageId, ct).ConfigureAwait(false);
                if (!ok && item.Id == "vigembus")
                {
                    ok = await InstallViGEmBusFallbackAsync(ct).ConfigureAwait(false);
                }

                results.Add(new InstallStepResult(
                    item.Id,
                    ok,
                    item.RequiresRebootOnInstall,
                    ok
                        ? $"{item.DisplayName} instalado com sucesso."
                        : $"Falha ao instalar {item.DisplayName} ({item.WingetPackageId})."));
            }
            else if (item.Id == "interception" && includeOptionalInterception)
            {
                var ok = await InstallInterceptionSilentlyAsync(ct).ConfigureAwait(false);
                results.Add(new InstallStepResult(
                    item.Id,
                    ok,
                    true,
                    ok
                        ? "Interception instalado. Reinicie o Windows para ativar o driver de filtro."
                        : "Não foi possível instalar o Interception automaticamente."));
            }
        }

        return results;
    }

    private static async Task<bool> RunWingetInstallAsync(string packageId, CancellationToken ct)
    {
        try
        {
            using var proc = new Process
            {
                StartInfo = new ProcessStartInfo
                {
                    FileName = "winget",
                    Arguments = $"install --id {packageId} --exact --silent --accept-package-agreements --accept-source-agreements",
                    UseShellExecute = false,
                    CreateNoWindow = true,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true
                }
            };

            proc.Start();
            await proc.WaitForExitAsync(ct).ConfigureAwait(false);
            return proc.ExitCode == 0;
        }
        catch
        {
            return false;
        }
    }

    private static async Task<bool> InstallViGEmBusFallbackAsync(CancellationToken ct)
    {
        var installerPath = Path.Combine(Path.GetTempPath(), $"ViGEmBus_1.22.0_{Guid.NewGuid():N}.exe");
        try
        {
            using var http = new HttpClient();
            var bytes = await http.GetByteArrayAsync(ViGEmBusReleaseUrl, ct).ConfigureAwait(false);
            await File.WriteAllBytesAsync(installerPath, bytes, ct).ConfigureAwait(false);

            using var proc = new Process
            {
                StartInfo = new ProcessStartInfo
                {
                    FileName = installerPath,
                    Arguments = "/quiet /norestart",
                    UseShellExecute = false,
                    CreateNoWindow = true
                }
            };

            proc.Start();
            await proc.WaitForExitAsync(ct).ConfigureAwait(false);
            return proc.ExitCode is 0 or 3010;
        }
        catch
        {
            return false;
        }
        finally
        {
            if (File.Exists(installerPath))
            {
                try { File.Delete(installerPath); } catch { }
            }
        }
    }

    private static async Task<bool> InstallInterceptionSilentlyAsync(CancellationToken ct)
    {
        const string releaseZipUrl = "https://github.com/oblitum/Interception/releases/download/v1.0.1/Interception.zip";
        var workDir = Path.Combine(Path.GetTempPath(), $"dualplay_interception_{Guid.NewGuid():N}");
        var zipPath = Path.Combine(workDir, "Interception.zip");

        try
        {
            Directory.CreateDirectory(workDir);
            using var http = new HttpClient();
            var bytes = await http.GetByteArrayAsync(releaseZipUrl, ct).ConfigureAwait(false);
            await File.WriteAllBytesAsync(zipPath, bytes, ct).ConfigureAwait(false);

            var extractDir = Path.Combine(workDir, "extracted");
            ZipFile.ExtractToDirectory(zipPath, extractDir, overwriteFiles: true);

            var installerExe = Directory.GetFiles(extractDir, "install-interception.exe", SearchOption.AllDirectories)
                .FirstOrDefault();

            if (string.IsNullOrWhiteSpace(installerExe))
            {
                return false;
            }

            using var proc = new Process
            {
                StartInfo = new ProcessStartInfo
                {
                    FileName = installerExe,
                    Arguments = "/install",
                    UseShellExecute = true,
                    Verb = "runas",
                    CreateNoWindow = true
                }
            };

            proc.Start();
            await proc.WaitForExitAsync(ct).ConfigureAwait(false);
            return proc.ExitCode == 0;
        }
        catch
        {
            return false;
        }
    }
}
