using FeverLauncherClient.Common;

namespace FeverLauncherClient.Models
{
    /// <summary>A game shown in the home page library.</summary>
    public sealed class LibraryGame : ObservableObject
    {
        public const int MinecraftBedrockAppId = 81;
        public const int MinecraftJavaAppId = 1;

        /// <summary>Category title of the two Minecraft editions on the home page.</summary>
        public const string MinecraftCategoryName = "我的世界";

        /// <summary>Category title of every other owned game.</summary>
        public const string OtherCategoryName = "其他游戏";

        private bool _isSelected;
        private bool _isInstalled;

        public int AppId { get; set; }

        public int AppType { get; set; }

        public string AppName { get; set; }

        public string DisplayName { get; set; }

        public string Icon { get; set; }

        public string MainImage { get; set; }

        public string GameId { get; set; }

        public bool IsHidden { get; set; }

        public bool Shutdown { get; set; }

        public bool IsOwned { get; set; } = true;

        public bool IsSelected
        {
            get { return _isSelected; }
            set { SetProperty(ref _isSelected, value); }
        }

        /// <summary>Refreshed by the home page so the tile can show its state.</summary>
        public bool IsInstalled
        {
            get { return _isInstalled; }
            set
            {
                if (SetProperty(ref _isInstalled, value))
                {
                    OnPropertyChanged(nameof(TileFooter));
                }
            }
        }

        /// <summary>True for the two Minecraft editions, which share one category.</summary>
        public bool IsMinecraftEdition
        {
            get { return AppId == MinecraftBedrockAppId || AppId == MinecraftJavaAppId; }
        }

        /// <summary>Category title the tile belongs to on the home page.</summary>
        public string CategoryName
        {
            get { return IsMinecraftEdition ? MinecraftCategoryName : OtherCategoryName; }
        }

        /// <summary>Small caption above the tile title.</summary>
        public string TileCaption
        {
            get
            {
                if (IsMinecraftEdition)
                {
                    return MinecraftCategoryName;
                }

                return string.IsNullOrWhiteSpace(AppName) ? string.Empty : AppName.Trim();
            }
        }

        /// <summary>
        /// Title of the tile: the edition name for the Minecraft variants, the
        /// game name for everything else.
        /// </summary>
        public string TileTitle
        {
            get
            {
                string edition = EditionName;
                return string.IsNullOrEmpty(edition) ? Title : edition;
            }
        }

        /// <summary>Bottom line of the tile: whether the game is ready to launch.</summary>
        public string TileFooter
        {
            get { return _isInstalled ? "已安装" : "未安装"; }
        }

        /// <summary>
        /// Name used in status texts and dialogs: "我的世界 基岩互通版" for the
        /// editions, the plain game name for everything else.
        /// </summary>
        public string DisplayTitle
        {
            get
            {
                string edition = EditionName;
                return string.IsNullOrEmpty(edition)
                    ? Title
                    : MinecraftCategoryName + " " + edition;
            }
        }

        public string Title
        {
            get
            {
                if (!string.IsNullOrWhiteSpace(DisplayName))
                {
                    return DisplayName.Trim();
                }

                return string.IsNullOrWhiteSpace(AppName) ? "未命名游戏" : AppName.Trim();
            }
        }

        public string CoverImage
        {
            get
            {
                if (!string.IsNullOrWhiteSpace(Icon))
                {
                    return Icon.Trim();
                }

                return string.IsNullOrWhiteSpace(MainImage) ? null : MainImage.Trim();
            }
        }

        public string EditionName
        {
            get
            {
                switch (AppId)
                {
                    case MinecraftBedrockAppId:
                        return "基岩互通版";
                    case MinecraftJavaAppId:
                        return "Java 经典版";
                    default:
                        return string.Empty;
                }
            }
        }

        public string SubtitleText
        {
            get
            {
                string edition = EditionName;
                if (!string.IsNullOrEmpty(edition))
                {
                    return edition;
                }

                if (!string.IsNullOrWhiteSpace(GameId))
                {
                    return GameId.Trim();
                }

                return AppId > 0 ? "App " + AppId : string.Empty;
            }
        }

        public string StatusText
        {
            get
            {
                if (Shutdown)
                {
                    return "已停止运营";
                }

                return IsOwned ? "已拥有" : string.Empty;
            }
        }
    }
}
