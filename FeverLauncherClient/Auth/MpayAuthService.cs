using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using FeverLauncherClient.Services;

namespace FeverLauncherClient.Auth
{
    /// <summary>
    /// Minimal Mpay client covering the three supported login channels:
    /// SMS phone login, account/password login and QR-code login.
    /// </summary>
    public sealed class MpayAuthService
    {
        private static readonly HttpClient Client = CreateClient();

        // Session-scoped identifiers. The official client sends the same values
        // with every Mpay login request, so they are generated once per process.
        private static readonly string ClientUdid = RandomHexUpper(16);
        private static readonly string TransactionId = CreateTransactionId(ClientUdid);
        private static readonly string UniTransactionId = CreateTransactionId(ClientUdid);
        private static readonly string MCountTransactionId = Guid.NewGuid().ToString("D") + "-4";
        private static readonly string ProcessId = System.Diagnostics.Process
            .GetCurrentProcess()
            .Id
            .ToString(CultureInfo.InvariantCulture);

        private readonly SemaphoreSlim _deviceLock = new SemaphoreSlim(1, 1);
        private MpayDevice _device;

        public async Task<MpayDevice> GetOrRegisterDeviceAsync(CancellationToken cancellationToken)
        {
            if (_device != null)
            {
                return _device;
            }

            await _deviceLock.WaitAsync(cancellationToken).ConfigureAwait(false);
            try
            {
                if (_device != null)
                {
                    return _device;
                }

                MpayDevice cached = TryLoadDevice();
                if (cached != null)
                {
                    _device = cached;
                    return cached;
                }

                string uniqueId = Guid.NewGuid().ToString("N");
                Dictionary<string, string> form = GetBaseParams();
                form["unique_id"] = uniqueId;
                form["brand"] = "Microsoft";
                form["device_model"] = "pc_mode";
                form["device_name"] = "PC-" + Guid.NewGuid().ToString("N").Substring(0, 6);
                form["device_type"] = "Computer";
                form["init_urs_device"] = "0";
                form["mac"] = GenerateMac();
                form["resolution"] = "1920x1080";
                form["system_name"] = "windows";
                form["system_version"] = Environment.OSVersion.Version.ToString();

                JObject json;
                try
                {
                    json = await PostFormAsync(
                        "/mpay/games/" + MpayOptions.ProjectId + "/devices",
                        form,
                        cancellationToken).ConfigureAwait(false);
                }
                catch (MpayAuthException ex)
                {
                    throw new MpayAuthException("设备注册失败：" + ex.Message, ex.Json, ex.VerifyUrl);
                }

                JToken device = json["device"];
                string deviceId = device == null ? null : device["id"]?.ToString();
                string deviceKey = device == null ? null : device["key"]?.ToString();
                if (string.IsNullOrEmpty(deviceId) || string.IsNullOrEmpty(deviceKey))
                {
                    throw new MpayAuthException("设备注册失败：服务器未返回设备凭据。");
                }

                _device = new MpayDevice
                {
                    DeviceId = deviceId,
                    DeviceKey = deviceKey,
                    UniqueId = uniqueId
                };
                TrySaveDevice(_device);
                return _device;
            }
            finally
            {
                _deviceLock.Release();
            }
        }

        // ----------------- 手机验证码登录 ----------------- //

        public async Task<SmsSendResult> SendSmsAsync(string phoneNumber, CancellationToken cancellationToken)
        {
            try
            {
                MpayDevice device = await GetOrRegisterDeviceAsync(cancellationToken).ConfigureAwait(false);
                Dictionary<string, string> form = GetBaseParams();
                form["device_id"] = device.DeviceId;
                form["mobile"] = phoneNumber;

                JObject json = await PostFormAsync(
                    "/mpay/api/users/login/mobile/get_sms",
                    form,
                    cancellationToken).ConfigureAwait(false);

                SmsSendResult upstream = TryBuildUpstreamResult(json);
                if (upstream != null)
                {
                    return upstream;
                }

                string error = GetJsonError(json);
                if (!string.IsNullOrEmpty(error))
                {
                    return SmsSendResult.Failed(error, GetVerifyUrl(json));
                }

                return SmsSendResult.Success("验证码已发送。");
            }
            catch (MpayAuthException ex)
            {
                SmsSendResult upstream = TryBuildUpstreamResult(ex.Json);
                if (upstream != null)
                {
                    return upstream;
                }

                return SmsSendResult.Failed(ex.Message, ex.VerifyUrl);
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception ex)
            {
                Log.Error("MpayAuth", "发送验证码失败", ex);
                return SmsSendResult.Failed("发送验证码失败：" + ex.Message);
            }
        }

        public async Task<SmsVerifyResult> VerifySmsAsync(
            string phoneNumber,
            string code,
            string upstreamContent,
            CancellationToken cancellationToken)
        {
            try
            {
                MpayDevice device = await GetOrRegisterDeviceAsync(cancellationToken).ConfigureAwait(false);
                Dictionary<string, string> form = GetBaseParams();
                form["device_id"] = device.DeviceId;
                form["mobile"] = phoneNumber;
                form["smscode"] = code ?? string.Empty;
                form["up_content"] = upstreamContent ?? string.Empty;

                JObject json = await PostFormAsync(
                    "/mpay/api/users/login/mobile/verify_sms",
                    form,
                    cancellationToken).ConfigureAwait(false);

                string ticket = json["ticket"]?.ToString();
                if (string.IsNullOrEmpty(ticket))
                {
                    return new SmsVerifyResult
                    {
                        Success = false,
                        ErrorMessage = GetJsonError(json) ?? "验证码验证失败。",
                        VerifyUrl = GetVerifyUrl(json)
                    };
                }

                return new SmsVerifyResult { Success = true, Ticket = ticket };
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (MpayAuthException ex)
            {
                return new SmsVerifyResult
                {
                    Success = false,
                    ErrorMessage = ex.Message,
                    VerifyUrl = ex.VerifyUrl
                };
            }
            catch (Exception ex)
            {
                Log.Error("MpayAuth", "验证验证码失败", ex);
                return new SmsVerifyResult { Success = false, ErrorMessage = "验证验证码失败：" + ex.Message };
            }
        }

        public async Task<MpayLoginResult> CompletePhoneLoginAsync(
            string phoneNumber,
            string ticket,
            CancellationToken cancellationToken)
        {
            try
            {
                MpayDevice device = await GetOrRegisterDeviceAsync(cancellationToken).ConfigureAwait(false);
                Dictionary<string, string> form = GetBaseParams();
                form["device_id"] = device.DeviceId;
                form["ticket"] = ticket;
                form["opt_fields"] = MpayOptions.OptFields;

                string path = "/mpay/api/users/login/mobile/finish?un="
                    + Uri.EscapeDataString(Base64Encode(phoneNumber));

                JObject json = await PostFormAsync(path, form, cancellationToken).ConfigureAwait(false);
                return BuildLoginResult(json, device, phoneNumber);
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (MpayAuthException ex)
            {
                return MpayLoginResult.Failed(ex.Message, ex.VerifyUrl);
            }
            catch (Exception ex)
            {
                Log.Error("MpayAuth", "完成登录失败", ex);
                return MpayLoginResult.Failed("完成登录失败：" + ex.Message);
            }
        }

        // ----------------- 账号密码登录 ----------------- //

        public async Task<MpayLoginResult> PasswordLoginAsync(
            string username,
            string password,
            CancellationToken cancellationToken)
        {
            if (string.IsNullOrWhiteSpace(username) || string.IsNullOrEmpty(password))
            {
                return MpayLoginResult.Failed("请输入账号和密码。");
            }

            try
            {
                MpayDevice device = await GetOrRegisterDeviceAsync(cancellationToken).ConfigureAwait(false);
                if (string.IsNullOrEmpty(device.DeviceKey))
                {
                    return MpayLoginResult.Failed("设备密钥缺失，请重启启动器后重试。");
                }

                var loginParams = new JObject
                {
                    ["username"] = username,
                    ["password"] = Md5Hash(password),
                    ["unique_id"] = device.UniqueId
                };

                Dictionary<string, string> form = GetBaseParams();
                form["opt_fields"] = MpayOptions.OptFields;
                form["params"] = AesEncryptHex(loginParams.ToString(Formatting.None), device.DeviceKey);
                form["un"] = Base64Encode(username);

                string path = "/mpay/games/" + MpayOptions.ProjectId + "/devices/" + device.DeviceId + "/users";
                JObject json = await PostFormAsync(path, form, cancellationToken).ConfigureAwait(false);
                return BuildLoginResult(json, device, username);
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (MpayAuthException ex)
            {
                return MpayLoginResult.Failed(ex.Message, ex.VerifyUrl);
            }
            catch (Exception ex)
            {
                Log.Error("MpayAuth", "登录失败", ex);
                return MpayLoginResult.Failed("登录失败：" + ex.Message);
            }
        }

        // ----------------- 二维码登录 ----------------- //

        public async Task<QrLoginSession> CreateQrLoginAsync(CancellationToken cancellationToken)
        {
            MpayDevice device = await GetOrRegisterDeviceAsync(cancellationToken).ConfigureAwait(false);
            Dictionary<string, string> query = GetBaseParams(useLongGameId: true);
            query["device_id"] = device.DeviceId;
            query["is_outer_browser_open"] = "1";
            query["is_remember"] = "2";
            query["qrcode_channel_type"] = "2";

            JObject json = await GetJsonAsync(
                "/mpay/api/qrcode/create_login",
                query,
                cancellationToken).ConfigureAwait(false);

            string uuid = json["uuid"]?.ToString();
            if (string.IsNullOrEmpty(uuid))
            {
                throw new MpayAuthException(
                    GetJsonError(json) ?? "获取登录二维码失败。",
                    json,
                    GetVerifyUrl(json));
            }

            int interval = 1;
            JToken intervalToken = json["query_interval"];
            if (intervalToken != null)
            {
                interval = intervalToken.Value<int>();
            }

            return new QrLoginSession(uuid, Math.Max(1, Math.Min(interval, 5)));
        }

        public async Task<byte[]> GetQrLoginImageAsync(string uuid, CancellationToken cancellationToken)
        {
            Dictionary<string, string> query = GetBaseParams(useLongGameId: true);
            query["is_outer_browser_open"] = "1";
            query["uuid"] = uuid;

            return await GetBytesAsync(
                "/mpay/api/qrcode/image",
                query,
                cancellationToken).ConfigureAwait(false);
        }

        public async Task<QrQueryResult> QueryQrLoginAsync(
            string uuid,
            int currentStatus,
            CancellationToken cancellationToken)
        {
            Dictionary<string, string> query = GetBaseParams(useLongGameId: true);
            query["is_outer_browser_open"] = "1";
            query["uuid"] = uuid;
            query["curr_status"] = Math.Max(0, currentStatus).ToString(CultureInfo.InvariantCulture);

            JObject json = await GetJsonAsync(
                "/mpay/api/qrcode/query",
                query,
                cancellationToken).ConfigureAwait(false);

            var qrcode = json["qrcode"] as JObject;
            int status = qrcode == null || qrcode["status"] == null
                ? -1
                : qrcode["status"].Value<int>();

            var loginInfo = json["login_info"] as JObject;
            string code = loginInfo == null ? null : loginInfo["code"]?.ToString();

            return new QrQueryResult(status, code);
        }

        public async Task<MpayLoginResult> ExchangeQrLoginAsync(string code, CancellationToken cancellationToken)
        {
            try
            {
                if (string.IsNullOrWhiteSpace(code))
                {
                    return MpayLoginResult.Failed("二维码登录失败：缺少登录确认码。");
                }

                MpayDevice device = await GetOrRegisterDeviceAsync(cancellationToken).ConfigureAwait(false);
                if (string.IsNullOrEmpty(device.DeviceKey))
                {
                    return MpayLoginResult.Failed("设备密钥缺失，无法完成扫码登录。");
                }

                Dictionary<string, string> form = GetBaseParams(useLongGameId: true);
                form["device_id"] = device.DeviceId;
                // The confirmation code returned by the query endpoint is AES
                // encrypted with the device key, exactly like the "params" field
                // used by the account/password login.
                form["encrypt_code"] = AesEncryptHex(code.Trim(), device.DeviceKey);
                form["is_outer_browser_open"] = "1";
                form["opt_fields"] = MpayOptions.OptFields;

                JObject json = await PostFormAsync(
                    "/mpay/api/users/login/qrcode/exchange_token",
                    form,
                    cancellationToken,
                    includeTimestamp: true).ConfigureAwait(false);

                return BuildLoginResult(json, device, null);
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (MpayAuthException ex)
            {
                return MpayLoginResult.Failed(ex.Message, ex.VerifyUrl);
            }
            catch (Exception ex)
            {
                Log.Error("MpayAuth", "二维码登录失败", ex);
                return MpayLoginResult.Failed("二维码登录失败：" + ex.Message);
            }
        }

        // ----------------- HTTP helpers ----------------- //

        private static HttpClient CreateClient()
        {
            var client = new HttpClient { Timeout = TimeSpan.FromSeconds(25) };
            client.DefaultRequestHeaders.TryAddWithoutValidation("User-Agent", MpayOptions.UserAgent);
            return client;
        }

        private static Dictionary<string, string> GetBaseParams(bool useLongGameId = false)
        {
            return new Dictionary<string, string>
            {
                ["app_channel"] = MpayOptions.AppChannel,
                ["app_mode"] = "2",
                ["app_type"] = "games",
                ["arch"] = "win_x64",
                ["cv"] = MpayOptions.ClientVersion,
                ["mcount_app_key"] = MpayOptions.MCountAppKey,
                ["mcount_transaction_id"] = MCountTransactionId,
                ["process_id"] = ProcessId,
                ["sv"] = Environment.OSVersion.Version.ToString(),
                ["updater_cv"] = "c1.0.0",
                ["game_id"] = useLongGameId ? MpayOptions.GameId : MpayOptions.ProjectId,
                ["jf_game_id"] = MpayOptions.JfGameId,
                ["gv"] = MpayOptions.GameVersion,
                ["transid"] = TransactionId,
                ["uni_transaction_id"] = UniTransactionId
            };
        }

        private static async Task<JObject> PostFormAsync(
            string path,
            Dictionary<string, string> form,
            CancellationToken cancellationToken,
            bool includeTimestamp = false)
        {
            using (var request = new HttpRequestMessage(HttpMethod.Post, MpayOptions.Host + path))
            {
                request.Content = new FormUrlEncodedContent(form);
                if (includeTimestamp)
                {
                    request.Headers.TryAddWithoutValidation(
                        "X-Mpay-Timestamp",
                        DateTimeOffset.UtcNow.ToUnixTimeSeconds().ToString(CultureInfo.InvariantCulture));
                }

                using (HttpResponseMessage response = await Client
                    .SendAsync(request, cancellationToken)
                    .ConfigureAwait(false))
                {
                    string body = await response.Content
                        .ReadAsStringAsync()
                        .ConfigureAwait(false);

                    if (!response.IsSuccessStatusCode)
                    {
                        throw CreateAuthException(body, response);
                    }

                    JObject json = TryParseJson(body);
                    if (json == null)
                    {
                        throw new MpayAuthException("服务器返回了无法解析的响应。");
                    }

                    return json;
                }
            }
        }

        private static async Task<JObject> GetJsonAsync(
            string path,
            Dictionary<string, string> query,
            CancellationToken cancellationToken)
        {
            string url = MpayOptions.Host + path + "?" + BuildQuery(query);
            using (HttpResponseMessage response = await Client
                .GetAsync(url, cancellationToken)
                .ConfigureAwait(false))
            {
                string body = await response.Content
                    .ReadAsStringAsync()
                    .ConfigureAwait(false);

                if (!response.IsSuccessStatusCode)
                {
                    throw CreateAuthException(body, response);
                }

                JObject json = TryParseJson(body);
                if (json == null)
                {
                    throw new MpayAuthException("服务器返回了无法解析的响应。");
                }

                return json;
            }
        }

        private static async Task<byte[]> GetBytesAsync(
            string path,
            Dictionary<string, string> query,
            CancellationToken cancellationToken)
        {
            string url = MpayOptions.Host + path + "?" + BuildQuery(query);
            using (HttpResponseMessage response = await Client
                .GetAsync(url, cancellationToken)
                .ConfigureAwait(false))
            {
                if (!response.IsSuccessStatusCode)
                {
                    string body = await response.Content
                        .ReadAsStringAsync()
                        .ConfigureAwait(false);
                    throw CreateAuthException(body, response);
                }

                return await response.Content
                    .ReadAsByteArrayAsync()
                    .ConfigureAwait(false);
            }
        }

        private static string BuildQuery(Dictionary<string, string> query)
        {
            var builder = new StringBuilder();
            foreach (KeyValuePair<string, string> pair in query)
            {
                if (builder.Length > 0)
                {
                    builder.Append('&');
                }

                builder.Append(Uri.EscapeDataString(pair.Key));
                builder.Append('=');
                builder.Append(Uri.EscapeDataString(pair.Value ?? string.Empty));
            }

            return builder.ToString();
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

        private static MpayAuthException CreateAuthException(string body, HttpResponseMessage response)
        {
            JObject json = TryParseJson(body);
            string message = json == null
                ? "请求失败（HTTP " + (int)response.StatusCode + "）。"
                : GetJsonError(json) ?? "请求失败（HTTP " + (int)response.StatusCode + "）。";
            return new MpayAuthException(message, json, GetVerifyUrl(json));
        }

        private static string GetJsonError(JObject json)
        {
            if (json == null)
            {
                return null;
            }

            string reason = json["reason"]?.ToString();
            if (string.IsNullOrEmpty(reason))
            {
                reason = json["msg"]?.ToString();
            }

            if (string.IsNullOrEmpty(reason))
            {
                reason = json["message"]?.ToString();
            }

            return reason;
        }

        /// <summary>
        /// Reads the web security-check URL the Mpay service returns when a
        /// login is blocked for a suspected account risk (for example after
        /// signing in from many different devices). The value is normalised to
        /// an absolute http(s) URL so the shell can open it in the browser.
        /// </summary>
        private static string GetVerifyUrl(JObject json)
        {
            if (json == null)
            {
                return null;
            }

            string url = json["verify_url"]?.ToString();
            if (string.IsNullOrWhiteSpace(url))
            {
                return null;
            }

            url = url.Trim();
            if (url.StartsWith("//", StringComparison.Ordinal))
            {
                return "https:" + url;
            }

            Uri absolute;
            if (Uri.TryCreate(url, UriKind.Absolute, out absolute)
                && (absolute.Scheme == Uri.UriSchemeHttp || absolute.Scheme == Uri.UriSchemeHttps))
            {
                return absolute.AbsoluteUri;
            }

            return url.StartsWith("/", StringComparison.Ordinal)
                ? MpayOptions.Host + url
                : MpayOptions.Host + "/" + url;
        }

        private static SmsSendResult TryBuildUpstreamResult(JObject json)
        {
            if (json == null)
            {
                return null;
            }

            JToken code = json["code"];
            if (code == null || code.Type == JTokenType.Null || code.Value<int>() != 1373)
            {
                return null;
            }

            JToken reply = json["reply_sms"];
            string content = reply == null ? null : reply["content"]?.ToString();
            string number = reply == null ? null : reply["number"]?.ToString();
            return SmsSendResult.Upstream(content, number);
        }

        private static MpayLoginResult BuildLoginResult(JObject json, MpayDevice device, string fallbackAccount)
        {
            var user = json["user"] as JObject;
            if (user == null)
            {
                return MpayLoginResult.Failed(
                    GetJsonError(json) ?? "登录失败：服务器未返回账号信息。",
                    GetVerifyUrl(json));
            }

            string userId = user["id"]?.ToString();
            string token = user["token"]?.ToString();
            if (string.IsNullOrEmpty(userId) || string.IsNullOrEmpty(token))
            {
                return MpayLoginResult.Failed("登录失败：账号凭据不完整。");
            }

            string accountName = user["username"]?.ToString();
            if (string.IsNullOrEmpty(accountName))
            {
                accountName = user["client_username"]?.ToString();
            }

            if (string.IsNullOrEmpty(accountName))
            {
                accountName = fallbackAccount ?? string.Empty;
            }

            string nickname = user["nickname"]?.ToString();
            string sauthDeviceId = json["device"]?["id"]?.ToString();
            if (string.IsNullOrEmpty(sauthDeviceId))
            {
                sauthDeviceId = device.DeviceId;
            }

            return new MpayLoginResult
            {
                Success = true,
                UserId = userId,
                Token = token,
                AccountName = accountName,
                Nickname = nickname,
                SauthJson = GenerateSauthString(userId, token, sauthDeviceId)
            };
        }

        private static string GenerateSauthString(string userId, string token, string deviceId)
        {
            var sauth = new JObject
            {
                ["gameid"] = MpayOptions.SauthGameId,
                ["login_channel"] = "netease",
                ["app_channel"] = "netease",
                ["platform"] = MpayOptions.SauthPlatform,
                ["sdkuid"] = userId,
                ["sessionid"] = token,
                ["sdk_version"] = MpayOptions.SdkVersion,
                ["udid"] = ClientUdid,
                ["deviceid"] = deviceId,
                ["aim_info"] = "{\"aim\":\"127.0.0.1\",\"country\":\"CN\",\"tz\":\"+0800\",\"tzid\":\"\"}",
                ["client_login_sn"] = RandomHexUpper(16),
                ["gas_token"] = string.Empty,
                ["source_platform"] = "pc",
                ["ip"] = "127.0.0.1",
                ["get_access_token"] = "1"
            };

            return sauth.ToString(Formatting.None);
        }

        private static string Md5Hash(string input)
        {
            using (MD5 md5 = MD5.Create())
            {
                return BitConverter
                    .ToString(md5.ComputeHash(Encoding.UTF8.GetBytes(input)))
                    .Replace("-", string.Empty)
                    .ToLowerInvariant();
            }
        }

        private static string AesEncryptHex(string plainText, string hexKey)
        {
            byte[] keyBytes = new byte[hexKey.Length / 2];
            for (int i = 0; i < keyBytes.Length; i++)
            {
                keyBytes[i] = Convert.ToByte(hexKey.Substring(i * 2, 2), 16);
            }

            using (Aes aes = Aes.Create())
            {
                aes.Key = keyBytes;
                aes.Mode = CipherMode.ECB;
                aes.Padding = PaddingMode.PKCS7;

                using (ICryptoTransform encryptor = aes.CreateEncryptor())
                {
                    byte[] plainBytes = Encoding.UTF8.GetBytes(plainText);
                    byte[] cipherBytes = encryptor.TransformFinalBlock(plainBytes, 0, plainBytes.Length);
                    return BitConverter
                        .ToString(cipherBytes)
                        .Replace("-", string.Empty)
                        .ToLowerInvariant();
                }
            }
        }

        private static string Base64Encode(string value)
        {
            return Convert.ToBase64String(Encoding.UTF8.GetBytes(value));
        }

        private static string GenerateMac()
        {
            var bytes = new byte[6];
            using (RandomNumberGenerator random = RandomNumberGenerator.Create())
            {
                random.GetBytes(bytes);
            }

            return string.Join(":", Array.ConvertAll(bytes, b => b.ToString("x2")));
        }

        private static string RandomHexUpper(int byteCount)
        {
            var bytes = new byte[byteCount];
            using (RandomNumberGenerator random = RandomNumberGenerator.Create())
            {
                random.GetBytes(bytes);
            }

            return BitConverter.ToString(bytes).Replace("-", string.Empty).ToUpperInvariant();
        }

        private static string CreateTransactionId(string udid)
        {
            string timestamp = DateTimeOffset.UtcNow
                .ToUnixTimeMilliseconds()
                .ToString(CultureInfo.InvariantCulture);

            var bytes = new byte[4];
            using (RandomNumberGenerator random = RandomNumberGenerator.Create())
            {
                random.GetBytes(bytes);
            }

            int value = Math.Abs(BitConverter.ToInt32(bytes, 0));
            string sequence = (100000000 + (value % 900000000)).ToString(CultureInfo.InvariantCulture);

            return udid + "_" + timestamp + "_" + sequence;
        }

        // ----------------- Device cache ----------------- //

        private static string AppDataDirectory
        {
            get
            {
                return Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                    MpayOptions.AppDataFolderName);
            }
        }

        private static string DeviceCachePath
        {
            get { return Path.Combine(AppDataDirectory, "device.json"); }
        }

        private static MpayDevice TryLoadDevice()
        {
            try
            {
                if (!File.Exists(DeviceCachePath))
                {
                    return null;
                }

                JObject json = JObject.Parse(File.ReadAllText(DeviceCachePath));
                var device = new MpayDevice
                {
                    DeviceId = json["device_id"]?.ToString(),
                    DeviceKey = json["device_key"]?.ToString(),
                    UniqueId = json["unique_id"]?.ToString()
                };

                return string.IsNullOrEmpty(device.DeviceId) ? null : device;
            }
            catch
            {
                return null;
            }
        }

        private static void TrySaveDevice(MpayDevice device)
        {
            try
            {
                Directory.CreateDirectory(AppDataDirectory);
                var json = new JObject
                {
                    ["device_id"] = device.DeviceId,
                    ["device_key"] = device.DeviceKey,
                    ["unique_id"] = device.UniqueId
                };

                File.WriteAllText(DeviceCachePath, json.ToString(Formatting.Indented));
            }
            catch
            {
                // A non-persisted device still works for the current session.
            }
        }
    }
}
