namespace BuildUploader
{
    /// <summary>
    /// Pages of the Steamworks site, for what this tool cannot do there itself: depots, launch options, and
    /// setting a build live. Each opens in the browser, where the person is signed in to Steamworks.
    /// </summary>
    internal static class SteamworksPages
    {
        /// <summary>The list of every app the person's Steamworks account can see.</summary>
        public const string AllApps = "https://partner.steamgames.com/apps/";

        /// <summary>An app's page: its settings and the Publish tab.</summary>
        public static string App(uint appId) => $"https://partner.steamgames.com/apps/landing/{appId}";

        /// <summary>SteamPipe, Builds: the uploads, and setting one live on a branch.</summary>
        public static string Builds(uint appId) => $"https://partner.steamgames.com/apps/builds/{appId}";

        /// <summary>SteamPipe, Depots: the app's depots and their platforms.</summary>
        public static string Depots(uint appId) => $"https://partner.steamgames.com/apps/depots/{appId}";

        /// <summary>Installation, General Installation: the launch options, which file starts the game on each platform.</summary>
        public static string LaunchOptions(uint appId) => $"https://partner.steamgames.com/apps/config/{appId}";
    }
}
