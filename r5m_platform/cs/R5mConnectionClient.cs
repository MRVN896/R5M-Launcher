using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using System.Web.Script.Serialization;

namespace R5M.Platform
{
    public sealed class ClientIdentityContext
    {
        public string ClientBuild = "R5pc_r5-301_J28_CL11570498_FSv30_1_2026_09_16_17_18";
        public string ClientVersion = "v3.0.1.28";
        public int ProtocolVersion = 1;
        public bool EulaAccepted = true;
        public int EulaAcceptedVersion = 5;
        public bool IsOfflineLaunch = true;
        public bool HasVerifiedEaEntitlement = false;
        public List<string> InstalledMods = new List<string> { "r5m.platform" };
    }

    public sealed class AttemptRecord
    {
        public int Attempt;
        public string EndpointId;
        public string TargetHost;
        public int TargetPort;
        public string Stage;
        public string Code;
        public string Message;
        public long ElapsedMs;
        public int BackoffAfterMs;
        public string TimestampUtc;
    }

    public sealed class ConnectionReceipt
    {
        public bool Success;
        public string Code;
        public string UserMessage;
        public string ConfigPath;
        public int ConfigSchemaVersion;
        public string ConfigSha256;
        public string ProfileMode;
        public string SelectedEndpointId;
        public string SelectedDisplayName;
        public string SelectedHost;
        public int SelectedGamePort;
        public int SelectedControlPort;
        public string ResolvedIp;
        public bool FallbackUsed;
        public bool CancelledBySwitch;
        public string ServerVersionReported;
        public int ServerProtocolReported;
        public string ServerEndpointIdReported;
        public string LaunchConnectTarget;
        public List<string> GameArgs = new List<string>();
        public List<AttemptRecord> Attempts = new List<AttemptRecord>();
    }

    public sealed class R5mConnectionClient
    {
        private readonly PlatformConfig _config;
        private readonly object _gate = new object();
        private CancellationTokenSource _activeCts;
        private string _activeServerId;

        public R5mConnectionClient(PlatformConfig config)
        {
            if (config == null) throw new ArgumentNullException("config");
            _config = config;
        }

        public string ActiveServerId
        {
            get { lock (_gate) { return _activeServerId; } }
        }

        public void CancelActive()
        {
            lock (_gate)
            {
                if (_activeCts != null && !_activeCts.IsCancellationRequested)
                    _activeCts.Cancel();
            }
        }

        public ConnectionReceipt BuildValidatedPlan(string serverId, ClientIdentityContext identity)
        {
            if (identity == null) identity = new ClientIdentityContext();
            ServerEndpoint ep = _config.SelectServer(serverId);

            // Re-validate endpoint against profile mode before any DNS / socket / process action.
            PlatformConfig.ValidateHostAndPort(ep.Host, ep.GamePort, _config.ProfileMode, "select:" + ep.Id);

            CheckClientCompatibilityAndPolicies(ep, identity);

            var receipt = BaseReceipt(ep);
            receipt.Success = true;
            receipt.Code = PlatformErrorCodes.Ok;
            receipt.UserMessage = "第一方连接计划校验通过：" + ep.DisplayName + " (" + ep.GameAddress + ")";
            receipt.LaunchConnectTarget = ep.GameAddress;
            receipt.GameArgs = BuildGameLaunchArgs(ep, identity);
            return receipt;
        }

        public ConnectionReceipt ConnectOrProbe(string serverId, ClientIdentityContext identity, CancellationToken externalToken)
        {
            if (identity == null) identity = new ClientIdentityContext();
            ServerEndpoint ep = _config.SelectServer(serverId);

            CancellationTokenSource linkedCts;
            lock (_gate)
            {
                // Switching targets cancels any in-flight attempt to the prior endpoint immediately.
                if (_activeCts != null && !_activeCts.IsCancellationRequested)
                    _activeCts.Cancel();
                _activeCts = CancellationTokenSource.CreateLinkedTokenSource(externalToken);
                _activeServerId = ep.Id;
                linkedCts = _activeCts;
            }

            var receipt = BaseReceipt(ep);
            try
            {
                // Pre-DNS validation & policy gates.
                PlatformConfig.ValidateHostAndPort(ep.Host, ep.GamePort, _config.ProfileMode, "probe:" + ep.Id);
                CheckClientCompatibilityAndPolicies(ep, identity);

                IPAddress targetIp = ResolveHostSafe(ep.Host);
                receipt.ResolvedIp = targetIp.ToString();

                int targetPort = ep.ControlPort > 0 ? ep.ControlPort : ep.GamePort;
                int maxAttempts = 1 + _config.ConnectionPolicy.MaxRetries;
                double delayMs = _config.ConnectionPolicy.InitialBackoffMs;

                for (int attempt = 1; attempt <= maxAttempts; attempt++)
                {
                    if (linkedCts.IsCancellationRequested)
                    {
                        receipt.Success = false;
                        receipt.Code = PlatformErrorCodes.Cancelled;
                        receipt.UserMessage = "连接已取消，未回退到任何其他服务器。";
                        receipt.CancelledBySwitch = !externalToken.IsCancellationRequested;
                        return receipt;
                    }

                    var sw = Stopwatch.StartNew();
                    AttemptRecord rec = new AttemptRecord
                    {
                        Attempt = attempt,
                        EndpointId = ep.Id,
                        TargetHost = ep.Host,
                        TargetPort = targetPort,
                        Stage = "handshake",
                        TimestampUtc = DateTime.UtcNow.ToString("o", CultureInfo.InvariantCulture)
                    };

                    try
                    {
                        Dictionary<string, object> reply = ExecuteTcpHandshake(targetIp, targetPort, ep, identity, linkedCts.Token);
                        sw.Stop();
                        rec.ElapsedMs = sw.ElapsedMilliseconds;

                        ValidateHandshakeReply(ep, identity, reply, receipt);
                        rec.Code = PlatformErrorCodes.Ok;
                        rec.Message = "handshake_ok";
                        receipt.Attempts.Add(rec);

                        receipt.Success = true;
                        receipt.Code = PlatformErrorCodes.Ok;
                        receipt.UserMessage = "已验证第一方服务器 " + ep.DisplayName + " (" + ep.GameAddress + ")。";
                        receipt.LaunchConnectTarget = ep.GameAddress;
                        receipt.GameArgs = BuildGameLaunchArgs(ep, identity);
                        return receipt;
                    }
                    catch (PlatformException pex)
                    {
                        sw.Stop();
                        rec.ElapsedMs = sw.ElapsedMilliseconds;
                        rec.Code = pex.Code;
                        rec.Message = pex.Message;

                        if (pex.Code == PlatformErrorCodes.Cancelled)
                        {
                            rec.BackoffAfterMs = 0;
                            receipt.Attempts.Add(rec);
                            receipt.Success = false;
                            receipt.Code = PlatformErrorCodes.Cancelled;
                            receipt.UserMessage = "握手期间已取消连接，未回退到任何上游服务器。";
                            receipt.CancelledBySwitch = !externalToken.IsCancellationRequested;
                            return receipt;
                        }

                        bool isTransient = pex.Code == PlatformErrorCodes.ServerUnavailable ||
                                           pex.Code == PlatformErrorCodes.ConnectTimeout;

                        if (!isTransient || attempt >= maxAttempts)
                        {
                            rec.BackoffAfterMs = 0;
                            receipt.Attempts.Add(rec);
                            receipt.Success = false;
                            receipt.Code = pex.Code;
                            receipt.UserMessage = pex.UserMessage;
                            return receipt;
                        }

                        int sleepMs = Math.Min(_config.ConnectionPolicy.MaxBackoffMs, (int)Math.Round(delayMs));
                        rec.BackoffAfterMs = sleepMs;
                        receipt.Attempts.Add(rec);

                        if (linkedCts.Token.WaitHandle.WaitOne(sleepMs))
                        {
                            receipt.Success = false;
                            receipt.Code = PlatformErrorCodes.Cancelled;
                            receipt.UserMessage = "退避等待期间已取消连接，未回退到任何上游服务器。";
                            receipt.CancelledBySwitch = !externalToken.IsCancellationRequested;
                            return receipt;
                        }
                        delayMs = Math.Min(_config.ConnectionPolicy.MaxBackoffMs, delayMs * _config.ConnectionPolicy.BackoffMultiplier);
                    }
                }

                receipt.Success = false;
                receipt.Code = PlatformErrorCodes.ServerUnavailable;
                receipt.UserMessage = "目标服务器暂不可用，重试耗尽后已停止且不回退上游。";
                return receipt;
            }
            catch (PlatformException pex)
            {
                receipt.Success = false;
                receipt.Code = pex.Code;
                receipt.UserMessage = pex.UserMessage;
                return receipt;
            }
        }

        public ConnectionReceipt ReconnectActive(ClientIdentityContext identity, CancellationToken externalToken)
        {
            string active = ActiveServerId;
            if (string.IsNullOrWhiteSpace(active))
                throw new PlatformException(PlatformErrorCodes.EndpointNotFound,
                    "当前没有已选中的第一方目标，无法执行显式重连。");
            return ConnectOrProbe(active, identity, externalToken);
        }

        private void CheckClientCompatibilityAndPolicies(ServerEndpoint ep, ClientIdentityContext identity)
        {
            if (!string.Equals(identity.ClientBuild, _config.Compatibility.ClientBuild, StringComparison.Ordinal))
                throw new PlatformException(PlatformErrorCodes.VersionIncompatible,
                    "客户端构建号与第一方配置不兼容。",
                    "client=" + identity.ClientBuild + " expected=" + _config.Compatibility.ClientBuild);

            if (!string.Equals(identity.ClientVersion, _config.Compatibility.ClientVersion, StringComparison.Ordinal))
                throw new PlatformException(PlatformErrorCodes.VersionIncompatible,
                    "客户端版本与第一方配置不兼容。",
                    "client=" + identity.ClientVersion + " expected=" + _config.Compatibility.ClientVersion);

            if (identity.ProtocolVersion != _config.Compatibility.ProtocolVersion)
                throw new PlatformException(PlatformErrorCodes.VersionIncompatible,
                    "协议版本不兼容。",
                    "client=" + identity.ProtocolVersion + " expected=" + _config.Compatibility.ProtocolVersion);

            if ((_config.EntitlementPolicy.EulaRequired || ep.RequiresEula) &&
                (!identity.EulaAccepted || identity.EulaAcceptedVersion < _config.EntitlementPolicy.EulaMinVersion))
            {
                throw new PlatformException(PlatformErrorCodes.EulaNotAccepted,
                    "尚未同意当前版本的 R5M 用户须知（EULA），已拒绝进入受保护入口。",
                    "accepted=" + identity.EulaAccepted + " ver=" + identity.EulaAcceptedVersion + " min=" + _config.EntitlementPolicy.EulaMinVersion);
            }

            bool isLoopback = PlatformConfig.IsNumericLoopbackHost(ep.Host);
            if (identity.IsOfflineLaunch)
            {
                if (!isLoopback)
                    throw new PlatformException(PlatformErrorCodes.EntitlementRequired,
                        "离线模式仅允许连接本机回环服务器，禁止以离线身份访问线上入口。", ep.Host);
                if (ep.RequiresEntitlement)
                    throw new PlatformException(PlatformErrorCodes.EntitlementRequired,
                        "目标服务器要求正版 Apex Legends 与在线 EA 账户资格，禁止使用离线身份冒充。", ep.Id);
            }
            else if (ep.RequiresEntitlement && !identity.HasVerifiedEaEntitlement)
            {
                throw new PlatformException(PlatformErrorCodes.EntitlementRequired,
                    "缺少有效的 EA 账户与正版 Apex Legends 资格校验，已拒绝接入受保护线上服务器。", ep.Id);
            }

            if (ep.RequiredMods != null && ep.RequiredMods.Count > 0)
            {
                var installed = new HashSet<string>(identity.InstalledMods ?? new List<string>(), StringComparer.OrdinalIgnoreCase);
                foreach (string req in ep.RequiredMods)
                {
                    if (!installed.Contains(req))
                        throw new PlatformException(PlatformErrorCodes.ModPolicyMismatch,
                            "缺少目标服务器要求的必需 Reaper 模组：" + req, ep.Id);
                }
            }
        }

        private IPAddress ResolveHostSafe(string host)
        {
            if (_config.ProfileMode == "qa_loopback")
            {
                // Never call DNS in QA loopback mode.
                if (!PlatformConfig.IsNumericLoopbackHost(host))
                    throw new PlatformException(PlatformErrorCodes.QaNonLoopbackRejected,
                        "QA 模式禁止解析非数字回环主机。", host);
                return IPAddress.Parse(host.Trim('[', ']'));
            }

            IPAddress parsed;
            if (IPAddress.TryParse(host.Trim('[', ']'), out parsed))
                return parsed;

            try
            {
                IPAddress[] addrs = Dns.GetHostAddresses(host);
                if (addrs == null || addrs.Length == 0)
                    throw new PlatformException(PlatformErrorCodes.DnsResolutionFailed, "无法解析服务器域名：" + host);
                return addrs[0];
            }
            catch (PlatformException) { throw; }
            catch (Exception ex)
            {
                throw new PlatformException(PlatformErrorCodes.DnsResolutionFailed,
                    "解析第一方服务器域名失败，不会回退到默认或上游服务器。", ex.Message);
            }
        }

        private Dictionary<string, object> ExecuteTcpHandshake(
            IPAddress targetIp,
            int targetPort,
            ServerEndpoint ep,
            ClientIdentityContext identity,
            CancellationToken token)
        {
            int timeoutMs = _config.ConnectionPolicy.ProbeTimeoutMs;
            using (var tcp = new TcpClient(targetIp.AddressFamily))
            {
                tcp.ReceiveTimeout = timeoutMs;
                tcp.SendTimeout = timeoutMs;
                IAsyncResult ar = tcp.BeginConnect(targetIp, targetPort, null, null);
                int signaled = WaitHandle.WaitAny(new[] { ar.AsyncWaitHandle, token.WaitHandle }, timeoutMs);
                if (signaled == 1)
                {
                    try { tcp.Close(); } catch { }
                    throw new PlatformException(PlatformErrorCodes.Cancelled, "连接请求已取消。");
                }
                if (signaled == WaitHandle.WaitTimeout)
                {
                    try { tcp.Close(); } catch { }
                    throw new PlatformException(PlatformErrorCodes.ConnectTimeout,
                        "连接第一方服务器超时，请确认服务器已就绪后重试。", ep.Id + " " + targetIp + ":" + targetPort);
                }
                try
                {
                    tcp.EndConnect(ar);
                }
                catch (SocketException sex)
                {
                    throw new PlatformException(PlatformErrorCodes.ServerUnavailable,
                        "第一方服务器当前不可用或未监听。", sex.SocketErrorCode.ToString());
                }

                var reqPayload = new Dictionary<string, object>
                {
                    { "type", "r5m_handshake_v1" },
                    { "endpoint_id", ep.Id },
                    { "client_build", identity.ClientBuild },
                    { "client_version", identity.ClientVersion },
                    { "protocol_version", identity.ProtocolVersion },
                    { "offline", identity.IsOfflineLaunch },
                    { "eula_version", identity.EulaAcceptedVersion },
                    { "installed_mods", identity.InstalledMods ?? new List<string>() }
                };
                var serializer = new JavaScriptSerializer();
                byte[] wire = Encoding.UTF8.GetBytes(serializer.Serialize(reqPayload) + "\n");

                using (token.Register(() => { try { tcp.Close(); } catch { } }))
                using (NetworkStream ns = tcp.GetStream())
                {
                    ns.WriteTimeout = timeoutMs;
                    ns.ReadTimeout = timeoutMs;
                    try
                    {
                        ns.Write(wire, 0, wire.Length);
                        ns.Flush();
                    }
                    catch (Exception wex)
                    {
                        if (token.IsCancellationRequested)
                            throw new PlatformException(PlatformErrorCodes.Cancelled, "连接请求已取消。");
                        throw new PlatformException(PlatformErrorCodes.ServerUnavailable,
                            "向第一方服务器发送握手请求失败。", wex.Message);
                    }

                    var buf = new byte[4096];
                    var ms = new MemoryStream();
                    while (true)
                    {
                        if (token.IsCancellationRequested)
                            throw new PlatformException(PlatformErrorCodes.Cancelled, "连接请求已取消。");
                        int n;
                        try
                        {
                            n = ns.Read(buf, 0, buf.Length);
                        }
                        catch (Exception ioex)
                        {
                            if (token.IsCancellationRequested)
                                throw new PlatformException(PlatformErrorCodes.Cancelled, "连接请求已取消。");
                            throw new PlatformException(PlatformErrorCodes.ConnectTimeout,
                                "等待第一方服务器握手响应超时。", ioex.Message);
                        }
                        if (n <= 0) break;
                        ms.Write(buf, 0, n);
                        if (Array.IndexOf(buf, (byte)'\n', 0, n) >= 0 || ms.Length > 65536)
                            break;
                    }

                    string line = Encoding.UTF8.GetString(ms.ToArray()).Trim();
                    if (string.IsNullOrEmpty(line))
                        throw new PlatformException(PlatformErrorCodes.ServerUnavailable,
                            "第一方服务器关闭连接且未返回握手信息。");
                    try
                    {
                        var resp = serializer.Deserialize<Dictionary<string, object>>(line);
                        if (resp == null)
                            throw new PlatformException(PlatformErrorCodes.ServerUnavailable, "第一方服务器返回空握手响应。");
                        return resp;
                    }
                    catch (PlatformException) { throw; }
                    catch (Exception ex)
                    {
                        throw new PlatformException(PlatformErrorCodes.ServerUnavailable,
                            "第一方服务器握手响应格式无法解析。", ex.Message);
                    }
                }
            }
        }

        private void ValidateHandshakeReply(
            ServerEndpoint ep,
            ClientIdentityContext identity,
            Dictionary<string, object> reply,
            ConnectionReceipt receipt)
        {
            string reportedId = reply.ContainsKey("endpoint_id") ? Convert.ToString(reply["endpoint_id"], CultureInfo.InvariantCulture) : "";
            string reportedVer = reply.ContainsKey("server_version") ? Convert.ToString(reply["server_version"], CultureInfo.InvariantCulture) : "";
            int reportedProto = reply.ContainsKey("protocol_version") ? Convert.ToInt32(reply["protocol_version"], CultureInfo.InvariantCulture) : 0;
            bool ok = reply.ContainsKey("ok") && Convert.ToBoolean(reply["ok"], CultureInfo.InvariantCulture);
            string errCode = reply.ContainsKey("error_code") ? Convert.ToString(reply["error_code"], CultureInfo.InvariantCulture) : "";
            string errMsg = reply.ContainsKey("message") ? Convert.ToString(reply["message"], CultureInfo.InvariantCulture) : "";

            receipt.ServerEndpointIdReported = reportedId;
            receipt.ServerVersionReported = reportedVer;
            receipt.ServerProtocolReported = reportedProto;

            if (!ok)
            {
                string code = string.IsNullOrEmpty(errCode) ? PlatformErrorCodes.ServerUnavailable : errCode;
                string msg = string.IsNullOrEmpty(errMsg) ? "第一方服务器拒绝了连接请求。" : errMsg;
                throw new PlatformException(code, msg, "endpoint=" + ep.Id);
            }

            if (!string.Equals(reportedId, ep.Id, StringComparison.OrdinalIgnoreCase))
                throw new PlatformException(PlatformErrorCodes.VersionIncompatible,
                    "服务器返回的端点标识与所选第一方目标不一致，已拒绝接入。",
                    "expected=" + ep.Id + " actual=" + reportedId);

            if (!string.Equals(reportedVer, _config.Compatibility.ServerVersion, StringComparison.Ordinal))
                throw new PlatformException(PlatformErrorCodes.VersionIncompatible,
                    "第一方服务器版本与本客户端不兼容。",
                    "expected=" + _config.Compatibility.ServerVersion + " actual=" + reportedVer);

            if (reportedProto != _config.Compatibility.ProtocolVersion)
                throw new PlatformException(PlatformErrorCodes.VersionIncompatible,
                    "第一方服务器协议版本不兼容。",
                    "expected=" + _config.Compatibility.ProtocolVersion + " actual=" + reportedProto);
        }

        private List<string> BuildGameLaunchArgs(ServerEndpoint ep, ClientIdentityContext identity)
        {
            var args = new List<string>
            {
                "-nodiscord",
                "-nopresence",
                "-novid",
                "+discord_enable", "0",
                "+backtrace_enabled", "0",
                "+spire_matchmaking_enabled", "0",
                "+spire_matchmaking_hostname", "127.0.0.1:0",
                "+spire_host_visibility", "0"
            };
            if (_config.ProfileMode == "qa_loopback" || identity.IsOfflineLaunch)
            {
                // Keep -offline (arms client_s30 S30OriginOffline_Apply + loopback-only NET-GUARD)
                // without -noorigin so r5apex_dx12 still invokes MapOriginLocale (+0x5C6050) for
                // Neon R2 Chinese default locale and -language overrides.
                args.Add("-offline");
                args.Add("+cl_onlineAuthEnable");
                args.Add("0");
            }
            args.Add("+connect");
            args.Add(ep.GameAddress);
            return args;
        }

        /// <summary>
        /// Strips ambient proxy variables ONLY on the spawned child process environment block
        /// (never mutating host OS settings) so local proxy listeners on 127.0.0.1 cannot
        /// unintentionally tunnel blocked outbound requests past loopback-only guards.
        /// </summary>
        public static void ApplyIsolatedChildEnvironment(ProcessStartInfo psi)
        {
            if (psi == null) throw new ArgumentNullException("psi");
            psi.UseShellExecute = false;
            string[] proxyVars =
            {
                "HTTP_PROXY", "HTTPS_PROXY", "ALL_PROXY", "FTP_PROXY",
                "http_proxy", "https_proxy", "all_proxy", "ftp_proxy"
            };
            foreach (string name in proxyVars)
            {
                if (psi.EnvironmentVariables.ContainsKey(name))
                    psi.EnvironmentVariables.Remove(name);
            }
            psi.EnvironmentVariables["NO_PROXY"] = "*";
            psi.EnvironmentVariables["no_proxy"] = "*";
        }

        private ConnectionReceipt BaseReceipt(ServerEndpoint ep)
        {
            return new ConnectionReceipt
            {
                ConfigPath = _config.SourcePath,
                ConfigSchemaVersion = _config.SchemaVersion,
                ConfigSha256 = _config.SourceSha256,
                ProfileMode = _config.ProfileMode,
                SelectedEndpointId = ep != null ? ep.Id : "",
                SelectedDisplayName = ep != null ? ep.DisplayName : "",
                SelectedHost = ep != null ? ep.Host : "",
                SelectedGamePort = ep != null ? ep.GamePort : 0,
                SelectedControlPort = ep != null ? ep.ControlPort : 0,
                FallbackUsed = false
            };
        }
    }
}
