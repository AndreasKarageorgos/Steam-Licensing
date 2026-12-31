namespace SteamLicensing
{
    public enum LicenseMode
    {
        // Never needs your server. Best for single player.
        Offline,

        // Needs your server once every few days. Good middle ground.
        OnlineSometimes,

        // Needs your server while playing. Best for online games.
        AlwaysOnline
    }

    public enum FileCheckMode
    {
        Off,

        // Game code and libraries. Fast.
        CodeOnly,

        // Also all the game data. Slow for big games.
        AllFiles
    }

    // The only file you need to edit.
    public static class LicenseSettings
    {
        // Your Steam App ID. 480 is Valve's test game and only works for testing.
        public static readonly uint GameAppId = 480;

        public static readonly LicenseMode Mode = LicenseMode.Offline;

        // Close the game when the check fails.
        // Set to false to show your own message with SteamLicense.OnFailed.
        public static readonly bool QuitOnFail = true;

        // Only for OnlineSometimes and AlwaysOnline.
        // Example: https://license.mygame.com/check
        public static readonly string ServerUrl = "";
        public static readonly string ServerKey = "";

        // OnlineSometimes: days a player can stay offline.
        public static readonly int OfflineDays = 7;

        // AlwaysOnline: minutes between checks, and extra time if the connection drops.
        public static readonly int RecheckMinutes = 15;
        public static readonly int ExtraMinutes = 10;

        // Finds changed game files. Windows and Linux builds only.
        // Get the key from the menu: Tools > Steam Licensing > Copy File Key.
        public static readonly FileCheckMode FileCheck = FileCheckMode.Off;
        public static readonly string FilesKey = "";
    }
}
