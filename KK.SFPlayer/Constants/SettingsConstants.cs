namespace KK.SFPlayer.Constants
{
    public static class SettingsConstants
    {
        public const string Settings = "Settings";
        public const string ClientId = "Spotify Client ID";
        public const string InvalidClientId = "Enter a valid Spotify Client ID.";
        public const string SignInPort = "Sign-in port";
        public const string SignInPortHint = "0 = automatic. Register http://127.0.0.1/callback/ in Spotify.";
        public const string InvalidSignInPort = "Enter a port from 0 to 65535. Use 0 for automatic selection.";
        public const string EmptyClientId = "Spotify Client ID is empty";
        public const string StartWithWindows = "Start with Windows";
        public const string StartupError = "Cannot update Windows startup.";
        public const string StartupUnsupported = "Start with Windows is available only on Windows.";
        public const string ClientIdRequired = "Enter your Spotify Client ID in Settings.";
        public const string SettingsError = "Cannot read or save local settings. Check file permissions.";
    }
}
