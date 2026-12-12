using System.Collections.ObjectModel;
using FeverLauncherClient.Common;

namespace FeverLauncherClient.Models
{
    /// <summary>
    /// One category of the home page library. The two Minecraft editions share
    /// the "我的世界" category; every other owned game goes into "其他游戏".
    /// </summary>
    public sealed class GameGroup : ObservableObject
    {
        public GameGroup(string title, string subtitle)
        {
            Title = title ?? string.Empty;
            Subtitle = subtitle ?? string.Empty;
            Games = new ObservableCollection<LibraryGame>();
        }

        public string Title { get; private set; }

        /// <summary>Short description shown next to the category title.</summary>
        public string Subtitle { get; private set; }

        public ObservableCollection<LibraryGame> Games { get; }

        /// <summary>Game count of the category, e.g. "2 款".</summary>
        public string CountText
        {
            get { return Games.Count + " 款"; }
        }

        /// <summary>True when the category has no games (nothing to render).</summary>
        public bool HasGames
        {
            get { return Games.Count > 0; }
        }

        /// <summary>Re-raises the properties that depend on <see cref="Games"/>.</summary>
        public void RefreshHeader()
        {
            OnPropertyChanged(nameof(CountText));
            OnPropertyChanged(nameof(HasGames));
        }
    }
}
