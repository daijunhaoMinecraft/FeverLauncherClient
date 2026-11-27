namespace FeverLauncherClient.Auth
{
    /// <summary>
    /// Constants for the NetEase Mpay account APIs.
    ///
    /// The device endpoints and sauth layout follow the reference implementation
    /// (MpayLogin.cs). The Qpay/QR parameters were taken from the captured
    /// FeverGamesInstaller.exe session, and a live device registration plus QR
    /// session was verified against service.mkey.163.com.
    /// </summary>
    public static class MpayOptions
    {
        public const string Host = "https://service.mkey.163.com";

        /// <summary>Short project id used by the device endpoints.</summary>
        public const string ProjectId = "a50";

        /// <summary>Short game id (jf_game_id) used by the QR flow.</summary>
        public const string JfGameId = "a50";

        /// <summary>Long game id used by the QR flow.</summary>
        public const string GameId = "aecglf6ee4aaaarz-g-a50";

        /// <summary>Channel sent with Mpay requests.</summary>
        public const string AppChannel = "netease.allysdk3rd";

        /// <summary>App/SSDK version string sent with requests.</summary>
        public const string ClientVersion = "c4.21.0";

        /// <summary>Game version string sent with requests.</summary>
        public const string GameVersion = "1.18.45.8";

        /// <summary>SDK version written into the generated sauth payload.</summary>
        public const string SdkVersion = "4.21.0";

        /// <summary>Game id written into the generated sauth payload.</summary>
        public const string SauthGameId = "a50";

        /// <summary>Platform written into the generated sauth payload.</summary>
        public const string SauthPlatform = "ad";

        /// <summary>Client key used by the Mpay statistics endpoints.</summary>
        public const string MCountAppKey = "EEkEEXLymcNjM42yLY3Bn6AO15aGy4yq";

        public const string UserAgent = "WPFLauncher/0.0.0.0";

        public const string OptFields =
            "nickname,avatar,realname_status,mobile_bind_status,mask_related_mobile,related_login_status";

        public const string AppDataFolderName = "FeverLauncher";
    }
}
