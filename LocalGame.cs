using System;
using System.Collections;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Web.Script.Serialization;
using Microsoft.Win32.SafeHandles;

namespace R5M
{
    public static class LocalGame
    {
        private const string Game = "r5apex_dx12.exe";
        private const string Join = "Join Tournament.exe";
        private const string Host = "Tournament Map Host.exe";
        private const string Installer = "Offline Install.exe";
        private const string CoreIndex = "core.index.zlib";
        private const string CorePayload = "core.bin";
        private const string StarIndex = "starpak-private-index.zlib";
        private const int StarIndexBytes = 5333740;
        private const string StarPayload = "starpak-private-payload.bin";
        private const long StarPayloadBytes = 6167873110;
        private const string InstallMarker = ".mrvn-offline-v8";
        private const string MapMarker = ".mrvn-map-host";
        private const string MaterializedMarker = ".mrvn-maps-materialized";
        private const string Stage = ".mrvn-offline-v8-staging";
        private const string Store = "map-store";
        private const string MapIndex = "range-s31maps.tsv";
        private const string ArchiveNote = "开始安装 C2.1.txt";
        private const string ArchiveNoteV2 = "README-Neon-R2.txt";
        private const string JoinHash = "54c13e83dcbcdde5657d3de3eeb03051178c620fbd990f132c33f4f79de820bb";
        private const string StarHash = "68ddcd9e922ec8a9dd87d0da4c2967cdcc860706e1f7d952f0a9b4a1ad8c0128";
        private const string MapHash = "a78c0fae13ebd0dd36375146bf191a69e08daf198f12f8d603db74bf60870659";
        private const string StockLoaderHash = "8ada8479cdb433f3815a3d295d134043a81a1dccf1eb984a68cf57991a5b044f";
        private const long ReaperLoaderBytes = 174080;
        private const string ReaperLoaderHash = "398bbb62ad5782aa78d4d49673deda3b51f5423404859c927a6f858be0124f37";
        private const long ReaperHostCoreBytes = 976384;
        private const string ReaperHostCoreHash = "46991498c59577569eea83cce23763cca27aad7bbf956a947aeb46b3ef0ac599";
        private const long ReaperCtlBytes = 877056;
        private const string ReaperCtlHash = "6407f7516a7676e64c3251683b1281d61636c9ff3f8790040dd7be7856bfc970";
        private const long M1oReaperLoaderBytes = 174080;
        private const string M1oReaperLoaderHash = "f99e8dbc43e68b2248be851a2af2ce906a36b580c326170aca59a2087a77f08f";
        private const long M1oReaperHostCoreBytes = 999936;
        private const string M1oReaperHostCoreHash = "e6dd52d4617fd1e68c80b3962a286adbc8a19a695709bbb6753e25a685b30a0a";
        private const long M1oReaperCtlBytes = 901120;
        private const string M1oReaperCtlHash = "5adecda1103906e7986509f27e2742834514dc4815e11862801218ba9a06f290";
        private const long V1ReaperLoaderBytes = 175104;
        private const string V1ReaperLoaderHash = "16808623b30a2a21fb3971f8c48be174e39add437c14c92a15cd0e21f1f56756";
        private const long V1Reaper20261202LoaderBytes = 175104;
        private const string V1Reaper20261202LoaderHash = "4b3fad2802e46c3fadde07266975c437b4b6e3f75099d45f6f2e8d89dd5793be";
        private const long V1ReaperHostCoreBytes = 1121792;
        private const string V1ReaperHostCoreHash = "2f02820a4df1768851f179b575ec47563071f07d7ca54e5cd3b702c293d5fa7d";
        private const long V1UnifiedReaperHostCoreBytes = 1121792;
        private const string V1UnifiedReaperHostCoreHash = "8151585c5018cf87efeb6b3cd7c3adcf0a9acb003cbe59629d2c739aec325e6d";
        private const long V1ReaperCtlBytes = 1019392;
        private const string V1ReaperCtlHash = "dde772ab5c5913fecdc7a484d6241c9205bf089dc6a053a1c504dba9b7300af6";
        private const long V1Reaper20261202CtlBytes = 1019392;
        private const string V1Reaper20261202CtlHash = "dace8f581b2e4b3fbe7953f18a6021d56500d9a102b6b97e08262ce0dc4d9193";
        private const long V1HostLegacyBytes = 396800;
        private const string V1HostLegacyHash = "4f81511bd1eb98cb92ebb9a17471ae243e5cf0de5dc8514f7c860aa1037cd1b6";
        private const long V1Host20261202Bytes = 412160;
        private const string V1Host20261202Hash = "02b043de43359483263389eeaf14d8209782e8026f2d88e78681a451d06bb8ba";
        private const long V1Host20261203MatBytes = 436224;
        private const string V1Host20261203MatHash = "8a25e40bf16c6570811a3e1deb3a7211ccbee3b25114359c384e7a39eec2ee6e";
        private const long V1Host20261203Fix4Bytes = 447488;
        private const string V1Host20261203Fix4Hash = "13d1d53c79f4656ffc24df2e70400c5907ad011e2f68c941c40b9e2321813e5e";
        private const long LegacyV1InstallerBytes = 351744;
        private const string LegacyV1InstallerHash = "59ceb9f7f7b7e7276fa612bf895a2dbd18a884a5b9aee87b01c614ead79bd143";
        private const long M1oInstallerBytes = 492544;
        private const string M1oInstallerHash = "041ce169b36f280eb87bbe37fdb330d15fe33bb58430556bb6c8cc79acfe0b6e";
        private const long V1FixedInstallerBytes = 493056;
        private const string V1FixedInstallerHash = "50ac86823362ccd08e5e376bfd647cda28ac47e4fe09d174a20334fd3ff406aa";
        private const string NeonR2StarHash = "8933a66dad1a2e1b512cd8f0609cd3464398847865c2f0666500006f4dc07b69";
        private const string NeonR1StarHash = "b56497b98fb13989cfb2717d5803124e9e65ed78935a7826288538a3314cda30";
        private const string NeonR3StarHash = "9202e93d4e4a70e8330a2c5661a8db8e21202f71de23658580effa930e1363bf";
        private const string NeonR3SixMapStarHash = "b9d8fb7b96941335d15eddc817c4e192265b5950bb208400c68172d2222209c2";
        private const string NeonR2MapHash = "b77452288783f381db960a766f7484c51a148cec96d16be95f5ef7be3beb1364";
        private const string NeonR3MapHash = "daa504ada8b03715e4dc06233049400e46f0381ab5ab17776a20554906af2867";
        private const string NeonR3SixMapMapHash = "8fcfc983bb918a238cc3a93bce4bea1ea9b254898ec7ddf6a791021300f0cb47";
        private const string NeonR2LoaderHash = "cc876d701b145977543b051328dc1556277a3d74bd3fbf9c977d541afe74f262";
        private const string OwnerHeader = "MRVN J28 offline installer v1\n";
        private const string MapHeader = "MRVN-TOURNAMENT-MAP-HOST-1\n";
        private static readonly StringComparer PathComparer = StringComparer.OrdinalIgnoreCase;
        private static readonly Regex Device = new Regex(@"\A(?:CON|PRN|AUX|NUL|CLOCK\$|CONIN\$|CONOUT\$|COM[0-9¹²³]|LPT[0-9¹²³])\z",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        private static readonly Regex Digest = new Regex(@"\A[0-9a-f]{64}\z", RegexOptions.CultureInvariant);
        private static readonly string[] BuiltInProtectedRoots = new string[0];

        private static string[] GetProtectedRoots()
        {
            string extra = Environment.GetEnvironmentVariable("R5M_PROTECTED_ROOTS");
            if (String.IsNullOrWhiteSpace(extra)) return BuiltInProtectedRoots;
            var list = new List<string>(BuiltInProtectedRoots);
            foreach (string raw in extra.Split(';'))
            {
                if (!String.IsNullOrWhiteSpace(raw)) list.Add(raw.Trim());
            }
            return list.ToArray();
        }
        private static readonly string[] AncestorMarkers = {
            Game, "r5apex.exe", "r5apex_ds.exe", "r5flowstate.exe", Installer, CoreIndex,
            InstallMarker, MapMarker, ".mrvn-recipe", ".r5m-managed", ".r5m-owner-v1-7e2042a7"
        };

        private sealed class Fingerprint
        {
            internal readonly string Name, Hash;
            internal readonly long Bytes;

            internal Fingerprint(string name, long bytes, string hash)
            {
                Name = name;
                Bytes = bytes;
                Hash = hash;
            }
        }

        private sealed class Edition
        {
            internal readonly int FormatVersion;
            internal readonly string Label, CoreHash, StarHashValue, MapHashValue, LoaderHashValue, V1InstallerHashValue, HostHashValue;
            internal readonly long IndexBytes, PayloadBytes, StarIndexBytesValue, RangeAllMapsBytes, RangeExtraBytes, MapIndexBytes, LoaderBytes, V1InstallerBytesValue, HostBytes;
            internal readonly bool HasLoaderStock;
            internal readonly Fingerprint[] V2ArchivePayloads;

            internal Edition(string label, string coreHash, long indexBytes, long payloadBytes,
                long loaderBytes = 202752, string loaderHash = StockLoaderHash, bool hasLoaderStock = false,
                long v1InstallerBytes = LegacyV1InstallerBytes, string v1InstallerHash = LegacyV1InstallerHash,
                long hostBytes = V1HostLegacyBytes, string hostHash = V1HostLegacyHash)
            {
                FormatVersion = 1;
                Label = label;
                CoreHash = coreHash;
                IndexBytes = indexBytes;
                PayloadBytes = payloadBytes;
                StarIndexBytesValue = StarIndexBytes;
                StarHashValue = StarHash;
                MapHashValue = MapHash;
                RangeAllMapsBytes = 2797075814;
                RangeExtraBytes = 1818042389;
                MapIndexBytes = 9616965;
                LoaderBytes = loaderBytes;
                LoaderHashValue = loaderHash;
                V1InstallerBytesValue = v1InstallerBytes;
                V1InstallerHashValue = v1InstallerHash;
                HostBytes = hostBytes;
                HostHashValue = hostHash;
                HasLoaderStock = hasLoaderStock;
                V2ArchivePayloads = null;
            }

            internal Edition(string label, string coreHash, long indexBytes, long starIndexBytes, string starHash, string mapHash,
                long rangeAllMapsBytes, long rangeExtraBytes, long mapIndexBytes,
                long loaderBytes, string loaderHash, bool hasLoaderStock, Fingerprint[] v2ArchivePayloads,
                long hostBytes = V1HostLegacyBytes, string hostHash = V1HostLegacyHash)
            {
                FormatVersion = 2;
                Label = label;
                CoreHash = coreHash;
                IndexBytes = indexBytes;
                PayloadBytes = 0;
                StarIndexBytesValue = starIndexBytes;
                StarHashValue = starHash;
                MapHashValue = mapHash;
                RangeAllMapsBytes = rangeAllMapsBytes;
                RangeExtraBytes = rangeExtraBytes;
                MapIndexBytes = mapIndexBytes;
                LoaderBytes = loaderBytes;
                LoaderHashValue = loaderHash;
                V1InstallerBytesValue = 0;
                V1InstallerHashValue = null;
                HostBytes = hostBytes;
                HostHashValue = hostHash;
                HasLoaderStock = hasLoaderStock;
                V2ArchivePayloads = v2ArchivePayloads;
            }

            internal string Identity { get { return OwnerHeader + CoreHash + "\n" + StarHashValue + "\n" + JoinHash + "\n"; } }
        }

        private static readonly Fingerprint[] NeonR2V2Payloads = {
            new Fingerprint(Installer, 490496, "3b9e86e61aeb270d131c49c4e4f0716e170819d92a45b4eda2c6ce00dadfc880"),
            new Fingerprint("zlib1.dll", 128488, "93e9243a44c29200eeacaf9658efe2558581770e4b11ca4b500e18e424a6e3b5"),
            new Fingerprint("LICENSE-zlib.txt", 1002, "e32ff4e00d9d94930537635291da39e7e612703334bf6fde8c7f1686fe8a45a2"),
            new Fingerprint(Join + ".sha256", 66, "20f81bcba1bdaa278193f1e61252b8a7f392ad8d8f7a310465e8ba434e158d9c"),
            new Fingerprint("liblzma-5.dll", 191836, "dc9edb9bd83b0371fe68d96cb3e70cd17b7a5aba958326a18f8210cb812432e9"),
            new Fingerprint("XZ-LICENSE.txt", 3835, "d57962464a9452ccd4ea1096b069266e5bc6716edcc17d566333a0e65ce0435f"),
            new Fingerprint("starpak-v2.index.xz", 75640, NeonR2StarHash),
            new Fingerprint("starpak-v2.xz", 4958373652, "5c92ab7cccbfb18934ee808722a349905ded18616730b17d2d79d0662bf75d69"),
            new Fingerprint("core-common.xz", 588473208, "5c734043128130306b4aa4d666613dc1922133c212fa236dfb4882f41b784668"),
            new Fingerprint("core-rpaks.xz", 217430996, "f71f766d78583bd75ad3d9dc746185cd2d1a926dc9276baecd9a1416967f2560"),
            new Fingerprint("core-misc.xz", 99173672, "129dcee69c39bb17687ccb62c3f8c723358a12d9a395390e8e781f94a07d74eb"),
            new Fingerprint("core-audio-cs.xz", 39528320, "3acdb2a31e55e7fb7b5c0e5b0ffab425f720ef8ea571c5225ce1bff0425c22a6"),
            new Fingerprint("core-audio-st.xz", 902329728, "c289c25c04242c1153ebc08995ed0fd6cafc7453bcf613ca8eb387a812547142"),
            new Fingerprint("map-store/range-s31maps.tsv.xz", 2919160, "e39314fdb68639962923083b376e6d4929940c62a9da71352745a76c339c60c7"),
            new Fingerprint("map-store/maps-order.xz", 2316856, "0aed34db22ac615f882e37e768f46ce01ca50b3b1ca12426c189d55bf98244db"),
            new Fingerprint("map-store/range-s31maps.extra", 654716, "1d3d57a985129de952f40aed44fe499e5769d8dba2b6338ca694872d1098c096"),
            new Fingerprint("map-store/maps-olympus.xz", 851117724, "45270b90237f4c1eadfcbae198170f628f1349c74c0dcffd9be906c07ed5659f"),
            new Fingerprint("map-store/maps-district.xz", 627730620, "7a1eed2e65ed8853b1cc93909ca5844429b316a67673e16d919a2167f2d090d0"),
            new Fingerprint("map-store/maps-canyonlands.xz", 564445912, "e618937a4dc235cb5e10d03faa640bedd075f5b8da44b07c6515b7c6a51fc878"),
            new Fingerprint("map-store/maps-tropic_island.xz", 468523096, "0b5f8943fb73d126708d76e1220b900a123414ec27b24110b337280674e8f402"),
            new Fingerprint("map-store/maps-divided_moon.xz", 389019440, "c42953a3f4d78e07dd350116cecf6044c4f14040dc088e8829cddc3fa1fa6fae"),
            new Fingerprint("map-store/maps-desertlands.xz", 266765220, "4b5bf9c4748787dea8f41eafe0fa28be9cf5fe3e27a92bdc98ae2fa993917f70")
        };

        private static readonly Fingerprint[] M1nNeonR2V2Payloads = {
            new Fingerprint(Installer, 490496, "3b9e86e61aeb270d131c49c4e4f0716e170819d92a45b4eda2c6ce00dadfc880"),
            new Fingerprint("zlib1.dll", 128488, "93e9243a44c29200eeacaf9658efe2558581770e4b11ca4b500e18e424a6e3b5"),
            new Fingerprint("LICENSE-zlib.txt", 1002, "e32ff4e00d9d94930537635291da39e7e612703334bf6fde8c7f1686fe8a45a2"),
            new Fingerprint(Join + ".sha256", 66, "20f81bcba1bdaa278193f1e61252b8a7f392ad8d8f7a310465e8ba434e158d9c"),
            new Fingerprint("liblzma-5.dll", 191836, "dc9edb9bd83b0371fe68d96cb3e70cd17b7a5aba958326a18f8210cb812432e9"),
            new Fingerprint("XZ-LICENSE.txt", 3835, "d57962464a9452ccd4ea1096b069266e5bc6716edcc17d566333a0e65ce0435f"),
            new Fingerprint("starpak-v2.index.xz", 75640, NeonR2StarHash),
            new Fingerprint("starpak-v2.xz", 4958373652, "5c92ab7cccbfb18934ee808722a349905ded18616730b17d2d79d0662bf75d69"),
            new Fingerprint("core-common.xz", 588473208, "5c734043128130306b4aa4d666613dc1922133c212fa236dfb4882f41b784668"),
            new Fingerprint("core-rpaks.xz", 217430996, "f71f766d78583bd75ad3d9dc746185cd2d1a926dc9276baecd9a1416967f2560"),
            new Fingerprint("core-misc.xz", 99620320, "7d0f4189b7c5e9ad58e954dbc1305d326aaea7df493f6d85350ced8005a54519"),
            new Fingerprint("core-audio-cs.xz", 39528320, "3acdb2a31e55e7fb7b5c0e5b0ffab425f720ef8ea571c5225ce1bff0425c22a6"),
            new Fingerprint("core-audio-st.xz", 902329728, "c289c25c04242c1153ebc08995ed0fd6cafc7453bcf613ca8eb387a812547142"),
            new Fingerprint("map-store/range-s31maps.tsv.xz", 2919160, "e39314fdb68639962923083b376e6d4929940c62a9da71352745a76c339c60c7"),
            new Fingerprint("map-store/maps-order.xz", 2316856, "0aed34db22ac615f882e37e768f46ce01ca50b3b1ca12426c189d55bf98244db"),
            new Fingerprint("map-store/range-s31maps.extra", 654716, "1d3d57a985129de952f40aed44fe499e5769d8dba2b6338ca694872d1098c096"),
            new Fingerprint("map-store/maps-olympus.xz", 851117724, "45270b90237f4c1eadfcbae198170f628f1349c74c0dcffd9be906c07ed5659f"),
            new Fingerprint("map-store/maps-district.xz", 627730620, "7a1eed2e65ed8853b1cc93909ca5844429b316a67673e16d919a2167f2d090d0"),
            new Fingerprint("map-store/maps-canyonlands.xz", 564445912, "e618937a4dc235cb5e10d03faa640bedd075f5b8da44b07c6515b7c6a51fc878"),
            new Fingerprint("map-store/maps-tropic_island.xz", 468523096, "0b5f8943fb73d126708d76e1220b900a123414ec27b24110b337280674e8f402"),
            new Fingerprint("map-store/maps-divided_moon.xz", 389019440, "c42953a3f4d78e07dd350116cecf6044c4f14040dc088e8829cddc3fa1fa6fae"),
            new Fingerprint("map-store/maps-desertlands.xz", 266765220, "4b5bf9c4748787dea8f41eafe0fa28be9cf5fe3e27a92bdc98ae2fa993917f70")
        };

        private static readonly Fingerprint[] M1nNeonR1V2Payloads = {
            new Fingerprint(Installer, 490496, "3b9e86e61aeb270d131c49c4e4f0716e170819d92a45b4eda2c6ce00dadfc880"),
            new Fingerprint("zlib1.dll", 128488, "93e9243a44c29200eeacaf9658efe2558581770e4b11ca4b500e18e424a6e3b5"),
            new Fingerprint("LICENSE-zlib.txt", 1002, "e32ff4e00d9d94930537635291da39e7e612703334bf6fde8c7f1686fe8a45a2"),
            new Fingerprint(Join + ".sha256", 66, "20f81bcba1bdaa278193f1e61252b8a7f392ad8d8f7a310465e8ba434e158d9c"),
            new Fingerprint("liblzma-5.dll", 191836, "dc9edb9bd83b0371fe68d96cb3e70cd17b7a5aba958326a18f8210cb812432e9"),
            new Fingerprint("XZ-LICENSE.txt", 3835, "d57962464a9452ccd4ea1096b069266e5bc6716edcc17d566333a0e65ce0435f"),
            new Fingerprint("starpak-v2.index.xz", 69976, NeonR1StarHash),
            new Fingerprint("starpak-v2.xz", 5471511500, "23c5d45dd8dbeaebee4da6ae8e75665b50718cea9b84967c3488e168806f5cf4"),
            new Fingerprint("core-common.xz", 604710372, "25a59ff2cd60292eebf0c4d29702863d6441a59170bfd91db416bf71510f8d72"),
            new Fingerprint("core-rpaks.xz", 296204640, "f6dbc82e2cfb8d0ced7d5a442905372423bb0fe25d57986ce99a73407aa41eb1"),
            new Fingerprint("core-misc.xz", 109307220, "c31c8c78d3330b7d94a7b4a7945487b1f958cb0aa170fd664e304de85e5ebc8f"),
            new Fingerprint("core-audio-cs.xz", 39528320, "3acdb2a31e55e7fb7b5c0e5b0ffab425f720ef8ea571c5225ce1bff0425c22a6"),
            new Fingerprint("core-audio-en.xz", 2588689200, "48728b1488101dc9b70e36e41f3050a5745e0d1ce101b4144069dc957a734c21"),
            new Fingerprint("core-audio-st.xz", 2389554164, "f1fed3581d656d043f41a406d29590b6b02f9d102ab9c9e39f85716330c116f8"),
            new Fingerprint("map-store/range-s31maps.tsv.xz", 3581600, "a47dbf71ed9eff4eb919531db47f64f56df15f9e9039ed7dd94ad306a8c6ba77"),
            new Fingerprint("map-store/maps-order.xz", 2007984, "565e1cb9fc5ed441538c2935d4c1b0bc8553c970fda7061f50d37c3f5b5328d2"),
            new Fingerprint("map-store/range-s31maps.extra", 1818042389, "467136baad3842ed91343134f17e95269379faf6edd1a651e2f18a95a0a1883c"),
            new Fingerprint("map-store/maps-olympus.xz", 407728428, "12f3833bd7c56a41ffbb354c62d2225de904e6ecca258319cc8cf954741f5cd2"),
            new Fingerprint("map-store/maps-district.xz", 342507560, "2184d66799f05f7f5a1c329dab06d797a001be00489cae1697ff2f56dd27fbac"),
            new Fingerprint("map-store/maps-canyonlands.xz", 154784772, "b605f47ffbbcc19d1af54f7b7304673715fbb9aee80caa7ea52c6097ddde2785"),
            new Fingerprint("map-store/maps-tropic_island.xz", 339339232, "32c2775efa51f0a4c4444356db12b9853892b57f57b0d38ea6b47c6bc1cb13f8"),
            new Fingerprint("map-store/maps-divided_moon.xz", 142274048, "0d1298d54ab1b28fb3df1b01ff15925441bc185511d169cfda07e5b81dac2f09"),
            new Fingerprint("map-store/maps-desertlands.xz", 123963724, "80b1e4e1b92d2cbe98b5052f0e6accaaac2e038588087912ffc599f37f63488d")
        };

        private static readonly Fingerprint[] V1NeonR3V2_20261202_Payloads = {
            new Fingerprint(Installer, V1FixedInstallerBytes, V1FixedInstallerHash),
            new Fingerprint("zlib1.dll", 128488, "93e9243a44c29200eeacaf9658efe2558581770e4b11ca4b500e18e424a6e3b5"),
            new Fingerprint("LICENSE-zlib.txt", 1002, "e32ff4e00d9d94930537635291da39e7e612703334bf6fde8c7f1686fe8a45a2"),
            new Fingerprint(Join + ".sha256", 66, "20f81bcba1bdaa278193f1e61252b8a7f392ad8d8f7a310465e8ba434e158d9c"),
            new Fingerprint("liblzma-5.dll", 191836, "dc9edb9bd83b0371fe68d96cb3e70cd17b7a5aba958326a18f8210cb812432e9"),
            new Fingerprint("XZ-LICENSE.txt", 3835, "d57962464a9452ccd4ea1096b069266e5bc6716edcc17d566333a0e65ce0435f"),
            new Fingerprint("starpak-v2.index.xz", 76812, NeonR3StarHash),
            new Fingerprint("starpak-v2.xz", 3392684620, "b63eea0cc83f6950378cfad4c54a67e885ca9108ccec43cc6fa032d4c132a388"),
            new Fingerprint("core-common.xz", 923056000, "518812108b4781c114100ec37f2d412217275b9f40074fbc521ff8c634e2ef3a"),
            new Fingerprint("core-rpaks.xz", 254211488, "1a7167f749e28260559f993ba004beb1a92fc8176ab6bdc31e439b903765b790"),
            new Fingerprint("core-misc.xz", 128231544, "62d9384f84f51aa78e19bd8a2b10fad4b93c826bd21c84ee14b550360a0b700c"),
            new Fingerprint("core-audio-cs.xz", 4491212, "73efff76031335b8379ba7edd9a332de181e5f6db1b3fbbd65135174b4854ca3"),
            new Fingerprint("core-audio-st.xz", 770147940, "bb7bbcc9347ecc6bb4c25d1ed4c8bacdf70486c2a2349587dcb61604569430f5"),
            new Fingerprint("core-listen-host.xz", 376847072, "f5d4a455fe5313dd44ab6da9243cea746da31e931550de15d7a0d931689bdbe0"),
            new Fingerprint("map-store/range-s31maps.tsv.xz", 460324, "a1633868e79a38a599f04746e352e105ac50f2f46d253f370e7a36cfe25a934d"),
            new Fingerprint("map-store/maps-order.xz", 414704, "4710a708298341f531f828f358cc3af66a0c6e8cec3bc3bb5bb1bde2f996ba42"),
            new Fingerprint("map-store/range-s31maps.extra", 654716, "1d3d57a985129de952f40aed44fe499e5769d8dba2b6338ca694872d1098c096"),
            new Fingerprint("map-store/maps-olympus.xz", 289053472, "d5e55cb471a22481a8a5e44c6302347ca5333b181df6f2b936ada533346202fb"),
            new Fingerprint("map-store/maps-district.xz", 281470440, "aeb8ae5803f6a7b6e15c81dcf66424ac05df5d6c0e84897bab3f21f47fed0a9d"),
            new Fingerprint("map-store/maps-canyonlands.xz", 342315532, "9f957f9d96233c88d25d3196c445e085fa0ebb97be2971e99ca08312edc6b7d5"),
            new Fingerprint("map-store/maps-divided_moon.xz", 275220692, "0bb1e937c8d4645462afc33b07ab6981f460261da8f295ffb8ff25dc217c770f"),
            new Fingerprint("map-store/maps-desertlands.xz", 278860252, "04710f665acf957bceacabbca76ba764d19755ae0f05e940ffab8a6dbbec6f59")
        };

        private static readonly Fingerprint[] V1NeonR3V2Payloads = {
            new Fingerprint(Installer, M1oInstallerBytes, M1oInstallerHash),
            new Fingerprint("zlib1.dll", 128488, "93e9243a44c29200eeacaf9658efe2558581770e4b11ca4b500e18e424a6e3b5"),
            new Fingerprint("LICENSE-zlib.txt", 1002, "e32ff4e00d9d94930537635291da39e7e612703334bf6fde8c7f1686fe8a45a2"),
            new Fingerprint(Join + ".sha256", 66, "20f81bcba1bdaa278193f1e61252b8a7f392ad8d8f7a310465e8ba434e158d9c"),
            new Fingerprint("liblzma-5.dll", 191836, "dc9edb9bd83b0371fe68d96cb3e70cd17b7a5aba958326a18f8210cb812432e9"),
            new Fingerprint("XZ-LICENSE.txt", 3835, "d57962464a9452ccd4ea1096b069266e5bc6716edcc17d566333a0e65ce0435f"),
            new Fingerprint("starpak-v2.index.xz", 76812, NeonR3StarHash),
            new Fingerprint("starpak-v2.xz", 3392684620, "b63eea0cc83f6950378cfad4c54a67e885ca9108ccec43cc6fa032d4c132a388"),
            new Fingerprint("core-common.xz", 923056000, "518812108b4781c114100ec37f2d412217275b9f40074fbc521ff8c634e2ef3a"),
            new Fingerprint("core-rpaks.xz", 254211488, "1a7167f749e28260559f993ba004beb1a92fc8176ab6bdc31e439b903765b790"),
            new Fingerprint("core-misc.xz", 127870204, "40ec1b0e3885e9cf2437db8ec3c7e8a93bc95efb9f6400f8dffd681d84f0be63"),
            new Fingerprint("core-audio-cs.xz", 4491212, "73efff76031335b8379ba7edd9a332de181e5f6db1b3fbbd65135174b4854ca3"),
            new Fingerprint("core-audio-st.xz", 770147940, "bb7bbcc9347ecc6bb4c25d1ed4c8bacdf70486c2a2349587dcb61604569430f5"),
            new Fingerprint("core-listen-host.xz", 376847072, "f5d4a455fe5313dd44ab6da9243cea746da31e931550de15d7a0d931689bdbe0"),
            new Fingerprint("map-store/range-s31maps.tsv.xz", 460324, "a1633868e79a38a599f04746e352e105ac50f2f46d253f370e7a36cfe25a934d"),
            new Fingerprint("map-store/maps-order.xz", 414704, "4710a708298341f531f828f358cc3af66a0c6e8cec3bc3bb5bb1bde2f996ba42"),
            new Fingerprint("map-store/range-s31maps.extra", 654716, "1d3d57a985129de952f40aed44fe499e5769d8dba2b6338ca694872d1098c096"),
            new Fingerprint("map-store/maps-olympus.xz", 289053472, "d5e55cb471a22481a8a5e44c6302347ca5333b181df6f2b936ada533346202fb"),
            new Fingerprint("map-store/maps-district.xz", 281470440, "aeb8ae5803f6a7b6e15c81dcf66424ac05df5d6c0e84897bab3f21f47fed0a9d"),
            new Fingerprint("map-store/maps-canyonlands.xz", 342315532, "9f957f9d96233c88d25d3196c445e085fa0ebb97be2971e99ca08312edc6b7d5"),
            new Fingerprint("map-store/maps-divided_moon.xz", 275220692, "0bb1e937c8d4645462afc33b07ab6981f460261da8f295ffb8ff25dc217c770f"),
            new Fingerprint("map-store/maps-desertlands.xz", 278860252, "04710f665acf957bceacabbca76ba764d19755ae0f05e940ffab8a6dbbec6f59")
        };

        private static readonly Fingerprint[] M1oNeonR3V2Payloads = {
            new Fingerprint(Installer, M1oInstallerBytes, M1oInstallerHash),
            new Fingerprint("zlib1.dll", 128488, "93e9243a44c29200eeacaf9658efe2558581770e4b11ca4b500e18e424a6e3b5"),
            new Fingerprint("LICENSE-zlib.txt", 1002, "e32ff4e00d9d94930537635291da39e7e612703334bf6fde8c7f1686fe8a45a2"),
            new Fingerprint(Join + ".sha256", 66, "20f81bcba1bdaa278193f1e61252b8a7f392ad8d8f7a310465e8ba434e158d9c"),
            new Fingerprint("liblzma-5.dll", 191836, "dc9edb9bd83b0371fe68d96cb3e70cd17b7a5aba958326a18f8210cb812432e9"),
            new Fingerprint("XZ-LICENSE.txt", 3835, "d57962464a9452ccd4ea1096b069266e5bc6716edcc17d566333a0e65ce0435f"),
            new Fingerprint("starpak-v2.index.xz", 76812, NeonR3StarHash),
            new Fingerprint("starpak-v2.xz", 3392684620, "b63eea0cc83f6950378cfad4c54a67e885ca9108ccec43cc6fa032d4c132a388"),
            new Fingerprint("core-common.xz", 923056000, "518812108b4781c114100ec37f2d412217275b9f40074fbc521ff8c634e2ef3a"),
            new Fingerprint("core-rpaks.xz", 254211488, "1a7167f749e28260559f993ba004beb1a92fc8176ab6bdc31e439b903765b790"),
            new Fingerprint("core-misc.xz", 86837104, "a481e658f59d981acc700380eb0c2525bfce5bf36475ebac96a34b112095c255"),
            new Fingerprint("core-audio-cs.xz", 4491212, "73efff76031335b8379ba7edd9a332de181e5f6db1b3fbbd65135174b4854ca3"),
            new Fingerprint("core-audio-st.xz", 770147940, "bb7bbcc9347ecc6bb4c25d1ed4c8bacdf70486c2a2349587dcb61604569430f5"),
            new Fingerprint("core-listen-host.xz", 376847072, "f5d4a455fe5313dd44ab6da9243cea746da31e931550de15d7a0d931689bdbe0"),
            new Fingerprint("map-store/range-s31maps.tsv.xz", 460324, "a1633868e79a38a599f04746e352e105ac50f2f46d253f370e7a36cfe25a934d"),
            new Fingerprint("map-store/maps-order.xz", 414704, "4710a708298341f531f828f358cc3af66a0c6e8cec3bc3bb5bb1bde2f996ba42"),
            new Fingerprint("map-store/range-s31maps.extra", 654716, "1d3d57a985129de952f40aed44fe499e5769d8dba2b6338ca694872d1098c096"),
            new Fingerprint("map-store/maps-olympus.xz", 289053472, "d5e55cb471a22481a8a5e44c6302347ca5333b181df6f2b936ada533346202fb"),
            new Fingerprint("map-store/maps-district.xz", 281470440, "aeb8ae5803f6a7b6e15c81dcf66424ac05df5d6c0e84897bab3f21f47fed0a9d"),
            new Fingerprint("map-store/maps-canyonlands.xz", 342315532, "9f957f9d96233c88d25d3196c445e085fa0ebb97be2971e99ca08312edc6b7d5"),
            new Fingerprint("map-store/maps-divided_moon.xz", 275220692, "0bb1e937c8d4645462afc33b07ab6981f460261da8f295ffb8ff25dc217c770f"),
            new Fingerprint("map-store/maps-desertlands.xz", 278860252, "04710f665acf957bceacabbca76ba764d19755ae0f05e940ffab8a6dbbec6f59")
        };

        private static readonly Fingerprint[] M1oNeonR3SixMapV2Payloads = {
            new Fingerprint(Installer, M1oInstallerBytes, M1oInstallerHash),
            new Fingerprint("zlib1.dll", 128488, "93e9243a44c29200eeacaf9658efe2558581770e4b11ca4b500e18e424a6e3b5"),
            new Fingerprint("LICENSE-zlib.txt", 1002, "e32ff4e00d9d94930537635291da39e7e612703334bf6fde8c7f1686fe8a45a2"),
            new Fingerprint(Join + ".sha256", 66, "20f81bcba1bdaa278193f1e61252b8a7f392ad8d8f7a310465e8ba434e158d9c"),
            new Fingerprint("liblzma-5.dll", 191836, "dc9edb9bd83b0371fe68d96cb3e70cd17b7a5aba958326a18f8210cb812432e9"),
            new Fingerprint("XZ-LICENSE.txt", 3835, "d57962464a9452ccd4ea1096b069266e5bc6716edcc17d566333a0e65ce0435f"),
            new Fingerprint("starpak-v2.index.xz", 80644, NeonR3SixMapStarHash),
            new Fingerprint("starpak-v2.xz", 4159812260, "38bfc58ff3c5f8d4c60597b98fdba1c9f9149eb1bc49c04454eb555bbc828aa0"),
            new Fingerprint("core-common.xz", 923056000, "518812108b4781c114100ec37f2d412217275b9f40074fbc521ff8c634e2ef3a"),
            new Fingerprint("core-rpaks.xz", 285847108, "e2811c32d39ebab859c261b83b73841bcb90308f4f646cab05c112b910516d81"),
            new Fingerprint("core-misc.xz", 86837104, "a481e658f59d981acc700380eb0c2525bfce5bf36475ebac96a34b112095c255"),
            new Fingerprint("core-audio-cs.xz", 4491212, "73efff76031335b8379ba7edd9a332de181e5f6db1b3fbbd65135174b4854ca3"),
            new Fingerprint("core-audio-st.xz", 770147940, "bb7bbcc9347ecc6bb4c25d1ed4c8bacdf70486c2a2349587dcb61604569430f5"),
            new Fingerprint("core-listen-host.xz", 472501512, "03b1b8dc32a5da6b6a3413cfcc7e51f5255b37acece8d59427c8dfe03fb46811"),
            new Fingerprint("map-store/range-s31maps.tsv.xz", 565420, "81ad882439d4041552ebd5ab2c2bf515e8ec08d53a22fa770af24c1bc7e1c71c"),
            new Fingerprint("map-store/maps-order.xz", 510452, "5fedbb918199c817bba52c2fa8e0dd70c83f0b88f0607bc526b45d1b1839e88c"),
            new Fingerprint("map-store/range-s31maps.extra", 654716, "1d3d57a985129de952f40aed44fe499e5769d8dba2b6338ca694872d1098c096"),
            new Fingerprint("map-store/maps-olympus.xz", 289053472, "d5e55cb471a22481a8a5e44c6302347ca5333b181df6f2b936ada533346202fb"),
            new Fingerprint("map-store/maps-district.xz", 281470440, "aeb8ae5803f6a7b6e15c81dcf66424ac05df5d6c0e84897bab3f21f47fed0a9d"),
            new Fingerprint("map-store/maps-canyonlands.xz", 342315532, "9f957f9d96233c88d25d3196c445e085fa0ebb97be2971e99ca08312edc6b7d5"),
            new Fingerprint("map-store/maps-tropic_island.xz", 296413972, "b5d26d87ea3d677a6a5f3867e0404d02c6916275ed409633b3df7fcc4ca3fa83"),
            new Fingerprint("map-store/maps-divided_moon.xz", 275220692, "0bb1e937c8d4645462afc33b07ab6981f460261da8f295ffb8ff25dc217c770f"),
            new Fingerprint("map-store/maps-desertlands.xz", 278860252, "04710f665acf957bceacabbca76ba764d19755ae0f05e940ffab8a6dbbec6f59")
        };

        private static readonly Fingerprint[] M1oNeonR1V2Payloads = {
            new Fingerprint(Installer, M1oInstallerBytes, M1oInstallerHash),
            new Fingerprint("zlib1.dll", 128488, "93e9243a44c29200eeacaf9658efe2558581770e4b11ca4b500e18e424a6e3b5"),
            new Fingerprint("LICENSE-zlib.txt", 1002, "e32ff4e00d9d94930537635291da39e7e612703334bf6fde8c7f1686fe8a45a2"),
            new Fingerprint(Join + ".sha256", 66, "20f81bcba1bdaa278193f1e61252b8a7f392ad8d8f7a310465e8ba434e158d9c"),
            new Fingerprint("liblzma-5.dll", 191836, "dc9edb9bd83b0371fe68d96cb3e70cd17b7a5aba958326a18f8210cb812432e9"),
            new Fingerprint("XZ-LICENSE.txt", 3835, "d57962464a9452ccd4ea1096b069266e5bc6716edcc17d566333a0e65ce0435f"),
            new Fingerprint("starpak-v2.index.xz", 69976, NeonR1StarHash),
            new Fingerprint("starpak-v2.xz", 5471511500, "23c5d45dd8dbeaebee4da6ae8e75665b50718cea9b84967c3488e168806f5cf4"),
            new Fingerprint("core-common.xz", 604710372, "25a59ff2cd60292eebf0c4d29702863d6441a59170bfd91db416bf71510f8d72"),
            new Fingerprint("core-rpaks.xz", 296204640, "f6dbc82e2cfb8d0ced7d5a442905372423bb0fe25d57986ce99a73407aa41eb1"),
            new Fingerprint("core-misc.xz", 119014256, "998f918515396bcc78131d89c759fbd7a098aa18482fe77f9b23cf891458170c"),
            new Fingerprint("core-audio-cs.xz", 39528320, "3acdb2a31e55e7fb7b5c0e5b0ffab425f720ef8ea571c5225ce1bff0425c22a6"),
            new Fingerprint("core-audio-en.xz", 2588689200, "48728b1488101dc9b70e36e41f3050a5745e0d1ce101b4144069dc957a734c21"),
            new Fingerprint("core-audio-st.xz", 2389554164, "f1fed3581d656d043f41a406d29590b6b02f9d102ab9c9e39f85716330c116f8"),
            new Fingerprint("core-listen-host.xz", 1056894104, "c106903826cd284e329984321234d6c12e26e335ccbf0b5532f0186fc1f0136e"),
            new Fingerprint("map-store/range-s31maps.tsv.xz", 3581600, "a47dbf71ed9eff4eb919531db47f64f56df15f9e9039ed7dd94ad306a8c6ba77"),
            new Fingerprint("map-store/maps-order.xz", 2007984, "565e1cb9fc5ed441538c2935d4c1b0bc8553c970fda7061f50d37c3f5b5328d2"),
            new Fingerprint("map-store/range-s31maps.extra", 1818042389, "467136baad3842ed91343134f17e95269379faf6edd1a651e2f18a95a0a1883c"),
            new Fingerprint("map-store/maps-olympus.xz", 407728428, "12f3833bd7c56a41ffbb354c62d2225de904e6ecca258319cc8cf954741f5cd2"),
            new Fingerprint("map-store/maps-district.xz", 342507560, "2184d66799f05f7f5a1c329dab06d797a001be00489cae1697ff2f56dd27fbac"),
            new Fingerprint("map-store/maps-canyonlands.xz", 154784772, "b605f47ffbbcc19d1af54f7b7304673715fbb9aee80caa7ea52c6097ddde2785"),
            new Fingerprint("map-store/maps-tropic_island.xz", 339339232, "32c2775efa51f0a4c4444356db12b9853892b57f57b0d38ea6b47c6bc1cb13f8"),
            new Fingerprint("map-store/maps-divided_moon.xz", 142274048, "0d1298d54ab1b28fb3df1b01ff15925441bc185511d169cfda07e5b81dac2f09"),
            new Fingerprint("map-store/maps-desertlands.xz", 123963724, "80b1e4e1b92d2cbe98b5052f0e6accaaac2e038588087912ffc599f37f63488d")
        };

        // Published legacy + M1-N + M1-O (Local Listen Host + Firing Range + Reaper 2.0 + R5M V1.0) receipts.
        private static readonly Edition[] Editions = {
            new Edition("S30.1 J28 Neon R3 · 7.3GB 极限版（2026-12-02 · 双持BR + 10 Mod + 120Hz 私房/联机）",
                "d900531aff5d4c624f65fb050c19c2b6a92e240ffa3a7c5f9373c51045d00888", 231881,
                76812, NeonR3StarHash, NeonR3MapHash,
                1884157453, 654716, 1103556,
                V1Reaper20261202LoaderBytes, V1Reaper20261202LoaderHash, true, V1NeonR3V2_20261202_Payloads,
                V1Host20261202Bytes, V1Host20261202Hash),
            new Edition("S30.1 J28 C2.1 B · 全语音", "1bde95a7a9851a6d7c77f2a1ffdf4ef028137a1a94281018505353d6b1495966", 697854, 7837581743),
            new Edition("S30.1 J28 B · 语音极简版", "0fafe4f5d1c68b298ddaf34eebab31a303f34b0564ee64a087f8dff5d7393f60", 598661, 4654271680),
            new Edition("S30.1 J28 Neon R2 · 9.98GB 精简中文基线",
                "8c88cc8efb8aa51f9bd3de9d196424330e224fdb4a1d9f6bd50a1c6ae37d188b", 193862,
                75640, NeonR2StarHash, NeonR2MapHash,
                4622612670, 654716, 8198692,
                156672, NeonR2LoaderHash, true, NeonR2V2Payloads),
            new Edition("S30.1 J28 Neon R2 · 内置 Reaper + R5M",
                "048579b3a829028370260f3a55a759f57468fcce5e3b4ddf46bf22186c9edf70", 196911,
                75640, NeonR2StarHash, NeonR2MapHash,
                4622612670, 654716, 8198692,
                ReaperLoaderBytes, ReaperLoaderHash, true, M1nNeonR2V2Payloads),
            new Edition("S30.1 J28 Neon R1 · 全语音主版（内置 Reaper + R5M）",
                "6586d2c9562fa5ce3bdb8537a7f40a155b16b22612a78ca332bfef368954e123", 200381,
                69976, NeonR1StarHash, MapHash,
                2797075814, 1818042389, 9616965,
                ReaperLoaderBytes, ReaperLoaderHash, true, M1nNeonR1V2Payloads),
            new Edition("S30.1 J28 C2.1 B · 全语音（内置 Reaper + R5M）",
                "94a34c307fb5b6be6a512668366f3b3bc1b0ac9073a18edc7150ece3cda15fcb", 702918, 7840231969,
                ReaperLoaderBytes, ReaperLoaderHash, true),
            new Edition("S30.1 J28 B · 语音极简版（内置 Reaper + R5M）",
                "b93ae0a55e26f1130ced3a4b30079cf9cdc4bfae161d25f38e1bde49e2278658", 603750, 4656921926,
                ReaperLoaderBytes, ReaperLoaderHash, true),
            new Edition("S30.1 J28 Neon R3 · 7.3GB 极限版（本地私房 + 靶场 + 双持BR + R5M V1.0）",
                "10898bb75e5b2b6872ea22c58029309ade472a8c8abb2625a103d46d36dd3746", 222142,
                76812, NeonR3StarHash, NeonR3MapHash,
                1884157453, 654716, 1103556,
                V1ReaperLoaderBytes, V1ReaperLoaderHash, true, V1NeonR3V2Payloads),
            new Edition("S30.1 J28 Neon R3 · 7GB 极限版（本地私房 + 靶场 + R5M V1.0）",
                "9cc343031fefede44cf6adf67d81e95a2823176bee4fae85db4673a80dbcea29", 216704,
                76812, NeonR3StarHash, NeonR3MapHash,
                1884157453, 654716, 1103556,
                M1oReaperLoaderBytes, M1oReaperLoaderHash, true, M1oNeonR3V2Payloads),
            new Edition("S30.1 J28 Neon R3 · 6 图完整版（本地私房 + 靶场 + R5M V1.0）",
                "4a2500c91b7ca9ea7c1edcd3567314127d19c07c79b1d21ca5e525eff3692c25", 217169,
                80644, NeonR3SixMapStarHash, NeonR3SixMapMapHash,
                2292923646, 654716, 1359437,
                M1oReaperLoaderBytes, M1oReaperLoaderHash, true, M1oNeonR3SixMapV2Payloads),
            new Edition("S30.1 J28 Neon R1 · 全语音主版（本地私房 + 靶场 + R5M V1.0）",
                "c910be1f64f80519e7b143a538bf8d36c60014ce7300dbeb76f770f56a9d54eb", 218475,
                69976, NeonR1StarHash, MapHash,
                2797075814, 1818042389, 9616965,
                M1oReaperLoaderBytes, M1oReaperLoaderHash, true, M1oNeonR1V2Payloads),
            new Edition("S30.1 J28 C2.1 B · 全语音（本地私房 + 靶场 + R5M V1.0）",
                "013b2949f50e826ec73b7c19a2663017cfd962bc50997cd361f3048ee2fad58c", 862810, 9231891555,
                M1oReaperLoaderBytes, M1oReaperLoaderHash, true, M1oInstallerBytes, M1oInstallerHash),
            new Edition("S30.1 J28 B · 语音极简版（本地私房 + 靶场 + R5M V1.0）",
                "ed5a4174e6d71c74e9f65851887aa16bc638c913bafe83ca626f3cb35f0abd18", 763757, 6048581529,
                M1oReaperLoaderBytes, M1oReaperLoaderHash, true, M1oInstallerBytes, M1oInstallerHash)
        };

        private static readonly Fingerprint[] Runtime = {
            new Fingerprint(Join, 23552, JoinHash),
            new Fingerprint(Host, V1HostLegacyBytes, V1HostLegacyHash),
            new Fingerprint("libzstd.dll", 1218273, "b95c223a9548a9ecf51377c962e0bc8f0c51eb0c6f67a296dbc885996f0dd40d"),
            new Fingerprint("Zstandard-LICENSE.txt", 1549, "7055266497633c9025b777c78eb7235af13922117480ed5c674677adc381c9d8")
        };

        private static Fingerprint[] RuntimeFor(Edition edition)
        {
            return new[] {
                Runtime[0],
                new Fingerprint(Host, edition.HostBytes, edition.HostHashValue),
                Runtime[2],
                Runtime[3]
            };
        }
        private const long ClientS30R5mBannerBytes = 2727424;
        private const string ClientS30R5mBannerHash = "9cc226764decef537700d710abc6e42636ceaf2fc18c2e5a9e11847730fb3b7d";
        private const string ClientS30NoirConsoleHash = "5649ae8155947656657ad1214ea8bc3470618c2b8184040e3ea3943735651bac";
        private const long ServerDllR5mBannerBytes = 9251840;
        private const string ServerDllR5mBannerHash = "6f0fab98ec4658b0aec03e9d205c76504cbf043a08dc35f2740c61217da74371";
        private static readonly Fingerprint[] Installed = {
            new Fingerprint(Game, 42933248, "e9ec136e3e87f6535f2acf2d4be2ae56e847f471c5865a89e7bf9d6c1f29b87a"),
            new Fingerprint("loader.dll", 202752, "8ada8479cdb433f3815a3d295d134043a81a1dccf1eb984a68cf57991a5b044f"),
            new Fingerprint("client_s30.dll", 2727424, "c687c44a47463ce082fe5c47790a0174deed9c30f4f841acb9038f10715d2756")
        };
        private static readonly Fingerprint[] ArchiveRuntime = {
            new Fingerprint(Installer, 351744, "59ceb9f7f7b7e7276fa612bf895a2dbd18a884a5b9aee87b01c614ead79bd143"),
            new Fingerprint("zlib1.dll", 128488, "93e9243a44c29200eeacaf9658efe2558581770e4b11ca4b500e18e424a6e3b5"),
            new Fingerprint("LICENSE-zlib.txt", 1002, "e32ff4e00d9d94930537635291da39e7e612703334bf6fde8c7f1686fe8a45a2"),
            new Fingerprint(Join + ".sha256", 66, "20f81bcba1bdaa278193f1e61252b8a7f392ad8d8f7a310465e8ba434e158d9c"),
            new Fingerprint(StarIndex, StarIndexBytes, StarHash)
        };
        private static readonly Fingerprint[] MapRuntime = {
            new Fingerprint("range-allmaps.bin", 2797075814, null),
            new Fingerprint("range-s31maps.extra", 1818042389, null),
            new Fingerprint(MapIndex, 9616965, MapHash)
        };

        internal static bool HasNativeInstaller(Release release)
        {
            return release.Files.Exists(file => PathComparer.Equals(file.Path, Installer));
        }

        internal static void PreflightRelease(Release release)
        {
            if (!HasNativeInstaller(release)) return;
            // Feed has verified the signature and canonicalized the file list. Check the
            // native adapter before copying large payloads or opening the destination.
            var files = new Dictionary<string, Payload>(PathComparer);
            foreach (Payload file in release.Files) files.Add(file.Path, file);
            Payload core;
            if (!files.TryGetValue(CoreIndex, out core)) throw UnsupportedRelease(CoreIndex);
            Edition edition = FindArchiveEdition(core.Size, core.Sha256);
            if (edition == null) throw UnsupportedRelease(CoreIndex);
            files.Remove(CoreIndex);
            foreach (Fingerprint file in RuntimeFor(edition)) CheckReleaseFile(files, file.Name, file.Bytes, file.Hash);
            if (edition.FormatVersion == 1)
            {
                CheckReleaseFile(files, CorePayload, edition.PayloadBytes, null);
                CheckReleaseFile(files, StarPayload, StarPayloadBytes, null);
                CheckReleaseFile(files, Installer, edition.V1InstallerBytesValue, edition.V1InstallerHashValue);
                foreach (Fingerprint file in ArchiveRuntime)
                    if (!PathComparer.Equals(file.Name, Installer))
                        CheckReleaseFile(files, file.Name, file.Bytes, file.Hash);
                foreach (Fingerprint file in MapRuntime) CheckReleaseFile(files, Store + "/" + file.Name, file.Bytes, file.Hash);
                files.Remove(ArchiveNote);
            }
            else
            {
                foreach (Fingerprint file in edition.V2ArchivePayloads) CheckReleaseFile(files, file.Name, file.Bytes, file.Hash);
                files.Remove(ArchiveNoteV2);
            }
            foreach (string unexpected in files.Keys) throw UnsupportedRelease(unexpected);
        }

        private static void CheckReleaseFile(Dictionary<string, Payload> files, string path, long bytes, string hash)
        {
            Payload file;
            if (!files.TryGetValue(path, out file) || file.Size != bytes ||
                (hash != null && !PathComparer.Equals(hash, file.Sha256))) throw UnsupportedRelease(path);
            files.Remove(path);
        }

        private static InvalidDataException UnsupportedRelease(string path)
        {
            return new InvalidDataException("当前启动器尚未支持此载体（" + path + "）。请先更新启动器。");
        }

        private const long FastCacheThresholdBytes = 10L * 1024L * 1024L;

        public static string Inspect(string root)
        {
            return InspectVerifiedRoot(LocalDirectory(root, false, true), null);
        }

        public static string InspectFast(string root)
        {
            string canonical = LocalDirectory(root, false, true);
            FastVerifyCache cache = FastVerifyCache.Load(canonical);
            string edition = InspectVerifiedRoot(canonical, cache);
            cache.SaveBestEffort();
            return edition;
        }

        private static SignedHotfixOverrides LoadHotfixOverrides(string root)
        {
            try
            {
                return GameHotfix.TryLoadVerifiedLocalOverrides(root, LauncherService.ReadPublicKey());
            }
            catch (Exception)
            {
                return null;
            }
        }

        private static void VerifyFileOrHotfix(string root, string relPath, long baseBytes, string baseHash, SignedHotfixOverrides overrides, FastVerifyCache cache = null)
        {
            SignedHotfixOverrideEntry ov;
            string norm = relPath.Replace('\\', '/');
            if (overrides != null && overrides.Files != null && overrides.Files.TryGetValue(norm, out ov))
            {
                VerifyFile(Path.Combine(root, norm.Replace('/', '\\')), ov.Size, ov.Sha256, cache);
                return;
            }
            VerifyFile(Path.Combine(root, norm.Replace('/', '\\')), baseBytes, baseHash, cache);
        }

        private static void VerifyClientS30OrHotfix(string root, SignedHotfixOverrides overrides, FastVerifyCache cache = null)
        {
            SignedHotfixOverrideEntry ov;
            if (overrides != null && overrides.Files != null && overrides.Files.TryGetValue(Installed[2].Name, out ov))
            {
                VerifyFile(Path.Combine(root, Installed[2].Name), ov.Size, ov.Sha256, cache);
                return;
            }
            string fullPath = Path.Combine(root, Installed[2].Name);
            if (TryVerifyFile(fullPath, ClientS30R5mBannerBytes, ClientS30R5mBannerHash, cache) ||
                TryVerifyFile(fullPath, ClientS30R5mBannerBytes, ClientS30NoirConsoleHash, cache))
                return;
            VerifyFile(fullPath, Installed[2].Bytes, Installed[2].Hash, cache);
        }

        private static bool TryVerifyHotfixOverride(string root, string relPath, SignedHotfixOverrides overrides, FastVerifyCache cache = null)
        {
            SignedHotfixOverrideEntry ov;
            string norm = relPath.Replace('\\', '/');
            if (overrides == null || overrides.Files == null || !overrides.Files.TryGetValue(norm, out ov))
                return false;
            return TryVerifyFile(Path.Combine(root, norm.Replace('/', '\\')), ov.Size, ov.Sha256, cache);
        }

        private static string InspectVerifiedRoot(string root, FastVerifyCache cache = null)
        {
            string markerPath = Path.Combine(root, InstallMarker);
            if (!Exists(markerPath))
                return InspectFullS30Root(root, cache);
            string marker = ReadMarker(markerPath);
            Edition edition = Array.Find(Editions, item => item.Identity == marker);
            if (edition == null)
                throw new InvalidDataException("选择已验证的 S30.1 J28 赛事客户端目录。");
            string markerHash = Hash(Encoding.ASCII.GetBytes(marker));
            string binding = MapHeader + DirectoryIdentity(root) + "\n" + markerHash + "\n" + edition.MapHashValue + "\n";
            string mapMarkerPath = Path.Combine(root, MapMarker);
            string actualBinding = Exists(mapMarkerPath) ? ReadMarker(mapMarkerPath) : String.Empty;
            bool needRebind = actualBinding != binding;
            if (needRebind)
            {
                bool portableMaterialized = IsPortableMaterialized(root, edition, markerHash, actualBinding);
                bool movedSameEdition = CanRebindMovedInstall(edition, markerHash, actualBinding);
                if (!portableMaterialized && !movedSameEdition)
                    throw new InvalidDataException("地图库绑定与这份物理安装不匹配，请用原生安装器重新安装。");
            }
            SignedHotfixOverrides overrides = LoadHotfixOverrides(root);
            CheckDirectory(Path.Combine(root, "paks"));
            CheckDirectory(Path.Combine(root, "paks", "Win64"));
            foreach (Fingerprint f in RuntimeFor(edition))
                VerifyFileOrHotfix(root, f.Name, f.Bytes, f.Hash, overrides, cache);
            VerifyFileOrHotfix(root, Installed[0].Name, Installed[0].Bytes, Installed[0].Hash, overrides, cache);
            VerifyFileOrHotfix(root, "loader.dll", edition.LoaderBytes, edition.LoaderHashValue, overrides, cache);
            VerifyClientS30OrHotfix(root, overrides, cache);
            if (edition.HasLoaderStock)
                VerifyFileOrHotfix(root, "loader_stock.dll", 202752, StockLoaderHash, overrides, cache);
            VerifyMapStore(root, edition, allowMaterializedWithoutAllMaps: true, overrides: overrides, cache: cache);
            if (needRebind)
                TryWriteAsciiFile(mapMarkerPath, binding);
            return edition.Label;
        }

        private static bool TryVerifyFile(string path, long bytes, string hash, FastVerifyCache cache = null)
        {
            if (!Exists(path)) return false;
            try { VerifyFile(path, bytes, hash, cache); return true; }
            catch (InvalidDataException) { return false; }
            catch (Win32Exception) { return false; }
            catch (IOException) { return false; }
            catch (UnauthorizedAccessException) { return false; }
            catch (InvalidOperationException) { return false; }
        }

        private static string InspectFullS30Root(string root, FastVerifyCache cache = null)
        {
            SignedHotfixOverrides overrides = LoadHotfixOverrides(root);
            CheckDirectory(Path.Combine(root, "paks"));
            CheckDirectory(Path.Combine(root, "paks", "Win64"));
            CheckDirectory(Path.Combine(root, "reaper"));
            VerifyFileOrHotfix(root, Installed[0].Name, Installed[0].Bytes, Installed[0].Hash, overrides, cache);
            VerifyClientS30OrHotfix(root, overrides, cache);
            VerifyFileOrHotfix(root, "loader_stock.dll", 202752, StockLoaderHash, overrides, cache);
            bool v1Reaper = (TryVerifyHotfixOverride(root, "loader.dll", overrides, cache)
                    || TryVerifyFile(Path.Combine(root, "loader.dll"), V1Reaper20261202LoaderBytes, V1Reaper20261202LoaderHash, cache)
                    || TryVerifyFile(Path.Combine(root, "loader.dll"), V1ReaperLoaderBytes, V1ReaperLoaderHash, cache))
                && (TryVerifyHotfixOverride(root, "reaper/reaper_host_core.dll", overrides, cache)
                    || TryVerifyFile(Path.Combine(root, "reaper", "reaper_host_core.dll"), V1UnifiedReaperHostCoreBytes, V1UnifiedReaperHostCoreHash, cache)
                    || TryVerifyFile(Path.Combine(root, "reaper", "reaper_host_core.dll"), V1ReaperHostCoreBytes, V1ReaperHostCoreHash, cache))
                && (TryVerifyHotfixOverride(root, "reaper/reaper_ctl.exe", overrides, cache)
                    || TryVerifyFile(Path.Combine(root, "reaper", "reaper_ctl.exe"), V1Reaper20261202CtlBytes, V1Reaper20261202CtlHash, cache)
                    || TryVerifyFile(Path.Combine(root, "reaper", "reaper_ctl.exe"), V1ReaperCtlBytes, V1ReaperCtlHash, cache));
            bool m1oReaper = !v1Reaper
                && TryVerifyFile(Path.Combine(root, "loader.dll"), M1oReaperLoaderBytes, M1oReaperLoaderHash, cache)
                && TryVerifyFile(Path.Combine(root, "reaper", "reaper_host_core.dll"), M1oReaperHostCoreBytes, M1oReaperHostCoreHash, cache)
                && TryVerifyFile(Path.Combine(root, "reaper", "reaper_ctl.exe"), M1oReaperCtlBytes, M1oReaperCtlHash, cache);
            if (!v1Reaper && !m1oReaper)
            {
                VerifyFileOrHotfix(root, "loader.dll", ReaperLoaderBytes, ReaperLoaderHash, overrides, cache);
                VerifyFileOrHotfix(root, "reaper/reaper_host_core.dll", ReaperHostCoreBytes, ReaperHostCoreHash, overrides, cache);
                VerifyFileOrHotfix(root, "reaper/reaper_ctl.exe", ReaperCtlBytes, ReaperCtlHash, overrides, cache);
            }
            if (!Exists(Path.Combine(root, "r5apex_listen_host.dll")))
                throw new InvalidDataException("完整 S30.1 社区版缺少 r5apex_listen_host.dll。");
            if (v1Reaper) return "S30.1 J28 完整社区版 · 双持BR + 本地私房 + 靶场 + R5M V1.0";
            return m1oReaper ? "S30.1 J28 完整社区版 · 本地私房 + 靶场 + R5M V1.0" : "S30.1 J28 完整社区版 · 内置 Reaper + R5M";
        }

        private static string AppendCustomLaunchArgs(string gameFlags, string customLaunchArgs)
        {
            string extra = LauncherSettings.SanitizeCustomLaunchArgs(customLaunchArgs, false);
            return extra.Length == 0 ? gameFlags : (gameFlags + " " + extra);
        }

        public static ProcessStartInfo LaunchPlan(string root, int loopbackPort)
        {
            return LaunchPlan(root, loopbackPort, "schinese", "english", null);
        }

        public static ProcessStartInfo LaunchPlan(string root, int loopbackPort, string textLanguage, string voiceLanguage)
        {
            return LaunchPlan(root, loopbackPort, textLanguage, voiceLanguage, null);
        }

        public static ProcessStartInfo LaunchPlan(string root, int loopbackPort, string textLanguage, string voiceLanguage, string customLaunchArgs)
        {
            if (loopbackPort < 1 || loopbackPort > 65535)
                throw new ArgumentOutOfRangeException("loopbackPort", "请输入 1 至 65535 的本机端口。");
            string textLang = (textLanguage ?? "schinese").Trim().ToLowerInvariant();
            if (textLang != "schinese" && textLang != "english" && textLang != "auto")
                throw new ArgumentException("不支持的文本语言：" + textLanguage, "textLanguage");
            string voiceLang = (voiceLanguage ?? "english").Trim().ToLowerInvariant();
            if (voiceLang != "english" && voiceLang != "mandarin")
                throw new ArgumentException("不支持的语音语言：" + voiceLanguage, "voiceLanguage");
            root = LocalDirectory(root, false, true);
            InspectVerifiedRoot(root);
            // Use Tournament Map Host when present (on-demand map-store editions), or r5apex_dx12.exe directly on Full S30.1.
            string endpoint = "127.0.0.1:" + loopbackPort.ToString(CultureInfo.InvariantCulture);
            string langArg = textLang == "english" ? " -language english" : (textLang == "schinese" ? " -language schinese" : String.Empty);
            string hdArg = HasOptionalHdTextures(root) ? String.Empty : " -hd_textures 0";
            string gameFlags = AppendCustomLaunchArgs(
                "-nodiscord -nopresence -novid -offline" + hdArg + langArg + " +miles_language " + voiceLang +
                " +discord_enable 0 +cl_onlineAuthEnable 0 +backtrace_enabled 0 +spire_matchmaking_enabled 0 +spire_matchmaking_hostname 127.0.0.1:0 +spire_host_visibility 0 +connect " + endpoint,
                customLaunchArgs);
            if (Exists(Path.Combine(root, Host)))
            {
                string arguments = "--game-root " + Quote(root) + " --store " + Quote(Path.Combine(root, Store)) + " -- " + gameFlags;
                return Plan(root, Host, arguments);
            }
            return Plan(root, Game, gameFlags);
        }

        private static bool HasOptionalHdTextures(string root)
        {
            try
            {
                string paksDir = Path.Combine(root, "paks", "Win64");
                if (!Directory.Exists(paksDir))
                    return false;
                return Directory.GetFiles(paksDir, "*.opt.starpak").Length > 0;
            }
            catch (Exception)
            {
                return false;
            }
        }

        public static bool HasLocalListenHost(string root)
        {
            if (String.IsNullOrWhiteSpace(root)) return false;
            try
            {
                string dir = LocalDirectory(root, false, true);
                return Exists(Path.Combine(dir, "r5apex_listen_host.dll"))
                    && Exists(Path.Combine(dir, "r5apex_ds.exe"))
                    && Exists(Path.Combine(dir, "server.dll"));
            }
            catch (Exception) { return false; }
        }

        public static ProcessStartInfo SoloLocalLaunchPlan(string root, string textLanguage, string voiceLanguage)
        {
            return SoloLocalLaunchPlan(root, textLanguage, voiceLanguage, null);
        }

        public static ProcessStartInfo SoloLocalLaunchPlan(string root, string textLanguage, string voiceLanguage, string customLaunchArgs)
        {
            string textLang = (textLanguage ?? "schinese").Trim().ToLowerInvariant();
            if (textLang != "schinese" && textLang != "english" && textLang != "auto")
                throw new ArgumentException("不支持的文本语言：" + textLanguage, "textLanguage");
            string voiceLang = (voiceLanguage ?? "english").Trim().ToLowerInvariant();
            if (voiceLang != "english" && voiceLang != "mandarin")
                throw new ArgumentException("不支持的语音语言：" + voiceLanguage, "voiceLanguage");
            root = LocalDirectory(root, false, true);
            InspectVerifiedRoot(root);
            if (!HasLocalListenHost(root))
                throw new InvalidOperationException("当前安装不包含本地监听服组件（需要 r5apex_listen_host.dll / r5apex_ds.exe / server.dll）。");
            string langArg = textLang == "english" ? " -language english" : (textLang == "schinese" ? " -language schinese" : String.Empty);
            string hdArg = HasOptionalHdTextures(root) ? String.Empty : " -hd_textures 0";
            string gameFlags = AppendCustomLaunchArgs(
                "-nodiscord -nopresence -novid" + hdArg + langArg + " +miles_language " + voiceLang +
                " +eula_version_accepted 4 +origin_disconnectWhenOffline 0 +not_focus_sleep 0" +
                " +discord_enable 0 +cl_onlineAuthEnable 0 +cl_local_match_cheats 1 +backtrace_enabled 0 +spire_matchmaking_enabled 0 +spire_matchmaking_hostname 127.0.0.1:0 +spire_host_visibility 0" +
                " +r5m_local_private_match 1 +cl_local_host_inprocess 1 +bridge_netmode 1 +cl_local_match_tickrate 60 +bridge_tickrate 60 +cl_updaterate_mp 60 +cl_updaterate_mp_override 60 +net_maxroutable 1200 +sv_onlineAuthEnable 0",
                customLaunchArgs);
            if (Exists(Path.Combine(root, Host)))
            {
                string arguments = "--game-root " + Quote(root) + " --store " + Quote(Path.Combine(root, Store)) + " -- " + gameFlags;
                return Plan(root, Host, arguments);
            }
            return Plan(root, Game, gameFlags);
        }

        private static readonly string[][] V1FirstPartyNativeMods = {
            new[] { "r5m.mode.dual_br", @"plugin\r5m_dual_br.dll", "5c9179ea96916fdae88a1f2ea97a6b2ca52348c632e398a3825be29236f78781" },
            new[] { "r5m.mode.dual_br", @"plugin\r5m_dual_br.dll", "e32b5653d5f7dcff9297d76d0335aab041b32a4e8f833042792cc70abb4e6d19" },
            new[] { "r5m.mode.dual_br", @"plugin\r5m_dual_br.dll", "1190af4f593323ae4dc739485e7db854c9e1e97da9c5b3d1ed7dcd8b3125553f" },
            new[] { "r5m.mode.dual_br", @"plugin\r5m_dual_br.dll", "3892ffd5ca90c5e641862998968bbeb76be2877634b3ca56253dcb16b50b565e" },
            new[] { "r5m.mode.dual_br", @"plugin\r5m_dual_br.dll", "8017963fbb6f6db7d6e18b1147904b2bc9f87128d1b56617ab1b5de243d108f7" },
            new[] { "r5m.mode.dual_br", @"plugin\r5m_dual_br.dll", "13a6ec39577851a6251373013083c2fa9c233a3b55dd14e66842504d1a52d021" },
            new[] { "r5m.mode.dual_br", @"plugin\r5m_dual_br.dll", "8a85b0a8c5d21d9f600aa73a3c55b1d991c6932e7dbc3b8e1c1075b666550365" },
            new[] { "r5m.mode.dual_br", @"plugin\r5m_dual_br.dll", "e4117267479f42bf2a5dd9e32c10e6de28462267fcb46679383a78e861e38c1f" },
            new[] { "r5m.mode.dual_br", @"plugin\r5m_dual_br.dll", "768677f2f30a16d01a48a6bffbc7e42dda2dea13de5936cea86d560f2917419f" },
            new[] { "r5m.s30.bot_native", @"plugin\r5m_s30_bot_native.dll", "c229903c782fe3365ed9cbc421257287e2e5b5ed7eec88c45bd3d7fa1a5592b4" },
            new[] { "r5m.s30.bot_native", @"plugin\r5m_s30_bot_native.dll", "e9ffd77644af6b4a7b9f88e3345cd5b8c25059c2d6e47fc1cb35d7b542f54e8d" },
            new[] { "r5m.s30.bot_native", @"plugin\r5m_s30_bot_native.dll", "387b109f91a1376b3de3e6aaeb6c1d4cdf412f681147a14a3baaf2095513c4f8" },
            new[] { "r5m.s30.bot_native", @"plugin\r5m_s30_bot_native.dll", "3882678b0f0ecbbd79422d92c1c42c30717d036b19ba7dbe6f8d3fa845e7807b" },
            new[] { "r5m.s30.bot_native", @"plugin\r5m_s30_bot_native.dll", "b68efc553552a747ff87be24e187bb2dfb943f83e2340061c3944cab4fcc1138" },
            new[] { "r5m.s30.bot_native", @"plugin\r5m_s30_bot_native.dll", "c18ea17c527378f19d5947d9bc55fbfd9ae4883d85663645257712fc56c062d8" },
            new[] { "r5m.s30.bot_native", @"plugin\r5m_s30_bot_native.dll", "5896d4c48f3d6c2d61ccf57f9dd585c9c4c5a001be9048aa823fea08dbfa1fe3" },
            new[] { "r5m.s30.bot_native", @"plugin\r5m_s30_bot_native.dll", "ba20d782a3b32ed56a0668686bfad49ee749de12b6c283a105920d56e727af79" },
            new[] { "r5m.s30.bot_native", @"plugin\r5m_s30_bot_native.dll", "0b106f0f24a3fa516e94983b05ae59beb07743f963382034801a85d528069997" },
            new[] { "r5m.s30.bot_native", @"plugin\r5m_s30_bot_native.dll", "087e9af38d98e7bf9a7fa6870235f064f8dde4daae41975906b0b02b8636d82e" },
            new[] { "r5m.perf.turbo", @"plugin\r5m_perf_turbo.dll", "63af4bd6edd2f6ccd0973e09350abcc3a87e05d65e5fcb5e70d8f5cdc442e576" },
            new[] { "r5m.perf.turbo", @"plugin\r5m_perf_turbo.dll", "b74941de6cb13ef1321c1bc09f96e49e16991889a70793aa3541d80586d605f4" },
            new[] { "r5m.perf.turbo", @"plugin\r5m_perf_turbo.dll", "b74941de6cb12035c8c64bc650870a727fec4bc28cdcf1f4552280e8a1baca53" },
            new[] { "r5m.perf.turbo", @"plugin\r5m_perf_turbo.dll", "c516d1d2f3cb0eba038e0118daefabf443a046603299fa37e44ebeaf3534b5c2" },
            new[] { "r5m.perf.turbo", @"plugin\r5m_perf_turbo.dll", "2f3f4fc514af86598ade9e017b09196b5f01447f3dbf6312e1dba5f439f4d3c8" },
            new[] { "r5m.s30.diag_bridge", @"plugin\r5m_s30_diag_bridge.dll", "dd400b81fe2b08577eb879bf5dca2b4618596c9efad9b3ecec2b127beb639d65" },
            new[] { "r5m.s30.diag_bridge", @"plugin\r5m_s30_diag_bridge.dll", "192522cad16068b5457c08314951e3e9b07d127d1bbcb333820502a7a58c3f54" },
            new[] { "r5m.s30.diag_bridge", @"plugin\r5m_s30_diag_bridge.dll", "43490da9b32790246311d723375a681fc4e8943ba6a30aa3f2b682cbbcf8c046" },
            new[] { "r5m.s30.diag_bridge", @"plugin\r5m_s30_diag_bridge.dll", "92b48fa49594727be6040f0b46a3e03f5ef6637d7dbce799ceee0783456ece7f" },
            new[] { "r5m.s30.diag_bridge", @"plugin\r5m_s30_diag_bridge.dll", "26807bebf1a76b657912eef33083b46ca567f448fb87a3aaa0c664f68d650416" },
            new[] { "r5m.s30.teardown_fix", @"plugin\r5m_s30_teardown_fix.dll", "e37daf670dbcddcc04faeb749a44ceb10a80fb06dc28db44840cf39ab7b8ab29" },
            new[] { "r5m.s30.teardown_fix", @"plugin\r5m_s30_teardown_fix.dll", "dfcd41f520a86b3a98d2f45c7d0c59792a101909f74a3cb2a81e7f5a608dc7c6" },
            new[] { "r5m.s30.teardown_fix", @"plugin\r5m_s30_teardown_fix.dll", "a87f9e68873313b97511701dd83399143d5c2ae75c854c74e1a0ee6b55cbb02f" },
            new[] { "r5m.s30.teardown_fix", @"plugin\r5m_s30_teardown_fix.dll", "5305c9af1b0e709ba4e78ca727509dd5e1d2b19774d832a05dfaea35fbb0da3d" },
            new[] { "r5m.s30.teardown_fix", @"plugin\r5m_s30_teardown_fix.dll", "b517f71c6270506b3f9b925443077363c03d72fa3ce3922ad235cd170aacdd1e" },
            new[] { "r5m.s30.teardown_fix", @"plugin\r5m_s30_teardown_fix.dll", "aa975e5528af12009a9335120c22c57c81da08c3a362a5cd0904e7e432ec9e0d" },
            new[] { "r5m.s30.teardown_fix", @"plugin\r5m_s30_teardown_fix.dll", "21bf2f34864e158c60123c7e2817d6a1b7fee11c45fbea15f66d9049bf6dfb08" },
            new[] { "r5m.s30.teardown_fix", @"plugin\r5m_s30_teardown_fix.dll", "511c8d8dacc58d1aa3b4e402bd1c1ec7542bc43715518582867013de27e0c13e" },
            new[] { "r5m.s30.teardown_fix", @"plugin\r5m_s30_teardown_fix.dll", "45c7336f974d92abf1375d3dbd94d07e9caea492c0bc72854b33d8ba95e72b34" },
            new[] { "r5m.s30.teardown_fix", @"plugin\r5m_s30_teardown_fix.dll", "37a142907094958a0f1d3d7f1989bcede02ce81c6b6c4f82ae3a323649fea758" },
            new[] { "r5m.s30.teardown_fix", @"plugin\r5m_s30_teardown_fix.dll", "20f12402808c8561aa39ddadba767748523ec7e6a708e281a25d84bbe0ef18fa" },
            new[] { "r5m.s30.teardown_fix", @"plugin\r5m_s30_teardown_fix.dll", "8c63534e67225b6173fb58883cac435c19c22af33853eeaf5965947d20ac1bd0" },
            new[] { "r5m.s30.teardown_fix", @"plugin\r5m_s30_teardown_fix.dll", "999bc5aee6b6656c5db88da9369eea061934e1404c28d2c45b979ad8896732d7" },
            new[] { "r5m.s30.teardown_fix", @"plugin\r5m_s30_teardown_fix.dll", "1ecf5b25be76071a3679067bdbfbc786bba8151fae76eda06db4a65a0365832e" },
            new[] { "r5m.s30.teardown_fix", @"plugin\r5m_s30_teardown_fix.dll", "2f6124a147390fb1e5991ee49975bf4939fb7bf8e27d18c9f90196f1e977cee2" },
            new[] { "r5m.s30.language_override", @"plugin\r5m_s30_language_override.dll", "ae9385bbb8f1677032fba6fd3efe81c891772ce089d061eeda0ca673a2487021" }
        };

        public static void EnsureV1NativeTrust(string root)
        {
            if (String.IsNullOrWhiteSpace(root)) return;
            string ctl = Path.Combine(root, "reaper", "reaper_ctl.exe");
            string trustPath = Path.Combine(root, "reaper", "trust.json");
            if (!Exists(ctl)) return;
            string trustText = String.Empty;
            if (Exists(trustPath))
            {
                try { trustText = File.ReadAllText(trustPath, Encoding.UTF8); }
                catch (Exception) { trustText = String.Empty; }
            }
            string edition = Exists(Path.Combine(root, InstallMarker)) ? "neon-r3" : "full-s30";
            foreach (string[] entry in V1FirstPartyNativeMods)
            {
                string modId = entry[0];
                string dllRel = entry[1];
                string expectedSha = entry[2];
                if (trustText.IndexOf(expectedSha, StringComparison.OrdinalIgnoreCase) >= 0) continue;
                string dllPath = Path.Combine(root, "reaper", "mods", modId, dllRel);
                if (!Exists(dllPath)) continue;
                try
                {
                    string actualSha;
                    using (FileStream fs = File.OpenRead(dllPath))
                    using (var sha = SHA256.Create())
                        actualSha = Hex(sha.ComputeHash(fs));
                    if (!PathComparer.Equals(actualSha, expectedSha)) continue;

                    var psi = new ProcessStartInfo
                    {
                        FileName = ctl,
                        Arguments = "trust-add " + modId + " --root " + Quote(root) + " --role client --edition " + edition +
                            " --safe --first-party --source r5m-v1-launcher",
                        WorkingDirectory = root,
                        UseShellExecute = false,
                        CreateNoWindow = true,
                        RedirectStandardOutput = true,
                        RedirectStandardError = true
                    };
                    using (Process p = Process.Start(psi))
                    {
                        if (p != null) p.WaitForExit(15000);
                    }
                }
                catch (Exception)
                {
                }
            }
        }

        public static Process StartSoloLocal(string root, string textLanguage, string voiceLanguage)
        {
            return StartSoloLocal(root, textLanguage, voiceLanguage, null);
        }

        public static Process StartSoloLocal(string root, string textLanguage, string voiceLanguage, string customLaunchArgs)
        {
            ProcessStartInfo psi = SoloLocalLaunchPlan(root, textLanguage, voiceLanguage, customLaunchArgs);
            EnsureV1NativeTrust(LocalDirectory(root, false, true));
            return Process.Start(psi);
        }

        public static Process Start(string root, int loopbackPort)
        {
            ProcessStartInfo psi = LaunchPlan(root, loopbackPort);
            EnsureV1NativeTrust(LocalDirectory(root, false, true));
            return Process.Start(psi);
        }

        public static Process Start(string root, int loopbackPort, string textLanguage, string voiceLanguage)
        {
            return Start(root, loopbackPort, textLanguage, voiceLanguage, null);
        }

        public static Process Start(string root, int loopbackPort, string textLanguage, string voiceLanguage, string customLaunchArgs)
        {
            ProcessStartInfo psi = LaunchPlan(root, loopbackPort, textLanguage, voiceLanguage, customLaunchArgs);
            EnsureV1NativeTrust(LocalDirectory(root, false, true));
            return Process.Start(psi);
        }

        public static bool IsLocalSpireShimActive
        {
            get { return LocalSpireShim.IsRunning; }
        }

        private static bool CanRebindMovedInstall(Edition edition, string markerHash, string actualBinding)
        {
            // Allow moving/unzipping a cryptographically verified OneClick Neon R3 install onto another drive/PC.
            // Runtime + map-store hashes are still verified before .mrvn-map-host is rewritten!
            if (String.IsNullOrWhiteSpace(actualBinding)) return true;
            try
            {
                string[] lines = actualBinding.Replace("\r\n", "\n").Split('\n');
                return lines.Length >= 4 &&
                    lines[0] == "MRVN-TOURNAMENT-MAP-HOST-1" &&
                    lines[2] == markerHash &&
                    PathComparer.Equals(lines[3], edition.MapHashValue);
            }
            catch (Exception)
            {
                return false;
            }
        }

        public static bool TryResolveGameRoot(string pickedDir, out string resolvedRoot, out string editionLabel, out string failureDetail)
        {
            resolvedRoot = null;
            editionLabel = null;
            failureDetail = null;
            if (String.IsNullOrWhiteSpace(pickedDir))
            {
                failureDetail = "未选择有效目录。";
                return false;
            }

            string baseDir;
            try { baseDir = Path.GetFullPath(pickedDir.Trim().Replace('/', '\\')).TrimEnd('\\'); }
            catch (Exception ex)
            {
                failureDetail = "目录路径格式无效：" + ex.Message;
                return false;
            }
            if (!Directory.Exists(baseDir))
            {
                failureDetail = "所选目录不存在：" + baseDir;
                return false;
            }

            var candidates = new List<string>();
            var seen = new HashSet<string>(PathComparer);
            Action<string> addCand = delegate(string d)
            {
                if (String.IsNullOrWhiteSpace(d)) return;
                try
                {
                    string f = Path.GetFullPath(d).TrimEnd('\\');
                    if (Directory.Exists(f) && seen.Add(f)) candidates.Add(f);
                }
                catch (Exception) { }
            };
            Action<string> addManagedChildren = delegate(string rootDir)
            {
                if (String.IsNullOrWhiteSpace(rootDir)) return;
                try
                {
                    string active = GameChannel.Current(rootDir);
                    if (!String.IsNullOrEmpty(active)) addCand(active);
                }
                catch (Exception) { }
                string installs = Path.Combine(rootDir, ".r5m-managed", "native", "installs");
                if (Directory.Exists(installs))
                {
                    try
                    {
                        foreach (string sub in Directory.GetDirectories(installs)) addCand(sub);
                    }
                    catch (Exception) { }
                }
            };

            // 1. Exact folder, managed active/installs under it, or direct .r5m-managed / native / installs folders
            addCand(baseDir);
            addManagedChildren(baseDir);
            string leaf = Path.GetFileName(baseDir);
            if (PathComparer.Equals(leaf, ".r5m-managed"))
            {
                string parent = Path.GetDirectoryName(baseDir);
                if (!String.IsNullOrEmpty(parent)) addManagedChildren(parent);
                string installs = Path.Combine(baseDir, "native", "installs");
                if (Directory.Exists(installs))
                {
                    try { foreach (string sub in Directory.GetDirectories(installs)) addCand(sub); }
                    catch (Exception) { }
                }
            }
            else if (PathComparer.Equals(leaf, "native"))
            {
                string installs = Path.Combine(baseDir, "installs");
                if (Directory.Exists(installs))
                {
                    try { foreach (string sub in Directory.GetDirectories(installs)) addCand(sub); }
                    catch (Exception) { }
                }
            }
            else if (PathComparer.Equals(leaf, "installs"))
            {
                try { foreach (string sub in Directory.GetDirectories(baseDir)) addCand(sub); }
                catch (Exception) { }
            }

            // 2. Depth 1-2 child folders (e.g. unzipped wrapper folders like H:\game\R5M\Game or OneClick folders)
            try
            {
                foreach (string c1 in Directory.GetDirectories(baseDir))
                {
                    string n1 = Path.GetFileName(c1);
                    if (String.IsNullOrEmpty(n1) || n1.StartsWith(".", StringComparison.Ordinal)) continue;
                    addCand(c1);
                    addManagedChildren(c1);
                    try
                    {
                        foreach (string c2 in Directory.GetDirectories(c1))
                        {
                            string n2 = Path.GetFileName(c2);
                            if (String.IsNullOrEmpty(n2) || n2.StartsWith(".", StringComparison.Ordinal)) continue;
                            if (File.Exists(Path.Combine(c2, Game)) || Directory.Exists(Path.Combine(c2, ".r5m-managed")))
                            {
                                addCand(c2);
                                addManagedChildren(c2);
                            }
                        }
                    }
                    catch (Exception) { }
                }
            }
            catch (Exception) { }

            string bestError = null;
            string bestErrorPath = null;
            bool sawGameExe = false;
            foreach (string cand in candidates)
            {
                bool hasExe = File.Exists(Path.Combine(cand, Game));
                bool hasMarker = File.Exists(Path.Combine(cand, InstallMarker));
                if (!hasExe && !hasMarker) continue;
                sawGameExe = sawGameExe || hasExe;
                try
                {
                    string ed = Inspect(cand);
                    resolvedRoot = cand;
                    editionLabel = ed;
                    return true;
                }
                catch (Exception ex)
                {
                    if (bestError == null)
                    {
                        bestError = ex.Message;
                        bestErrorPath = cand;
                    }
                }
            }

            if (bestError != null)
            {
                failureDetail = "已定位到客户端目录（" + bestErrorPath + "），但校验未通过：" + bestError;
                return false;
            }
            if (!sawGameExe)
            {
                // Check if user only has compressed versions/staging without unpacked native install yet
                string versionsDir = Path.Combine(baseDir, ".r5m-managed", "versions");
                if (Directory.Exists(versionsDir))
                {
                    failureDetail = "检测到该目录内只有未解压的安装缓存（.r5m-managed\\versions），尚未生成游戏本体（r5apex_dx12.exe）。请将该目录设为上方「游戏安装位置」并在首页点击下载/继续安装，或确认网盘压缩包已完整解压。";
                    return false;
                }
                failureDetail = "在所选目录及子目录（含 .r5m-managed）中未找到 R5M 客户端本体（r5apex_dx12.exe）。请确认压缩包已完整解压并选择包含游戏的目录。";
                return false;
            }
            failureDetail = "无法验证所选目录中的游戏文件。";
            return false;
        }

        private static bool IsPortableMaterialized(string root, Edition edition, string markerHash, string actualBinding)
        {
            string matPath = Path.Combine(root, MaterializedMarker);
            if (!Exists(matPath)) return false;
            try
            {
                string matText = ReadMarker(matPath).Trim();
                if (!PathComparer.Equals(matText, edition.MapHashValue)) return false;
                if (!String.IsNullOrEmpty(actualBinding))
                {
                    string[] lines = actualBinding.Replace("\r\n", "\n").Split('\n');
                    if (lines.Length >= 4 && lines[0] == "MRVN-TOURNAMENT-MAP-HOST-1" &&
                        lines[2] == markerHash && PathComparer.Equals(lines[3], edition.MapHashValue))
                        return true;
                }
                return true;
            }
            catch (Exception)
            {
                return false;
            }
        }

        private static void TryWriteAsciiFile(string path, string content)
        {
            try
            {
                string tmp = path + ".rebind.tmp";
                File.WriteAllText(tmp, content, Encoding.ASCII);
                if (File.Exists(path)) File.Delete(path);
                File.Move(tmp, path);
            }
            catch (Exception) { }
        }

        public static bool EnsureMaterializedMaps(string root)
        {
            if (String.IsNullOrWhiteSpace(root)) return false;
            try
            {
                string canonical = LocalDirectory(root, false, true);
                if (!Exists(Path.Combine(canonical, InstallMarker))) return false;
                string hostPath = Path.Combine(canonical, Host);
                string storeDir = Path.Combine(canonical, Store);
                if (!Exists(hostPath) || !Directory.Exists(storeDir)) return false;

                bool hasMatMarker = Exists(Path.Combine(canonical, MaterializedMarker));
                bool hasDuplicateRangeBin = Exists(Path.Combine(storeDir, "range-allmaps.bin"));
                if (hasMatMarker && !hasDuplicateRangeBin) return false;

                SignedHotfixOverrides overrides = LoadHotfixOverrides(canonical);
                bool isFix4Host = TryVerifyFile(hostPath, V1Host20261203Fix4Bytes, V1Host20261203Fix4Hash)
                    || (overrides != null && TryVerifyHotfixOverride(canonical, Host, overrides));
                bool supportsMaterialize = isFix4Host
                    || (!hasMatMarker && TryVerifyFile(hostPath, V1Host20261203MatBytes, V1Host20261203MatHash));
                if (!supportsMaterialize) return false;

                string args = "--game-root " + Quote(canonical) + " --store " + Quote(storeDir) + " --materialize";
                ProcessStartInfo psi = Plan(canonical, Host, args);
                psi.RedirectStandardOutput = true;
                psi.RedirectStandardError = true;
                using (Process p = Process.Start(psi))
                {
                    if (p == null) return false;
                    p.WaitForExit(180000);
                    return p.HasExited && p.ExitCode == 0;
                }
            }
            catch (Exception)
            {
                return false;
            }
        }

        private static bool HasBuiltInLocalSpire(string root)
        {
            string hostPath = Path.Combine(root, Host);
            if (!Exists(hostPath)) return false;
            if (TryVerifyFile(hostPath, V1Host20261202Bytes, V1Host20261202Hash)
                || TryVerifyFile(hostPath, V1Host20261203MatBytes, V1Host20261203MatHash)
                || TryVerifyFile(hostPath, V1Host20261203Fix4Bytes, V1Host20261203Fix4Hash))
                return true;
            SignedHotfixOverrides overrides = LoadHotfixOverrides(root);
            return overrides != null && overrides.HasLocalSpire && TryVerifyHotfixOverride(root, Host, overrides);
        }

        public static ProcessStartInfo OnlineMenuLaunchPlan(string root, string textLanguage, string voiceLanguage)
        {
            return OnlineMenuLaunchPlan(root, textLanguage, voiceLanguage, null);
        }

        public static ProcessStartInfo OnlineMenuLaunchPlan(string root, string textLanguage, string voiceLanguage, string customLaunchArgs)
        {
            string canonical = LocalDirectory(root, false, true);
            if (HasBuiltInLocalSpire(canonical))
            {
                InspectVerifiedRoot(canonical);
                string textLang = (textLanguage ?? "schinese").Trim().ToLowerInvariant();
                if (textLang != "schinese" && textLang != "english" && textLang != "auto")
                    throw new ArgumentException("不支持的文本语言：" + textLanguage, "textLanguage");
                string voiceLang = (voiceLanguage ?? "english").Trim().ToLowerInvariant();
                if (voiceLang != "english" && voiceLang != "mandarin")
                    throw new ArgumentException("不支持的语音语言：" + voiceLanguage, "voiceLanguage");
                string langArg = textLang == "english" ? " -language english" : (textLang == "schinese" ? " -language schinese" : String.Empty);
                string hdArg = HasOptionalHdTextures(canonical) ? String.Empty : " -hd_textures 0";
                string gameFlags = AppendCustomLaunchArgs(
                    "-nodiscord -nopresence -novid" + hdArg + langArg + " +miles_language " + voiceLang +
                    " +eula_version_accepted 4 +origin_disconnectWhenOffline 0 +not_focus_sleep 0" +
                    " +discord_enable 0 +cl_onlineAuthEnable 0 +backtrace_enabled 0" +
                    " +r5m_match_server 101.42.252.148:37015 +r5m_match_connect_timeout 45" +
                    " +r5m_diag_report_url https://r5mrvn.com/api/client-reports" +
                    " +cl_updaterate_mp 20 +cl_updaterate_mp_override 20 +net_maxroutable 1200 +bridge_netmode 0 +bridge_tickrate 20",
                    customLaunchArgs);
                string arguments = "--game-root " + Quote(canonical) + " --store " + Quote(Path.Combine(canonical, Store)) + " --local-spire -- " + gameFlags;
                return Plan(canonical, Host, arguments);
            }
            return OnlineMenuLaunchPlan(canonical, textLanguage, voiceLanguage, LocalSpireShim.EnsureStarted(), customLaunchArgs);
        }

        public static ProcessStartInfo OnlineMenuLaunchPlan(string root, string textLanguage, string voiceLanguage, int spirePort)
        {
            return OnlineMenuLaunchPlan(root, textLanguage, voiceLanguage, spirePort, null);
        }

        public static ProcessStartInfo OnlineMenuLaunchPlan(string root, string textLanguage, string voiceLanguage, int spirePort, string customLaunchArgs)
        {
            if (spirePort < 1 || spirePort > 65535)
                throw new ArgumentOutOfRangeException("spirePort", "本地联机认证端口无效。");
            string textLang = (textLanguage ?? "schinese").Trim().ToLowerInvariant();
            if (textLang != "schinese" && textLang != "english" && textLang != "auto")
                throw new ArgumentException("不支持的文本语言：" + textLanguage, "textLanguage");
            string voiceLang = (voiceLanguage ?? "english").Trim().ToLowerInvariant();
            if (voiceLang != "english" && voiceLang != "mandarin")
                throw new ArgumentException("不支持的语音语言：" + voiceLanguage, "voiceLanguage");
            root = LocalDirectory(root, false, true);
            InspectVerifiedRoot(root);
            // Launch directly to R5M MainMenu without -offline and route Spire join-auth to our
            // loopback-only LocalSpireShim so [JOIN-AUTH] can mint a local session token for
            // first-party R5M match servers (101.42.252.148:37015) without contacting Flowstate.
            string langArg = textLang == "english" ? " -language english" : (textLang == "schinese" ? " -language schinese" : String.Empty);
            string hdArg = HasOptionalHdTextures(root) ? String.Empty : " -hd_textures 0";
            string gameFlags = AppendCustomLaunchArgs(
                "-nodiscord -nopresence -novid" + hdArg + langArg + " +miles_language " + voiceLang +
                " +eula_version_accepted 4 +discord_enable 0 +cl_onlineAuthEnable 0 +origin_disconnectWhenOffline 0 +not_focus_sleep 0 +backtrace_enabled 0" +
                " +spire_matchmaking_insecure 1 +spire_matchmaking_hostname 127.0.0.1:" + spirePort.ToString(CultureInfo.InvariantCulture) +
                " +spire_matchmaking_enabled 1 +spire_host_visibility 0" +
                " +r5m_match_server 101.42.252.148:37015 +r5m_match_connect_timeout 45" +
                " +r5m_diag_report_url https://r5mrvn.com/api/client-reports" +
                " +cl_updaterate_mp 20 +cl_updaterate_mp_override 20 +net_maxroutable 1200 +bridge_netmode 0 +bridge_tickrate 20",
                customLaunchArgs);
            if (Exists(Path.Combine(root, Host)))
            {
                string arguments = "--game-root " + Quote(root) + " --store " + Quote(Path.Combine(root, Store)) + " -- " + gameFlags;
                return Plan(root, Host, arguments);
            }
            return Plan(root, Game, gameFlags);
        }

        private static void ResetStaleDiagState(string root)
        {
            string[] staleFiles = {
                Path.Combine(root, "platform", "cfg", "user", "r5m_diag_state.cfg"),
                Path.Combine(root, "platform", "logs", "r5m_diag_state.json")
            };
            foreach (string path in staleFiles)
            {
                try
                {
                    if (File.Exists(path)) File.Delete(path);
                }
                catch (Exception) { }
            }
        }

        public static void StopLocalSpireShim()
        {
            LocalSpireShim.Stop();
        }

        public static Process StartOnlineMenu(string root, string textLanguage, string voiceLanguage)
        {
            return StartOnlineMenu(root, textLanguage, voiceLanguage, null);
        }

        public static Process StartOnlineMenu(string root, string textLanguage, string voiceLanguage, string customLaunchArgs)
        {
            string canonical = LocalDirectory(root, false, true);
            ProcessStartInfo psi = OnlineMenuLaunchPlan(canonical, textLanguage, voiceLanguage, customLaunchArgs);
            EnsureV1NativeTrust(canonical);
            ResetStaleDiagState(canonical);
            return Process.Start(psi);
        }

        public static ProcessStartInfo InstallPlan(string archive, string destination)
        {
            return BuildInstallPlan(archive, destination, null);
        }

        internal static ProcessStartInfo ManagedInstallPlan(string archive, string destination, string managedState)
        {
            // GameChannel owns the state lock and passes its current verified kit.
            // Keep the exception to the direct native slot and kit paths only.
            managedState = LocalDirectory(managedState, false, true);
            archive = LocalDirectory(archive, false, false);
            destination = LocalDirectory(destination, true, true);
            if (!PathComparer.Equals(Path.GetFileName(managedState), ".r5m-managed") ||
                !PathComparer.Equals(Path.GetFileName(archive), "app") ||
                !PathComparer.Equals(Path.GetDirectoryName(Path.GetDirectoryName(archive)), Path.Combine(managedState, "versions")) ||
                !PathComparer.Equals(Path.GetDirectoryName(destination), Path.Combine(managedState, "native", "installs")) ||
                !Regex.IsMatch(Path.GetFileName(destination), @"\A[0-9a-f]{32}\z", RegexOptions.CultureInvariant))
                throw new InvalidOperationException("原生热更新需要独立的托管安装槽。");
            return BuildInstallPlan(archive, destination, Path.GetDirectoryName(managedState));
        }

        internal static string ArchiveEdition(string archive)
        {
            return ReadArchiveEdition(LocalDirectory(archive, false, false)).Key.Label;
        }

        internal static List<string> VerifyInstalled(string root, string archive, CancellationToken token,
            Action<string, long, long> progress, bool stopAfterFirst = false)
        {
            token.ThrowIfCancellationRequested();
            root = LocalDirectory(root, false, true);
            archive = LocalDirectory(archive, false, false);
            List<Fingerprint> inventory = InstalledInventory(root, archive, token);
            long total = 0, completed = 0;
            foreach (Fingerprint file in inventory) total = checked(total + file.Bytes);
            var damaged = new List<string>();
            var buffer = new byte[1024 * 1024];
            foreach (Fingerprint file in inventory)
            {
                token.ThrowIfCancellationRequested();
                long start = completed;
                if (!MatchesInstalled(root, file, buffer, token,
                    progress == null ? null : (Action<long>)(bytes => progress(file.Name, start + bytes, total))))
                {
                    damaged.Add(file.Name);
                    if (stopAfterFirst) return damaged;
                }
                completed += file.Bytes;
                if (progress != null) progress(file.Name, completed, total);
            }
            return damaged;
        }

        private static List<Fingerprint> InstalledInventory(string root, string archive, CancellationToken token)
        {
            var catalog = ReadArchiveEdition(archive);
            Edition edition = catalog.Key;
            var core = CatalogObject(ReadIndex(catalog.Value));
            token.ThrowIfCancellationRequested();
            var files = new List<Fingerprint>();
            var names = new HashSet<string>(PathComparer);
            int coreSpecLen = edition.FormatVersion == 2 ? 5 : 3;
            foreach (DictionaryEntry item in CatalogObject(core["files"]))
            {
                token.ThrowIfCancellationRequested();
                var spec = CatalogArray(item.Value, coreSpecLen);
                AddFingerprint(files, names, item.Key as string, CatalogSize(spec[0]), spec[1] as string);
            }
            if (edition.FormatVersion == 1)
            {
                byte[] starIndex = ReadSmall(Path.Combine(archive, StarIndex), StarIndexBytes);
                if (Hash(starIndex) != StarHash)
                    throw new InvalidDataException("STARPAK 清单已改变。");
                var star = CatalogArray(ReadIndex(starIndex), 2);
                var starBlocks = CatalogObject(star[0]);
                foreach (DictionaryEntry item in CatalogObject(star[1]))
                {
                    token.ThrowIfCancellationRequested();
                    var spec = CatalogObject(item.Value);
                    var refs = spec["refs"] as object[];
                    if (refs == null) throw new InvalidDataException("STARPAK 清单缺少数据块引用。");
                    long size = 0;
                    foreach (object reference in refs)
                    {
                        token.ThrowIfCancellationRequested();
                        string block = reference as string;
                        if (block == null || !starBlocks.Contains(block))
                            throw new InvalidDataException("STARPAK 清单引用了未知数据块。");
                        size = checked(size + CatalogSize(CatalogArray(starBlocks[block], 4)[2]));
                    }
                    AddFingerprint(files, names, item.Key as string, size, spec["sha256"] as string);
                }
            }
            else
            {
                VerifyFile(Path.Combine(archive, "starpak-v2.index.xz"), edition.StarIndexBytesValue, edition.StarHashValue);
            }
            SignedHotfixOverrides overrides = LoadHotfixOverrides(root);
            bool skipDeletedAllMaps = !Exists(Path.Combine(root, Store, "range-allmaps.bin"))
                && IsAllMapsMaterializedOnDisk(root, edition, overrides);
            foreach (DictionaryEntry item in CatalogObject(core["local_maps"]))
            {
                string mapRel = item.Key as string;
                if (skipDeletedAllMaps && String.Equals(mapRel, "map-store/range-allmaps.bin", StringComparison.OrdinalIgnoreCase))
                    continue;
                var spec = CatalogArray(item.Value, 2);
                AddFingerprint(files, names, mapRel, CatalogSize(spec[0]), spec[1] as string);
            }
            AddFingerprint(files, names, Runtime[0].Name, Runtime[0].Bytes, Runtime[0].Hash);
            byte[] identity = Encoding.ASCII.GetBytes(edition.Identity);
            byte[] binding = Encoding.ASCII.GetBytes(MapHeader + DirectoryIdentity(root) + "\n" + Hash(identity) + "\n" + edition.MapHashValue + "\n");
            AddFingerprint(files, names, InstallMarker, identity.Length, Hash(identity));
            AddFingerprint(files, names, MapMarker, binding.Length, Hash(binding));
            if (overrides != null && overrides.Files != null && overrides.Files.Count > 0)
            {
                for (int i = 0; i < files.Count; i++)
                {
                    SignedHotfixOverrideEntry ov;
                    if (overrides.Files.TryGetValue(files[i].Name.Replace('\\', '/'), out ov))
                        files[i] = new Fingerprint(files[i].Name, ov.Size, ov.Sha256);
                }
            }
            Dictionary<string, Tuple<long, string>> voiceOverrides = VoicePackManager.GetInstalledFileOverrides(root);
            if (voiceOverrides != null && voiceOverrides.Count > 0)
            {
                for (int i = 0; i < files.Count; i++)
                {
                    Tuple<long, string> vpOv;
                    if (voiceOverrides.TryGetValue(files[i].Name.Replace('\\', '/'), out vpOv))
                        files[i] = new Fingerprint(files[i].Name, vpOv.Item1, vpOv.Item2);
                }
            }
            files.Sort((left, right) => StringComparer.Ordinal.Compare(left.Name, right.Name));
            return files;
        }

        private static void AddFingerprint(List<Fingerprint> files, HashSet<string> names, string name, long bytes, string sha)
        {
            if (String.IsNullOrEmpty(name) || name.Length > 1024 || sha == null || !Digest.IsMatch(sha) ||
                !names.Add(name) || Array.Exists(name.Split('/'), InvalidComponent))
                throw new InvalidDataException("无效或重复的游戏文件清单项：" + name);
            files.Add(new Fingerprint(name, bytes, sha));
        }

        private static bool MatchesInstalled(string root, Fingerprint expected, byte[] buffer, CancellationToken token,
            Action<long> progress)
        {
            string path = Path.Combine(root, expected.Name.Replace('/', '\\'));
            try
            {
                using (var input = new FileStream(OpenPhysical(path, false, true, sequential: true), FileAccess.Read))
                using (var sha = SHA256.Create())
                {
                    if (input.Length != expected.Bytes) return false;
                    long read = 0, nextReport = 64 * 1024 * 1024;
                    int count;
                    while ((count = input.Read(buffer, 0, buffer.Length)) != 0)
                    {
                        token.ThrowIfCancellationRequested();
                        sha.TransformBlock(buffer, 0, count, null, 0);
                        read += count;
                        if (progress != null && read >= nextReport && read < expected.Bytes)
                        {
                            progress(read);
                            nextReport = read + 64 * 1024 * 1024;
                        }
                    }
                    sha.TransformFinalBlock(buffer, 0, 0);
                    string actualHash = Hex(sha.Hash);
                    if (read == expected.Bytes && actualHash == expected.Hash) return true;
                    if (String.Equals(expected.Name, "client_s30.dll", StringComparison.OrdinalIgnoreCase) &&
                        read == ClientS30R5mBannerBytes &&
                        (actualHash == ClientS30R5mBannerHash || actualHash == ClientS30NoirConsoleHash))
                        return true;
                    if (String.Equals(expected.Name, "server.dll", StringComparison.OrdinalIgnoreCase) &&
                        read == ServerDllR5mBannerBytes && actualHash == ServerDllR5mBannerHash)
                        return true;
                    return false;
                }
            }
            catch (Win32Exception) { return false; }
            catch (IOException) { return false; }
            catch (InvalidOperationException) { return false; }
            catch (UnauthorizedAccessException) { return false; }
        }

        private static IDictionary CatalogObject(object content)
        {
            var map = content as IDictionary;
            if (map == null) throw new InvalidDataException("无效的归档清单对象。");
            return map;
        }

        private static object[] CatalogArray(object content, int length)
        {
            var array = content as object[];
            if (array == null || array.Length != length) throw new InvalidDataException("无效的归档清单项目。");
            return array;
        }

        private static long CatalogSize(object content)
        {
            long size = content is int ? (int)content : content is long ? (long)content : -1;
            if (size < 0 || size > (1L << 40)) throw new InvalidDataException("归档清单文件大小不正确。");
            return size;
        }

        private static KeyValuePair<Edition, byte[]> ReadArchiveEdition(string archive)
        {
            byte[] core = ReadSmall(Path.Combine(archive, CoreIndex), 4 * 1024 * 1024);
            Edition edition = FindArchiveEdition(core.Length, Hash(core));
            if (edition == null)
                throw new InvalidDataException("不支持此 Core 清单。请选择已签名的 S30.1 J28 M1-N 客户端载体。");
            return new KeyValuePair<Edition, byte[]>(edition, core);
        }

        private static Edition FindArchiveEdition(long indexBytes, string coreHash)
        {
            return Array.Find(Editions, item => item.IndexBytes == indexBytes && PathComparer.Equals(item.CoreHash, coreHash));
        }

        private static ProcessStartInfo BuildInstallPlan(string archive, string destination, string managedRoot)
        {
            archive = LocalDirectory(archive, false, false);
            destination = LocalDirectory(destination, true, true);
            if (Related(archive, destination))
                throw new InvalidOperationException("离线载体和安装目的目录必须分开。");
            foreach (string path in GetProtectedRoots())
                if (Related(path, destination))
                    throw new InvalidOperationException("请选择与原件、源码和参考目录独立的安装位置。");
            for (string parent = Path.GetDirectoryName(destination); parent != null; parent = Path.GetDirectoryName(parent))
            {
                foreach (string name in AncestorMarkers)
                {
                    bool ownedMarker = PathComparer.Equals(parent, managedRoot) &&
                        (name == ".r5m-managed" || name == ".r5m-owner-v1-7e2042a7");
                    if (!ownedMarker && Exists(Path.Combine(parent, name)))
                        throw new InvalidOperationException("安装目的目录不能位于已有游戏或载体内。");
                }
            }

            var catalog = ReadArchiveEdition(archive);
            CheckArchiveLayout(archive, catalog.Key);
            VerifyFiles(archive, RuntimeFor(catalog.Key));
            if (catalog.Key.FormatVersion == 1)
            {
                VerifyFile(Path.Combine(archive, Installer), catalog.Key.V1InstallerBytesValue, catalog.Key.V1InstallerHashValue);
                foreach (Fingerprint file in ArchiveRuntime)
                    if (!PathComparer.Equals(file.Name, Installer))
                        VerifyFile(Path.Combine(archive, file.Name), file.Bytes, file.Hash);
                VerifyMapStore(archive, catalog.Key);
                VerifyFile(Path.Combine(archive, CorePayload), catalog.Key.PayloadBytes, null);
                VerifyFile(Path.Combine(archive, StarPayload), StarPayloadBytes, null);
            }
            else
            {
                CheckDirectory(Path.Combine(archive, Store));
                foreach (Fingerprint file in catalog.Key.V2ArchivePayloads)
                {
                    bool smallMeta = file.Bytes <= 16L * 1024 * 1024;
                    VerifyFile(Path.Combine(archive, file.Name.Replace('/', '\\')), file.Bytes, smallMeta ? file.Hash : null);
                }
            }
            CheckDestination(destination, archive, catalog.Key, catalog.Value, managedRoot != null);
            return Plan(archive, Installer, "--archive " + Quote(archive) + " --dest " + Quote(destination));
        }

        private static ProcessStartInfo Plan(string root, string program, string arguments)
        {
            var psi = new ProcessStartInfo(Path.Combine(root, program), arguments) {
                UseShellExecute = false, WorkingDirectory = root, CreateNoWindow = true
            };
            R5M.Platform.R5mConnectionClient.ApplyIsolatedChildEnvironment(psi);
            return psi;
        }

        private static string Quote(string path)
        {
            // LocalDirectory rejects quotes and removes final separators before arguments are composed.
            return "\"" + path + "\"";
        }

        private static void CheckArchiveLayout(string archive, Edition edition)
        {
            // Keep unrelated files out of the native installer's DLL search directory.
            var allowed = new HashSet<string>(PathComparer) { CoreIndex, Store };
            foreach (Fingerprint file in Runtime) allowed.Add(file.Name);
            if (edition.FormatVersion == 1)
            {
                allowed.Add(CorePayload);
                allowed.Add(StarPayload);
                allowed.Add(ArchiveNote);
                foreach (Fingerprint file in ArchiveRuntime) allowed.Add(file.Name);
            }
            else
            {
                allowed.Add(ArchiveNoteV2);
                foreach (Fingerprint file in edition.V2ArchivePayloads)
                {
                    int slash = file.Name.IndexOf('/');
                    allowed.Add(slash < 0 ? file.Name : file.Name.Substring(0, slash));
                }
            }
            foreach (string entry in Directory.EnumerateFileSystemEntries(archive))
                if (!allowed.Contains(Path.GetFileName(entry)))
                    throw new InvalidDataException("离线包目录包含清单以外的路径：" + Path.GetFileName(entry));
        }

        private static void CheckDestination(string destination, string archive, Edition edition, byte[] core, bool managed)
        {
            if (!Exists(destination)) return;
            using (var entries = Directory.EnumerateFileSystemEntries(destination).GetEnumerator())
                if (!entries.MoveNext()) return;
            string marker = Path.Combine(destination, InstallMarker);
            bool bound = Exists(Path.Combine(destination, MapMarker));
            if ((!managed && bound) || !Exists(marker))
                throw new InvalidOperationException("请选择新空目录，或用原来的包继续尚未完成的安装。");
            string existingIdentity = ReadMarker(marker);
            if (existingIdentity != edition.Identity)
            {
                // A stopped native process can leave a prefix before any payload
                // writes. The installer itself locks and completes that marker.
                if (managed && !bound && edition.Identity.StartsWith(existingIdentity, StringComparison.Ordinal) &&
                    Directory.GetFileSystemEntries(destination).Length == 1)
                    return;
                throw new InvalidOperationException("请选择新空目录，或用原来的包继续尚未完成的安装。");
            }
            if (bound && InspectVerifiedRoot(destination) != edition.Label)
                throw new InvalidDataException("中断安装的已绑定版本与当前载体不匹配。");

            // An exact marker and only catalog-owned paths are required for a partial root. The installer
            // independently verifies existing file bytes, handles locks, and commits only verified files.
            var files = new HashSet<string>(PathComparer) { InstallMarker, Join };
            if (bound) files.Add(MapMarker);
            AddCatalogFiles(core, files, false);
            if (edition.FormatVersion == 1)
            {
                byte[] star = ReadSmall(Path.Combine(archive, StarIndex), StarIndexBytes);
                if (Hash(star) != StarHash)
                    throw new InvalidDataException("STARPAK 清单已改变。");
                AddCatalogFiles(star, files, true);
            }
            else
            {
                VerifyFile(Path.Combine(archive, "starpak-v2.index.xz"), edition.StarIndexBytesValue, edition.StarHashValue);
            }
            foreach (Fingerprint file in Runtime) files.Add(file.Name);
            foreach (Fingerprint file in MapRuntime) files.Add(Path.Combine(Store, file.Name));
            var folders = new HashSet<string>(PathComparer) { Stage };
            if (edition.FormatVersion == 2) folders.Add(Path.Combine("paks", "Win64"));
            foreach (string file in files)
                for (string parent = Path.GetDirectoryName(file); !String.IsNullOrEmpty(parent); parent = Path.GetDirectoryName(parent))
                    folders.Add(parent);

            var pending = new Stack<string>();
            pending.Push(destination);
            while (pending.Count != 0)
            {
                foreach (string entry in Directory.EnumerateFileSystemEntries(pending.Pop()))
                {
                    string relative = entry.Substring(destination.Length + 1);
                    if (folders.Contains(relative))
                    {
                        CheckDirectory(entry);
                        pending.Push(entry);
                    }
                    else if (files.Contains(relative) || IsPart(relative) ||
                        (edition.FormatVersion == 2 && relative.StartsWith(@"paks\Win64\", StringComparison.OrdinalIgnoreCase) &&
                         relative.EndsWith(".starpak", StringComparison.OrdinalIgnoreCase)))
                    {
                        using (OpenPhysical(entry, false, false)) { }
                    }
                    else throw new InvalidOperationException("中断安装包含清单以外的路径：" + relative);
                }
            }
        }

        private static bool IsPart(string relative)
        {
            if (!PathComparer.Equals(Path.GetDirectoryName(relative), Stage) ||
                !PathComparer.Equals(Path.GetExtension(relative), ".part")) return false;
            Guid token;
            return Guid.TryParseExact(Path.GetFileNameWithoutExtension(relative), "B", out token);
        }

        private static void AddCatalogFiles(byte[] compressed, HashSet<string> files, bool star)
        {
            object document = ReadIndex(compressed);
            IDictionary index;
            if (star) index = CatalogObject(CatalogArray(document, 2)[1]);
            else index = CatalogObject(CatalogObject(document)["files"]);
            foreach (string name in index.Keys) files.Add(name.Replace('/', '\\'));
        }

        private static object ReadIndex(byte[] compressed)
        {
            // The byte range excludes the zlib header and Adler-32 trailer. The full compressed
            // object's SHA-256 is checked before extracting its names.
            using (var source = new MemoryStream(compressed, 2, compressed.Length - 6, false))
            using (var decoded = new DeflateStream(source, CompressionMode.Decompress))
            using (var reader = new StreamReader(decoded, Encoding.UTF8))
            {
                var parser = new JavaScriptSerializer { MaxJsonLength = 64 * 1024 * 1024 };
                return parser.DeserializeObject(reader.ReadToEnd());
            }
        }

        private static void VerifyFiles(string directory, Fingerprint[] files)
        {
            foreach (Fingerprint file in files) VerifyFile(Path.Combine(directory, file.Name), file.Bytes, file.Hash);
        }

        private static bool IsAllMapsMaterializedOnDisk(string root, Edition edition, SignedHotfixOverrides overrides)
        {
            string matPath = Path.Combine(root, MaterializedMarker);
            string tsvPath = Path.Combine(root, Store, MapIndex);
            string paksDir = Path.Combine(root, "paks", "Win64");
            if (!Exists(matPath) || !Exists(tsvPath) || !Directory.Exists(paksDir)) return false;
            try
            {
                string matText = ReadMarker(matPath).Trim();
                if (!PathComparer.Equals(matText, edition.MapHashValue)) return false;

                int verifiedCount = 0;
                using (var reader = new StreamReader(tsvPath, Encoding.UTF8))
                {
                    string line;
                    while ((line = reader.ReadLine()) != null)
                    {
                        if (!line.StartsWith("F\t", StringComparison.Ordinal)) continue;
                        string[] parts = line.Split('\t');
                        if (parts.Length < 3) return false;
                        string mapFile = parts[1].Trim();
                        long expectedLen;
                        if (String.IsNullOrEmpty(mapFile) || !Int64.TryParse(parts[2].Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out expectedLen))
                            return false;
                        string full = Path.Combine(paksDir, mapFile);
                        uint attrs = GetFileAttributes(Extended(full));
                        if (attrs == UInt32.MaxValue) return false;
                        // Reject cloud placeholders (RecallOnDataAccess 0x400000 | Offline 0x1000)
                        if ((attrs & 0x401000U) != 0U) return false;
                        long actualLen = new FileInfo(full).Length;
                        if (actualLen != expectedLen)
                        {
                            SignedHotfixOverrideEntry ov;
                            string rel = "paks/Win64/" + mapFile;
                            if (overrides == null || overrides.Files == null || !overrides.Files.TryGetValue(rel, out ov) || ov.Size != actualLen)
                                return false;
                        }
                        verifiedCount++;
                    }
                }
                return verifiedCount > 0;
            }
            catch (Exception)
            {
                return false;
            }
        }

        private static void VerifyMapStore(string directory, Edition edition, bool allowMaterializedWithoutAllMaps = false, SignedHotfixOverrides overrides = null, FastVerifyCache cache = null)
        {
            string path = Path.Combine(directory, Store);
            CheckDirectory(path);
            VerifyFile(Path.Combine(path, "range-s31maps.extra"), edition.RangeExtraBytes, null, cache);
            VerifyFile(Path.Combine(path, MapIndex), edition.MapIndexBytes, edition.MapHashValue, cache);
            string allMapsPath = Path.Combine(path, "range-allmaps.bin");
            if (allowMaterializedWithoutAllMaps && !Exists(allMapsPath) && IsAllMapsMaterializedOnDisk(directory, edition, overrides))
                return;
            VerifyFile(allMapsPath, edition.RangeAllMapsBytes, null, cache);
        }

        private static long ToFileSize(uint high, uint low)
        {
            return (((long)high) << 32) | (long)low;
        }

        private static long ToFileTimeTicks(uint high, uint low)
        {
            return (((long)high) << 32) | (long)low;
        }

        private static void VerifyFile(string path, long bytes, string hash, FastVerifyCache cache = null)
        {
            if (hash == null || (cache != null && bytes > FastCacheThresholdBytes))
            {
                FileInformation attrInfo;
                using (OpenPhysical(path, false, false, false, out attrInfo))
                {
                    long attrBytes = ToFileSize(attrInfo.SizeHigh, attrInfo.SizeLow);
                    if (attrBytes != bytes)
                        throw new InvalidDataException("安装文件大小不匹配：" + Path.GetFileName(path));
                    if (hash == null)
                        return;
                    long writeTicks = ToFileTimeTicks(attrInfo.WriteHigh, attrInfo.WriteLow);
                    if (cache.Matches(path, attrBytes, writeTicks, hash))
                        return;
                }
            }
            FileInformation info;
            using (var file = new FileStream(OpenPhysical(path, false, true, bytes > 1024L * 1024L, out info), FileAccess.Read))
            {
                if (file.Length != bytes)
                    throw new InvalidDataException("安装文件大小不匹配：" + Path.GetFileName(path));
                if (hash != null)
                {
                    string actualHash;
                    using (var sha = SHA256.Create())
                        actualHash = Hex(sha.ComputeHash(file));
                    if (actualHash != hash)
                        throw new InvalidDataException("安装文件 SHA-256 不匹配：" + Path.GetFileName(path));
                    if (cache != null && bytes > FastCacheThresholdBytes)
                        cache.Record(path, file.Length, ToFileTimeTicks(info.WriteHigh, info.WriteLow), actualHash);
                }
            }
        }

        private static byte[] ReadSmall(string path, int maxBytes)
        {
            using (var file = new FileStream(OpenPhysical(path, false, true), FileAccess.Read))
            {
                if (file.Length > maxBytes)
                    throw new InvalidDataException("清单或安装标记大小异常：" + Path.GetFileName(path));
                byte[] bytes = new byte[(int)file.Length];
                int offset = 0;
                while (offset < bytes.Length)
                {
                    int count = file.Read(bytes, offset, bytes.Length - offset);
                    if (count == 0) throw new EndOfStreamException(path);
                    offset += count;
                }
                return bytes;
            }
        }

        private static string ReadMarker(string path) { return Encoding.ASCII.GetString(ReadSmall(path, 512)); }
        private static string Hex(byte[] bytes) { return BitConverter.ToString(bytes).Replace("-", "").ToLowerInvariant(); }
        private static string Hash(byte[] bytes)
        {
            using (var sha = SHA256.Create()) return Hex(sha.ComputeHash(bytes));
        }

        private static bool Related(string left, string right) { return Within(left, right) || Within(right, left); }
        private static bool Within(string parent, string child)
        {
            return PathComparer.Equals(child, parent) || child.StartsWith(parent + "\\", StringComparison.OrdinalIgnoreCase);
        }

        private static string LocalDirectory(string input, bool allowMissing, bool requireNtfs)
        {
            string path = (input ?? String.Empty).Replace('/', '\\').TrimEnd('\\');
            if (path.Length < 4 || !Regex.IsMatch(path, @"\A[A-Za-z]:\\") || path.IndexOf(':', 2) >= 0)
                throw new ArgumentException("请选择本机驱动器上的绝对目录路径。");
            string[] parts = path.Substring(3).Split('\\');
            foreach (string part in parts)
                if (InvalidComponent(part))
                    throw new ArgumentException("目录路径包含无效或别名组件。");
            string volume = path.Substring(0, 3);
            var drive = new DriveInfo(volume);
            if (drive.DriveType != DriveType.Fixed && drive.DriveType != DriveType.Removable)
                throw new InvalidOperationException("请选择本地物理驱动器。");
            CheckDirectory(volume);
            if (requireNtfs && !PathComparer.Equals(drive.DriveFormat, "NTFS"))
                throw new InvalidOperationException("按需地图库需要本机 NTFS 安装目录（当前 " + volume + " 为 " + drive.DriveFormat + " 格式）。");
            string current = volume;
            bool exists = true;
            foreach (string part in parts)
            {
                current = Path.Combine(current, part);
                exists = exists && Exists(current);
                if (exists) CheckDirectory(current);
                else if (!allowMissing) throw new DirectoryNotFoundException(current);
            }
            return path;
        }

        private static bool InvalidComponent(string part)
        {
            return part.Length == 0 || part.Length > 255 || part[0] == ' ' ||
                part.EndsWith(".", StringComparison.Ordinal) || part.EndsWith(" ", StringComparison.Ordinal) ||
                part.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 || Device.IsMatch(part.Split('.')[0].TrimEnd(' '));
        }

        private static bool Exists(string path)
        {
            uint attributes = GetFileAttributes(Extended(path));
            if (attributes != UInt32.MaxValue) return true;
            int error = Marshal.GetLastWin32Error();
            if (error == 2 || error == 3) return false;
            throw new Win32Exception(error, path);
        }

        private static void CheckDirectory(string path)
        {
            using (OpenPhysical(path, true, false)) { }
        }

        private static string DirectoryIdentity(string path)
        {
            using (SafeFileHandle directory = OpenPhysical(path, true, false))
            {
                FileInformation info = GetInfo(directory);
                return info.Volume.ToString(CultureInfo.InvariantCulture) + "-" +
                    (((ulong)info.IndexHigh << 32) | info.IndexLow).ToString(CultureInfo.InvariantCulture);
            }
        }

        private static string Extended(string path) { return @"\\?\" + path; }

        private static SafeFileHandle OpenPhysical(string path, bool directory, bool read, bool sequential = false)
        {
            FileInformation ignored;
            return OpenPhysical(path, directory, read, sequential, out ignored);
        }

        private static SafeFileHandle OpenPhysical(string path, bool directory, bool read, bool sequential, out FileInformation info)
        {
            const uint ReadAttributes = 0x80, GenericRead = 0x80000000, ShareRead = 1, ShareWrite = 2;
            const uint OpenExisting = 3, BackupSemantics = 0x02000000, OpenReparsePoint = 0x00200000;
            const uint ScanSequentially = 0x08000000;
            var handle = CreateFile(Extended(path), read ? GenericRead : ReadAttributes,
                directory ? ShareRead | ShareWrite : ShareRead, IntPtr.Zero, OpenExisting,
                BackupSemantics | OpenReparsePoint | (sequential ? ScanSequentially : 0), IntPtr.Zero);
            if (handle.IsInvalid)
            {
                int error = Marshal.GetLastWin32Error();
                handle.Dispose();
                throw new Win32Exception(error, "无法打开本机路径：" + path);
            }
            try
            {
                info = GetInfo(handle);
                var flags = (FileAttributes)info.Attributes;
                if ((flags & (FileAttributes.ReparsePoint | FileAttributes.Device)) != 0 ||
                    ((flags & FileAttributes.Directory) != 0) != directory || (!directory && info.Links != 1))
                    throw new InvalidOperationException("需要物理普通目录或单链接普通文件：" + path);
                var resolved = new StringBuilder(path.Length + 1024);
                uint count = GetFinalPathNameByHandle(handle, resolved, (uint)resolved.Capacity, 0);
                if (count == 0) throw new Win32Exception(Marshal.GetLastWin32Error(), path);
                if (count >= resolved.Capacity || !PathComparer.Equals(resolved.ToString().TrimEnd('\\'), Extended(path).TrimEnd('\\')))
                    throw new InvalidOperationException("请选择原始路径，不能使用别名：" + path);
                return handle;
            }
            catch
            {
                handle.Dispose();
                throw;
            }
        }

        private sealed class CachedVerifyEntry
        {
            internal long Size;
            internal long WriteUtcTicks;
            internal string Sha256;
        }

        private sealed class FastVerifyCache
        {
            private const string CacheDirName = ".r5m-hotfix";
            private const string CacheFileName = "verify_cache.json";
            private const int MaxCacheBytes = 2 * 1024 * 1024;
            private readonly string root;
            private readonly string rootPrefix;
            private readonly Dictionary<string, CachedVerifyEntry> entries =
                new Dictionary<string, CachedVerifyEntry>(StringComparer.OrdinalIgnoreCase);
            private bool dirty;

            private FastVerifyCache(string canonicalRoot)
            {
                root = canonicalRoot;
                rootPrefix = canonicalRoot.TrimEnd('\\') + "\\";
            }

            internal static FastVerifyCache Load(string canonicalRoot)
            {
                var cache = new FastVerifyCache(canonicalRoot);
                try
                {
                    string cachePath = Path.Combine(canonicalRoot, CacheDirName, CacheFileName);
                    if (!File.Exists(cachePath)) return cache;
                    uint attrs = GetFileAttributes(Extended(cachePath));
                    if (attrs == UInt32.MaxValue || (attrs & 0x400U) != 0U) return cache;
                    if (new FileInfo(cachePath).Length > MaxCacheBytes) return cache;
                    string raw = File.ReadAllText(cachePath, Encoding.UTF8);
                    var ser = new JavaScriptSerializer { MaxJsonLength = MaxCacheBytes, RecursionLimit = 12 };
                    var doc = ser.DeserializeObject(raw) as IDictionary<string, object>;
                    long schema;
                    if (doc == null || !TryReadInt64(doc, "schema", out schema) || schema != 1)
                        return cache;
                    object entriesObj;
                    if (!doc.TryGetValue("entries", out entriesObj)) return cache;
                    var rawEntries = entriesObj as IDictionary<string, object>;
                    if (rawEntries == null) return cache;
                    foreach (var kv in rawEntries)
                    {
                        var rec = kv.Value as IDictionary<string, object>;
                        if (rec == null) continue;
                        long size, ticks;
                        object shaObj;
                        string sha;
                        if (!TryReadInt64(rec, "size", out size) ||
                            !TryReadInt64(rec, "write_utc_ticks", out ticks) ||
                            !rec.TryGetValue("sha256", out shaObj))
                            continue;
                        sha = (shaObj as string) ?? String.Empty;
                        if (size <= 0 || String.IsNullOrEmpty(kv.Key) || !Digest.IsMatch(sha))
                            continue;
                        cache.entries[kv.Key.Replace('\\', '/')] = new CachedVerifyEntry
                        {
                            Size = size,
                            WriteUtcTicks = ticks,
                            Sha256 = sha
                        };
                    }
                }
                catch (Exception) { }
                return cache;
            }

            internal bool Matches(string fullPath, long size, long writeUtcTicks, string expectedHash)
            {
                string key = RelativeKey(fullPath);
                if (key == null || expectedHash == null) return false;
                CachedVerifyEntry entry;
                if (!entries.TryGetValue(key, out entry)) return false;
                return entry.Size == size &&
                    entry.WriteUtcTicks == writeUtcTicks &&
                    String.Equals(entry.Sha256, expectedHash, StringComparison.OrdinalIgnoreCase);
            }

            internal void Record(string fullPath, long size, long writeUtcTicks, string sha256)
            {
                string key = RelativeKey(fullPath);
                if (key == null || String.IsNullOrEmpty(sha256)) return;
                CachedVerifyEntry existing;
                if (entries.TryGetValue(key, out existing) &&
                    existing.Size == size &&
                    existing.WriteUtcTicks == writeUtcTicks &&
                    String.Equals(existing.Sha256, sha256, StringComparison.OrdinalIgnoreCase))
                    return;
                entries[key] = new CachedVerifyEntry
                {
                    Size = size,
                    WriteUtcTicks = writeUtcTicks,
                    Sha256 = sha256
                };
                dirty = true;
            }

            internal void SaveBestEffort()
            {
                if (!dirty) return;
                string tmpPath = null;
                try
                {
                    string cacheDir = Path.Combine(root, CacheDirName);
                    if (Directory.Exists(cacheDir))
                    {
                        uint dirAttrs = GetFileAttributes(Extended(cacheDir));
                        if (dirAttrs == UInt32.MaxValue || (dirAttrs & 0x400U) != 0U) return;
                    }
                    else
                    {
                        Directory.CreateDirectory(cacheDir);
                    }
                    string cachePath = Path.Combine(cacheDir, CacheFileName);
                    var rawEntries = new Dictionary<string, object>(StringComparer.OrdinalIgnoreCase);
                    foreach (var kv in entries)
                    {
                        var item = new Dictionary<string, object>(StringComparer.Ordinal);
                        item["size"] = kv.Value.Size;
                        item["write_utc_ticks"] = kv.Value.WriteUtcTicks;
                        item["sha256"] = kv.Value.Sha256;
                        rawEntries[kv.Key] = item;
                    }
                    var doc = new Dictionary<string, object>(StringComparer.Ordinal);
                    doc["schema"] = 1;
                    doc["entries"] = rawEntries;
                    var ser = new JavaScriptSerializer { MaxJsonLength = MaxCacheBytes, RecursionLimit = 12 };
                    string json = ser.Serialize(doc);
                    tmpPath = Path.Combine(cacheDir, CacheFileName + ".tmp." + Guid.NewGuid().ToString("N"));
                    File.WriteAllText(tmpPath, json, new UTF8Encoding(false));
                    if (File.Exists(cachePath)) File.Replace(tmpPath, cachePath, null);
                    else File.Move(tmpPath, cachePath);
                    dirty = false;
                }
                catch (Exception)
                {
                    if (!String.IsNullOrEmpty(tmpPath))
                    {
                        try { if (File.Exists(tmpPath)) File.Delete(tmpPath); }
                        catch (Exception) { }
                    }
                }
            }

            private string RelativeKey(string fullPath)
            {
                if (String.IsNullOrEmpty(fullPath)) return null;
                string norm = Path.GetFullPath(fullPath);
                if (!norm.StartsWith(rootPrefix, StringComparison.OrdinalIgnoreCase) || norm.Length <= rootPrefix.Length)
                    return null;
                return norm.Substring(rootPrefix.Length).Replace('\\', '/');
            }

            private static bool TryReadInt64(IDictionary<string, object> dict, string key, out long value)
            {
                value = 0;
                object obj;
                if (dict == null || !dict.TryGetValue(key, out obj) || obj == null) return false;
                try
                {
                    if (obj is string)
                        return Int64.TryParse((string)obj, NumberStyles.Integer, CultureInfo.InvariantCulture, out value);
                    value = Convert.ToInt64(obj, CultureInfo.InvariantCulture);
                    return true;
                }
                catch (Exception)
                {
                    return false;
                }
            }
        }

        private static FileInformation GetInfo(SafeFileHandle file)
        {
            FileInformation info;
            if (!GetFileInformationByHandle(file, out info)) throw new Win32Exception(Marshal.GetLastWin32Error());
            return info;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct FileInformation
        {
            internal uint Attributes, CreationLow, CreationHigh, AccessLow, AccessHigh, WriteLow, WriteHigh,
                Volume, SizeHigh, SizeLow, Links, IndexHigh, IndexLow;
        }

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true, EntryPoint = "CreateFileW")]
        private static extern SafeFileHandle CreateFile(string name, uint access, uint sharing, IntPtr security,
            uint disposition, uint flags, IntPtr template);

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true, EntryPoint = "GetFileAttributesW")]
        private static extern uint GetFileAttributes(string path);

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true, EntryPoint = "GetFinalPathNameByHandleW")]
        private static extern uint GetFinalPathNameByHandle(SafeFileHandle handle, StringBuilder path, uint length, uint flags);

        [DllImport("kernel32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool GetFileInformationByHandle(SafeFileHandle handle, out FileInformation information);
    }
}
