using Agent.Service;
using Agent.Service.LockEnforcement;
using Agent.Service.Sync;
using Agent.Service.Tracking;
using Agent.Shared;

var builder = Host.CreateApplicationBuilder(args);

string prodConfigPath = Path.Combine(
    Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData),
    "ParentalControlAgent",
    "appsettings.json");

if (File.Exists(prodConfigPath))
{
    builder.Configuration.AddJsonFile(prodConfigPath, optional: true, reloadOnChange: true);
}

var agentConfig = ConfigLoader.Load(args, builder.Configuration);
string dbPath = Path.Combine(agentConfig.DataDirectory, "agent_buffer.db");

// One-shot CLI helper used by the installer to hash & save the parent's offline PIN
int pinIdx = Array.FindIndex(args, a => a.Equals("--set-pin", StringComparison.OrdinalIgnoreCase));
if (pinIdx >= 0 && pinIdx + 1 < args.Length)
{
    using var store = new LocalBufferStore(dbPath);
    store.SetOfflinePinHash(agentConfig.DeviceId, SecurityHelper.HashPin(args[pinIdx + 1]));
    Console.WriteLine("Offline parent PIN updated.");
    return;
}

builder.Services.AddWindowsService(options =>
{
    options.ServiceName = "ParentalControlAgent";
});

builder.Services.AddSingleton(agentConfig);
builder.Services.AddSingleton(sp => new LocalBufferStore(dbPath));

builder.Services.AddHttpClient<FirebaseSyncClient>();
builder.Services.AddSingleton<TimeLimitEnforcer>();
builder.Services.AddSingleton<LockEnforcer>();
builder.Services.AddSingleton<IActiveWindowProvider, Win32ActiveWindowProvider>();
builder.Services.AddSingleton(sp => new ForegroundAppTracker(
    sp.GetRequiredService<IActiveWindowProvider>(),
    sp.GetRequiredService<LocalBufferStore>(),
    agentConfig.DeviceId));
builder.Services.AddSingleton(sp => new BrowserHistoryCollector(
    sp.GetRequiredService<LocalBufferStore>(),
    agentConfig.DeviceId));
builder.Services.AddSingleton(sp => new LocalExtensionListener(
    sp.GetRequiredService<LocalBufferStore>(),
    agentConfig.DeviceId,
    sp.GetRequiredService<ILogger<LocalExtensionListener>>()));

builder.Services.AddHostedService<Worker>();

var host = builder.Build();
host.Run();
