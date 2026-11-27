using System;
using FeverLauncherClient.Common;
using FeverLauncherClient.Services;

namespace FeverLauncherClient.ViewModels
{
    /// <summary>State of the "create desktop shortcut" dialog.</summary>
    public sealed class CreateShortcutViewModel : ObservableObject
    {
        private bool _useHeadless;

        public CreateShortcutViewModel(int appId, string title)
        {
            AppId = appId;
            GameTitle = string.IsNullOrWhiteSpace(title) ? "游戏 " + appId : title.Trim();
        }

        public int AppId { get; }

        public string GameTitle { get; }

        /// <summary>True when the shortcut starts the game without the launcher UI.</summary>
        public bool UseHeadless
        {
            get { return _useHeadless; }
            set
            {
                if (SetProperty(ref _useHeadless, value))
                {
                    OnPropertyChanged(nameof(ShortcutFileName));
                    OnPropertyChanged(nameof(ShortcutPath));
                    OnPropertyChanged(nameof(ArgumentsPreview));
                    OnPropertyChanged(nameof(ModeDescription));
                    OnPropertyChanged(nameof(ModeTitle));
                }
            }
        }

        public string ShortcutFileName
        {
            get { return ShortcutService.GetShortcutFileName(GameTitle, UseHeadless); }
        }

        public string ShortcutPath
        {
            get { return ShortcutService.GetDesktopShortcutPath(GameTitle, UseHeadless); }
        }

        public string ArgumentsPreview
        {
            get { return ShortcutService.BuildArguments(AppId, UseHeadless); }
        }

        public string ModeTitle
        {
            get { return UseHeadless ? "无头模式（无界面）" : "带界面模式"; }
        }

        public string ModeDescription
        {
            get
            {
                return UseHeadless
                    ? "不初始化启动器界面，直接启动游戏并完成登录；文件完整性校验等仍按设置执行。"
                    : "正常打开启动器并启动游戏（文件完整性校验等仍按设置执行），游戏启动后自动关闭启动器。";
            }
        }
    }
}
