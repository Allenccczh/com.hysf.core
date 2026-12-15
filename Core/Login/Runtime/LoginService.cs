using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Core.Logging;
using Core.Net;
using Core.Platform;
using Core.Save;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace Core.Login
{
    /// <summary>登录时服务器保存的原始记录，deadline 为 Unix 秒。</summary>
    public readonly struct LoginRecord
    {
        public readonly string key;
        public readonly string customKey;
        public readonly int value;
        public readonly int deadline;

        internal LoginRecord(string key, string customKey, int value, int deadline)
        {
            this.key = key;
            this.customKey = customKey;
            this.value = value;
            this.deadline = deadline;
        }
    }

    /// <summary>身份和登录时的只读存档。不可用的存档字段为 null，空列表表示没有记录。</summary>
    public sealed class LoginResult
    {
        public string accountName { get; }
        public string openID { get; }
        public int playerID { get; }
        public bool? isNew { get; }
        public int? stage { get; }
        public IReadOnlyList<LoginRecord> recordList { get; }

        /// <summary>保存当前账号、平台身份和游戏服玩家编号。</summary>
        internal LoginResult(string accountName, string openID, LoginData data)
        {
            this.accountName = accountName;
            this.openID = openID;
            playerID = data.id;
            isNew = data.isNew;
            stage = data.stage;
            recordList = data.recordList;
        }
    }

    /// <summary>游戏服务器登录请求。</summary>
    [Serializable]
    public sealed class LoginReq
    {
        public string accountName;
        public int platform;
    }

    /// <summary>游戏服务器返回的登录数据。</summary>
    [Serializable]
    public sealed class LoginData
    {
        public int id;
        public bool? isNew { get; private set; }
        public int? stage { get; private set; }
        public IReadOnlyList<LoginRecord> recordList { get; private set; }

        // 服务器用 key 和 custom 作为两层属性名，空字符串也是有效的 custom。
        internal void readSave(string text)
        {
            var root = JObject.Parse(text, new JsonLoadSettings
            {
                DuplicatePropertyNameHandling = DuplicatePropertyNameHandling.Error
            });
            if (!(root["data"] is JObject source)) return;
            if (source["isNew"]?.Type == JTokenType.Boolean) isNew = (bool)source["isNew"];
            if (tryReadInt(source["stage"], out int progress) && progress >= 1) stage = progress;
            JToken list = source["recordList"];
            if (list == null && isNew.HasValue)
            {
                recordList = Array.Empty<LoginRecord>();
                return;
            }
            if (!(list is JObject groups)) return;
            var records = new List<LoginRecord>();
            foreach (var group in groups.Properties())
            {
                if (string.IsNullOrWhiteSpace(group.Name) || !(group.Value is JObject customs) || !customs.HasValues)
                    return;
                foreach (var entry in customs.Properties())
                {
                    if (!(entry.Value is JObject state) ||
                        !tryReadInt(state["value"], out int value) ||
                        !tryReadInt(state["deadline"], out int deadline) || deadline < 0) return;
                    records.Add(new LoginRecord(group.Name, entry.Name, value, deadline));
                }
            }
            recordList = records.AsReadOnly();
        }

        private static bool tryReadInt(JToken token, out int value)
        {
            value = 0;
            return token?.Type == JTokenType.Integer && int.TryParse(token.ToString(), out value);
        }
    }

    /// <summary>游戏服务器登录响应。</summary>
    [Serializable]
    public sealed class LoginAck : BaseAck
    {
        public LoginData data;

        /// <summary>成功响应中的玩家编号必须来自 data.id 整数字段。</summary>
        internal override void validate(string text)
        {
            base.validate(text);
            if (code != 0 || data == null) return;
            HttpJsonRequester.requireInteger(text, "id", data.id, "data");
            try { data.readSave(text); }
            catch (JsonException error)
            {
                CoreLog.Warning(LogCategory.Login, $"[LoginService] 登录存档解析失败，保留本地数据。{error}");
            }
        }
    }

    /// <summary>登录游戏服，并提供可选的完整登录与调试快捷入口。</summary>
    public static partial class LoginService
    {
        /// <summary>当前游戏服确认的登录结果。仅兑换 Portal 身份不会产生游戏服登录。</summary>
        public static LoginResult currentLogin { get; private set; }

        public static bool isLoggedIn => currentLogin != null;

        /// <summary>包括等待配置、取码和重试的后台登录，以及直接发起的登录请求。</summary>
        public static bool isLoggingIn => m_pending > 0 || (m_background != null && !m_background.IsCompleted);

        private static int m_pending;

        /// <summary>先兑换平台账号，再使用完整账号登录游戏服。</summary>
        public static async Task<LoginResult> loginAsync(string portalUrl)
        {
            ShortConnect.ensureInitialized();
            m_pending++;
            try
            {
                var account = await PortalLoginService.loginAsync(portalUrl);
                return await loginServerAsync(account.accountName, account.openID);
            }
            finally { m_pending--; }
        }

        /// <summary>仅允许编辑器、Windows 和普通 Web 使用调试快捷入口。</summary>
        public static async Task<LoginResult> debugLoginAsync(string accountName)
        {
            var type = PlatformManager.instance.Type;
            if (type != PlatformType.Windows && type != PlatformType.Web)
                throw new PlatformNotSupportedException("当前平台不允许调试登录。");
            return await loginServerAsync(accountName);
        }

        /// <summary>只用已有账号登录游戏服，按当前运行平台选择服务端编号。</summary>
        public static Task<LoginResult> loginServerAsync(string accountName, string openID = "") =>
            loginServerAsync(accountName, openID, CancellationToken.None);

        internal static async Task<LoginResult> loginServerAsync(string accountName, string openID,
            CancellationToken cancellation)
        {
            if (string.IsNullOrWhiteSpace(accountName) || accountName.Contains("://"))
                throw new ArgumentException("请输入有效账号，不能使用 URL。", nameof(accountName));
            int platform = PlatformManager.instance.Type switch
            {
                PlatformType.Wechat => 1,
                PlatformType.Douyin => 66,
                PlatformType.Windows or PlatformType.Web => -1,
                _ => throw new PlatformNotSupportedException("未知游戏服渠道。")
            };
            var request = new LoginReq { accountName = accountName, platform = platform };
            CoreLog.Log(LogCategory.Login, $"[LoginService] 请求游戏服登录，platform={platform}。");
            m_pending++;
            try
            {
                LoginAck ack = await ShortConnect.sendRequestAsync<LoginAck>(request, "/sc_login", true, cancellation);
                cancellation.ThrowIfCancellationRequested();
                if (ack.data == null || ack.data.id <= 0) throw new FormatException("游戏服未返回有效的 playerID。");
                currentLogin = new LoginResult(accountName, openID ?? "", ack.data);
                CoreLog.Log(LogCategory.Login, $"[LoginService] 游戏服登录成功，playerID={ack.data.id}。");
                SaveManager.onLogin(currentLogin, cancellation);
                return currentLogin;
            }
            finally { m_pending--; }
        }
    }
}
