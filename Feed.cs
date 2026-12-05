using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Net;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Web.Script.Serialization;
using System.Xml;
using Microsoft.Win32.SafeHandles;

namespace R5M
{
    internal sealed class P2pSpec
    {
        public string TorrentUrl, TorrentSha256, InfoHash, RootName;
        public List<string> Trackers;
        public List<string> WebSeeds;
        public List<string> Peers;
    }

    internal class Release
    {
        public string Version, Tier;
        public List<Payload> Files;
        public P2pSpec P2p;
    }

    internal class AddonSpec
    {
        public string Id, Name, Kind, Language, Version, Format, Note;
        public bool Available;
        public List<Payload> Files;
    }

    internal class Payload
    {
        public string Path, Sha256;
        public long Size;
        internal string RelativeUrl;
    }

    internal sealed class CatalogSnapshot
    {
        public string Channel;
        public Dictionary<string, Release> Releases;
        public List<AddonSpec> Addons;
    }

    internal static class Feed
    {
        private const int MaxManifestBytes = 8 * 1024 * 1024;
        private const int MaxSignatureBytes = 16 * 1024;
        private const int MaxTorrentBytes = 4 * 1024 * 1024;
        private const int MaxFiles = 16384;
        private const long MaxFileBytes = 64L * 1024 * 1024 * 1024;
        private const long MaxReleaseBytes = 256L * 1024 * 1024 * 1024;
        private const int BufferSize = 128 * 1024;
        private const long ProgressInterval = 128 * 1024;
        private static readonly Encoding StrictUtf8 = new UTF8Encoding(false, true);
        private static readonly Regex HashFormat = new Regex(@"\A[0-9A-Fa-f]{64}\z", RegexOptions.CultureInvariant);
        private static readonly Regex InfoHashFormat = new Regex(@"\A[0-9A-Fa-f]{40}\z", RegexOptions.CultureInvariant);
        private static readonly Regex ChannelFormat = new Regex(@"\A[A-Za-z0-9][A-Za-z0-9._-]{0,63}\z", RegexOptions.CultureInvariant);
        private static readonly Regex AddonIdFormat = new Regex(@"\A[a-z0-9][a-z0-9._-]{0,31}\z", RegexOptions.CultureInvariant);
        private static readonly Regex LanguageFormat = new Regex(@"\A[a-z][a-z0-9_-]{0,31}\z", RegexOptions.CultureInvariant);
        private static readonly Regex VersionFormat = new Regex(
            @"\A[0-9]+\.[0-9]+\.[0-9]+(?:-[A-Za-z0-9-]+(?:\.[A-Za-z0-9-]+)*)?(?:\+[A-Za-z0-9-]+(?:\.[A-Za-z0-9-]+)*)?\z",
            RegexOptions.CultureInvariant);
        private static readonly Regex HttpLoopbackFormat = new Regex(
            @"\Ahttp://(?:127(?:\.[0-9]{1,3}){3}|\[::1\])(?::[0-9]+)?/",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        private static readonly Regex DeviceNameFormat = new Regex(
            @"\A(?:CON|PRN|AUX|NUL|CLOCK\$|CONIN\$|CONOUT\$|COM[0-9]|LPT[0-9])\z",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        private static readonly ConditionalWeakTable<Payload, SignedPayload> SignedFiles =
            new ConditionalWeakTable<Payload, SignedPayload>();
        private static readonly ConditionalWeakTable<P2pSpec, SignedP2p> SignedP2pSpecs =
            new ConditionalWeakTable<P2pSpec, SignedP2p>();
        private static readonly string[] RecoveryPayloads =
        {
            "core.bin", "starpak-private-payload.bin", "map-store/range-allmaps.bin", "map-store/range-s31maps.extra"
        };

        private sealed class SignedP2p
        {
            public readonly string Source, TorrentUrl, TorrentSha256, InfoHash, RootName;

            public SignedP2p(string source, P2pSpec p2p)
            {
                Source = source;
                TorrentUrl = p2p.TorrentUrl;
                TorrentSha256 = p2p.TorrentSha256;
                InfoHash = p2p.InfoHash;
                RootName = p2p.RootName;
            }
        }

        private sealed class SignedPayload
        {
            public readonly string Source, Path, Sha256, RelativeUrl;
            public readonly long Size;

            public SignedPayload(string source, Payload file)
            {
                Source = source;
                Path = file.Path;
                Sha256 = file.Sha256;
                Size = file.Size;
                RelativeUrl = file.RelativeUrl;
            }
        }

        private sealed class Location
        {
            public Uri ManifestUri;
            public string ManifestPath;

            public string Identity
            {
                get { return ManifestUri == null ? ManifestPath : ManifestUri.AbsoluteUri; }
            }
        }

        public static Release Load(string source, string publicKeyXml, string tier, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            if (!KnownTier(tier))
                throw new InvalidDataException("Unknown download tier.");

            Location location;
            IDictionary<string, object> catalog = LoadSignedCatalog(source, publicKeyXml, token, out location);

            var releases = catalog["releases"] as object[];
            if (releases == null || releases.Length == 0 || releases.Length > 5)
                throw new InvalidDataException("Invalid release list in the signed manifest.");

            var seenTiers = new HashSet<string>(StringComparer.Ordinal);
            Release selected = null;
            foreach (object item in releases)
            {
                var rawRec = item as IDictionary<string, object>;
                var record = rawRec != null && rawRec.ContainsKey("p2p")
                    ? ReadObject(item, "tier", "version", "files", "p2p")
                    : ReadObject(item, "tier", "version", "files");
                string releaseTier = ReadString(record["tier"]);
                if (!KnownTier(releaseTier) || !seenTiers.Add(releaseTier))
                    throw new InvalidDataException("The signed manifest lists an unknown or duplicate tier.");
                string version = ReadString(record["version"]);
                if (version.Length > 64 || !VersionFormat.IsMatch(version))
                    throw new InvalidDataException("Invalid version in the signed manifest.");
                List<Payload> files = ReadFiles(record["files"], token);
                P2pSpec p2p = record.ContainsKey("p2p") ? ReadP2pSpec(record["p2p"]) : null;
                if (releaseTier == tier)
                    selected = new Release { Version = version, Tier = releaseTier, Files = files, P2p = p2p };
            }

            if (selected == null)
                throw new InvalidDataException("当前更新源尚未发布所选规格。");
            foreach (Payload file in selected.Files)
                SignedFiles.Add(file, new SignedPayload(location.Identity, file));
            if (selected.P2p != null)
                SignedP2pSpecs.Add(selected.P2p, new SignedP2p(location.Identity, selected.P2p));
            return selected;
        }

        public static CatalogSnapshot LoadCatalog(string source, string publicKeyXml, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            Location location;
            IDictionary<string, object> catalog = LoadSignedCatalog(source, publicKeyXml, token, out location);
            string channel = ReadString(catalog["channel"]);

            var releasesRaw = catalog["releases"] as object[];
            if (releasesRaw == null || releasesRaw.Length == 0 || releasesRaw.Length > 5)
                throw new InvalidDataException("Invalid release list in the signed manifest.");

            var releases = new Dictionary<string, Release>(StringComparer.Ordinal);
            foreach (object item in releasesRaw)
            {
                token.ThrowIfCancellationRequested();
                var rawRec = item as IDictionary<string, object>;
                var record = rawRec != null && rawRec.ContainsKey("p2p")
                    ? ReadObject(item, "tier", "version", "files", "p2p")
                    : ReadObject(item, "tier", "version", "files");
                string releaseTier = ReadString(record["tier"]);
                if (!KnownTier(releaseTier) || releases.ContainsKey(releaseTier))
                    throw new InvalidDataException("The signed manifest lists an unknown or duplicate tier.");
                string version = ReadString(record["version"]);
                if (version.Length > 64 || !VersionFormat.IsMatch(version))
                    throw new InvalidDataException("Invalid version in the signed manifest.");
                List<Payload> files = ReadFiles(record["files"], token);
                P2pSpec p2p = record.ContainsKey("p2p") ? ReadP2pSpec(record["p2p"]) : null;
                foreach (Payload file in files)
                    SignedFiles.Add(file, new SignedPayload(location.Identity, file));
                if (p2p != null)
                    SignedP2pSpecs.Add(p2p, new SignedP2p(location.Identity, p2p));
                releases[releaseTier] = new Release { Version = version, Tier = releaseTier, Files = files, P2p = p2p };
            }

            List<AddonSpec> addons = ParseAddons(catalog, location, token);
            return new CatalogSnapshot { Channel = channel, Releases = releases, Addons = addons };
        }

        public static List<AddonSpec> LoadAddons(string source, string publicKeyXml, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            Location location;
            IDictionary<string, object> catalog = LoadSignedCatalog(source, publicKeyXml, token, out location);
            return ParseAddons(catalog, location, token);
        }

        private static List<AddonSpec> ParseAddons(IDictionary<string, object> catalog, Location location, CancellationToken token)
        {
            var list = new List<AddonSpec>();
            if (!catalog.ContainsKey("addons"))
                return list;
            var entries = catalog["addons"] as object[];
            if (entries == null || entries.Length > 32)
                throw new InvalidDataException("Invalid optional add-on list in the signed manifest.");
            var seenIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (object item in entries)
            {
                token.ThrowIfCancellationRequested();
                var record = ReadObject(item, "id", "name", "kind", "language", "version", "available", "format", "note", "files");
                string id = ReadString(record["id"]);
                if (!AddonIdFormat.IsMatch(id) || !seenIds.Add(id))
                    throw new InvalidDataException("Invalid or duplicate signed add-on id.");
                string name = ReadString(record["name"]);
                if (String.IsNullOrWhiteSpace(name) || name.Length > 128)
                    throw new InvalidDataException("Invalid signed add-on name.");
                string kind = ReadString(record["kind"]);
                if (kind != "text" && kind != "voice")
                    throw new InvalidDataException("Invalid signed add-on kind: " + kind);
                string language = ReadString(record["language"]);
                if (!LanguageFormat.IsMatch(language))
                    throw new InvalidDataException("Invalid signed add-on language: " + language);
                string version = ReadString(record["version"]);
                if (version.Length > 64 || !VersionFormat.IsMatch(version))
                    throw new InvalidDataException("Invalid signed add-on version.");
                if (!(record["available"] is bool))
                    throw new InvalidDataException("Expected a boolean availability flag for signed add-on: " + id);
                bool available = (bool)record["available"];
                string format = ReadString(record["format"]);
                if (format != "raw" && format != "xz-sparse")
                    throw new InvalidDataException("Invalid signed add-on format: " + format);
                string note = ReadString(record["note"]);
                if (note.Length > 512)
                    throw new InvalidDataException("Signed add-on note exceeds length limit.");

                List<Payload> files;
                var rawFiles = record["files"] as object[];
                if (!available && rawFiles != null && rawFiles.Length == 0)
                {
                    files = new List<Payload>();
                }
                else
                {
                    if (!available)
                        throw new InvalidDataException("Unavailable signed add-on must have an empty file list: " + id);
                    files = ReadFiles(record["files"], token);
                    foreach (Payload file in files)
                        SignedFiles.Add(file, new SignedPayload(location.Identity, file));
                }
                list.Add(new AddonSpec
                {
                    Id = id,
                    Name = name,
                    Kind = kind,
                    Language = language,
                    Version = version,
                    Available = available,
                    Format = format,
                    Note = note,
                    Files = files
                });
            }
            return list;
        }

        private static IDictionary<string, object> LoadSignedCatalog(string source, string publicKeyXml,
            CancellationToken token, out Location location)
        {
            location = Locate(source);
            byte[] manifest = ReadMetadata(location, false, MaxManifestBytes, token);
            byte[] signature = ReadMetadata(location, true, MaxSignatureBytes, token);
            VerifySignature(manifest, signature, publicKeyXml);

            var serializer = new JavaScriptSerializer { MaxJsonLength = MaxManifestBytes, RecursionLimit = 16 };
            object json;
            try
            {
                json = serializer.DeserializeObject(DecodeUtf8(manifest));
            }
            catch (ArgumentException ex)
            {
                throw new InvalidDataException("The signed manifest is not valid UTF-8 JSON.", ex);
            }
            catch (InvalidOperationException ex)
            {
                throw new InvalidDataException("The signed manifest is not valid JSON.", ex);
            }

            var rawCatalog = json as IDictionary<string, object>;
            var catalog = rawCatalog != null && rawCatalog.ContainsKey("addons")
                ? ReadObject(json, "schema", "channel", "releases", "addons")
                : ReadObject(json, "schema", "channel", "releases");
            if (ReadInteger(catalog["schema"]) != 1)
                throw new InvalidDataException("Unsupported signed manifest schema.");
            if (!ChannelFormat.IsMatch(ReadString(catalog["channel"])))
                throw new InvalidDataException("Invalid channel in the signed manifest.");
            return catalog;
        }

        public static string SafeRelative(string path)
        {
            if (String.IsNullOrEmpty(path) || path.Length > 1024)
                throw new InvalidDataException("A payload path is empty or too long.");

            string normalized = path.Replace('\\', '/');
            string[] segments = normalized.Split('/');
            if (segments.Length > 32)
                throw new InvalidDataException("A payload path has too many directory levels: " + path);
            foreach (string segment in segments)
            {
                if (segment.Length == 0 || segment.Length > 255 || segment[0] == ' ' ||
                    segment[segment.Length - 1] == ' ' || segment[segment.Length - 1] == '.')
                    throw new InvalidDataException("Invalid Windows payload path: " + path);

                foreach (char ch in segment)
                {
                    if (ch < ' ' || ch > '~' || "\"<>:|?*%~".IndexOf(ch) >= 0)
                        throw new InvalidDataException("Invalid Windows payload path: " + path);
                }

                int extension = segment.IndexOf('.');
                string stem = extension < 0 ? segment : segment.Substring(0, extension).TrimEnd(' ');
                if (DeviceNameFormat.IsMatch(stem))
                    throw new InvalidDataException("Reserved Windows payload path: " + path);
            }
            return normalized;
        }

        internal static void RequireRecoverySource(Release release, string root)
        {
            if (release == null || release.Files == null)
                throw new InvalidDataException("需要已验签的恢复源。");

            var targets = new List<Payload>();
            bool allV1 = true;
            foreach (string name in RecoveryPayloads)
            {
                Payload file = release.Files.Find(item => item != null && item.Path == name);
                if (file == null) { allV1 = false; break; }
                targets.Add(file);
            }
            if (!allV1)
            {
                targets.Clear();
                foreach (Payload item in release.Files)
                {
                    if (item != null && InstallStore.IsV2ReleasablePayload(item.Path, item.Size))
                        targets.Add(item);
                }
                if (targets.Count == 0)
                    throw new InvalidDataException("需要已验签的恢复源。");
            }

            Location location = null;
            string managedPrefix = null;
            foreach (Payload file in targets)
            {
                SignedPayload signed = RequireSignedPayload(file);
                if (location == null)
                {
                    location = Locate(signed.Source);
                    if (location.ManifestUri == null)
                        managedPrefix = PhysicalPath((root ?? String.Empty).TrimEnd('\\', '/')) + "\\";
                }
                else if (!String.Equals(location.Identity, signed.Source, StringComparison.Ordinal))
                {
                    throw new InvalidDataException("待恢复载荷必须来自同一份已验签目录。");
                }

                if (location.ManifestUri != null) continue;
                string path = LocalPayloadPath(location, signed);
                if (path.StartsWith(managedPrefix, StringComparison.OrdinalIgnoreCase))
                    throw new InvalidDataException("本机恢复源必须位于托管安装根外：" + path);

                // Opening checks the physical identity and the signed length. Fetch checks the full hash.
                using (OpenLocalPayload(path, signed)) { }
            }
        }

        public static void Fetch(string source, Payload file, string partFile, CancellationToken token, Action<long> progress)
        {
            token.ThrowIfCancellationRequested();
            Location location = Locate(source);
            SignedPayload signed = RequireSignedPayload(file);
            if (!String.Equals(location.Identity, signed.Source, StringComparison.Ordinal))
                throw new InvalidDataException("The payload does not belong to this authenticated feed.");

            string destination = PhysicalPath(partFile);
            CheckPhysicalPath(destination, true);
            using (var output = new FileStream(destination, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None, BufferSize))
            {
                CheckPhysicalPath(destination, false);
                CheckFileHandle(output);
                if (output.Length == signed.Size && VerifyFile(output, signed, token))
                {
                    Report(progress, signed.Size);
                    return;
                }
                if (output.Length >= signed.Size)
                    output.SetLength(0);

                long offset = output.Length;
                Report(progress, offset);
                for (;;)
                {
                    if (location.ManifestUri == null)
                        CopyLocal(location, signed, output, offset, token, progress);
                    else
                        offset = CopyHttp(location, signed, output, offset, token, progress);
                    output.Flush(true);
                    if (VerifyFile(output, signed, token))
                        return;

                    output.SetLength(0);
                    Report(progress, 0);
                    if (offset == 0)
                        throw new InvalidDataException("SHA-256 verification failed for " + signed.Path + ".");
                    offset = 0;
                }
            }
        }

        public static void FetchSignedTorrent(string source, P2pSpec p2p, string destinationPath, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            Location location = Locate(source);
            SignedP2p signed;
            if (p2p == null || !SignedP2pSpecs.TryGetValue(p2p, out signed) ||
                !String.Equals(location.Identity, signed.Source, StringComparison.Ordinal) ||
                p2p.TorrentUrl != signed.TorrentUrl || p2p.TorrentSha256 != signed.TorrentSha256 ||
                p2p.InfoHash != signed.InfoHash || p2p.RootName != signed.RootName)
                throw new InvalidDataException("The P2P torrent metadata does not belong to this authenticated feed.");

            string destination = PhysicalPath(destinationPath);
            CheckPhysicalPath(destination, true);
            byte[] raw;
            if (location.ManifestUri == null)
            {
                string srcPath = Path.Combine(Path.GetDirectoryName(location.ManifestPath), signed.TorrentUrl.Replace('/', '\\'));
                CheckPhysicalPath(srcPath, false);
                using (var input = new FileStream(srcPath, FileMode.Open, FileAccess.Read, FileShare.Read))
                {
                    CheckPhysicalPath(srcPath, false);
                    CheckFileHandle(input);
                    raw = ReadLimited(input, input.Length, MaxTorrentBytes, token);
                }
            }
            else
            {
                string[] segments = signed.TorrentUrl.Split('/');
                for (int i = 0; i < segments.Length; i++)
                    segments[i] = Uri.EscapeDataString(segments[i]);
                var uri = new Uri(location.ManifestUri, String.Join("/", segments));
                raw = FetchBytesResilient(uri, MaxTorrentBytes, token);
            }

            string actualSha;
            using (SHA256 sha256 = SHA256.Create())
                actualSha = BitConverter.ToString(sha256.ComputeHash(raw)).Replace("-", "").ToLowerInvariant();
            if (!String.Equals(actualSha, signed.TorrentSha256, StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("SHA-256 verification failed for signed torrent " + signed.TorrentUrl + ".");

            string dir = Path.GetDirectoryName(destination);
            if (!Directory.Exists(dir)) Directory.CreateDirectory(dir);
            string tmp = Path.Combine(dir, Guid.NewGuid().ToString("N") + ".tmp");
            try
            {
                using (var output = new FileStream(tmp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                {
                    output.Write(raw, 0, raw.Length);
                    output.Flush(true);
                }
                if (File.Exists(destination)) File.Replace(tmp, destination, null);
                else File.Move(tmp, destination);
            }
            finally
            {
                if (File.Exists(tmp)) File.Delete(tmp);
            }
        }

        private static P2pSpec ReadP2pSpec(object value)
        {
            var record = ReadObject(value, "torrent_url", "torrent_sha256", "infohash", "root_name", "trackers", "webseeds", "peers");
            string torrentUrl = ReadString(record["torrent_url"]);
            if (torrentUrl != SafeRelative(torrentUrl))
                throw new InvalidDataException("Signed P2P torrent_url must use safe forward slashes.");
            string torrentSha = ReadString(record["torrent_sha256"]);
            if (!HashFormat.IsMatch(torrentSha))
                throw new InvalidDataException("Invalid signed P2P torrent SHA-256.");
            string infoHash = ReadString(record["infohash"]);
            if (!InfoHashFormat.IsMatch(infoHash))
                throw new InvalidDataException("Invalid signed P2P infohash.");
            string rootName = ReadString(record["root_name"]);
            if (String.IsNullOrEmpty(rootName) || rootName.IndexOf('/') >= 0 || rootName.IndexOf('\\') >= 0 ||
                rootName != SafeRelative(rootName))
                throw new InvalidDataException("Invalid signed P2P root_name.");

            var trackers = ReadBoundedStringList(record["trackers"], 32, 256, "trackers");
            foreach (string tr in trackers)
            {
                if (!(tr.StartsWith("udp://", StringComparison.OrdinalIgnoreCase) ||
                      tr.StartsWith("https://", StringComparison.OrdinalIgnoreCase) ||
                      tr.StartsWith("http://127.0.0.1:", StringComparison.OrdinalIgnoreCase)))
                    throw new InvalidDataException("Unsupported signed P2P tracker scheme: " + tr);
            }

            var webseeds = ReadBoundedStringList(record["webseeds"], 8, 512, "webseeds");
            foreach (string ws in webseeds)
            {
                if (!(ws.StartsWith("https://", StringComparison.OrdinalIgnoreCase) ||
                      HttpLoopbackFormat.IsMatch(ws)))
                    throw new InvalidDataException("Unsupported signed P2P webseed URL.");
            }

            var peers = ReadBoundedStringList(record["peers"], 16, 128, "peers");
            foreach (string p in peers)
            {
                if (!IsValidPeerEndpoint(p))
                    throw new InvalidDataException("Invalid signed P2P bootstrap peer: " + p);
            }

            return new P2pSpec
            {
                TorrentUrl = torrentUrl,
                TorrentSha256 = torrentSha.ToLowerInvariant(),
                InfoHash = infoHash.ToLowerInvariant(),
                RootName = rootName,
                Trackers = trackers,
                WebSeeds = webseeds,
                Peers = peers
            };
        }

        private static List<string> ReadBoundedStringList(object value, int maxCount, int maxLen, string field)
        {
            var raw = value as object[];
            if (raw == null || raw.Length > maxCount)
                throw new InvalidDataException("Invalid signed P2P list for " + field + ".");
            var list = new List<string>(raw.Length);
            foreach (object entry in raw)
            {
                string item = ReadString(entry).Trim();
                if (item.Length == 0 || item.Length > maxLen)
                    throw new InvalidDataException("Invalid signed P2P entry in " + field + ".");
                list.Add(item);
            }
            return list;
        }

        private static bool IsValidPeerEndpoint(string endpoint)
        {
            if (String.IsNullOrEmpty(endpoint)) return false;
            string host, portText;
            if (endpoint[0] == '[')
            {
                int rb = endpoint.IndexOf(']');
                if (rb < 2 || rb + 2 >= endpoint.Length || endpoint[rb + 1] != ':') return false;
                host = endpoint.Substring(1, rb - 1);
                portText = endpoint.Substring(rb + 2);
            }
            else
            {
                int colon = endpoint.LastIndexOf(':');
                if (colon <= 0 || colon + 1 >= endpoint.Length) return false;
                host = endpoint.Substring(0, colon);
                portText = endpoint.Substring(colon + 1);
            }
            IPAddress ip;
            int port;
            return IPAddress.TryParse(host, out ip) &&
                Int32.TryParse(portText, NumberStyles.None, CultureInfo.InvariantCulture, out port) &&
                port >= 1 && port <= 65535;
        }

        private static SignedPayload RequireSignedPayload(Payload file)
        {
            SignedPayload signed;
            if (file == null || !SignedFiles.TryGetValue(file, out signed) ||
                file.Path != signed.Path || file.Size != signed.Size || file.Sha256 != signed.Sha256 ||
                file.RelativeUrl != signed.RelativeUrl)
                throw new InvalidDataException("The payload does not belong to this authenticated feed.");
            return signed;
        }

        private static List<Payload> ReadFiles(object value, CancellationToken token)
        {
            var entries = value as object[];
            if (entries == null || entries.Length == 0 || entries.Length > MaxFiles)
                throw new InvalidDataException("Invalid payload count in the signed manifest.");
            var paths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var directories = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            var files = new List<Payload>(entries.Length);
            long total = 0;
            foreach (object entry in entries)
            {
                token.ThrowIfCancellationRequested();
                var properties = entry as IDictionary<string, object>;
                var record = properties != null && properties.ContainsKey("url")
                    ? ReadObject(entry, "path", "size", "sha256", "url")
                    : ReadObject(entry, "path", "size", "sha256");
                string path = SafeRelative(ReadString(record["path"]));
                string relativeUrl = path;
                if (record.ContainsKey("url"))
                {
                    relativeUrl = ReadString(record["url"]);
                    if (relativeUrl != SafeRelative(relativeUrl))
                        throw new InvalidDataException("A signed payload URL must use forward slashes: " + relativeUrl);
                }
                if (!paths.Add(path) || directories.ContainsKey(path))
                    throw new InvalidDataException("Duplicate or conflicting signed payload path: " + path);
                for (int slash = path.IndexOf('/'); slash >= 0; slash = path.IndexOf('/', slash + 1))
                {
                    string directory = path.Substring(0, slash);
                    string previous;
                    if (paths.Contains(directory) ||
                        (directories.TryGetValue(directory, out previous) && previous != directory))
                        throw new InvalidDataException("Conflicting signed payload directory: " + directory);
                    directories[directory] = directory;
                }

                long size = ReadInteger(record["size"]);
                if (size < 0 || size > MaxFileBytes || size > MaxReleaseBytes - total)
                    throw new InvalidDataException("Signed payload exceeds download size limits: " + path);
                total += size;
                string sha256 = ReadString(record["sha256"]);
                if (!HashFormat.IsMatch(sha256))
                    throw new InvalidDataException("Invalid signed SHA-256 for " + path + ".");
                files.Add(new Payload { Path = path, Size = size, Sha256 = sha256.ToLowerInvariant(), RelativeUrl = relativeUrl });
            }
            return files;
        }

        private static IDictionary<string, object> ReadObject(object value, params string[] names)
        {
            var record = value as IDictionary<string, object>;
            if (record == null || record.Count != names.Length)
                throw new InvalidDataException("Unexpected object in the signed manifest.");
            foreach (string name in names)
            {
                if (!record.ContainsKey(name))
                    throw new InvalidDataException("Missing signed manifest property: " + name);
            }
            return record;
        }

        private static string ReadString(object value)
        {
            string result = value as string;
            if (result == null)
                throw new InvalidDataException("Expected a string in the signed manifest.");
            return result;
        }

        private static long ReadInteger(object value)
        {
            if (value is int)
                return (int)value;
            if (value is long)
                return (long)value;
            throw new InvalidDataException("Expected an integer in the signed manifest.");
        }

        private static bool KnownTier(string tier)
        {
            return tier == "small" || tier == "standard" || tier == "full" || tier == "c2" || tier == "lite";
        }

        private static Location Locate(string source)
        {
            if (String.IsNullOrWhiteSpace(source))
                throw new InvalidDataException("A signed manifest URL or absolute path is required.");

            if (source.IndexOf("://", StringComparison.Ordinal) >= 0)
            {
                Uri uri;
                if (!Uri.TryCreate(source, UriKind.Absolute, out uri) || !uri.IsWellFormedOriginalString() ||
                    uri.UserInfo.Length != 0 || uri.Query.Length != 0 || uri.Fragment.Length != 0 ||
                    uri.AbsolutePath.EndsWith("/", StringComparison.Ordinal))
                    throw new InvalidDataException("Invalid manifest URL.");

                IPAddress address;
                if (uri.Scheme != Uri.UriSchemeHttps &&
                    !(uri.Scheme == Uri.UriSchemeHttp && HttpLoopbackFormat.IsMatch(source) &&
                      IPAddress.TryParse(uri.Host.Trim('[', ']'), out address) && IPAddress.IsLoopback(address)))
                    throw new InvalidDataException("Feed URLs require HTTPS or literal loopback HTTP.");

                return new Location { ManifestUri = uri };
            }

            return new Location { ManifestPath = PhysicalPath(source) };
        }

        private static string PhysicalPath(string path)
        {
            if (String.IsNullOrEmpty(path) || path.Length < 4 ||
                ((path[0] < 'A' || path[0] > 'Z') && (path[0] < 'a' || path[0] > 'z')) ||
                path[1] != ':' || (path[2] != '\\' && path[2] != '/') || path.IndexOf(':', 2) >= 0)
                throw new InvalidDataException("A physical absolute Windows file path is required.");

            string normalized = path.Replace('/', '\\');
            string fullPath = Path.GetFullPath(normalized);
            if (!String.Equals(normalized, fullPath, StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("A canonical Windows file path is required: " + path);
            foreach (string segment in normalized.Substring(3).Split('\\'))
            {
                if (segment.Length == 0 || segment[0] == ' ' ||
                    segment[segment.Length - 1] == ' ' || segment[segment.Length - 1] == '.' ||
                    segment.IndexOf('~') >= 0 ||
                    DeviceNameFormat.IsMatch(segment.Split('.')[0].TrimEnd(' ')))
                    throw new InvalidDataException("Invalid physical Windows file path: " + path);
            }
            return fullPath;
        }

        private static void CheckPhysicalPath(string path, bool missingFileAllowed)
        {
            string directory = Path.GetDirectoryName(path);
            while (!String.IsNullOrEmpty(directory))
            {
                FileAttributes attrs = File.GetAttributes(directory);
                if ((attrs & FileAttributes.ReparsePoint) != 0 || (attrs & FileAttributes.Directory) == 0)
                    throw new InvalidDataException("A physical directory is required: " + directory);
                directory = Path.GetDirectoryName(directory);
            }

            FileAttributes fileAttrs;
            try
            {
                fileAttrs = File.GetAttributes(path);
            }
            catch (FileNotFoundException)
            {
                if (missingFileAllowed)
                    return;
                throw;
            }
            if ((fileAttrs & (FileAttributes.ReparsePoint | FileAttributes.Directory)) != 0)
                throw new InvalidDataException("A physical file is required: " + path);
        }

        private static byte[] ReadMetadata(Location location, bool signature, int limit, CancellationToken token)
        {
            string suffix = signature ? ".sig" : String.Empty;
            if (location.ManifestUri == null)
            {
                string path = location.ManifestPath + suffix;
                CheckPhysicalPath(path, false);
                using (var input = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read))
                {
                    CheckPhysicalPath(path, false);
                    CheckFileHandle(input);
                    return ReadLimited(input, input.Length, limit, token);
                }
            }

            var uri = new Uri(location.ManifestUri.AbsoluteUri + suffix, UriKind.Absolute);
            return FetchBytesResilient(uri, limit, token);
        }

        private static byte[] ReadLimited(Stream input, long length, int limit, CancellationToken token)
        {
            if (length > limit)
                throw new InvalidDataException("Signed feed metadata exceeds the size limit.");
            byte[] buffer = new byte[8192];
            using (var bytes = new MemoryStream())
            {
                for (;;)
                {
                    token.ThrowIfCancellationRequested();
                    int count = input.Read(buffer, 0, (int)Math.Min(buffer.Length, limit - bytes.Length + 1));
                    if (count == 0)
                    {
                        if (length >= 0 && bytes.Length != length)
                            throw new EndOfStreamException("Signed feed metadata ended before its declared size.");
                        return bytes.ToArray();
                    }
                    if (count > limit - bytes.Length)
                        throw new InvalidDataException("Signed feed metadata exceeds the size limit.");
                    bytes.Write(buffer, 0, count);
                }
            }
        }

        private static string DecodeUtf8(byte[] bytes)
        {
            int offset = bytes.Length >= 3 && bytes[0] == 0xef && bytes[1] == 0xbb && bytes[2] == 0xbf ? 3 : 0;
            return StrictUtf8.GetString(bytes, offset, bytes.Length - offset);
        }

        internal static void VerifyDetachedSignature(byte[] payload, byte[] encodedSignature, string publicKeyXml)
        {
            VerifySignature(payload, encodedSignature, publicKeyXml);
        }

        internal static bool TryReadSignedSidecar(string catalogSource, string sidecarFileName, string publicKeyXml,
            CancellationToken token, out byte[] rawManifest, out byte[] rawSignature, out IDictionary<string, object> parsed)
        {
            token.ThrowIfCancellationRequested();
            rawManifest = null;
            rawSignature = null;
            parsed = null;
            if (String.IsNullOrWhiteSpace(sidecarFileName) || sidecarFileName != SafeRelative(sidecarFileName))
                throw new InvalidDataException("Invalid sidecar manifest path.");

            Location baseLoc = Locate(catalogSource);
            Location sidecarLoc;
            if (baseLoc.ManifestUri != null)
            {
                sidecarLoc = new Location { ManifestUri = new Uri(baseLoc.ManifestUri, sidecarFileName) };
            }
            else
            {
                string dir = Path.GetDirectoryName(baseLoc.ManifestPath);
                sidecarLoc = new Location { ManifestPath = PhysicalPath(Path.Combine(dir, sidecarFileName.Replace('/', '\\'))) };
            }

            try
            {
                rawManifest = ReadMetadata(sidecarLoc, false, MaxManifestBytes, token);
            }
            catch (FileNotFoundException)
            {
                return false;
            }
            catch (DirectoryNotFoundException)
            {
                return false;
            }
            catch (IOException ex)
            {
                if (ex.Message != null && ex.Message.IndexOf("404", StringComparison.Ordinal) >= 0)
                    return false;
                throw;
            }

            rawSignature = ReadMetadata(sidecarLoc, true, MaxSignatureBytes, token);
            VerifySignature(rawManifest, rawSignature, publicKeyXml);

            var serializer = new JavaScriptSerializer { MaxJsonLength = MaxManifestBytes, RecursionLimit = 16 };
            object json;
            try
            {
                json = serializer.DeserializeObject(DecodeUtf8(rawManifest));
            }
            catch (ArgumentException ex)
            {
                throw new InvalidDataException("Signed sidecar manifest is not valid UTF-8 JSON.", ex);
            }
            catch (InvalidOperationException ex)
            {
                throw new InvalidDataException("Signed sidecar manifest is not valid JSON.", ex);
            }
            parsed = json as IDictionary<string, object>;
            if (parsed == null)
                throw new InvalidDataException("Signed sidecar manifest root must be a JSON object.");
            return true;
        }

        internal sealed class HotfixRoute
        {
            public Uri Uri;
            public bool BypassProxy;
            public string Label;
        }

        internal static void ResolveSignedUrl(string catalogSource, string urlOrRelative,
            out Uri absoluteUri, out string localSrcPath)
        {
            if (String.IsNullOrWhiteSpace(urlOrRelative))
                throw new InvalidDataException("Signed download URL is required.");

            Location baseLoc = Locate(catalogSource);
            absoluteUri = null;
            localSrcPath = null;
            if (urlOrRelative.IndexOf("://", StringComparison.Ordinal) >= 0)
            {
                Uri uri;
                if (!Uri.TryCreate(urlOrRelative, UriKind.Absolute, out uri) || !uri.IsWellFormedOriginalString() ||
                    uri.UserInfo.Length != 0 || uri.Query.Length != 0 || uri.Fragment.Length != 0 ||
                    uri.AbsolutePath.EndsWith("/", StringComparison.Ordinal))
                    throw new InvalidDataException("Invalid signed download URL.");
                IPAddress addr;
                if (uri.Scheme != Uri.UriSchemeHttps &&
                    !(uri.Scheme == Uri.UriSchemeHttp && HttpLoopbackFormat.IsMatch(urlOrRelative) &&
                      IPAddress.TryParse(uri.Host.Trim('[', ']'), out addr) && IPAddress.IsLoopback(addr)))
                    throw new InvalidDataException("Signed download URL requires HTTPS or literal loopback HTTP.");
                absoluteUri = uri;
            }
            else
            {
                bool rootRelative = urlOrRelative.StartsWith("/", StringComparison.Ordinal);
                string candidate = rootRelative ? urlOrRelative.Substring(1) : urlOrRelative;
                string safeRel = SafeRelative(candidate);
                if (safeRel != candidate)
                    throw new InvalidDataException("Signed relative download URL must use forward slashes.");
                if (baseLoc.ManifestUri != null)
                {
                    string[] segs = safeRel.Split('/');
                    for (int i = 0; i < segs.Length; i++) segs[i] = Uri.EscapeDataString(segs[i]);
                    string joined = String.Join("/", segs);
                    absoluteUri = new Uri(baseLoc.ManifestUri, rootRelative ? ("/" + joined) : joined);
                }
                else
                {
                    localSrcPath = PhysicalPath(Path.Combine(Path.GetDirectoryName(baseLoc.ManifestPath), safeRel.Replace('/', '\\')));
                }
            }
        }

        internal static List<HotfixRoute> BuildDirectFirstRoutes(Uri primaryUri)
        {
            return BuildDirectFirstRoutes(primaryUri, null);
        }

        internal static List<HotfixRoute> BuildDirectFirstRoutes(Uri primaryUri, Uri mirrorUri)
        {
            var routes = new List<HotfixRoute>(5);
            if (mirrorUri != null)
            {
                bool mirrorHttps = mirrorUri.Scheme == Uri.UriSchemeHttps;
                bool mirrorProxy = mirrorHttps && HasConfiguredProxy(mirrorUri);
                routes.Add(new HotfixRoute { Uri = mirrorUri, BypassProxy = true, Label = "高速镜像" });
                if (mirrorProxy)
                    routes.Add(new HotfixRoute { Uri = mirrorUri, BypassProxy = false, Label = "高速镜像(代理)" });
            }
            if (primaryUri == null) return routes;

            Uri directUri = TryBuildMainlandDirectUri(primaryUri);
            if (directUri != null)
            {
                routes.Add(new HotfixRoute { Uri = directUri, BypassProxy = true, Label = "广州直连" });
            }

            bool isHttps = primaryUri.Scheme == Uri.UriSchemeHttps;
            bool hasProxy = isHttps && HasConfiguredProxy(primaryUri);
            if (hasProxy)
            {
                routes.Add(new HotfixRoute { Uri = primaryUri, BypassProxy = true, Label = "直连线路" });
                routes.Add(new HotfixRoute { Uri = primaryUri, BypassProxy = false, Label = "备用线路" });
            }
            else
            {
                routes.Add(new HotfixRoute { Uri = primaryUri, BypassProxy = !isHttps, Label = (directUri != null || mirrorUri != null) ? "备用线路" : "主线路" });
            }
            return routes;
        }

        internal static void DownloadVerifiedUrl(string catalogSource, string urlOrRelative, long expectedSize,
            string expectedSha256, string destinationPath, CancellationToken token, Action<long> progress)
        {
            DownloadVerifiedUrlInternal(catalogSource, urlOrRelative, expectedSize, expectedSha256,
                destinationPath, false, 0, 0, token, progress);
        }

        internal static void DownloadVerifiedUrlDirectFirst(string catalogSource, string urlOrRelative, long expectedSize,
            string expectedSha256OrNull, string destinationPath, long slowThresholdBps, int slowDurationMs,
            CancellationToken token, Action<long> progress)
        {
            DownloadVerifiedUrlInternal(catalogSource, urlOrRelative, expectedSize, expectedSha256OrNull,
                destinationPath, true, slowThresholdBps, slowDurationMs, token, progress);
        }

        private static void DownloadVerifiedUrlInternal(string catalogSource, string urlOrRelative, long expectedSize,
            string expectedSha256OrNull, string destinationPath, bool preferDirectFirst,
            long slowThresholdBps, int slowDurationMs, CancellationToken token, Action<long> progress)
        {
            token.ThrowIfCancellationRequested();
            if (expectedSize < 0 || expectedSize > MaxFileBytes)
                throw new InvalidDataException("Signed download size is out of bounds.");
            if (expectedSha256OrNull != null && (expectedSha256OrNull.Length == 0 || !HashFormat.IsMatch(expectedSha256OrNull)))
                throw new InvalidDataException("Invalid signed SHA-256 hash.");

            Location baseLoc = Locate(catalogSource);
            Uri absoluteUri;
            string localSrcPath;
            ResolveSignedUrl(catalogSource, urlOrRelative, out absoluteUri, out localSrcPath);

            string destination = PhysicalPath(destinationPath);
            string parentDir = Path.GetDirectoryName(destination);
            if (!String.IsNullOrEmpty(parentDir) && !Directory.Exists(parentDir))
                Directory.CreateDirectory(parentDir);
            CheckPhysicalPath(destination, true);

            string normSha = expectedSha256OrNull != null ? expectedSha256OrNull.ToLowerInvariant() : String.Empty;
            var synthetic = new SignedPayload(
                baseLoc.Identity,
                new Payload { Path = Path.GetFileName(destination), Size = expectedSize, Sha256 = normSha, RelativeUrl = "" });

            using (var output = new FileStream(destination, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None, BufferSize))
            {
                CheckPhysicalPath(destination, false);
                CheckFileHandle(output);
                if (output.Length == expectedSize &&
                    (expectedSha256OrNull == null || VerifyFile(output, synthetic, token)))
                {
                    Report(progress, expectedSize);
                    return;
                }
                if (output.Length >= expectedSize)
                    output.SetLength(0);

                long offset = output.Length;
                Report(progress, offset);
                for (;;)
                {
                    if (localSrcPath != null)
                    {
                        using (var input = OpenLocalPayload(localSrcPath, synthetic))
                        {
                            input.Position = offset;
                            CopyBounded(input, output, expectedSize, offset, token, progress);
                        }
                    }
                    else
                    {
                        offset = CopyHttpUri(absoluteUri, synthetic, output, offset, preferDirectFirst,
                            slowThresholdBps, slowDurationMs, token, progress);
                    }
                    output.Flush(true);
                    if (expectedSha256OrNull == null)
                    {
                        if (output.Length == expectedSize)
                            return;
                    }
                    else if (VerifyFile(output, synthetic, token))
                    {
                        return;
                    }

                    output.SetLength(0);
                    Report(progress, 0);
                    if (offset == 0)
                        throw new InvalidDataException("下载文件 SHA-256 校验未通过：" + Path.GetFileName(destination));
                    offset = 0;
                }
            }
        }

        private static long CopyHttpUri(Uri uri, SignedPayload file, FileStream output,
            long offset, CancellationToken token, Action<long> progress)
        {
            return CopyHttpUri(uri, file, output, offset, false, 0, 0, token, progress);
        }

        private static long CopyHttpUri(Uri uri, SignedPayload file, FileStream output,
            long offset, bool preferDirectFirst, long slowThresholdBps, int slowDurationMs,
            CancellationToken token, Action<long> progress)
        {
            List<RouteCandidate> candidates = preferDirectFirst
                ? BuildDirectFirstCandidates(uri)
                : BuildResilientCandidates(uri);
            Exception lastError = null;
            for (int i = 0; i < candidates.Count; i++)
            {
                RouteCandidate cand = candidates[i];
                bool hasNext = i + 1 < candidates.Count;
                int timeoutMs = hasNext ? 8000 : 15000;
                bool switchCandidate = false;
                while (!switchCandidate)
                {
                    token.ThrowIfCancellationRequested();
                    HttpWebRequest request = CreateRequest(cand.Uri, cand.BypassProxy, timeoutMs);
                    if (offset != 0)
                        request.AddRange(offset);
                    using (token.Register(request.Abort))
                    {
                        try
                        {
                            using (var response = (HttpWebResponse)request.GetResponse())
                            {
                                long responseOffset = response.StatusCode == HttpStatusCode.OK ? 0 : offset;
                                CheckResponse(response, responseOffset == 0 ? HttpStatusCode.OK : HttpStatusCode.PartialContent);
                                if (responseOffset != 0)
                                {
                                    string expectedRange = String.Format(CultureInfo.InvariantCulture,
                                        "bytes {0}-{1}/{2}", offset, file.Size - 1, file.Size);
                                    if (!String.Equals(response.Headers[HttpResponseHeader.ContentRange], expectedRange,
                                        StringComparison.OrdinalIgnoreCase))
                                        throw new InvalidDataException("Unexpected range for " + file.Path + ".");
                                }
                                else if (!String.IsNullOrEmpty(response.Headers[HttpResponseHeader.ContentRange]))
                                    throw new InvalidDataException("Unexpected range for a full payload request.");

                                if (response.ContentLength >= 0 && response.ContentLength != file.Size - responseOffset)
                                    throw new InvalidDataException("Unexpected HTTP payload size for " + file.Path + ".");
                                if (responseOffset != offset)
                                {
                                    output.SetLength(0);
                                    offset = 0;
                                    Report(progress, 0);
                                }
                                using (Stream input = response.GetResponseStream())
                                {
                                    // Preserve response start offset so callers distinguish a full-stream hash mismatch (0 -> fail) from a stale Range resume (>0 -> retry from 0).
                                    CopyBoundedWithSpeedCheck(input, output, file.Size, offset,
                                        hasNext ? slowThresholdBps : 0, hasNext ? slowDurationMs : 0,
                                        token, progress);
                                }
                                if (!preferDirectFirst)
                                    preferredRouteKind = cand.RouteKind;
                                return offset;
                            }
                        }
                        catch (WebException ex)
                        {
                            token.ThrowIfCancellationRequested();
                            var response = ex.Response as HttpWebResponse;
                            if (offset != 0 && response != null &&
                                response.StatusCode == HttpStatusCode.RequestedRangeNotSatisfiable)
                            {
                                response.Dispose();
                                output.SetLength(0);
                                offset = 0;
                                Report(progress, 0);
                                continue;
                            }
                            bool notFound = IsNotFound(ex);
                            IOException netErr = NetworkError(ex, token);
                            if (notFound && !hasNext) throw netErr;
                            lastError = netErr;
                            switchCandidate = true;
                        }
                        catch (IOException ex)
                        {
                            token.ThrowIfCancellationRequested();
                            lastError = ex;
                            switchCandidate = true;
                        }
                        catch (InvalidDataException ex)
                        {
                            token.ThrowIfCancellationRequested();
                            if (!hasNext) throw;
                            lastError = new IOException("Feed connection failed: " + ex.Message, ex);
                            switchCandidate = true;
                        }
                    }
                }
                if (hasNext)
                {
                    // Preserve downloaded bytes for Range resume on next route when preferDirectFirst is active
                    if (!preferDirectFirst)
                    {
                        output.SetLength(0);
                        offset = 0;
                        Report(progress, 0);
                    }
                    else
                    {
                        offset = output.Length;
                    }
                }
            }
            throw lastError ?? new IOException("Feed connection failed.");
        }

        private static List<RouteCandidate> BuildDirectFirstCandidates(Uri primaryUri)
        {
            var list = new List<RouteCandidate>(3);
            bool isHttps = primaryUri != null && primaryUri.Scheme == Uri.UriSchemeHttps;
            bool hasProxy = isHttps && HasConfiguredProxy(primaryUri);
            Uri directUri = TryBuildMainlandDirectUri(primaryUri);

            if (directUri != null)
                list.Add(new RouteCandidate { Uri = directUri, BypassProxy = true, RouteKind = 2 });
            if (hasProxy)
                list.Add(new RouteCandidate { Uri = primaryUri, BypassProxy = true, RouteKind = 1 });
            list.Add(new RouteCandidate { Uri = primaryUri, BypassProxy = false, RouteKind = 0 });
            return list;
        }

        private static long CopyBoundedWithSpeedCheck(Stream input, FileStream output, long size,
            long offset, long slowThresholdBps, int slowDurationMs,
            CancellationToken token, Action<long> progress)
        {
            byte[] buffer = new byte[BufferSize];
            output.Position = offset;
            long received = offset;
            long reported = offset;
            var watch = slowThresholdBps > 0 && slowDurationMs > 0 ? System.Diagnostics.Stopwatch.StartNew() : null;
            long winStartMs = 0;
            long winStartBytes = received;
            long slowAccumMs = 0;

            while (received < size)
            {
                token.ThrowIfCancellationRequested();
                int count = input.Read(buffer, 0, (int)Math.Min(buffer.Length, size - received));
                if (count == 0)
                    throw new EndOfStreamException("The payload ended before its signed size.");
                output.Write(buffer, 0, count);
                received += count;
                if (received - reported >= ProgressInterval)
                {
                    Report(progress, received);
                    reported = received;
                }
                if (watch != null)
                {
                    long nowMs = watch.ElapsedMilliseconds;
                    if (nowMs - winStartMs >= 1000)
                    {
                        long dtMs = nowMs - winStartMs;
                        long deltaBytes = received - winStartBytes;
                        winStartMs = nowMs;
                        winStartBytes = received;
                        if (nowMs >= 5000)
                        {
                            double bps = deltaBytes * 1000.0 / Math.Max(1L, dtMs);
                            if (bps < slowThresholdBps)
                            {
                                slowAccumMs += dtMs;
                                if (slowAccumMs >= slowDurationMs)
                                    throw new IOException("下载线路持续低速，正在切换备用线路。");
                            }
                            else
                            {
                                slowAccumMs = 0;
                            }
                        }
                    }
                }
            }
            token.ThrowIfCancellationRequested();
            if (input.ReadByte() != -1)
            {
                output.SetLength(offset);
                throw new InvalidDataException("The payload exceeds its signed size.");
            }
            if (reported != received)
                Report(progress, received);
            return received;
        }

        private static void VerifySignature(byte[] manifest, byte[] encodedSignature, string publicKeyXml)
        {
            if (String.IsNullOrWhiteSpace(publicKeyXml) || publicKeyXml.Length > MaxSignatureBytes)
                throw new InvalidDataException("A trusted RSA public key is required.");
            try
            {
                var xml = new XmlDocument { XmlResolver = null };
                using (var text = new StringReader(publicKeyXml))
                using (var reader = XmlReader.Create(text, new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit }))
                    xml.Load(reader);
                XmlElement key = xml.DocumentElement;
                if (key == null || key.Name != "RSAKeyValue" || key.ChildNodes.Count != 2 ||
                    key["Modulus"] == null || key["Exponent"] == null)
                    throw new InvalidDataException("Expected an RSA public key with a modulus and exponent.");

                var parameters = new RSAParameters
                {
                    Modulus = Convert.FromBase64String(key["Modulus"].InnerText),
                    Exponent = Convert.FromBase64String(key["Exponent"].InnerText)
                };
                byte[] signature = Convert.FromBase64String(DecodeUtf8(encodedSignature));
                var provider = new CspParameters(24) { Flags = CspProviderFlags.CreateEphemeralKey };
                using (var rsa = new RSACryptoServiceProvider(provider))
                {
                    rsa.ImportParameters(parameters);
                    if (rsa.KeySize < 2048 || signature.Length != rsa.KeySize / 8 ||
                        !rsa.VerifyData(manifest, CryptoConfig.MapNameToOID("SHA256"), signature))
                        throw new InvalidDataException("Signed manifest verification failed.");
                }
            }
            catch (FormatException ex)
            {
                throw new InvalidDataException("Invalid base64 in the signature or public key.", ex);
            }
            catch (DecoderFallbackException ex)
            {
                throw new InvalidDataException("The manifest signature is not UTF-8.", ex);
            }
            catch (XmlException ex)
            {
                throw new InvalidDataException("Invalid RSA public key XML.", ex);
            }
            catch (CryptographicException ex)
            {
                throw new InvalidDataException("Signed manifest verification failed.", ex);
            }
        }

        private struct RouteCandidate
        {
            public Uri Uri;
            public bool BypassProxy;
            public int RouteKind;
        }

        private static volatile int preferredRouteKind;
        private static int tlsConfigured;

        internal static void EnsureTls12Enabled()
        {
            if (Interlocked.Exchange(ref tlsConfigured, 1) != 0) return;
            try
            {
                // Always enable TLS 1.2 (and TLS 1.3 where OS supports it) even when SystemDefault == 0 lacks TLS 1.2 on older/custom Windows builds.
                ServicePointManager.SecurityProtocol |= SecurityProtocolType.Tls12 | (SecurityProtocolType)12288;
            }
            catch (Exception)
            {
                try { ServicePointManager.SecurityProtocol |= SecurityProtocolType.Tls12; }
                catch (Exception) { }
            }
        }

        internal static string DescribeConfiguredProxy()
        {
            return DescribeConfiguredProxy(new Uri("https://r5mrvn.com/channel/v1/catalog.json"));
        }

        private static string DescribeConfiguredProxy(Uri uri)
        {
            try
            {
                if (uri == null) return null;
                IWebProxy proxy = WebRequest.DefaultWebProxy;
                if (proxy == null || proxy.IsBypassed(uri)) return null;
                Uri proxyUri = proxy.GetProxy(uri);
                if (proxyUri == null || Uri.Equals(proxyUri, uri)) return null;
                return proxyUri.Scheme + "://" + proxyUri.Authority;
            }
            catch (Exception)
            {
                return null;
            }
        }

        private static bool HasConfiguredProxy(Uri uri)
        {
            try
            {
                IWebProxy proxy = WebRequest.DefaultWebProxy;
                if (proxy == null) return false;
                if (proxy.IsBypassed(uri)) return false;
                Uri proxyUri = proxy.GetProxy(uri);
                return proxyUri != null && !Uri.Equals(proxyUri, uri);
            }
            catch (Exception)
            {
                return true;
            }
        }

        private static Uri TryBuildMainlandDirectUri(Uri primaryUri)
        {
            if (primaryUri == null || primaryUri.Scheme != Uri.UriSchemeHttps)
                return null;
            if (!String.Equals(primaryUri.Host, "r5mrvn.com", StringComparison.OrdinalIgnoreCase) &&
                !String.Equals(primaryUri.Host, "www.r5mrvn.com", StringComparison.OrdinalIgnoreCase))
                return null;
            string path = primaryUri.AbsolutePath;
            if (!path.StartsWith("/channel/", StringComparison.Ordinal) &&
                !path.StartsWith("/downloads/", StringComparison.Ordinal))
                return null;
            return new Uri("http://106.52.123.29" + path, UriKind.Absolute);
        }

        private static List<RouteCandidate> BuildResilientCandidates(Uri primaryUri)
        {
            var list = new List<RouteCandidate>(3);
            bool isHttps = primaryUri != null && primaryUri.Scheme == Uri.UriSchemeHttps;
            bool hasProxy = isHttps && HasConfiguredProxy(primaryUri);
            Uri directUri = TryBuildMainlandDirectUri(primaryUri);

            var primaryProxy = new RouteCandidate { Uri = primaryUri, BypassProxy = false, RouteKind = 0 };
            var primaryDirect = new RouteCandidate { Uri = primaryUri, BypassProxy = true, RouteKind = 1 };
            var mainlandDirect = directUri != null
                ? new RouteCandidate { Uri = directUri, BypassProxy = true, RouteKind = 2 }
                : default(RouteCandidate);

            int pref = preferredRouteKind;
            // Default to Direct Guangzhou first for RSA-2048 signed channel metadata (bypasses China ISP Cloudflare blocks AND dead system proxies!),
            // then direct-socket HTTPS (bypassing dead system proxy), then system-proxy HTTPS last.
            if (pref == 1 && isHttps)
            {
                list.Add(primaryDirect);
                if (directUri != null) list.Add(mainlandDirect);
                if (hasProxy) list.Add(primaryProxy);
            }
            else if (pref == 3 && hasProxy)
            {
                list.Add(primaryProxy);
                if (directUri != null) list.Add(mainlandDirect);
                list.Add(primaryDirect);
            }
            else
            {
                if (directUri != null) list.Add(mainlandDirect);
                if (isHttps)
                {
                    list.Add(primaryDirect);
                    if (hasProxy) list.Add(primaryProxy);
                }
                else
                {
                    list.Add(primaryProxy);
                }
            }
            return list;
        }

        private static bool IsNotFound(WebException ex)
        {
            var http = ex != null ? ex.Response as HttpWebResponse : null;
            return http != null && http.StatusCode == HttpStatusCode.NotFound;
        }

        private static byte[] FetchBytesResilient(Uri uri, int limit, CancellationToken token)
        {
            List<RouteCandidate> candidates = BuildResilientCandidates(uri);
            Exception lastError = null;
            bool allNotFound = true;
            for (int i = 0; i < candidates.Count; i++)
            {
                token.ThrowIfCancellationRequested();
                RouteCandidate cand = candidates[i];
                int timeoutMs = i + 1 < candidates.Count ? 7000 : 14000;
                HttpWebRequest request = CreateRequest(cand.Uri, cand.BypassProxy, timeoutMs);
                using (token.Register(request.Abort))
                {
                    try
                    {
                        using (var response = (HttpWebResponse)request.GetResponse())
                        {
                            CheckResponse(response, HttpStatusCode.OK);
                            using (Stream input = response.GetResponseStream())
                            {
                                byte[] data = ReadLimited(input, response.ContentLength, limit, token);
                                preferredRouteKind = (cand.RouteKind == 0 && !cand.BypassProxy) ? 3 : cand.RouteKind;
                                return data;
                            }
                        }
                    }
                    catch (WebException ex)
                    {
                        bool notFound = IsNotFound(ex);
                        if (!notFound) allNotFound = false;
                        IOException netErr = NetworkError(ex, token);
                        lastError = netErr;
                        if (notFound && i + 1 >= candidates.Count && allNotFound)
                            throw netErr;
                    }
                    catch (IOException ex)
                    {
                        token.ThrowIfCancellationRequested();
                        allNotFound = false;
                        lastError = ex;
                    }
                    catch (InvalidDataException ex)
                    {
                        // e.g. captive portal / broken proxy returning 302/502/gzip -> try remaining direct/fallback candidates!
                        token.ThrowIfCancellationRequested();
                        allNotFound = false;
                        lastError = new IOException("Feed connection failed: " + ex.Message, ex);
                    }
                }
            }
            throw lastError ?? new IOException("Feed connection failed.");
        }

        private static HttpWebRequest CreateRequest(Uri uri, bool bypassProxy, int timeoutMs)
        {
            if (uri.Scheme == Uri.UriSchemeHttps)
                EnsureTls12Enabled();
            var request = (HttpWebRequest)WebRequest.Create(uri);
            request.AllowAutoRedirect = false;
            request.AutomaticDecompression = DecompressionMethods.None;
            request.Headers[HttpRequestHeader.AcceptEncoding] = "identity";
            request.UserAgent = "R5M-Launcher/" + LauncherUpdater.CurrentVersion + " (Windows NT)";
            request.Timeout = timeoutMs;
            request.ReadWriteTimeout = 20000;
            if (bypassProxy || uri.Scheme == Uri.UriSchemeHttp)
                request.Proxy = null;
            return request;
        }

        private static void CheckResponse(HttpWebResponse response, HttpStatusCode status)
        {
            if (response.StatusCode != status)
                throw new InvalidDataException("Unexpected feed HTTP status: " + (int)response.StatusCode + ".");
            if (!String.IsNullOrEmpty(response.ContentEncoding) &&
                !String.Equals(response.ContentEncoding, "identity", StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("Unexpected content encoding in the feed response.");
        }

        private static IOException NetworkError(WebException ex, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            int status = 0;
            if (ex.Response != null)
            {
                using (WebResponse response = ex.Response)
                {
                    var http = response as HttpWebResponse;
                    if (http != null)
                        status = (int)http.StatusCode;
                }
            }
            return new IOException(status == 0 ? "Feed connection failed: " + ex.Message :
                "Unexpected feed HTTP status: " + status + ".", ex);
        }

        private static void CopyLocal(Location location, SignedPayload file, FileStream output,
            long offset, CancellationToken token, Action<long> progress)
        {
            using (var input = OpenLocalPayload(LocalPayloadPath(location, file), file))
            {
                input.Position = offset;
                CopyBounded(input, output, file.Size, offset, token, progress);
            }
        }

        private static string LocalPayloadPath(Location location, SignedPayload file)
        {
            return Path.Combine(Path.GetDirectoryName(location.ManifestPath), file.RelativeUrl.Replace('/', '\\'));
        }

        private static FileStream OpenLocalPayload(string path, SignedPayload file)
        {
            CheckPhysicalPath(path, false);
            var input = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, BufferSize);
            try
            {
                CheckPhysicalPath(path, false);
                CheckFileHandle(input);
                if (input.Length != file.Size)
                    throw new InvalidDataException("Unexpected local payload size for " + file.Path + ".");
                return input;
            }
            catch
            {
                input.Dispose();
                throw;
            }
        }

        private static long CopyHttp(Location location, SignedPayload file, FileStream output,
            long offset, CancellationToken token, Action<long> progress)
        {
            string[] segments = file.RelativeUrl.Split('/');
            for (int index = 0; index < segments.Length; index++)
                segments[index] = Uri.EscapeDataString(segments[index]);
            var uri = new Uri(location.ManifestUri, String.Join("/", segments));
            return CopyHttpUri(uri, file, output, offset, token, progress);
        }

        private static void CopyBounded(Stream input, FileStream output, long size,
            long offset, CancellationToken token, Action<long> progress)
        {
            byte[] buffer = new byte[BufferSize];
            output.Position = offset;
            long received = offset;
            long reported = offset;
            while (received < size)
            {
                token.ThrowIfCancellationRequested();
                int count = input.Read(buffer, 0, (int)Math.Min(buffer.Length, size - received));
                if (count == 0)
                    throw new EndOfStreamException("The payload ended before its signed size.");
                output.Write(buffer, 0, count);
                received += count;
                if (received - reported >= ProgressInterval)
                {
                    Report(progress, received);
                    reported = received;
                }
            }
            token.ThrowIfCancellationRequested();
            if (input.ReadByte() != -1)
            {
                output.SetLength(offset);
                throw new InvalidDataException("The payload exceeds its signed size.");
            }
            if (reported != received)
                Report(progress, received);
        }

        private static bool VerifyFile(FileStream stream, SignedPayload file, CancellationToken token)
        {
            if (stream.Length != file.Size)
                return false;
            stream.Position = 0;
            byte[] buffer = new byte[BufferSize];
            using (SHA256 sha256 = SHA256.Create())
            {
                for (;;)
                {
                    token.ThrowIfCancellationRequested();
                    int count = stream.Read(buffer, 0, buffer.Length);
                    if (count == 0)
                        break;
                    sha256.TransformBlock(buffer, 0, count, buffer, 0);
                }
                sha256.TransformFinalBlock(new byte[0], 0, 0);
                return String.Equals(BitConverter.ToString(sha256.Hash).Replace("-", ""),
                    file.Sha256, StringComparison.OrdinalIgnoreCase);
            }
        }

        private static void Report(Action<long> progress, long bytes)
        {
            if (progress != null)
                progress(bytes);
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct FileInformation
        {
            public uint Attributes;
            public System.Runtime.InteropServices.ComTypes.FILETIME CreationTime, AccessTime, WriteTime;
            public uint VolumeSerialNumber, FileSizeHigh, FileSizeLow, NumberOfLinks, FileIndexHigh, FileIndexLow;
        }

        [DllImport("kernel32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool GetFileInformationByHandle(SafeFileHandle handle, out FileInformation information);

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern uint GetFinalPathNameByHandle(SafeFileHandle handle, StringBuilder path, uint length, uint flags);

        private static void CheckFileHandle(FileStream file)
        {
            FileInformation info;
            if (!GetFileInformationByHandle(file.SafeFileHandle, out info))
                throw new IOException("Unable to verify the physical file: " + file.Name,
                    new System.ComponentModel.Win32Exception(Marshal.GetLastWin32Error()));
            if (info.NumberOfLinks != 1 || ((FileAttributes)info.Attributes & FileAttributes.ReparsePoint) != 0)
                throw new InvalidDataException("A file with one physical link is required: " + file.Name);

            var resolved = new StringBuilder(file.Name.Length + 5);
            uint length = GetFinalPathNameByHandle(file.SafeFileHandle, resolved, (uint)resolved.Capacity, 0);
            if (length == 0)
                throw new IOException("Unable to resolve the physical file: " + file.Name,
                    new System.ComponentModel.Win32Exception(Marshal.GetLastWin32Error()));
            if (length >= resolved.Capacity ||
                !String.Equals(resolved.ToString(), @"\\?\" + file.Name, StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("The physical file cannot be opened through an alias: " + file.Name);
        }
    }
}
