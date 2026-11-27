using System;
using Newtonsoft.Json.Linq;

namespace FeverLauncherClient.Auth
{
    public sealed class MpayDevice
    {
        public string DeviceId { get; set; }

        public string DeviceKey { get; set; }

        public string UniqueId { get; set; }
    }

    public enum SmsSendStatus
    {
        Success,
        UpstreamRequired,
        Failed
    }

    public sealed class SmsSendResult
    {
        public SmsSendStatus Status { get; set; }

        public string Message { get; set; }

        public string UpstreamContent { get; set; }

        public string UpstreamNumber { get; set; }

        public static SmsSendResult Success(string message)
        {
            return new SmsSendResult { Status = SmsSendStatus.Success, Message = message };
        }

        public static SmsSendResult Upstream(string content, string number)
        {
            return new SmsSendResult
            {
                Status = SmsSendStatus.UpstreamRequired,
                UpstreamContent = content,
                UpstreamNumber = number,
                Message = "需要上行短信验证。"
            };
        }

        public static SmsSendResult Failed(string message)
        {
            return new SmsSendResult { Status = SmsSendStatus.Failed, Message = message };
        }
    }

    public sealed class SmsVerifyResult
    {
        public bool Success { get; set; }

        public string Ticket { get; set; }

        public string ErrorMessage { get; set; }
    }

    public sealed class MpayLoginResult
    {
        public bool Success { get; set; }

        public string ErrorMessage { get; set; }

        public string UserId { get; set; }

        public string Token { get; set; }

        public string AccountName { get; set; }

        public string Nickname { get; set; }

        public string SauthJson { get; set; }

        public static MpayLoginResult Failed(string message)
        {
            return new MpayLoginResult { Success = false, ErrorMessage = message };
        }
    }

    public sealed class QrLoginSession
    {
        public QrLoginSession(string uuid, int queryIntervalSeconds)
        {
            Uuid = uuid;
            QueryIntervalSeconds = queryIntervalSeconds;
        }

        public string Uuid { get; }

        public int QueryIntervalSeconds { get; }
    }

    public sealed class QrQueryResult
    {
        public QrQueryResult(int status, string code)
        {
            Status = status;
            Code = code;
        }

        /// <summary>0 = waiting for scan, 1 = scanned, 2 = confirmed.</summary>
        public int Status { get; }

        public string Code { get; }
    }

    public sealed class MpayAuthException : Exception
    {
        public MpayAuthException(string message)
            : base(message)
        {
        }

        public MpayAuthException(string message, JObject json)
            : base(message)
        {
            Json = json;
        }

        public JObject Json { get; }
    }
}
