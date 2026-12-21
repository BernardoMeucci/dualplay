using DualPlay.Core.Abstractions;
using DualPlay.Core.Storage;
using DualPlay.InputRouter.Cloaking;
using DualPlay.InputRouter.Discovery;
using DualPlay.InputRouter.Interception;
using DualPlay.InputRouter.VirtualGamepad;
using DualPlay.Service.Audio;
using DualPlay.Service.Display;
using DualPlay.Service.Hosting;
using DualPlay.Service.Ipc;
using DualPlay.Service.Safety;
using DualPlay.Service.Session;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

var builder = Host.CreateApplicationBuilder(args);

builder.Services.AddWindowsService(options =>
{
    options.ServiceName = "DualPlayService";
});

builder.Services.AddSingleton<JsonProfileStore>();
builder.Services.AddSingleton<RecoveryStateStore>();

builder.Services.AddSingleton<IDisplayDiscovery, Win32DisplayDiscovery>();
builder.Services.AddSingleton<IAudioRouter, WasapiAudioRouter>();
builder.Services.AddSingleton<IInputDeviceMonitor, Win32DeviceDiscoveryService>();
builder.Services.AddSingleton<IHidCloaker, HidHideController>();
builder.Services.AddSingleton<IPhysicalGamepadReader, XInputPhysicalGamepadReader>();
builder.Services.AddSingleton<IVirtualGamepadService, ViGEmGamepadService>();
builder.Services.AddSingleton<ITargetInputInjector, TargetWindowInputInjector>();
builder.Services.AddSingleton<IInterceptionBridge, InterceptionInputBridge>();
builder.Services.AddSingleton<DualPlay.InputRouter.Focus.GameFocusHookManager>();

builder.Services.AddSingleton<HiddenLocalUserManager>();
builder.Services.AddSingleton<ISessionHostStrategy, VirtualDisplaySessionStrategy>();
builder.Services.AddSingleton<ISessionHostStrategy, RdpLoopbackSessionStrategy>();
builder.Services.AddSingleton<ISessionHostStrategy, SimulatedSessionStrategy>();

builder.Services.AddSingleton<SessionOrchestrator>();
builder.Services.AddSingleton<SafetyWatchdogService>();
builder.Services.AddSingleton<NamedPipeIpcServer>();
builder.Services.AddHostedService<DualPlayWorker>();

var host = builder.Build();
await host.RunAsync();
