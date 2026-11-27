using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.NetworkInformation;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using FeverLauncherClient.Models;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace FeverLauncherClient.Services
{
    /// <summary>Raised when the launcher web gateway cannot satisfy a request.</summary>
    public class GameStoreException : Exception
    {
        public GameStoreException(string message)
            : base(message)
        {
        }
    }

    /// <summary>
    /// Raised when POST /app/v1/login rejects the stored sauth credentials: the
    /// account has to be signed in again.
    /// </summary>
    public sealed class GameStoreAuthException : GameStoreException
    {
        public GameStoreAuthException(string message)
            : base(message)
        {
        }
    }

    /// <summary>State handed out by <see cref="GameStoreService.LoginAsync"/>.</summary>
    public sealed class GameStoreSession
    {
        public string Sid { get; set; }

        public string DeviceId { get; set; }

        public string AccountId { get; set; }

        public string AccountName { get; set; }

        public string Nickname { get; set; }

        public string AvatarUrl { get; set; }
    }

    /// <summary>Result of a free-goods claim.</summary>
    public sealed class FreeGainResult
    {
        public bool IsNewGain { get; set; }

        public string Message { get; set; }
    }

    /// <summary>
    /// Client of the launcher web gateway (loadingbaycn.webapp.163.com).
    /// The sauth payload of the selected account is signed in on every load and
    /// the returned sid is forwarded as both header and cookie, which is exactly
    /// what the official client does.
    /// </summary>
    public sealed class GameStoreService
    {
        private const string Host = "https://loadingbaycn.webapp.163.com";
        private const string WebClientVersion = "w1.18.45.8";
        private const string Channel = "mkt-x19-official";
        private const string Locale = "zh_Hans";
        private const string Region = "US";
        private const string UserAgent = "FeverGamePlatform";
        private const string WebOrigin = "https://fever.163.com";

        private static readonly Lazy<GameStoreService> LazyInstance =
            new Lazy<GameStoreService>(() => new GameStoreService());

        private static readonly HttpClient Client = CreateClient();


        public static GameStoreService Instance
        {
            get { return LazyInstance.Value; }
        }

        // ----------------- Public API ----------------- //

        /// <summary>Signs the account in and returns the resulting session.</summary>
        public async Task<GameStoreSession> LoginAsync(string sauthJson, CancellationToken cancellationToken)
        {
            if (string.IsNullOrWhiteSpace(sauthJson))
            {
                throw new GameStoreAuthException("当前账号缺少登录凭据，请重新登录该账号。");
            }

            string deviceId = DeviceIdentity.DeviceId;
            var payload = new JObject
            {
                ["sauth_json"] = sauthJson,
                ["state"] = string.Empty
            };

            using (var request = new HttpRequestMessage(HttpMethod.Post, Host + "/app/v1/login"))
            {
                request.Content = new StringContent(
                    payload.ToString(Formatting.None),
                    Encoding.UTF8,
                    "application/json");
                ApplyCommonHeaders(request, deviceId, null, true);

                using (HttpResponseMessage response = await Client
                    .SendAsync(request, cancellationToken)
                    .ConfigureAwait(false))
                {
                    string body = await response.Content
                        .ReadAsStringAsync()
                        .ConfigureAwait(false);

                    JObject json = TryParseJson(body);
                    if (!response.IsSuccessStatusCode)
                    {
                        throw new GameStoreAuthException(DescribeError(json, body, response));
                    }

                    if (json == null)
                    {
                        throw new GameStoreAuthException("登录接口返回了无法解析的响应。");
                    }

                    int code = ReadInt(json, "code", 200);
                    if (code != 200)
                    {
                        throw new GameStoreAuthException(DescribeError(json, body, response));
                    }

                    var data = json["data"] as JObject;
                    string sid = data == null ? null : ReadString(data, "sid");
                    if (string.IsNullOrEmpty(sid))
                    {
                        sid = ReadSidCookie(response);
                    }

                    if (string.IsNullOrEmpty(sid))
                    {
                        throw new GameStoreAuthException(DescribeError(json, body, response));
                    }

                    return new GameStoreSession
                    {
                        Sid = sid,
                        DeviceId = deviceId,
                        AccountId = data == null ? null : ReadString(data, "account_id"),
                        AccountName = data == null ? null : FirstNonEmpty(
                            ReadString(data, "name"),
                            ReadString(data, "username"),
                            ReadString(data, "client_username")),
                        Nickname = data == null ? null : ReadString(data, "nickname"),
                        AvatarUrl = data == null ? null : ReadString(data, "avatar")
                    };
                }
            }
        }

        /// <summary>Reads the store hot list for an authenticated session.</summary>
        public async Task<IReadOnlyList<GameStoreItem>> GetHotGamesAsync(
            GameStoreSession session,
            string filterTagKey,
            CancellationToken cancellationToken)
        {
            if (session == null || string.IsNullOrEmpty(session.Sid))
            {
                throw new GameStoreException("尚未完成登录，无法获取游戏列表。");
            }

            string url = Host + "/app/v1/game_store/hot/list";
            if (!string.IsNullOrEmpty(filterTagKey))
            {
                url += "?filter_tag_key=" + Uri.EscapeDataString(filterTagKey);
            }

            using (var request = new HttpRequestMessage(HttpMethod.Get, url))
            {
                ApplyCommonHeaders(request, session.DeviceId, session.Sid, false);

                using (HttpResponseMessage response = await Client
                    .SendAsync(request, cancellationToken)
                    .ConfigureAwait(false))
                {
                    string body = await response.Content
                        .ReadAsStringAsync()
                        .ConfigureAwait(false);

                    JObject json = TryParseJson(body);
                    if (!response.IsSuccessStatusCode)
                    {
                        throw new GameStoreException(DescribeError(json, body, response));
                    }

                    if (json == null)
                    {
                        throw new GameStoreException("游戏列表接口返回了无法解析的响应。");
                    }

                    int code = ReadInt(json, "code", 200);
                    if (code != 200)
                    {
                        throw new GameStoreException(DescribeError(json, body, response));
                    }

                    var data = json["data"] as JArray;
                    if (data == null)
                    {
                        throw new GameStoreException("游戏列表数据格式不正确。");
                    }

                    var items = new List<GameStoreItem>(data.Count);
                    foreach (JToken token in data)
                    {
                        GameStoreItem item = ParseItem(token as JObject);
                        if (item != null)
                        {
                            items.Add(item);
                        }
                    }

                    return items;
                }
            }
        }

        /// <summary>Convenience helper: sign in, then load the hot list.</summary>
        public async Task<IReadOnlyList<GameStoreItem>> LoadHotGamesAsync(
            string sauthJson,
            CancellationToken cancellationToken)
        {
            GameStoreSession session = await LoginAsync(sauthJson, cancellationToken)
                .ConfigureAwait(false);

            return await GetHotGamesAsync(session, null, cancellationToken)
                .ConfigureAwait(false);
        }

        // ----------------- Goods / purchase ----------------- //

        /// <summary>Raised after the account library may have changed (a gain).</summary>
        public event EventHandler LibraryChanged;

        private void RaiseLibraryChanged()
        {
            EventHandler handler = LibraryChanged;
            if (handler != null)
            {
                handler(this, EventArgs.Empty);
            }
        }

        /// <summary>Reads the store goods detail of one app.</summary>
        public async Task<StoreGoods> GetGoodsAsync(
            GameStoreSession session,
            int appId,
            CancellationToken cancellationToken)
        {
            if (session == null || string.IsNullOrEmpty(session.Sid))
            {
                throw new GameStoreException("尚未完成登录，无法读取商品信息。");
            }

            string url = Host + "/app/v1/game_store/app_content_goods?app_id="
                + appId.ToString(CultureInfo.InvariantCulture);

            using (var request = new HttpRequestMessage(HttpMethod.Get, url))
            {
                ApplyCommonHeaders(request, session.DeviceId, session.Sid, false);

                using (HttpResponseMessage response = await Client
                    .SendAsync(request, cancellationToken)
                    .ConfigureAwait(false))
                {
                    string body = await response.Content
                        .ReadAsStringAsync()
                        .ConfigureAwait(false);

                    JObject json = TryParseJson(body);
                    if (!response.IsSuccessStatusCode)
                    {
                        throw new GameStoreException(DescribeError(json, body, response));
                    }

                    if (json == null)
                    {
                        throw new GameStoreException("商品接口返回了无法解析的响应。");
                    }

                    int code = ReadInt(json, "code", 200);
                    if (code != 200)
                    {
                        throw new GameStoreException(DescribeError(json, body, response));
                    }

                    StoreGoods goods = ParseGoods(json["data"] as JObject);
                    if (goods == null)
                    {
                        throw new GameStoreException("商品数据格式不正确。");
                    }

                    return goods;
                }
            }
        }

        /// <summary>
        /// Claims a free goods entry. The official client posts the goods id as a
        /// multipart form field, exactly like the captured traffic.
        /// </summary>
        public async Task<FreeGainResult> FreeGainAsync(
            GameStoreSession session,
            int appContentGoodsId,
            CancellationToken cancellationToken)
        {
            if (session == null || string.IsNullOrEmpty(session.Sid))
            {
                throw new GameStoreException("尚未完成登录，无法领取游戏。");
            }

            if (appContentGoodsId <= 0)
            {
                throw new GameStoreException("商品信息不完整，无法领取。");
            }

            using (var request = new HttpRequestMessage(
                HttpMethod.Post,
                Host + "/app/v1/game_store/app_content_goods/free_gain"))
            {
                var form = new MultipartFormDataContent();
                form.Add(
                    new StringContent(appContentGoodsId.ToString(CultureInfo.InvariantCulture)),
                    "app_content_goods_id");
                request.Content = form;

                ApplyCommonHeaders(request, session.DeviceId, session.Sid, false);

                using (HttpResponseMessage response = await Client
                    .SendAsync(request, cancellationToken)
                    .ConfigureAwait(false))
                {
                    string body = await response.Content
                        .ReadAsStringAsync()
                        .ConfigureAwait(false);

                    JObject json = TryParseJson(body);
                    if (!response.IsSuccessStatusCode)
                    {
                        throw new GameStoreException(DescribeError(json, body, response));
                    }

                    if (json == null)
                    {
                        throw new GameStoreException("领取接口返回了无法解析的响应。");
                    }

                    int code = ReadInt(json, "code", 200);
                    if (code != 200)
                    {
                        throw new GameStoreException(DescribeError(json, body, response));
                    }

                    var data = json["data"] as JObject;
                    bool isNewGain = data == null || ReadBool(data, "is_new_gain");

                    RaiseLibraryChanged();

                    return new FreeGainResult
                    {
                        IsNewGain = isNewGain,
                        Message = ReadString(json, "msg") ?? "领取成功。"
                    };
                }
            }
        }

        /// <summary>Reads the owned games of the account.</summary>
        public async Task<IReadOnlyList<LibraryGame>> GetLibraryAsync(
            GameStoreSession session,
            CancellationToken cancellationToken)
        {
            if (session == null || string.IsNullOrEmpty(session.Sid))
            {
                throw new GameStoreException("尚未完成登录，无法获取游戏库。");
            }

            using (var request = new HttpRequestMessage(
                HttpMethod.Get,
                Host + "/app/v1/game_library/app/brief_list?force=0"))
            {
                ApplyCommonHeaders(request, session.DeviceId, session.Sid, false);

                using (HttpResponseMessage response = await Client
                    .SendAsync(request, cancellationToken)
                    .ConfigureAwait(false))
                {
                    string body = await response.Content
                        .ReadAsStringAsync()
                        .ConfigureAwait(false);

                    JObject json = TryParseJson(body);
                    if (!response.IsSuccessStatusCode)
                    {
                        throw new GameStoreException(DescribeError(json, body, response));
                    }

                    if (json == null)
                    {
                        throw new GameStoreException("游戏库接口返回了无法解析的响应。");
                    }

                    int code = ReadInt(json, "code", 200);
                    if (code != 200)
                    {
                        throw new GameStoreException(DescribeError(json, body, response));
                    }

                    var data = json["data"] as JArray;
                    if (data == null)
                    {
                        throw new GameStoreException("游戏库数据格式不正确。");
                    }

                    var games = new List<LibraryGame>(data.Count);
                    foreach (JToken token in data)
                    {
                        var jsonGame = token as JObject;
                        if (jsonGame == null)
                        {
                            continue;
                        }

                        games.Add(new LibraryGame
                        {
                            AppId = ReadInt(jsonGame, "app_id", 0),
                            AppType = ReadInt(jsonGame, "app_type", 0),
                            AppName = ReadString(jsonGame, "app_name"),
                            DisplayName = ReadString(jsonGame, "display_name"),
                            Icon = ReadString(jsonGame, "icon"),
                            MainImage = ReadString(jsonGame, "main_image"),
                            GameId = ReadString(jsonGame, "game_id"),
                            IsHidden = ReadBool(jsonGame, "is_hidden"),
                            Shutdown = ReadBool(jsonGame, "shutdown")
                        });
                    }

                    return games;
                }
            }
        }

        /// <summary>
        /// Asks the launcher gateway for the executable and parameters of one app:
        /// POST /app/v1/game_library/app/startup {"app_id":"81"}.
        /// The returned startup_path is relative to the install directory.
        /// </summary>
        public async Task<GameStartupInfo> GetStartupAsync(
            GameStoreSession session,
            int appId,
            CancellationToken cancellationToken)
        {
            if (session == null || string.IsNullOrEmpty(session.Sid))
            {
                throw new GameStoreException("尚未完成登录，无法获取启动参数。");
            }

            var payload = new JObject
            {
                ["app_id"] = appId.ToString(CultureInfo.InvariantCulture)
            };

            using (var request = new HttpRequestMessage(
                HttpMethod.Post,
                Host + "/app/v1/game_library/app/startup"))
            {
                request.Content = new StringContent(
                    payload.ToString(Formatting.None),
                    Encoding.UTF8,
                    "application/json");

                ApplyCommonHeaders(request, session.DeviceId, session.Sid, false);

                using (HttpResponseMessage response = await Client
                    .SendAsync(request, cancellationToken)
                    .ConfigureAwait(false))
                {
                    string body = await response.Content
                        .ReadAsStringAsync()
                        .ConfigureAwait(false);

                    JObject json = TryParseJson(body);
                    if (!response.IsSuccessStatusCode)
                    {
                        throw new GameStoreException(DescribeError(json, body, response));
                    }

                    if (json == null)
                    {
                        throw new GameStoreException("启动参数接口返回了无法解析的响应。");
                    }

                    int code = ReadInt(json, "code", 200);
                    if (code != 200)
                    {
                        throw new GameStoreException(DescribeError(json, body, response));
                    }

                    var data = json["data"] as JObject;
                    if (data == null)
                    {
                        throw new GameStoreException("启动参数格式不正确。");
                    }

                    var info = new GameStartupInfo
                    {
                        AppId = appId,
                        StartupPath = ReadString(data, "startup_path"),
                        StartupParams = ReadString(data, "startup_params"),
                        MacStartupPath = ReadString(data, "mac_startup_path"),
                        GameId = ReadString(data, "game_id")
                    };

                    JToken tickRecord = data["tick_record_id"];
                    if (tickRecord != null && tickRecord.Type != JTokenType.Null)
                    {
                        long recordId;
                        if (long.TryParse(tickRecord.ToString(), out recordId))
                        {
                            info.TickRecordId = recordId;
                        }
                    }

                    if (string.IsNullOrEmpty(info.StartupPath))
                    {
                        throw new GameStoreException("启动参数缺少启动程序路径。");
                    }

                    return info;
                }
            }
        }

        // ----------------- HTTP plumbing ----------------- //

        private static HttpClient CreateClient()
        {
            // Cookies are forwarded manually so the sid that comes back from the
            // login endpoint is explicit, exactly like the captured traffic.
            var handler = new HttpClientHandler
            {
                UseCookies = false,
                AutomaticDecompression = DecompressionMethods.GZip | DecompressionMethods.Deflate
            };

            return new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(25) };
        }

        private static void ApplyCommonHeaders(
            HttpRequestMessage request,
            string deviceId,
            string sid,
            bool isLogin)
        {
            request.Headers.TryAddWithoutValidation("Accept", "application/json, text/plain, */*");
            request.Headers.TryAddWithoutValidation("Accept-Language", "zh-Hans,zh;q=0.9");
            request.Headers.TryAddWithoutValidation("Accept-Encoding", "gzip, deflate");
            request.Headers.TryAddWithoutValidation("User-Agent", UserAgent);
            request.Headers.TryAddWithoutValidation("cv", WebClientVersion);
            request.Headers.TryAddWithoutValidation("channel", Channel);
            request.Headers.TryAddWithoutValidation("locale", Locale);
            request.Headers.TryAddWithoutValidation("region", Region);
            request.Headers.TryAddWithoutValidation("deviceid", deviceId);
            request.Headers.TryAddWithoutValidation("Origin", WebOrigin);
            request.Headers.TryAddWithoutValidation("Referer", WebOrigin + "/");

            if (isLogin)
            {
                request.Headers.TryAddWithoutValidation("uni-mac", deviceId);
                request.Headers.TryAddWithoutValidation(
                    "timestamp",
                    DateTimeOffset.UtcNow.ToUnixTimeSeconds().ToString(CultureInfo.InvariantCulture));
                request.Headers.TryAddWithoutValidation("is-preview", "0");
            }

            if (!string.IsNullOrEmpty(sid))
            {
                request.Headers.TryAddWithoutValidation("sid", sid);
                request.Headers.TryAddWithoutValidation("Cookie", "sid=" + sid);
            }
        }

        private static string ReadSidCookie(HttpResponseMessage response)
        {
            IEnumerable<string> cookies;
            if (!response.Headers.TryGetValues("Set-Cookie", out cookies))
            {
                return null;
            }

            foreach (string cookie in cookies)
            {
                if (string.IsNullOrEmpty(cookie))
                {
                    continue;
                }

                string first = cookie.Split(';')[0].Trim();
                int index = first.IndexOf('=');
                if (index <= 0)
                {
                    continue;
                }

                if (string.Equals(first.Substring(0, index).Trim(), "sid", StringComparison.OrdinalIgnoreCase))
                {
                    string value = first.Substring(index + 1).Trim();
                    if (!string.IsNullOrEmpty(value))
                    {
                        return value;
                    }
                }
            }

            return null;
        }

        // ----------------- Payload parsing ----------------- //

        private static GameStoreItem ParseItem(JObject json)
        {
            if (json == null)
            {
                return null;
            }

            JObject app = json["app_data"] as JObject;
            var item = new GameStoreItem
            {
                RecommendId = ReadString(json, "recommend_id"),
                Title = ReadString(json, "title"),
                Description = ReadString(json, "description"),
                MainImage = ReadString(json, "main_image"),
                ShowPreRegisterButton = ReadBool(json, "show_pre_register_button"),
                PreRegisterDescription = ReadString(json, "pre_register_description"),
                PreRegisterExternalLink = ReadString(json, "pre_register_external_link"),
                HasRegistered = ReadBool(json, "has_registered"),
                AppId = app == null ? 0 : ReadInt(app, "app_id", 0),
                AppType = app == null ? 0 : ReadInt(app, "app_type", 0),
                AppDisplayName = app == null ? null : ReadString(app, "display_name"),
                GoodsUniqueName = app == null ? null : ReadString(app, "goods_unique_name"),
                GoodsImage = app == null ? null : ReadString(app, "goods_image"),
                IsFree = app == null || ReadInt(app, "is_free", 1) == 1,
                IsPremiumGame = app != null && ReadInt(app, "is_premium_game", 0) == 1
            };

            var tags = json["tags"] as JArray;
            if (tags != null)
            {
                foreach (JToken tag in tags)
                {
                    var tagObject = tag as JObject;
                    if (tagObject == null)
                    {
                        continue;
                    }

                    string name = ReadString(tagObject, "display_name");
                    if (string.IsNullOrEmpty(name))
                    {
                        name = ReadString(tagObject, "name");
                    }

                    if (!string.IsNullOrEmpty(name))
                    {
                        item.Tags.Add(name);
                    }
                }
            }

            var filterKeys = json["filter_tag_keys"] as JArray;
            if (filterKeys != null)
            {
                foreach (JToken key in filterKeys)
                {
                    string value = key.ToString();
                    if (!string.IsNullOrEmpty(value))
                    {
                        item.FilterTagKeys.Add(value);
                    }
                }
            }

            return item;
        }

        private static StoreGoods ParseGoods(JObject data)
        {
            if (data == null)
            {
                return null;
            }

            var goods = new StoreGoods
            {
                AppContentGoodsId = ReadInt(data, "app_content_goods_id", 0),
                AppId = ReadInt(data, "app_id", 0),
                AppType = ReadInt(data, "app_type", 0),
                DisplayName = ReadString(data, "display_name"),
                UniqueName = ReadString(data, "unique_name"),
                Slogan = ReadString(data, "slogan"),
                Introduction = HtmlToText(ReadString(data, "introduction")),
                Image = ReadString(data, "image"),
                Developer = ReadString(data, "developer"),
                Publisher = ReadString(data, "publisher"),
                IsFree = ReadInt(data, "is_free", 1) == 1,
                PriceText = FormatPrice(data["price_info"]),
                IsOwned = ReadBool(data, "is_owned"),
                IsOwnedMainContent = ReadBool(data, "is_owned_main_content"),
                HideFreeGainButton = ReadBool(data, "hide_free_gain_button")
            };

            var genres = data["genres"] as JArray;
            if (genres != null)
            {
                foreach (JToken genre in genres)
                {
                    string name = ReadTagName(genre as JObject);
                    if (!string.IsNullOrEmpty(name))
                    {
                        goods.Genres.Add(name);
                    }
                }
            }

            var tags = data["tags"] as JArray;
            if (tags != null)
            {
                foreach (JToken tag in tags)
                {
                    string name = ReadTagName(tag as JObject);
                    if (!string.IsNullOrEmpty(name))
                    {
                        goods.Tags.Add(name);
                    }
                }
            }

            var platforms = data["available_platforms"] as JArray;
            if (platforms != null)
            {
                foreach (JToken platform in platforms)
                {
                    string value = platform.Type == JTokenType.Null ? null : platform.ToString();
                    if (!string.IsNullOrEmpty(value))
                    {
                        goods.AvailablePlatforms.Add(value);
                    }
                }
            }

            var extend = data["app_extend_data"] as JObject;
            if (extend != null && ReadBool(extend, "hide_game_store_free_gain_button"))
            {
                goods.HideFreeGainButton = true;
            }

            if (string.IsNullOrWhiteSpace(goods.PriceText))
            {
                goods.PriceText = goods.IsFree ? "免费" : null;
            }

            return goods;
        }

        private static string ReadTagName(JObject json)
        {
            if (json == null)
            {
                return null;
            }

            string name = ReadString(json, "display_name");
            if (string.IsNullOrEmpty(name))
            {
                name = ReadString(json, "name");
            }

            return name;
        }

        private static string FormatPrice(JToken token)
        {
            if (token == null || token.Type == JTokenType.Null)
            {
                return null;
            }

            if (token.Type == JTokenType.String)
            {
                return token.ToString();
            }

            if (token.Type == JTokenType.Integer || token.Type == JTokenType.Float)
            {
                return FormatAmount(token.ToString());
            }

            var json = token as JObject;
            if (json == null)
            {
                return null;
            }

            string[] candidates = { "price", "sell_price", "current_price", "amount", "value", "original_price" };
            foreach (string candidate in candidates)
            {
                JToken value = json[candidate];
                if (value == null || value.Type == JTokenType.Null)
                {
                    continue;
                }

                string amount = FormatAmount(value.ToString());
                if (!string.IsNullOrEmpty(amount))
                {
                    string currency = ReadString(json, "currency");
                    if (!string.IsNullOrEmpty(currency)
                        && !string.Equals(currency, "CNY", StringComparison.OrdinalIgnoreCase)
                        && !string.Equals(currency, "RMB", StringComparison.OrdinalIgnoreCase))
                    {
                        return amount + " " + currency;
                    }

                    return amount;
                }
            }

            return null;
        }

        private static string FormatAmount(string value)
        {
            double amount;
            if (!double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out amount)
                || amount <= 0)
            {
                return null;
            }

            return "¥" + amount.ToString("0.##", CultureInfo.InvariantCulture);
        }

        /// <summary>Strips the store HTML markup so the text can go into a TextBlock.</summary>
        private static string HtmlToText(string html)
        {
            if (string.IsNullOrWhiteSpace(html))
            {
                return null;
            }

            string text = Regex.Replace(html, "<br\\s*/?>", "\n", RegexOptions.IgnoreCase);
            text = Regex.Replace(text, "</p\\s*>", "\n\n", RegexOptions.IgnoreCase);
            text = Regex.Replace(text, "</li\\s*>", "\n", RegexOptions.IgnoreCase);
            text = Regex.Replace(text, "<[^>]+>", string.Empty);
            text = WebUtility.HtmlDecode(text);
            text = Regex.Replace(text, "[ \t]+", " ");
            text = Regex.Replace(text, "\n{3,}", "\n\n");
            return text.Trim();
        }

        private static string ReadString(JObject json, string name)
        {
            if (json == null)
            {
                return null;
            }

            JToken token = json[name];
            if (token == null || token.Type == JTokenType.Null)
            {
                return null;
            }

            return token.ToString();
        }

        private static int ReadInt(JObject json, string name, int fallback)
        {
            if (json == null)
            {
                return fallback;
            }

            JToken token = json[name];
            if (token == null || token.Type == JTokenType.Null)
            {
                return fallback;
            }

            int value;
            if (token.Type == JTokenType.Integer)
            {
                return token.Value<int>();
            }

            return int.TryParse(token.ToString(), NumberStyles.Integer, CultureInfo.InvariantCulture, out value)
                ? value
                : fallback;
        }

        private static bool ReadBool(JObject json, string name)
        {
            if (json == null)
            {
                return false;
            }

            JToken token = json[name];
            if (token == null || token.Type == JTokenType.Null)
            {
                return false;
            }

            if (token.Type == JTokenType.Boolean)
            {
                return token.Value<bool>();
            }

            if (token.Type == JTokenType.Integer)
            {
                return token.Value<int>() != 0;
            }

            bool parsed;
            if (bool.TryParse(token.ToString(), out parsed))
            {
                return parsed;
            }

            return ReadInt(json, name, 0) != 0;
        }

        private static string FirstNonEmpty(params string[] values)
        {
            foreach (string value in values)
            {
                if (!string.IsNullOrWhiteSpace(value))
                {
                    return value;
                }
            }

            return null;
        }

        private static JObject TryParseJson(string body)
        {
            if (string.IsNullOrWhiteSpace(body))
            {
                return null;
            }

            try
            {
                return JObject.Parse(body);
            }
            catch (JsonException)
            {
                return null;
            }
        }

        private static string DescribeError(JObject json, string body, HttpResponseMessage response)
        {
            if (json != null)
            {
                string message = FirstNonEmpty(
                    ReadString(json, "msg"),
                    ReadString(json, "message"),
                    ReadString(json, "reason"));

                if (!string.IsNullOrEmpty(message))
                {
                    return message;
                }
            }

            if (response != null)
            {
                return "请求失败（HTTP " + (int)response.StatusCode + "）。";
            }

            if (!string.IsNullOrWhiteSpace(body))
            {
                string trimmed = body.Trim();
                return trimmed.Length > 200 ? trimmed.Substring(0, 200) : trimmed;
            }

            return "请求失败。";
        }
    }
}
