using FeverLauncherClient.Common;

namespace FeverLauncherClient.Models
{
    /// <summary>One game of the account library
    /// (/app/v1/game_library/app/brief_list).</summary>
    public sealed class LibraryGame : ObservableObject
    {
        private bool _isSelected;

        public int AppId { get; set; }

        public int AppType { get; set; }

        public string AppName { get; set; }

        public string DisplayName { get; set; }

        public string Icon { get; set; }

        public string MainImage { get; set; }

        public string GameId { get; set; }

        public bool IsHidden { get; set; }

        public bool Shutdown { get; set; }

        public bool IsSelected
        {
            get { return _isSelected; }
            set { SetProperty(ref _isSelected, value); }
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

        public string SubtitleText
        {
            get
            {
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

                return "已拥有";
            }
        }
    }
}
