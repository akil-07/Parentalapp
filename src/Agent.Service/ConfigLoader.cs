using Agent.Shared;

namespace Agent.Service;

public static class ConfigLoader
{
    public static AgentConfig Load(string[] args, IConfiguration configuration)
    {
        bool isDev = args.Contains("--dev", StringComparer.OrdinalIgnoreCase)
                     || !args.Contains("--prod", StringComparer.OrdinalIgnoreCase)
                     && Environment.UserInteractive;

        int dailyLimit = int.TryParse(configuration["Agent:DailyLimitMinutes"], out int parsedLimit) && parsedLimit > 0
            ? parsedLimit
            : 240;

        var config = new AgentConfig
        {
            DeviceId = configuration["Agent:DeviceId"] ?? Environment.MachineName,
            DeviceName = configuration["Agent:DeviceName"] ?? Environment.MachineName,
            SupabaseUrl = configuration["Agent:SupabaseUrl"],
            SupabaseAnonKey = configuration["Agent:SupabaseAnonKey"],
            FirebaseDatabaseUrl = configuration["Agent:FirebaseDatabaseUrl"],
            FirebaseApiKey = configuration["Agent:FirebaseApiKey"],
            FirebaseEmail = configuration["Agent:FirebaseEmail"] ?? "akilsudhagar7@gmail.com",
            FirebasePassword = configuration["Agent:FirebasePassword"],
            FirebaseAuthToken = configuration["Agent:FirebaseAuthToken"],
            DeviceSecret = configuration["Agent:DeviceSecret"],
            DailyLimitMinutes = dailyLimit,
            DevMode = isDev
        };

        if (isDev)
        {
            config.DataDirectory = Path.Combine(AppContext.BaseDirectory, "dev-data");
        }

        return config;
    }
}
