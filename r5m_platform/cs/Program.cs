using System;
using System.Collections.Generic;
using System.Globalization;
using System.Reflection;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;

[assembly: AssemblyTitle("R5M Platform CLI")]
[assembly: AssemblyProduct("R5M")]
[assembly: AssemblyDescription("R5M first-party endpoint configuration and connection verifier")]
[assembly: AssemblyVersion("1.0.0.0")]

namespace R5M.Platform
{
    internal static class Program
    {
        private static int Main(string[] args)
        {
            Console.OutputEncoding = new UTF8Encoding(false);
            var serializer = new JavaScriptSerializer { MaxJsonLength = 4 * 1024 * 1024 };

            if (args.Length == 0 || args[0] == "--help" || args[0] == "-h")
            {
                Console.WriteLine(
                    "R5M Platform CLI v1\n" +
                    "  --validate-config <config.json>\n" +
                    "  --list-servers <config.json>\n" +
                    "  --select-plan <config.json> --server <id> [--eula-accepted 0|1] [--eula-version N] [--offline 0|1] [--entitled 0|1] [--client-version V] [--client-build B] [--installed-mods a,b]\n" +
                    "  --probe <config.json> --server <id> [same identity flags]\n" +
                    "  --switch-probe <config.json> --first <id1> --second <id2> [--cancel-first-after-ms N] [same identity flags]");
                return 0;
            }

            try
            {
                string cmd = args[0];
                if (cmd == "--validate-config" && args.Length == 2)
                {
                    PlatformConfig cfg = PlatformConfig.LoadFromFile(args[1]);
                    Console.WriteLine(serializer.Serialize(new
                    {
                        ok = true,
                        code = PlatformErrorCodes.Ok,
                        schema_version = cfg.SchemaVersion,
                        profile_mode = cfg.ProfileMode,
                        source_path = cfg.SourcePath,
                        source_sha256 = cfg.SourceSha256,
                        default_server_id = cfg.DefaultServerId,
                        server_count = cfg.Servers.Count,
                        forbid_upstream_fallback = cfg.ConnectionPolicy.ForbidUpstreamFallback
                    }));
                    return 0;
                }

                if (cmd == "--list-servers" && args.Length == 2)
                {
                    PlatformConfig cfg = PlatformConfig.LoadFromFile(args[1]);
                    var items = new List<object>();
                    foreach (ServerEndpoint s in cfg.Servers)
                    {
                        items.Add(new
                        {
                            id = s.Id,
                            display_name = s.DisplayName,
                            host = s.Host,
                            game_port = s.GamePort,
                            control_port = s.ControlPort,
                            region = s.Region,
                            tick_rate = s.TickRate,
                            requires_entitlement = s.RequiresEntitlement,
                            requires_eula = s.RequiresEula,
                            mod_policy = s.ModPolicy,
                            required_mods = s.RequiredMods
                        });
                    }
                    Console.WriteLine(serializer.Serialize(new
                    {
                        ok = true,
                        code = PlatformErrorCodes.Ok,
                        schema_version = cfg.SchemaVersion,
                        profile_mode = cfg.ProfileMode,
                        default_server_id = cfg.DefaultServerId,
                        servers = items
                    }));
                    return 0;
                }

                if ((cmd == "--select-plan" || cmd == "--probe") && args.Length >= 2)
                {
                    PlatformConfig cfg = PlatformConfig.LoadFromFile(args[1]);
                    Dictionary<string, string> opts = ParseOptions(args, 2);
                    string serverId = opts.ContainsKey("--server") ? opts["--server"] : "";
                    ClientIdentityContext idCtx = BuildIdentity(opts, cfg);
                    var client = new R5mConnectionClient(cfg);
                    ConnectionReceipt receipt = cmd == "--select-plan"
                        ? client.BuildValidatedPlan(serverId, idCtx)
                        : client.ConnectOrProbe(serverId, idCtx, CancellationToken.None);
                    Console.WriteLine(serializer.Serialize(receipt));
                    return receipt.Success ? 0 : 2;
                }

                if (cmd == "--switch-probe" && args.Length >= 2)
                {
                    PlatformConfig cfg = PlatformConfig.LoadFromFile(args[1]);
                    Dictionary<string, string> opts = ParseOptions(args, 2);
                    string firstId = opts.ContainsKey("--first") ? opts["--first"] : "";
                    string secondId = opts.ContainsKey("--second") ? opts["--second"] : "";
                    int switchDelayMs = opts.ContainsKey("--cancel-first-after-ms")
                        ? int.Parse(opts["--cancel-first-after-ms"], CultureInfo.InvariantCulture)
                        : 0;
                    ClientIdentityContext idCtx = BuildIdentity(opts, cfg);
                    var client = new R5mConnectionClient(cfg);

                    if (switchDelayMs > 0)
                    {
                        // Start first attempt in background, then switch to second mid-flight to prove cancellation!
                        Task<ConnectionReceipt> firstTask = Task.Run(() => client.ConnectOrProbe(firstId, idCtx, CancellationToken.None));
                        Thread.Sleep(switchDelayMs);
                        ConnectionReceipt secondReceipt = client.ConnectOrProbe(secondId, idCtx, CancellationToken.None);
                        ConnectionReceipt firstReceipt = firstTask.GetAwaiter().GetResult();
                        Console.WriteLine(serializer.Serialize(new
                        {
                            ok = secondReceipt.Success,
                            mode = "midflight_switch",
                            first = firstReceipt,
                            second = secondReceipt
                        }));
                        return secondReceipt.Success ? 0 : 2;
                    }
                    else
                    {
                        ConnectionReceipt firstReceipt = client.ConnectOrProbe(firstId, idCtx, CancellationToken.None);
                        ConnectionReceipt secondReceipt = client.ConnectOrProbe(secondId, idCtx, CancellationToken.None);
                        Console.WriteLine(serializer.Serialize(new
                        {
                            ok = firstReceipt.Success && secondReceipt.Success,
                            mode = "sequential_switch",
                            first = firstReceipt,
                            second = secondReceipt
                        }));
                        return (firstReceipt.Success && secondReceipt.Success) ? 0 : 2;
                    }
                }

                Console.Error.WriteLine(serializer.Serialize(new
                {
                    ok = false,
                    code = "BAD_ARGS",
                    message = "未知命令或参数数量错误。"
                }));
                return 64;
            }
            catch (PlatformException pex)
            {
                Console.WriteLine(serializer.Serialize(new
                {
                    ok = false,
                    code = pex.Code,
                    user_message = pex.UserMessage,
                    detail = pex.Message,
                    fallback_used = false
                }));
                return 2;
            }
            catch (Exception ex)
            {
                Console.Error.WriteLine(serializer.Serialize(new
                {
                    ok = false,
                    code = "UNEXPECTED_ERROR",
                    message = ex.Message
                }));
                return 1;
            }
        }

        private static Dictionary<string, string> ParseOptions(string[] args, int startIdx)
        {
            var dict = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            for (int i = startIdx; i < args.Length; i++)
            {
                string key = args[i];
                if (!key.StartsWith("--", StringComparison.Ordinal))
                    throw new ArgumentException("Unexpected argument: " + key);
                if (i + 1 >= args.Length)
                    throw new ArgumentException("Missing value for " + key);
                dict[key] = args[++i];
            }
            return dict;
        }

        private static ClientIdentityContext BuildIdentity(Dictionary<string, string> opts, PlatformConfig cfg)
        {
            var ctx = new ClientIdentityContext
            {
                ClientBuild = opts.ContainsKey("--client-build") ? opts["--client-build"] : cfg.Compatibility.ClientBuild,
                ClientVersion = opts.ContainsKey("--client-version") ? opts["--client-version"] : cfg.Compatibility.ClientVersion,
                ProtocolVersion = opts.ContainsKey("--protocol-version")
                    ? int.Parse(opts["--protocol-version"], CultureInfo.InvariantCulture)
                    : cfg.Compatibility.ProtocolVersion,
                EulaAccepted = !opts.ContainsKey("--eula-accepted") || opts["--eula-accepted"] == "1",
                EulaAcceptedVersion = opts.ContainsKey("--eula-version")
                    ? int.Parse(opts["--eula-version"], CultureInfo.InvariantCulture)
                    : cfg.EntitlementPolicy.EulaMinVersion,
                IsOfflineLaunch = !opts.ContainsKey("--offline") || opts["--offline"] == "1",
                HasVerifiedEaEntitlement = opts.ContainsKey("--entitled") && opts["--entitled"] == "1"
            };
            if (opts.ContainsKey("--installed-mods"))
            {
                ctx.InstalledMods = new List<string>();
                foreach (string part in opts["--installed-mods"].Split(new[] { ',' }, StringSplitOptions.RemoveEmptyEntries))
                    ctx.InstalledMods.Add(part.Trim());
            }
            return ctx;
        }
    }
}
