using System;
using System.Collections.Generic;
using System.Globalization;
using System.Net.Http;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using FeverLauncherClient.Auth;
using FeverLauncherClient.Models;
using Newtonsoft.Json.Linq;

namespace FeverLauncherClient.Services
{
    /// <summary>
    /// Creates the Mpay login ticket for the signed-in account by calling
    /// POST https://service.mkey.163.com/mpay/api/users/create_ticket, exactly
    /// like the store launcher does before it hands the ticket to the game.
    /// </summary>
    public sealed class TicketService
    {
        private const string Host = "https://service.mkey.163.com";

        private static readonly HttpClient Client = new HttpClient
        {
            Timeout = TimeSpan.FromSeconds(20)
        };

        private static readonly object RandomGate = new object();
        private static readonly Random Random = new Random();

        private static readonly Lazy<TicketService> LazyInstance =
            new Lazy<TicketService>(() => new TicketService());

        public static TicketService Instance
        {
            get { return LazyInstance.Value; }
        }

        /// <summary>
        /// Creates one ticket for the sauth credentials of the account. The
        /// token / user id / device id are read from the stored sauth payload.
        /// </summary>
        public async Task<string> CreateTicketAsync(
            LauncherAccount account,
            string billPid,
            CancellationToken cancellationToken)
        {
            if (account == null)
            {
                throw new GameLaunchException("请先登录账号后再启动游戏。");
            }

            JObject sauth;
            try
            {
                sauth = JObject.Parse(account.SauthJson ?? string.Empty);
            }
            catch (Exception ex)
            {
                Log.Warn("Ticket", "账号登录凭据无法解析", ex);
                throw new GameLaunchException("账号登录凭据无法解析，请重新登录该账号。");
            }

            string token = sauth["sessionid"]?.ToString();
            string userId = sauth["sdkuid"]?.ToString();
            string deviceId = sauth["deviceid"]?.ToString();

            if (string.IsNullOrEmpty(token) || string.IsNullOrEmpty(userId))
            {
                Log.Warn("Ticket", "账号缺少 mpay 登录凭据（sessionid 或 sdkuid 为空）");
                throw new GameLaunchException("账号缺少 mpay 登录凭据，请重新登录该账号。");
            }

            if (string.IsNullOrEmpty(deviceId))
            {
                // Older stored accounts do not have the mpay device id yet.
                Log.Debug("Ticket", "账号没有 mpay 设备 ID，使用空值");
                deviceId = string.Empty;
            }

            string uniMac = DeviceIdentity.UniMac;
            long now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();

            var form = new List<KeyValuePair<string, string>>
            {
                new KeyValuePair<string, string>("app_channel", MpayOptions.AppChannel),
                new KeyValuePair<string, string>("app_mode", "2"),
                new KeyValuePair<string, string>("app_type", "games"),
                new KeyValuePair<string, string>("arch", IntPtr.Size == 8 ? "win_x64" : "win_x32"),
                new KeyValuePair<string, string>("bill_pid", billPid ?? "x19"),
                new KeyValuePair<string, string>("cv", MpayOptions.ClientVersion),
                new KeyValuePair<string, string>("device_id", deviceId),
                new KeyValuePair<string, string>("game_id", MpayOptions.GameId),
                new KeyValuePair<string, string>("gv", MpayOptions.GameVersion),
                new KeyValuePair<string, string>("is_outer_browser_open", "1"),
                new KeyValuePair<string, string>("jf_game_id", MpayOptions.JfGameId),
                new KeyValuePair<string, string>("mcount_app_key", MpayOptions.MCountAppKey),
                new KeyValuePair<string, string>("mcount_transaction_id", Guid.NewGuid().ToString("D") + "-2"),
                new KeyValuePair<string, string>(
                    "process_id",
                    System.Diagnostics.Process.GetCurrentProcess().Id.ToString(CultureInfo.InvariantCulture)),
                new KeyValuePair<string, string>("sv", OperatingSystemVersion()),
                new KeyValuePair<string, string>("token", token),
                new KeyValuePair<string, string>("transid", MakeTransactionId(uniMac, now)),
                new KeyValuePair<string, string>("uni_transaction_id", MakeTransactionId(uniMac, now + 1)),
                new KeyValuePair<string, string>("updater_cv", "c1.0.0"),
                new KeyValuePair<string, string>("user_id", userId)
            };

            using (var content = new FormUrlEncodedContent(form))
            using (var request = new HttpRequestMessage(
                HttpMethod.Post,
                Host + "/mpay/api/users/create_ticket"))
            {
                request.Content = content;
                Log.Debug("Ticket", "请求创建登录票据，bill_pid=" + (billPid ?? "x19"));

                using (HttpResponseMessage response = await Client
                    .SendAsync(request, cancellationToken)
                    .ConfigureAwait(false))
                {
                    string body = await response.Content
                        .ReadAsStringAsync()
                        .ConfigureAwait(false);

                    JObject json = null;
                    try
                    {
                        json = JObject.Parse(body);
                    }
                    catch (Exception)
                    {
                        // Left null; reported below.
                    }

                    string ticket = json?["ticket"]?.ToString();
                    if (string.IsNullOrEmpty(ticket))
                    {
                        // The body is not logged: it may echo credentials.
                        Log.Error("Ticket", "创建登录票据失败，HTTP " + (int)response.StatusCode
                            + (json == null ? "，响应不是有效 JSON" : string.Empty));
                        throw new GameLaunchException(
                            "创建登录票据失败（HTTP " + (int)response.StatusCode + "）。"
                            + (string.IsNullOrEmpty(body) ? string.Empty : " " + Trim(body)));
                    }

                    Log.Info("Ticket", "已创建登录票据（长度 " + ticket.Length + "）");
                    return ticket;
                }
            }
        }

        private static string MakeTransactionId(string uniMac, long timestamp)
        {
            int suffix;
            lock (RandomGate)
            {
                suffix = Random.Next(100000000, 999999999);
            }

            return uniMac
                   + "_" + timestamp.ToString(CultureInfo.InvariantCulture)
                   + "_" + suffix.ToString(CultureInfo.InvariantCulture);
        }

        private static string OperatingSystemVersion()
        {
            Version version = Environment.OSVersion.Version;
            return version.Major.ToString(CultureInfo.InvariantCulture)
                   + "." + version.Minor.ToString(CultureInfo.InvariantCulture)
                   + "." + version.Build.ToString(CultureInfo.InvariantCulture);
        }

        private static string Trim(string value)
        {
            if (string.IsNullOrEmpty(value))
            {
                return string.Empty;
            }

            return value.Length <= 200 ? value : value.Substring(0, 200) + "…";
        }
    }

    /// <summary>Raised when the launch pipeline cannot continue.</summary>
    public sealed class GameLaunchException : Exception
    {
        public GameLaunchException(string message)
            : base(message)
        {
        }

        public GameLaunchException(string message, Exception inner)
            : base(message, inner)
        {
        }
    }
}
