using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using DualPlay.Core.Contracts;
using DualPlay.Setup.Checks;
using DualPlay.Setup.Installers;
using DualPlay.Setup.ServiceRegistration;

namespace DualPlay.UI.ViewModels;

public sealed partial class SetupWizardViewModel : ObservableObject
{
    private readonly PrerequisiteChecker _checker = new();
    private readonly SilentDependencyInstaller _installer = new();
    private readonly WindowsServiceRegistrar _registrar = new();

    public ObservableCollection<PrerequisiteItem> Items { get; } = new();

    [ObservableProperty]
    private bool _includeOptionalInterception;

    [ObservableProperty]
    private bool _isBusy;

    [ObservableProperty]
    private string _statusMessage = "Clique em 'Verificar' ou 'Instalar Pendentes' para preparar o ambiente.";

    public SetupWizardViewModel()
    {
        CheckPrerequisites();
    }

    [RelayCommand]
    public void CheckPrerequisites()
    {
        var report = _checker.CheckAll();
        Items.Clear();
        foreach (var item in report.Items)
        {
            Items.Add(item);
        }

        StatusMessage = report.AllRequiredInstalled
            ? "Todos os pré-requisitos obrigatórios estão instalados."
            : "Existem drivers pendentes. Use 'Instalar Pendentes'.";
    }

    [RelayCommand]
    public async Task InstallMissingAsync()
    {
        if (IsBusy)
        {
            return;
        }

        IsBusy = true;
        StatusMessage = "Instalando dependências silenciosamente via winget (pode solicitar UAC)...";
        try
        {
            var setupExe = Path.Combine(AppContext.BaseDirectory, "DualPlay.Setup.exe");
            if (File.Exists(setupExe))
            {
                var args = IncludeOptionalInterception
                    ? "--install-missing --with-interception"
                    : "--install-missing";

                var exitCode = await RunElevatedSetupAsync(setupExe, args).ConfigureAwait(true);
                CheckPrerequisites();

                StatusMessage = exitCode switch
                {
                    0 when IncludeOptionalInterception => "Dependências instaladas. Reinicie o Windows para ativar o Interception.",
                    0 => "Dependências instaladas com sucesso!",
                    -1 => "Elevação UAC cancelada pelo usuário.",
                    _ => "Instalação concluída parcialmente; verifique a lista acima."
                };
                return;
            }

            var report = _checker.CheckAll();
            var results = await _installer.InstallMissingAsync(report, IncludeOptionalInterception).ConfigureAwait(true);
            CheckPrerequisites();
            StatusMessage = results.All(r => r.Success)
                ? "Dependências instaladas com sucesso!"
                : "Alguns pacotes exigem execução como Administrador.";
        }
        finally
        {
            IsBusy = false;
        }
    }

    [RelayCommand]
    public async Task RegisterServiceAsync()
    {
        if (IsBusy)
        {
            return;
        }

        IsBusy = true;
        StatusMessage = "Registrando e iniciando serviço DualPlayService (pode solicitar UAC)...";
        try
        {
            var serviceExe = Path.Combine(AppContext.BaseDirectory, "DualPlay.Service.exe");
            if (!File.Exists(serviceExe))
            {
                StatusMessage = $"DualPlay.Service.exe não encontrado em {AppContext.BaseDirectory}.";
                return;
            }

            var setupExe = Path.Combine(AppContext.BaseDirectory, "DualPlay.Setup.exe");
            if (File.Exists(setupExe))
            {
                var exitCode = await RunElevatedSetupAsync(setupExe, "--register-service").ConfigureAwait(true);
                CheckPrerequisites();
                StatusMessage = exitCode switch
                {
                    0 => "Serviço DualPlayService registrado e iniciado com sucesso!",
                    -1 => "Elevação UAC cancelada pelo usuário.",
                    _ => "Falha ao registrar serviço Windows."
                };
                return;
            }

            var ok = await _registrar.RegisterAndStartAsync(serviceExe).ConfigureAwait(true);
            CheckPrerequisites();
            StatusMessage = ok
                ? "Serviço DualPlayService registrado e iniciado!"
                : "Falha ao registrar serviço (execute como Administrador).";
        }
        finally
        {
            IsBusy = false;
        }
    }

    private static async Task<int> RunElevatedSetupAsync(string setupExePath, string arguments)
    {
        try
        {
            using var proc = Process.Start(new ProcessStartInfo
            {
                FileName = setupExePath,
                Arguments = arguments,
                UseShellExecute = true,
                Verb = "runas",
                WorkingDirectory = Path.GetDirectoryName(setupExePath) ?? AppContext.BaseDirectory
            });

            if (proc == null)
            {
                return 1;
            }

            await proc.WaitForExitAsync().ConfigureAwait(false);
            return proc.ExitCode;
        }
        catch (Win32Exception ex) when (ex.NativeErrorCode == 1223)
        {
            return -1; // UAC cancelado
        }
    }
}
