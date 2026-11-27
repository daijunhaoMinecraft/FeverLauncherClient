using System.Collections.Generic;
using System.Linq;

namespace FeverLauncherClient.Models
{
    /// <summary>
    /// Detail payload of a store goods entry
    /// (/app/v1/game_store/app_content_goods). Read-only snapshot.
    /// </summary>
    public sealed class StoreGoods
    {
        public StoreGoods()
        {
            Genres = new List<string>();
            Tags = new List<string>();
            AvailablePlatforms = new List<string>();
        }

        public int AppContentGoodsId { get; set; }

        public int AppId { get; set; }

        public int AppType { get; set; }

        public string DisplayName { get; set; }

        public string UniqueName { get; set; }

        public string Slogan { get; set; }

        /// <summary>Introduction with the store HTML markup stripped.</summary>
        public string Introduction { get; set; }

        public string Image { get; set; }

        public string Developer { get; set; }

        public string Publisher { get; set; }

        public List<string> Genres { get; private set; }

        public List<string> Tags { get; private set; }

        public List<string> AvailablePlatforms { get; private set; }

        public bool IsFree { get; set; }

        public string PriceText { get; set; }

        public bool IsOwned { get; set; }

        public bool IsOwnedMainContent { get; set; }

        public bool HideFreeGainButton { get; set; }

        // ---- derived ---- //

        public bool IsOwnedAnywhere
        {
            get { return IsOwned || IsOwnedMainContent; }
        }

        public bool CanFreeGain
        {
            get { return IsFree && !IsOwnedAnywhere && !HideFreeGainButton; }
        }

        public bool NeedsPaidPurchase
        {
            get { return !IsFree; }
        }

        public string DisplayTitle
        {
            get
            {
                return string.IsNullOrWhiteSpace(DisplayName) ? "未命名游戏" : DisplayName.Trim();
            }
        }

        public string GenresText
        {
            get
            {
                return Genres.Count == 0
                    ? null
                    : string.Join(" · ", Genres.Where(item => !string.IsNullOrWhiteSpace(item)));
            }
        }

        public string DeveloperText
        {
            get { return string.IsNullOrWhiteSpace(Developer) ? "—" : Developer.Trim(); }
        }

        public string PublisherText
        {
            get { return string.IsNullOrWhiteSpace(Publisher) ? "—" : Publisher.Trim(); }
        }

        public string PriceDisplay
        {
            get
            {
                if (IsFree)
                {
                    return IsOwnedAnywhere ? "免费 · 已拥有" : "免费";
                }

                return string.IsNullOrWhiteSpace(PriceText) ? "付费内容" : PriceText.Trim();
            }
        }

        public string GoodsIdText
        {
            get { return AppContentGoodsId <= 0 ? "—" : AppContentGoodsId.ToString(); }
        }

        public string PlatformsText
        {
            get
            {
                if (AvailablePlatforms.Count == 0)
                {
                    return "—";
                }

                return string.Join(" / ", AvailablePlatforms);
            }
        }

        public bool HasIntroduction
        {
            get { return !string.IsNullOrWhiteSpace(Introduction); }
        }
    }
}
