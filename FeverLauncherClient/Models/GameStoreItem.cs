using System.Collections.Generic;
using FeverLauncherClient.Common;

namespace FeverLauncherClient.Models
{
    /// <summary>
    /// One entry of the online game store (loadingbaycn) hot list. Only the
    /// ownership flag changes at runtime, so just that one notifies.
    /// </summary>
    public sealed class GameStoreItem : ObservableObject
    {
        private bool _hasRegistered;

        public GameStoreItem()
        {
            Tags = new List<string>();
            FilterTagKeys = new List<string>();
        }

        // ---- recommend payload ---- //

        public string RecommendId { get; set; }

        public string Title { get; set; }

        public string Description { get; set; }

        public string MainImage { get; set; }

        public bool ShowPreRegisterButton { get; set; }

        public string PreRegisterDescription { get; set; }

        public string PreRegisterExternalLink { get; set; }

        public bool HasRegistered
        {
            get { return _hasRegistered; }
            set
            {
                if (SetProperty(ref _hasRegistered, value))
                {
                    OnPropertyChanged(nameof(PriceText));
                    OnPropertyChanged(nameof(MetaText));
                    OnPropertyChanged(nameof(DetailMetaText));
                }
            }
        }

        public List<string> Tags { get; private set; }

        public List<string> FilterTagKeys { get; private set; }

        // ---- app_data payload ---- //

        public int AppId { get; set; }

        public int AppType { get; set; }

        public string AppDisplayName { get; set; }

        public string GoodsUniqueName { get; set; }

        public string GoodsImage { get; set; }

        public bool IsFree { get; set; }

        public bool IsPremiumGame { get; set; }

        // ---- derived view data ---- //

        public string DisplayTitle
        {
            get
            {
                if (!string.IsNullOrWhiteSpace(Title))
                {
                    return Title.Trim();
                }

                if (!string.IsNullOrWhiteSpace(AppDisplayName))
                {
                    return AppDisplayName.Trim();
                }

                return "未命名游戏";
            }
        }

        /// <summary>Remote cover used by the list card and the detail hero.</summary>
        public string CoverImage
        {
            get
            {
                if (!string.IsNullOrWhiteSpace(MainImage))
                {
                    return MainImage.Trim();
                }

                return string.IsNullOrWhiteSpace(GoodsImage) ? null : GoodsImage.Trim();
            }
        }

        public string DescriptionText
        {
            get
            {
                return string.IsNullOrWhiteSpace(Description)
                    ? "该游戏尚未提供简介。"
                    : Description.Trim();
            }
        }

        public string AppTypeText
        {
            get
            {
                switch (AppType)
                {
                    case 1:
                        return "游戏";
                    case 4:
                        return "应用";
                    default:
                        return AppType == 0 ? "未知" : "内容";
                }
            }
        }

        public string PriceText
        {
            get
            {
                if (IsFree)
                {
                    return HasRegistered ? "免费 · 已拥有" : "免费";
                }

                return IsPremiumGame ? "付费内容" : "需购买";
            }
        }

        public string MetaText
        {
            get
            {
                string meta = AppTypeText + " · " + PriceText;
                if (ShowPreRegisterButton && HasPreRegisterInfo)
                {
                    meta += " · 可预约";
                }

                return meta;
            }
        }

        public string DetailMetaText
        {
            get
            {
                string meta = AppTypeText + " · " + PriceText;
                if (!string.IsNullOrWhiteSpace(GoodsUniqueName))
                {
                    meta += " · 商品标识 " + GoodsUniqueName;
                }

                return meta;
            }
        }

        public bool HasTags
        {
            get { return Tags != null && Tags.Count > 0; }
        }

        public bool HasPreRegisterInfo
        {
            get
            {
                return ShowPreRegisterButton
                       || !string.IsNullOrWhiteSpace(PreRegisterDescription)
                       || !string.IsNullOrWhiteSpace(PreRegisterExternalLink);
            }
        }

        public bool HasExternalLink
        {
            get { return !string.IsNullOrWhiteSpace(PreRegisterExternalLink); }
        }

        public string PreRegisterText
        {
            get
            {
                if (!string.IsNullOrWhiteSpace(PreRegisterDescription))
                {
                    return PreRegisterDescription.Trim();
                }

                return ShowPreRegisterButton ? "该游戏支持预约，点击下方按钮前往官网查看。" : "暂无可用的预约信息。";
            }
        }

        public string AppIdText
        {
            get { return AppId <= 0 ? "—" : AppId.ToString(); }
        }

        public string GoodsText
        {
            get { return string.IsNullOrWhiteSpace(GoodsUniqueName) ? "—" : GoodsUniqueName; }
        }
    }
}
