using Agent.Service;
using Agent.Service.LockEnforcement;
using Agent.Service.Sync;
using Agent.Service.Tracking;
using Agent.Shared;

var builder = Host.CreateApplicationBuilder(args);

builder.Services.AddWindowsService(options =>
{
    options.ServiceName = "ParentalControlAgent";
});

var agentConfig = ConfigLoader.Load(args, builder.Configuration);
builder.Services.AddSingleton(agentConfig);
builder.Services.AddSingleton(sp =>
{
    string dbPath = Path.Combine(agentConfig.DataDirectory, "agent_buffer.db");
    return new LocalBufferStore(dbPath);
});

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
