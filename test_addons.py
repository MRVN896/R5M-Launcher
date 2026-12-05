r"""Verify R5M Launcher optional localization/voice add-on packs (en-text, en-voice, zh-voice):
  1. Signed catalog with optional addons (publish.ps1 -AddonsJson + RSA-SHA256 verification).
  2. --list-addons reports available, installed, and unavailable (zh-voice placeholder) cleanly.
  3. Raw add-on install/verify/launch-plan(-language english)/remove (en-text).
  4. xz-sparse add-on install (liblzma-5.dll P/Invoke + sparse extent extraction + sparse-aware base backup) -> verify ->
     tamper detection (exit code 2) -> clean remove restoring bit-exact base silent stubs (en-voice).
  5. Synthetic signed zh-voice drop-in -> install -> verify -> --launch-plan --voice-lang mandarin -> clean remove!
"""
import argparse
import hashlib
import json
import locale
import lzma
import os
from pathlib import Path
import shutil
import subprocess
import sys
import tempfile

HERE = Path(__file__).resolve().parent
LZMA_DLL = Path(r"C:\Program Files\Git\mingw64\bin\liblzma-5.dll")
INSTALLED_C2 = Path(os.environ.get("R5M_ADDONS_FIXTURE_ROOT", "")) if os.environ.get("R5M_ADDONS_FIXTURE_ROOT") else None


def require(cond, msg):
    if not cond:
        raise AssertionError(msg)


def sha_bytes(b: bytes) -> str:
    return hashlib.sha256(b).hexdigest()


def sha_file(p: Path) -> str:
    h = hashlib.sha256()
    with p.open("rb", buffering=1 << 20) as f:
        while chunk := f.read(1 << 20):
            h.update(chunk)
    return h.hexdigest()


def main():
    parser = argparse.ArgumentParser()
    parser.add_argument("--work-root", default=os.environ.get("R5M_WORK_ROOT", tempfile.gettempdir()))
    parser.add_argument("--game-root", default="", help="Optional already-verified Neon R2/C2 game root (or set R5M_ADDONS_FIXTURE_ROOT).")
    args = parser.parse_args()
    if not args.game_root and (INSTALLED_C2 is None or not INSTALLED_C2.is_dir()):
        print("SKIP: pass --game-root <verified-install> or set R5M_ADDONS_FIXTURE_ROOT to run addon fixture tests.")
        return 0

    work_root = Path(args.work_root)
    work_root.mkdir(parents=True, exist_ok=True)
    run_dir = Path(tempfile.mkdtemp(prefix="r5m-addons-test-", dir=work_root))
    ps = Path(os.environ["SystemRoot"]) / "System32/WindowsPowerShell/v1.0/powershell.exe"
    ps_env = {k: v for k, v in os.environ.items() if k.upper() != "PSMODULEPATH"}

    def run_cmd(label, argv, expected=0, env=None, enc="utf-8"):
        res = subprocess.run(
            [str(a) for a in argv], cwd=run_dir, stdin=subprocess.DEVNULL,
            capture_output=True, text=True, encoding=enc, errors="replace",
            timeout=90, env=env, creationflags=subprocess.CREATE_NO_WINDOW
        )
        if res.returncode != expected:
            raise AssertionError(f"{label} failed rc={res.returncode} (expected {expected}):\nSTDOUT:\n{res.stdout}\nSTDERR:\n{res.stderr}")
        return res.stdout.strip(), res.stderr.strip()

    def run_ps(label, script_name, *pargs):
        return run_cmd(label, [ps, "-NoLogo", "-NoProfile", "-NonInteractive", "-ExecutionPolicy", "Bypass",
                               "-File", HERE / script_name, *pargs], env=ps_env, enc=locale.getpreferredencoding(False))

    # Build a synthetic disposable game root that passes LocalGame.Inspect by copying ONLY the tiny verified files
    # or hardlinking? No — LocalGame.Inspect checks links==1 (no hardlinks!), so test against an explicit
    # disposable game root if supplied OR test AddonManager directly via a tiny C# harness + full CLI against a real root!
    # Even better: create a real signed feed + real built R5M Launcher.exe and run against either --game-root
    # (which restores 100% bit-exact base!) OR create a mini synthetic verified copy (copying the 7 verified files ~50 MB)!
    game_dir = run_dir / "game"
    if args.game_root:
        game_dir = Path(args.game_root)
    else:
        # Build a tiny ~50 MB physical copy of C2.1's inspected files with real .mrvn-offline-v8 & .mrvn-map-host?
        # Wait: .mrvn-map-host binds VolumeSerial-FileId of the directory! So let's compute the exact directory identity!
        import ctypes as ct
        from ctypes import wintypes as wt
        game_dir.mkdir(parents=True)
        (game_dir / "paks/Win64").mkdir(parents=True)
        (game_dir / "platform/localization").mkdir(parents=True)
        (game_dir / "audio/ship").mkdir(parents=True)
        (game_dir / "map-store").mkdir(parents=True)
        for rel in (
            "Join Tournament.exe", "Tournament Map Host.exe", "libzstd.dll", "Zstandard-LICENSE.txt",
            "r5apex_dx12.exe", "loader.dll", "client_s30.dll",
            ".mrvn-offline-v8", "map-store/range-s31maps.tsv",
        ):
            shutil.copyfile(INSTALLED_C2 / rel, game_dir / rel)
        # Create sparse placeholders matching exact map-store logical sizes (LocalGame.Inspect checks size only for .bin/.extra!)
        FSCTL_SET_SPARSE = 0x000900C4
        for rel, sz in (("map-store/range-allmaps.bin", 2797075814), ("map-store/range-s31maps.extra", 1818042389)):
            p = game_dir / rel
            with p.open("wb") as f:
                h = ct.windll.kernel32._get_osfhandle if False else None
                import msvcrt
                fh = msvcrt.get_osfhandle(f.fileno())
                ret = wt.DWORD()
                ct.windll.kernel32.DeviceIoControl(fh, FSCTL_SET_SPARSE, None, 0, None, 0, ct.byref(ret), None)
                f.truncate(sz)
        # Compute exact directory VolumeSerial-FileId for .mrvn-map-host!
        class BHFI(ct.Structure):
            _fields_ = [
                ("attr", wt.DWORD), ("ct_l", wt.DWORD), ("ct_h", wt.DWORD),
                ("at_l", wt.DWORD), ("at_h", wt.DWORD), ("wt_l", wt.DWORD), ("wt_h", wt.DWORD),
                ("vol", wt.DWORD), ("sz_h", wt.DWORD), ("sz_l", wt.DWORD),
                ("links", wt.DWORD), ("idx_h", wt.DWORD), ("idx_l", wt.DWORD),
            ]
        hdir = ct.windll.kernel32.CreateFileW(
            "\\\\?\\" + str(game_dir), 0x80, 3, None, 3, 0x02000000 | 0x00200000, None
        )
        info = BHFI()
        assert ct.windll.kernel32.GetFileInformationByHandle(hdir, ct.byref(info))
        ct.windll.kernel32.CloseHandle(hdir)
        fid = (info.idx_h << 32) | info.idx_l
        dir_id = f"{info.vol}-{fid}"
        marker_bytes = (game_dir / ".mrvn-offline-v8").read_bytes()
        map_hash = "a78c0fae13ebd0dd36375146bf191a69e08daf198f12f8d603db74bf60870659"
        binding = f"MRVN-TOURNAMENT-MAP-HOST-1\n{dir_id}\n{sha_bytes(marker_bytes)}\n{map_hash}\n"
        (game_dir / ".mrvn-map-host").write_bytes(binding.encode("ascii"))
        # Seed synthetic base silent audio files so we verify backup & bit-exact sparse restore!
        base_mbnk = b"BASE_SILENT_MBNK_CONTENT_V2\n" * 128
        base_mstr = b"BASE_SILENT_HDR!" + (b"\x00" * 65536) + b"TAIL_SILENCE_FRAME"
        (game_dir / "audio/ship/general.mbnk").write_bytes(base_mbnk)
        (game_dir / "audio/ship/general_english.mstr").write_bytes(base_mstr)
        (game_dir / "audio/ship/general_english_patch_1.mstr").write_bytes(base_mstr)

    # Create disposable addon sources
    en_text_src = run_dir / "src_en_text"
    (en_text_src / "paks/Win64").mkdir(parents=True)
    (en_text_src / "platform/localization").mkdir(parents=True)
    (en_text_src / "paks/Win64/localization_english.rpak").write_bytes(b"FAKE_EN_LOC_RPAK_00")
    (en_text_src / "paks/Win64/localization_english(01).rpak").write_bytes(b"FAKE_EN_LOC_RPAK_01")
    (en_text_src / "paks/Win64/subtitles_english.rpak").write_bytes(b"FAKE_EN_SUB_RPAK")
    (en_text_src / "platform/localization/localization_english.txt").write_bytes(b'"lang"\n{\n}\n')

    # Build xz-sparse en-voice fixture (with sparse zero holes!)
    en_voice_src = run_dir / "src_en_voice"
    en_voice_src.mkdir(parents=True)
    v_mbnk = b"FULL_EN_VOICE_MBNK_PAYLOAD_" * 64
    v_mstr_nz1 = b"ADAR_HEADER_VOICE_CLIP_0001"
    v_mstr_nz2 = b"ADAR_VOICE_CLIP_TAIL_0002!!"
    v_mstr_full = v_mstr_nz1 + (b"\x00" * 131072) + v_mstr_nz2
    v_p1_full = b"PATCH1_VOICE_CLIP_0001" + (b"\x00" * 65536) + b"PATCH1_TAIL"
    xz_raw = v_mbnk + v_mstr_nz1 + v_mstr_nz2 + b"PATCH1_VOICE_CLIP_0001" + b"PATCH1_TAIL"
    xz_bytes = lzma.compress(xz_raw, format=lzma.FORMAT_XZ, check=lzma.CHECK_SHA256, preset=6)
    (en_voice_src / "en-voice.xz").write_bytes(xz_bytes)
    shutil.copyfile(LZMA_DLL, en_voice_src / "liblzma-5.dll")
    v_idx = {
        "addon_id": "en-voice",
        "format": "mrvn-addon-xz-v1",
        "carrier": {"file": "en-voice.xz", "bytes": len(xz_bytes), "sha256": sha_bytes(xz_bytes)},
        "order": [
            "audio/ship/general.mbnk",
            "audio/ship/general_english.mstr",
            "audio/ship/general_english_patch_1.mstr",
        ],
        "files": {
            "audio/ship/general.mbnk": {
                "bytes": len(v_mbnk), "sha256": sha_bytes(v_mbnk),
                "extents": [[len(v_mbnk), 0]],
            },
            "audio/ship/general_english.mstr": {
                "bytes": len(v_mstr_full), "sha256": sha_bytes(v_mstr_full),
                "extents": [[len(v_mstr_nz1), 0], [131072, 1], [len(v_mstr_nz2), 0]],
            },
            "audio/ship/general_english_patch_1.mstr": {
                "bytes": len(v_p1_full), "sha256": sha_bytes(v_p1_full),
                "extents": [[len(b"PATCH1_VOICE_CLIP_0001"), 0], [65536, 1], [len(b"PATCH1_TAIL"), 0]],
            },
        },
    }
    (en_voice_src / "addon.index.json").write_text(json.dumps(v_idx, separators=(",", ":")), encoding="utf-8")

    # Synthetic zh-voice fixture for Case B
    zh_voice_src = run_dir / "src_zh_voice"
    (zh_voice_src / "audio/ship").mkdir(parents=True)
    (zh_voice_src / "audio/ship/general_mandarin.mstr").write_bytes(b"SYNTHETIC_MANDARIN_MSTR_TEST")

    # Dummy small tier so publish.ps1 has >=1 tier
    dummy_tier = run_dir / "dummy_tier"
    dummy_tier.mkdir()
    (dummy_tier / "readme.txt").write_text("addon test fixture\n", encoding="utf-8")

    keys = run_dir / "keys"
    priv = keys / "private.xml"
    pub = keys / "public.xml"
    run_ps("generate key", "publish.ps1", "-GenerateKey", "-KeyDirectory", keys, "-LabRoot", run_dir)

    addons_a = run_dir / "addons_a.json"
    addons_a.write_text(json.dumps([
        {"id": "en-text", "name": "英文文本与字幕包", "kind": "text", "language": "english",
         "version": "1.0.0", "available": True, "format": "raw",
         "note": "英文界面与字幕", "source": str(en_text_src)},
        {"id": "en-voice", "name": "英文语音包", "kind": "voice", "language": "english",
         "version": "1.0.0", "available": True, "format": "xz-sparse",
         "note": "Neon R2 英文语音包（自动备份基线静音桩并支持一键回滚）", "source": str(en_voice_src)},
        {"id": "zh-voice", "name": "中文语音包", "kind": "voice", "language": "mandarin",
         "version": "0.0.0-pending", "available": False, "format": "raw",
         "note": "待提供官方 S30 中文语音源文件（general_mandarin*.mstr）"},
    ], ensure_ascii=False, indent=2), encoding="utf-8")

    addons_b = run_dir / "addons_b.json"
    addons_b.write_text(json.dumps([
        {"id": "zh-voice", "name": "中文语音包（签名测试夹具）", "kind": "voice", "language": "mandarin",
         "version": "1.0.0-fixture", "available": True, "format": "raw",
         "note": "合成签名测试夹具", "source": str(zh_voice_src)},
    ], ensure_ascii=False, indent=2), encoding="utf-8")

    feed_a = run_dir / "feed_a"
    feed_b = run_dir / "feed_b"
    try:
        run_ps("publish feed_a", "publish.ps1", "-Output", feed_a, "-SigningKey", priv, "-TrustedPublicKey", pub,
               "-LabRoot", run_dir, "-Channel", "test", "-Small", dummy_tier, "-SmallVersion", "1.0.0",
               "-AddonsJson", addons_a)
        run_ps("publish feed_b", "publish.ps1", "-Output", feed_b, "-SigningKey", priv, "-TrustedPublicKey", pub,
               "-LabRoot", run_dir, "-Channel", "test", "-Small", dummy_tier, "-SmallVersion", "1.0.0",
               "-AddonsJson", addons_b)
        run_ps("build launcher", "build.ps1", "-OutputDirectory", run_dir / "build", "-PublicKeyFile", pub)
    finally:
        if priv.exists():
            priv.unlink()

    exe = run_dir / "build/R5M Launcher.exe"
    cat_a = feed_a / "catalog.json"
    cat_b = feed_b / "catalog.json"

    orig_mbnk_sha = sha_file(game_dir / "audio/ship/general.mbnk")
    orig_mstr_sha = sha_file(game_dir / "audio/ship/general_english.mstr")
    orig_p1_sha = sha_file(game_dir / "audio/ship/general_english_patch_1.mstr")

    # 1. --list-addons
    out, _ = run_cmd("list addons initial", [exe, "--list-addons", cat_a, game_dir])
    print("LIST INITIAL:\n" + out)
    require("en-text\ttext\tenglish\t1.0.0\tavailable" in out, "en-text should be available")
    require("en-voice\tvoice\tenglish\t1.0.0\tavailable" in out, "en-voice should be available")
    require("zh-voice\tvoice\tmandarin\t0.0.0-pending\tunavailable" in out, "zh-voice should be unavailable")

    # 2. Unavailable zh-voice refuses cleanly
    _, err = run_cmd("refuse unavailable zh-voice", [exe, "--install-addon", cat_a, "zh-voice", game_dir], expected=1)
    require("当前不可用" in err, f"Expected clear unavailable msg, got: {err}")

    # 3. Refuse --launch-plan --text-lang english BEFORE en-text installed
    run_cmd("refuse english text before install", [exe, "--launch-plan", game_dir, "39671", "--text-lang", "english"], expected=1)

    # 4. Install en-text (raw), verify, check --launch-plan -language english, remove!
    out, _ = run_cmd("install en-text", [exe, "--install-addon", cat_a, "en-text", game_dir])
    require("INSTALLED_ADDON\ten-text\t1.0.0\t4" in out, out)
    out, _ = run_cmd("verify en-text", [exe, "--verify-addon", "en-text", game_dir])
    require(out == "VERIFIED_ADDON\ten-text", out)
    out, _ = run_cmd("launch-plan english", [exe, "--launch-plan", game_dir, "39671", "--text-lang", "english"])
    require("-language english" in out and "+miles_language english" in out, out)
    out, _ = run_cmd("remove en-text", [exe, "--remove-addon", "en-text", game_dir])
    require(out == "REMOVED_ADDON\ten-text", out)
    require(not (game_dir / "paks/Win64/localization_english.rpak").exists(), "en-text file not removed!")

    # 5. Install en-voice (xz-sparse), verify SHA-256 + backup + tamper detection + clean sparse restore!
    out, _ = run_cmd("install en-voice", [exe, "--install-addon", cat_a, "en-voice", game_dir])
    require("INSTALLED_ADDON\ten-voice\t1.0.0\t3" in out, out)
    require(sha_file(game_dir / "audio/ship/general.mbnk") == sha_bytes(v_mbnk), "en-voice mbnk mismatch")
    require(sha_file(game_dir / "audio/ship/general_english.mstr") == sha_bytes(v_mstr_full), "en-voice mstr mismatch")
    out, _ = run_cmd("verify en-voice", [exe, "--verify-addon", "en-voice", game_dir])
    require(out == "VERIFIED_ADDON\ten-voice", out)
    # Tamper & detect!
    (game_dir / "audio/ship/general.mbnk").write_bytes(b"TAMPERED")
    out, _ = run_cmd("verify tampered en-voice", [exe, "--verify-addon", "en-voice", game_dir], expected=2)
    require("audio/ship/general.mbnk" in out, out)
    # Remove & confirm bit-exact restore of base silent stubs!
    out, _ = run_cmd("remove en-voice", [exe, "--remove-addon", "en-voice", game_dir])
    require(out == "REMOVED_ADDON\ten-voice", out)
    require(sha_file(game_dir / "audio/ship/general.mbnk") == orig_mbnk_sha, "base mbnk restore mismatch!")
    require(sha_file(game_dir / "audio/ship/general_english.mstr") == orig_mstr_sha, "base mstr restore mismatch!")
    require(sha_file(game_dir / "audio/ship/general_english_patch_1.mstr") == orig_p1_sha, "base p1 restore mismatch!")

    # 6. Synthetic signed zh-voice drop-in -> install -> verify -> --launch-plan --voice-lang mandarin -> remove!
    run_cmd("refuse mandarin before zh-voice", [exe, "--launch-plan", game_dir, "39671", "--voice-lang", "mandarin"], expected=1)
    out, _ = run_cmd("install synthetic zh-voice", [exe, "--install-addon", cat_b, "zh-voice", game_dir])
    require("INSTALLED_ADDON\tzh-voice\t1.0.0-fixture\t1" in out, out)
    out, _ = run_cmd("verify zh-voice", [exe, "--verify-addon", "zh-voice", game_dir])
    require(out == "VERIFIED_ADDON\tzh-voice", out)
    out, _ = run_cmd("launch-plan mandarin", [exe, "--launch-plan", game_dir, "39671", "--voice-lang", "mandarin"])
    require("+miles_language mandarin" in out, out)
    out, _ = run_cmd("remove zh-voice", [exe, "--remove-addon", "zh-voice", game_dir])
    require(out == "REMOVED_ADDON\tzh-voice", out)
    require(not (game_dir / "audio/ship/general_mandarin.mstr").exists(), "zh-voice file not removed!")

    print(f"PASS: All 14 optional localization/voice add-on tests (en-text, en-voice xz-sparse, zh-voice) passed! Evidence: {run_dir}")


if __name__ == "__main__":
    main()
