using System.Text.Json;
using DualPlay.Core.Contracts;
using DualPlay.Setup.Checks;
using DualPlay.Setup.Installers;
using DualPlay.Setup.ServiceRegistration;

var jsonOptions = new JsonSerializerOptions
{
    PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
    WriteIndented = true
};

var checker = new PrerequisiteChecker();
var installer = new SilentDependencyInstaller();
var registrar = new WindowsServiceRegistrar();

var mode = args.FirstOrDefault()?.ToLowerInvariant() ?? "--check";

switch (mode)
{
    case "--check":
    {
        var report = checker.CheckAll();
        Console.WriteLine(JsonSerializer.Serialize(report, jsonOptions));
        return report.AllRequiredInstalled ? 0 : 2;
    }

    case "--install-missing":
    {
        var includeInterception = args.Contains("--with-interception", StringComparer.OrdinalIgnoreCase);
        var report = checker.CheckAll();
        var results = await installer.InstallMissingAsync(report, includeInterception);
        Console.WriteLine(JsonSerializer.Serialize(results, jsonOptions));
        return results.All(r => r.Success) ? 0 : 1;
    }

    case "--register-service":
    {
        var servicePath = args.Skip(1).FirstOrDefault()
                          ?? Path.Combine(AppContext.BaseDirectory, "DualPlay.Service.exe");
        var ok = await registrar.RegisterAndStartAsync(servicePath);
        Console.WriteLine(JsonSerializer.Serialize(new { success = ok, servicePath }, jsonOptions));
        return ok ? 0 : 1;
    }

    case "--unregister-service":
    {
        var ok = await registrar.StopAndUnregisterAsync();
        Console.WriteLine(JsonSerializer.Serialize(new { success = ok }, jsonOptions));
        return ok ? 0 : 1;
    }

    default:
        Console.WriteLine("Uso: DualPlay.Setup [--check | --install-missing [--with-interception] | --register-service <path> | --unregister-service]");
        return 0;
}
