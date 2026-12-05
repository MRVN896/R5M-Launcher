using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Web.Script.Serialization;

namespace R5M.Platform
{
    public static class PlatformErrorCodes
    {
        public const string Ok = "OK";
        public const string ConfigMissing = "CONFIG_MISSING";
        public const string ConfigMalformed = "CONFIG_MALFORMED";
        public const string ConfigUnsupportedVersion = "CONFIG_UNSUPPORTED_VERSION";
        public const string EndpointNotFound = "ENDPOINT_NOT_FOUND";
        public const string EndpointInvalidHostOrPort = "ENDPOINT_INVALID_HOST_OR_PORT";
        public const string QaNonLoopbackRejected = "QA_NON_LOOPBACK_REJECTED";
        public const string ForbiddenUpstreamEndpoint = "FORBIDDEN_UPSTREAM_ENDPOINT";
        public const string EntitlementRequired = "ENTITLEMENT_REQUIRED";
        public const string EulaNotAccepted = "EULA_NOT_ACCEPTED";
        public const string ModPolicyMismatch = "MOD_POLICY_MISMATCH";
        public const string VersionIncompatible = "VERSION_INCOMPATIBLE";
        public const string DnsResolutionFailed = "DNS_RESOLUTION_FAILED";
        public const string ServerUnavailable = "SERVER_UNAVAILABLE";
        public const string ConnectTimeout = "CONNECT_TIMEOUT";
        public const string Cancelled = "CANCELLED";
    }

    public sealed class PlatformException : Exception
    {
        public string Code { get; private set; }
        public string UserMessage { get; private set; }

        public PlatformException(string code, string userMessage, string detail = null)
            : base(string.IsNullOrEmpty(detail) ? userMessage : userMessage + " (" + detail + ")")
        {
            Code = code;
            UserMessage = userMessage;
        }
    }

    public sealed class CompatibilitySpec
    {
        public string ClientBuild;
        public string ClientVersion;
        public string ServerVersion;
        public int ProtocolVersion;
    }

    public sealed class ServerEndpoint
    {
        public string Id;
        public string DisplayName;
        public string Host;
        public int GamePort;
        public int ControlPort;
        public string Region;
        public int TickRate;
        public bool RequiresEntitlement;
        public bool RequiresEula;
        public string ModPolicy;
        public List<string> RequiredMods = new List<string>();
        public string Notes;

        public string GameAddress
        {
            get
            {
                if (Host != null && Host.Contains(":") && !Host.StartsWith("[", StringComparison.Ordinal))
                    return "[" + Host + "]:" + GamePort.ToString(CultureInfo.InvariantCulture);
                return Host + ":" + GamePort.ToString(CultureInfo.InvariantCulture);
            }
        }
    }

    public sealed class UpdateFeedSpec
    {
        public string SourceMode;
        public string ChannelUrl;
        public string PublicKeySha256;
    }

    public sealed class EntitlementPolicySpec
    {
        public bool RequireEaAccountOnline;
        public bool RequireApexOwnershipOnline;
        public bool AllowOfflineLoopbackOnly;
        public bool ForbidOfflineSpoofing;
        public bool EulaRequired;
        public int EulaMinVersion;
    }

    public sealed class ConnectionPolicySpec
    {
        public int ConnectTimeoutMs;
        public int ProbeTimeoutMs;
        public int MaxRetries;
        public int InitialBackoffMs;
        public double BackoffMultiplier;
        public int MaxBackoffMs;
        public bool ForbidUpstreamFallback;
    }

    public sealed class PlatformConfig
    {
        public const int SupportedSchemaVersion = 1;

        public int SchemaVersion;
        public string ProfileMode;
        public string SourcePath;
        public string SourceSha256;
        public string Description;
        public CompatibilitySpec Compatibility;
        public string DefaultServerId;
        public List<ServerEndpoint> Servers = new List<ServerEndpoint>();
        public UpdateFeedSpec UpdateFeed;
        public EntitlementPolicySpec EntitlementPolicy;
        public ConnectionPolicySpec ConnectionPolicy;

        private static readonly Regex ServerIdRegex = new Regex(@"\A[a-z0-9][a-z0-9._-]{1,47}\z", RegexOptions.CultureInvariant);
        private static readonly Regex HostnameRegex = new Regex(@"\A(?=.{1,253}\z)[A-Za-z0-9](?:[A-Za-z0-9-]{0,61}[A-Za-z0-9])?(?:\.[A-Za-z0-9](?:[A-Za-z0-9-]{0,61}[A-Za-z0-9])?)*\z", RegexOptions.CultureInvariant);
        private static readonly Regex Sha256Regex = new Regex(@"\A[0-9a-fA-F]{64}\z", RegexOptions.CultureInvariant);

        private static readonly string[] ForbiddenUpstreamSuffixes = {
            "r5flowstate.org",
            "r5reloaded.com",
            "backtrace.io",
            "stryder.respawn.com",
            "data.ea.com",
            "gosca.ea.com",
            "friends.gs.ea.com",
            "groups.gameservices.ea.com"
        };

        public static bool IsNumericLoopbackHost(string host)
        {
            if (string.IsNullOrWhiteSpace(host)) return false;
            string trimmed = host.Trim();
            if (trimmed.StartsWith("[", StringComparison.Ordinal) && trimmed.EndsWith("]", StringComparison.Ordinal))
                trimmed = trimmed.Substring(1, trimmed.Length - 2);
            IPAddress ip;
            if (!IPAddress.TryParse(trimmed, out ip))
                return false;
            if (ip.AddressFamily == AddressFamily.InterNetwork)
            {
                byte[] b = ip.GetAddressBytes();
                return b.Length == 4 && b[0] == 127;
            }
            return IPAddress.IPv6Loopback.Equals(ip);
        }

        public static bool IsForbiddenUpstreamHost(string host)
        {
            if (string.IsNullOrWhiteSpace(host)) return false;
            string h = host.Trim().TrimEnd('.').ToLowerInvariant();
            foreach (string suffix in ForbiddenUpstreamSuffixes)
            {
                if (h == suffix || h.EndsWith("." + suffix, StringComparison.Ordinal))
                    return true;
            }
            return false;
        }

        public static void ValidateHostAndPort(string host, int port, string profileMode, string contextLabel)
        {
            if (string.IsNullOrWhiteSpace(host))
                throw new PlatformException(PlatformErrorCodes.EndpointInvalidHostOrPort,
                    "服务器地址不能为空。", contextLabel);
            if (port < 1 || port > 65535)
                throw new PlatformException(PlatformErrorCodes.EndpointInvalidHostOrPort,
                    "服务器端口无效，必须位于 1-65535 之间。", contextLabel + " port=" + port);

            string trimmed = host.Trim();
            if (IsForbiddenUpstreamHost(trimmed))
                throw new PlatformException(PlatformErrorCodes.ForbiddenUpstreamEndpoint,
                    "已拒绝配置上游 Flowstate / EA 正式服或崩溃回传地址，R5M 禁止回退到上游服务。",
                    contextLabel + " host=" + trimmed);

            if (string.Equals(profileMode, "qa_loopback", StringComparison.Ordinal))
            {
                // Enforce numeric loopback strictly BEFORE any DNS lookup, process spawn, or socket call.
                if (!IsNumericLoopbackHost(trimmed))
                    throw new PlatformException(PlatformErrorCodes.QaNonLoopbackRejected,
                        "QA 回环配置仅允许数字回环地址（127.0.0.1 / ::1），已在解析 DNS 和建连前拦截。",
                        contextLabel + " host=" + trimmed);
                return;
            }

            IPAddress ip;
            if (IPAddress.TryParse(trimmed.Trim('[', ']'), out ip))
                return;
            if (!HostnameRegex.IsMatch(trimmed))
                throw new PlatformException(PlatformErrorCodes.EndpointInvalidHostOrPort,
                    "服务器域名或 IP 格式无效。", contextLabel + " host=" + trimmed);
        }

        public static PlatformConfig LoadFromFile(string path)
        {
            if (string.IsNullOrWhiteSpace(path) || !File.Exists(path))
                throw new PlatformException(PlatformErrorCodes.ConfigMissing,
                    "未找到 R5M 第一方平台配置文件，已拒绝启动且不会回退到上游服务器。", path ?? "<null>");

            byte[] rawBytes;
            try
            {
                rawBytes = File.ReadAllBytes(path);
            }
            catch (Exception ex)
            {
                throw new PlatformException(PlatformErrorCodes.ConfigMissing,
                    "无法读取 R5M 第一方平台配置文件。", ex.Message);
            }

            string sha256 = ComputeSha256(rawBytes);
            string json = Encoding.UTF8.GetString(rawBytes);
            return Parse(json, Path.GetFullPath(path), sha256);
        }

        public static PlatformConfig Parse(string json, string sourcePath, string sourceSha256)
        {
            Dictionary<string, object> root;
            try
            {
                var serializer = new JavaScriptSerializer { MaxJsonLength = 4 * 1024 * 1024 };
                root = serializer.Deserialize<Dictionary<string, object>>(json);
            }
            catch (Exception ex)
            {
                throw new PlatformException(PlatformErrorCodes.ConfigMalformed,
                    "R5M 平台配置文件 JSON 格式损坏。", ex.Message);
            }

            if (root == null)
                throw new PlatformException(PlatformErrorCodes.ConfigMalformed, "R5M 平台配置文件为空。");

            int schemaVersion = RequireInt(root, "schema_version");
            if (schemaVersion != SupportedSchemaVersion)
                throw new PlatformException(PlatformErrorCodes.ConfigUnsupportedVersion,
                    string.Format(CultureInfo.InvariantCulture,
                        "不支持的配置版本 schema_version={0}（当前仅支持 {1}）。", schemaVersion, SupportedSchemaVersion));

            string profileMode = RequireString(root, "profile_mode");
            if (profileMode != "production" && profileMode != "qa_loopback")
                throw new PlatformException(PlatformErrorCodes.ConfigMalformed,
                    "profile_mode 必须为 production 或 qa_loopback。", profileMode);

            var cfg = new PlatformConfig
            {
                SchemaVersion = schemaVersion,
                ProfileMode = profileMode,
                SourcePath = sourcePath ?? "<memory>",
                SourceSha256 = sourceSha256 ?? ComputeSha256(Encoding.UTF8.GetBytes(json)),
                Description = OptionalString(root, "description", ""),
                DefaultServerId = OptionalString(root, "default_server_id", "")
            };

            var compatObj = RequireObject(root, "compatibility");
            cfg.Compatibility = new CompatibilitySpec
            {
                ClientBuild = RequireString(compatObj, "client_build"),
                ClientVersion = RequireString(compatObj, "client_version"),
                ServerVersion = RequireString(compatObj, "server_version"),
                ProtocolVersion = RequireInt(compatObj, "protocol_version")
            };
            if (cfg.Compatibility.ProtocolVersion < 1)
                throw new PlatformException(PlatformErrorCodes.ConfigMalformed, "compatibility.protocol_version 必须 >= 1。");

            var feedObj = RequireObject(root, "update_feed");
            cfg.UpdateFeed = new UpdateFeedSpec
            {
                SourceMode = RequireString(feedObj, "source_mode"),
                ChannelUrl = RequireString(feedObj, "channel_url"),
                PublicKeySha256 = RequireString(feedObj, "public_key_sha256").ToLowerInvariant()
            };
            if (cfg.UpdateFeed.SourceMode != "local_file" && cfg.UpdateFeed.SourceMode != "https" && cfg.UpdateFeed.SourceMode != "loopback_http")
                throw new PlatformException(PlatformErrorCodes.ConfigMalformed, "update_feed.source_mode 无效。", cfg.UpdateFeed.SourceMode);
            if (!Sha256Regex.IsMatch(cfg.UpdateFeed.PublicKeySha256))
                throw new PlatformException(PlatformErrorCodes.ConfigMalformed, "update_feed.public_key_sha256 必须为 64 位十六进制摘要。");
            ValidateUpdateFeedUrl(cfg.UpdateFeed, profileMode);

            var entObj = RequireObject(root, "entitlement_policy");
            cfg.EntitlementPolicy = new EntitlementPolicySpec
            {
                RequireEaAccountOnline = RequireBool(entObj, "require_ea_account_online"),
                RequireApexOwnershipOnline = RequireBool(entObj, "require_apex_ownership_online"),
                AllowOfflineLoopbackOnly = RequireBool(entObj, "allow_offline_loopback_only"),
                ForbidOfflineSpoofing = RequireBool(entObj, "forbid_offline_spoofing"),
                EulaRequired = RequireBool(entObj, "eula_required"),
                EulaMinVersion = RequireInt(entObj, "eula_min_version")
            };
            if (!cfg.EntitlementPolicy.ForbidOfflineSpoofing)
                throw new PlatformException(PlatformErrorCodes.ConfigMalformed,
                    "entitlement_policy.forbid_offline_spoofing 必须为 true，禁止离线身份冒充线上账号。");

            var connObj = RequireObject(root, "connection_policy");
            cfg.ConnectionPolicy = new ConnectionPolicySpec
            {
                ConnectTimeoutMs = RequireInt(connObj, "connect_timeout_ms"),
                ProbeTimeoutMs = RequireInt(connObj, "probe_timeout_ms"),
                MaxRetries = RequireInt(connObj, "max_retries"),
                InitialBackoffMs = RequireInt(connObj, "initial_backoff_ms"),
                BackoffMultiplier = RequireDouble(connObj, "backoff_multiplier"),
                MaxBackoffMs = RequireInt(connObj, "max_backoff_ms"),
                ForbidUpstreamFallback = RequireBool(connObj, "forbid_upstream_fallback")
            };
            if (!cfg.ConnectionPolicy.ForbidUpstreamFallback)
                throw new PlatformException(PlatformErrorCodes.ConfigMalformed,
                    "connection_policy.forbid_upstream_fallback 必须为 true。");
            if (cfg.ConnectionPolicy.ConnectTimeoutMs < 100 || cfg.ConnectionPolicy.ProbeTimeoutMs < 100 ||
                cfg.ConnectionPolicy.MaxRetries < 0 || cfg.ConnectionPolicy.MaxRetries > 10 ||
                cfg.ConnectionPolicy.InitialBackoffMs < 50 || cfg.ConnectionPolicy.BackoffMultiplier < 1.0)
                throw new PlatformException(PlatformErrorCodes.ConfigMalformed, "connection_policy 超时或退避参数越界。");

            var rawServers = RequireList(root, "servers");
            if (rawServers.Count == 0)
                throw new PlatformException(PlatformErrorCodes.ConfigMalformed, "servers 列表不能为空。");

            var seenIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (object item in rawServers)
            {
                var so = item as Dictionary<string, object>;
                if (so == null)
                    throw new PlatformException(PlatformErrorCodes.ConfigMalformed, "servers 条目必须为 JSON 对象。");

                string id = RequireString(so, "id");
                if (!ServerIdRegex.IsMatch(id))
                    throw new PlatformException(PlatformErrorCodes.ConfigMalformed, "服务器 id 格式非法。", id);
                if (!seenIds.Add(id))
                    throw new PlatformException(PlatformErrorCodes.ConfigMalformed, "存在重复的服务器 id。", id);

                string host = RequireString(so, "host");
                int gamePort = RequireInt(so, "game_port");
                int controlPort = OptionalInt(so, "control_port", 0);
                int tickRate = RequireInt(so, "tick_rate");
                if (tickRate != 20 && tickRate != 60 && tickRate != 120)
                    throw new PlatformException(PlatformErrorCodes.ConfigMalformed, "tick_rate 必须为 20、60 或 120。", id);

                ValidateHostAndPort(host, gamePort, profileMode, "server:" + id);
                if (controlPort != 0)
                    ValidateHostAndPort(host, controlPort, profileMode, "server:" + id + ":control");

                string modPolicy = RequireString(so, "mod_policy");
                if (modPolicy != "strict_reaper" && modPolicy != "verified_list")
                    throw new PlatformException(PlatformErrorCodes.ConfigMalformed, "mod_policy 必须为 strict_reaper 或 verified_list。", id);

                var ep = new ServerEndpoint
                {
                    Id = id,
                    DisplayName = RequireString(so, "display_name"),
                    Host = host.Trim(),
                    GamePort = gamePort,
                    ControlPort = controlPort,
                    Region = RequireString(so, "region"),
                    TickRate = tickRate,
                    RequiresEntitlement = RequireBool(so, "requires_entitlement"),
                    RequiresEula = RequireBool(so, "requires_eula"),
                    ModPolicy = modPolicy,
                    Notes = OptionalString(so, "notes", "")
                };
                if (so.ContainsKey("required_mods") && so["required_mods"] != null)
                {
                    var mods = so["required_mods"] as ArrayList;
                    if (mods == null)
                        throw new PlatformException(PlatformErrorCodes.ConfigMalformed, "required_mods 必须为数组。", id);
                    foreach (object m in mods)
                    {
                        string ms = m as string;
                        if (string.IsNullOrWhiteSpace(ms))
                            throw new PlatformException(PlatformErrorCodes.ConfigMalformed, "required_mods 含空项。", id);
                        ep.RequiredMods.Add(ms.Trim());
                    }
                }
                cfg.Servers.Add(ep);
            }

            if (!string.IsNullOrEmpty(cfg.DefaultServerId) && cfg.FindServer(cfg.DefaultServerId) == null)
                throw new PlatformException(PlatformErrorCodes.EndpointNotFound,
                    "default_server_id 不存在于 servers 列表中。", cfg.DefaultServerId);

            return cfg;
        }

        private static void ValidateUpdateFeedUrl(UpdateFeedSpec feed, string profileMode)
        {
            string url = feed.ChannelUrl.Trim();
            if (feed.SourceMode == "local_file")
                return;

            Uri uri;
            if (!Uri.TryCreate(url, UriKind.Absolute, out uri))
                throw new PlatformException(PlatformErrorCodes.ConfigMalformed, "update_feed.channel_url 不是合法 URL。", url);
            if (IsForbiddenUpstreamHost(uri.Host))
                throw new PlatformException(PlatformErrorCodes.ForbiddenUpstreamEndpoint,
                    "update_feed.channel_url 禁止指向 Flowstate 或 EA 上游域名。", url);
            if (feed.SourceMode == "https" && !string.Equals(uri.Scheme, "https", StringComparison.OrdinalIgnoreCase))
                throw new PlatformException(PlatformErrorCodes.ConfigMalformed, "update_feed.source_mode=https 需要 https:// 协议。", url);
            if (feed.SourceMode == "loopback_http" &&
                (!string.Equals(uri.Scheme, "http", StringComparison.OrdinalIgnoreCase) || !IsNumericLoopbackHost(uri.Host)))
                throw new PlatformException(PlatformErrorCodes.QaNonLoopbackRejected,
                    "loopback_http 更新源仅允许 http://127.0.0.1 或 http://[::1]。", url);
            if (profileMode == "qa_loopback" && !IsNumericLoopbackHost(uri.Host))
                throw new PlatformException(PlatformErrorCodes.QaNonLoopbackRejected,
                    "QA 模式下网络更新源仅允许数字回环地址。", url);
        }

        public ServerEndpoint FindServer(string serverId)
        {
            if (string.IsNullOrWhiteSpace(serverId)) return null;
            foreach (ServerEndpoint s in Servers)
            {
                if (string.Equals(s.Id, serverId.Trim(), StringComparison.OrdinalIgnoreCase))
                    return s;
            }
            return null;
        }

        public ServerEndpoint SelectServer(string requestedServerId)
        {
            string targetId = string.IsNullOrWhiteSpace(requestedServerId) ? DefaultServerId : requestedServerId.Trim();
            if (string.IsNullOrWhiteSpace(targetId))
                throw new PlatformException(PlatformErrorCodes.EndpointNotFound,
                    "未指定目标服务器且配置中没有 default_server_id，已拒绝默认回退。");

            ServerEndpoint ep = FindServer(targetId);
            if (ep == null)
                throw new PlatformException(PlatformErrorCodes.EndpointNotFound,
                    "未在第一方配置中找到指定服务器，不会回退到其他服务器或上游目录。", targetId);
            return ep;
        }

        private static Dictionary<string, object> RequireObject(Dictionary<string, object> obj, string key)
        {
            object val;
            if (!obj.TryGetValue(key, out val) || !(val is Dictionary<string, object>))
                throw new PlatformException(PlatformErrorCodes.ConfigMalformed, "缺少必需对象字段：" + key);
            return (Dictionary<string, object>)val;
        }

        private static ArrayList RequireList(Dictionary<string, object> obj, string key)
        {
            object val;
            if (!obj.TryGetValue(key, out val) || !(val is ArrayList))
                throw new PlatformException(PlatformErrorCodes.ConfigMalformed, "缺少必需数组字段：" + key);
            return (ArrayList)val;
        }

        private static string RequireString(Dictionary<string, object> obj, string key)
        {
            object val;
            if (!obj.TryGetValue(key, out val) || !(val is string) || string.IsNullOrWhiteSpace((string)val))
                throw new PlatformException(PlatformErrorCodes.ConfigMalformed, "缺少或空字符串字段：" + key);
            return (string)val;
        }

        private static string OptionalString(Dictionary<string, object> obj, string key, string def)
        {
            object val;
            if (!obj.TryGetValue(key, out val) || val == null) return def;
            string s = val as string;
            if (s == null) throw new PlatformException(PlatformErrorCodes.ConfigMalformed, "字段类型错误（应为字符串）：" + key);
            return s;
        }

        private static int RequireInt(Dictionary<string, object> obj, string key)
        {
            object val;
            if (!obj.TryGetValue(key, out val) || val == null)
                throw new PlatformException(PlatformErrorCodes.ConfigMalformed, "缺少整数字段：" + key);
            if (val is int) return (int)val;
            if (val is long) return checked((int)(long)val);
            throw new PlatformException(PlatformErrorCodes.ConfigMalformed, "字段类型错误（应为整数）：" + key);
        }

        private static int OptionalInt(Dictionary<string, object> obj, string key, int def)
        {
            object val;
            if (!obj.TryGetValue(key, out val) || val == null) return def;
            if (val is int) return (int)val;
            if (val is long) return checked((int)(long)val);
            throw new PlatformException(PlatformErrorCodes.ConfigMalformed, "字段类型错误（应为整数）：" + key);
        }

        private static double RequireDouble(Dictionary<string, object> obj, string key)
        {
            object val;
            if (!obj.TryGetValue(key, out val) || val == null)
                throw new PlatformException(PlatformErrorCodes.ConfigMalformed, "缺少数值字段：" + key);
            if (val is double) return (double)val;
            if (val is decimal) return (double)(decimal)val;
            if (val is int) return (int)val;
            if (val is long) return (long)val;
            throw new PlatformException(PlatformErrorCodes.ConfigMalformed, "字段类型错误（应为数值）：" + key);
        }

        private static bool RequireBool(Dictionary<string, object> obj, string key)
        {
            object val;
            if (!obj.TryGetValue(key, out val) || !(val is bool))
                throw new PlatformException(PlatformErrorCodes.ConfigMalformed, "缺少布尔字段：" + key);
            return (bool)val;
        }

        private static string ComputeSha256(byte[] data)
        {
            using (var sha = SHA256.Create())
            {
                byte[] hash = sha.ComputeHash(data);
                var sb = new StringBuilder(hash.Length * 2);
                foreach (byte b in hash) sb.Append(b.ToString("x2", CultureInfo.InvariantCulture));
                return sb.ToString();
            }
        }
    }
}
