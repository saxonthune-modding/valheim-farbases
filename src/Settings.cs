using BepInEx.Configuration;

namespace FarBases
{
    public static class Settings
    {
        // Server
        public static ConfigEntry<bool> ServerEnabled;
        public static ConfigEntry<float> ScanIntervalMinutes;
        public static ConfigEntry<float> ScanBudgetMs;
        public static ConfigEntry<float> MaxRadius;
        public static ConfigEntry<float> MinRequestIntervalSeconds;
        public static ConfigEntry<int> SendBytesPerSecond;
        public static ConfigEntry<float> SummaryIntervalMinutes;

        // Client
        public static ConfigEntry<bool> ClientEnabled;
        public static ConfigEntry<float> DrawDistance;
        public static ConfigEntry<float> RefreshMinutes;
        public static ConfigEntry<float> Brightness;
        public static ConfigEntry<bool> Instancing;

        public static void Bind(ConfigFile config)
        {
            ServerEnabled = config.Bind("Server", "Enabled", true,
                "On a server: keep a list of player-built pieces and send it to clients that ask. Off: answer nothing.");
            ScanIntervalMinutes = config.Bind("Server", "ScanIntervalMinutes", 5f,
                new ConfigDescription("Minutes between scans of the world for player-built pieces.", new AcceptableValueRange<float>(1f, 120f)));
            ScanBudgetMs = config.Bind("Server", "ScanBudgetMs", 2f,
                new ConfigDescription("Milliseconds of each server frame a scan may use. A scan spreads over as many frames as it needs.",
                    new AcceptableValueRange<float>(0.5f, 20f)));
            MaxRadius = config.Bind("Server", "MaxRadius", 4000f,
                new ConfigDescription("The largest radius, in metres, the server sends pieces for.", new AcceptableValueRange<float>(500f, 10000f)));
            MinRequestIntervalSeconds = config.Bind("Server", "MinRequestIntervalSeconds", 30f,
                new ConfigDescription("A client asking more often than this is ignored.", new AcceptableValueRange<float>(5f, 3600f)));
            SendBytesPerSecond = config.Bind("Server", "SendBytesPerSecond", 262144,
                new ConfigDescription("Compressed bytes per second the server sends to all clients together.", new AcceptableValueRange<int>(16384, 8388608)));
            SummaryIntervalMinutes = config.Bind("Server", "SummaryIntervalMinutes", 60f,
                new ConfigDescription("Minutes between summary lines in the log.", new AcceptableValueRange<float>(5f, 1440f)));

            ClientEnabled = config.Bind("Client", "Enabled", true, "Ask the server for distant bases and draw them.");
            DrawDistance = config.Bind("Client", "DrawDistance", 3000f,
                new ConfigDescription("How far distant bases are drawn, in metres.", new AcceptableValueRange<float>(300f, 10000f)));
            RefreshMinutes = config.Bind("Client", "RefreshMinutes", 15f,
                new ConfigDescription("Minutes between requests for changes. The client also asks on joining, and after moving 1 km.",
                    new AcceptableValueRange<float>(1f, 240f)));
            Brightness = config.Bind("Client", "Brightness", 1f,
                new ConfigDescription("Multiplies the colour of the distant pieces.", new AcceptableValueRange<float>(0.2f, 3f)));
            Instancing = config.Bind("Client", "Instancing", true,
                "Draw many pieces per call with GPU instancing. Off draws each piece on its own, which is slower, for checking whether the shader's instanced variant is missing from the game.");
        }
    }
}
