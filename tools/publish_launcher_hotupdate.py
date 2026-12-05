#!/usr/bin/env python3
"""
R5M Launcher Hot-Update Publisher (Sanitized Generic Toolchain).

Supports:
  1. `--local-output <dir>`: writes static artifacts (`channel/<ch>/launcher.json(.sig)`,
     `downloads/launcher/<sha256>.exe`, `downloads/R5M-Launcher.exe(.sha256)` with st_nlink=1)
     ready for GitHub Releases, Cloudflare R2, S3, COS, or Nginx.
  2. `--publish-ssh`: pushes immutable blob + metadata to a configured origin host & optional
     rclone COS bucket (`--s3-acl public-read`) strictly via CLI/environment variables.
"""
from __future__ import annotations

import argparse
import hashlib
import json
import os
import re
import subprocess
import sys
import urllib.request
from pathlib import Path

sys.path.insert(0, str(Path(__file__).resolve().parent))
import signing_utils as su


def main() -> None:
    ap = argparse.ArgumentParser(description="Publish signed R5M Launcher hot-update")
    ap.add_argument("--exe", required=True, help="Path to compiled R5M Launcher.exe")
    ap.add_argument("--version", required=True, help="SemVer version matching EXE --version (e.g. 1.2.20)")
    ap.add_argument("--notes", default="", help="Release notes shown in launcher update banner")
    ap.add_argument("--channel", default=os.environ.get("R5M_CHANNEL", "v1"))
    ap.add_argument("--key", default="", help="RSA private key path (PEM or XML). Defaults to env vars")
    ap.add_argument("--public-key", default=os.environ.get("R5M_PUBLIC_KEY_PATH", ""), help="Optional public.xml path to self-verify signature")
    ap.add_argument("--channel-base-url", default=os.environ.get("R5M_CHANNEL_BASE_URL", "https://r5mrvn.com"))
    ap.add_argument("--blob-base-url", default=os.environ.get("R5M_BLOB_BASE_URL", ""), help="Base URL for /downloads/launcher/<sha256>.exe (defaults to --channel-base-url)")
    ap.add_argument("--download-url", default="", help="Override exact download URL in launcher.json (e.g. GitHub Release asset URL)")
    ap.add_argument("--local-output", default="", help="Write static output tree to directory (no SSH required)")
    ap.add_argument("--skip-version-probe", action="store_true", help="Skip executing `<exe> --version` (for cross-OS signing)")
    ap.add_argument("--publish-ssh", action="store_true", help="Upload via SSH + optional rclone COS sync")
    ap.add_argument("--ssh-host", default=os.environ.get("R5M_PUBLISH_SSH_HOST", ""))
    ap.add_argument("--ssh-user", default=os.environ.get("R5M_PUBLISH_SSH_USER", ""))
    ap.add_argument("--ssh-key", default=os.environ.get("R5M_PUBLISH_SSH_KEY", ""))
    ap.add_argument("--remote-web-root", default=os.environ.get("R5M_REMOTE_WEB_ROOT", "/var/www/r5m"))
    ap.add_argument("--remote-db-path", default=os.environ.get("R5M_REMOTE_DB_PATH", ""))
    ap.add_argument("--rclone-remote", default=os.environ.get("R5M_RCLONE_REMOTE", ""))
    ap.add_argument("--rclone-config", default=os.environ.get("R5M_RCLONE_CONFIG", ""))
    ap.add_argument("--web-index", default="", help="Optional HTML download page file to update SHA-256 / size / version")
    args = ap.parse_args()

    exe_path = Path(args.exe).resolve()
    if not exe_path.is_file():
        raise FileNotFoundError(exe_path)

    exe_bytes = exe_path.read_bytes()
    if exe_bytes[:2] != b"MZ":
        raise ValueError("EXE must start with MZ PE header")
    exe_sha = hashlib.sha256(exe_bytes).hexdigest()
    exe_size = len(exe_bytes)
    mb_str = f"{exe_size / (1024 * 1024):.2f} MB"
    print(f"Launcher: {exe_path.name} size={exe_size} ({mb_str}) sha256={exe_sha}")

    if not args.skip_version_probe and sys.platform == "win32":
        ver_proc = subprocess.run(
            [str(exe_path), "--version"],
            stdin=subprocess.DEVNULL, capture_output=True, text=True, encoding="utf-8", errors="replace", timeout=30,
        )
        if ver_proc.returncode != 0:
            raise RuntimeError(f"{exe_path.name} --version failed (rc={ver_proc.returncode}): {ver_proc.stderr}")
        parts = ver_proc.stdout.strip().split()
        if len(parts) < 2 or parts[0] != args.version or parts[1].lower() != exe_sha:
            raise RuntimeError(
                f"Version/SHA mismatch! expected {args.version} {exe_sha}, binary reported {ver_proc.stdout.strip()!r}"
            )
        print(f"Verified binary --version OK: {parts[0]} ({parts[1][:16]}...)")

    blob_base = (args.blob_base_url or args.channel_base_url).rstrip("/")
    dl_url = args.download_url.strip() or f"{blob_base}/downloads/launcher/{exe_sha}.exe"
    manifest_obj = {
        "schema": 1,
        "version": args.version,
        "size": exe_size,
        "sha256": exe_sha,
        "url": dl_url,
        "notes": args.notes,
    }
    manifest_bytes = (json.dumps(manifest_obj, ensure_ascii=False, indent=2) + "\n").encode("utf-8")

    key_xml = su.resolve_signing_key_xml(args.key or None)
    sig_bytes = su.sign_bytes_rsa_sha256(manifest_bytes, key_xml)
    pub_xml = Path(args.public_key).read_text("utf-8") if args.public_key else su.extract_public_xml(key_xml)
    su.verify_bytes_rsa_sha256(manifest_bytes, sig_bytes, pub_xml)
    print(f"RSA-2048 signature verified OK ({hashlib.sha256(manifest_bytes).hexdigest()[:16]}).")

    sha_line = f"{exe_sha} *R5M Launcher.exe\n"

    if args.local_output:
        loc = Path(args.local_output).resolve()
        ch_dir = loc / "channel" / args.channel
        dl_dir = loc / "downloads"
        imm_dir = dl_dir / "launcher"
        ch_dir.mkdir(parents=True, exist_ok=True)
        imm_dir.mkdir(parents=True, exist_ok=True)
        (ch_dir / "launcher.json").write_bytes(manifest_bytes)
        (ch_dir / "launcher.json.sig").write_bytes(sig_bytes)
        su.copy_physical_no_hardlink(exe_path, imm_dir / f"{exe_sha}.exe")
        su.copy_physical_no_hardlink(exe_path, dl_dir / "R5M-Launcher.exe")
        (dl_dir / "R5M-Launcher.exe.sha256").write_text(sha_line, encoding="utf-8")
        print(f"LOCAL_OUTPUT_OK: {loc}")

    if args.publish_ssh:
        if not args.ssh_host:
            raise ValueError("--ssh-host or R5M_PUBLISH_SSH_HOST is required with --publish-ssh")
        target = su.ssh_target(args.ssh_host, args.ssh_user)
        web_root = args.remote_web_root.rstrip("/")
        dl_root = f"{web_root}/downloads"
        su.ssh_run_retry(target, args.ssh_key, f"mkdir -p '{dl_root}/launcher'")

        def scp_retry(src_file: Path, dest_remote: str) -> None:
            cmd = ["scp", *su.ssh_opts(args.ssh_key), str(src_file), f"{target}:{dest_remote}"]
            p = subprocess.run(cmd, stdin=subprocess.DEVNULL, capture_output=True, text=True, timeout=180)
            if p.returncode != 0:
                raise RuntimeError(f"SCP {src_file} -> {dest_remote} failed: {p.stderr}")

        scp_retry(exe_path, f"{dl_root}/launcher/{exe_sha}.exe")
        su.ssh_run_retry(
            target, args.ssh_key,
            f"cp -f '{dl_root}/launcher/{exe_sha}.exe' '{dl_root}/R5M-Launcher.exe.tmp' && "
            f"mv -f '{dl_root}/R5M-Launcher.exe.tmp' '{dl_root}/R5M-Launcher.exe'",
        )
        su.ssh_run_retry(target, args.ssh_key, f"cat > '{dl_root}/R5M-Launcher.exe.sha256'", stdin_bytes=sha_line.encode("utf-8"))

        if args.rclone_remote:
            cfg_flag = f"--config '{args.rclone_config}' " if args.rclone_config else ""
            rc_remote = args.rclone_remote.rstrip("/")
            su.ssh_run_retry(
                target, args.ssh_key,
                f"rclone {cfg_flag}copyto '{dl_root}/launcher/{exe_sha}.exe' '{rc_remote}/downloads/launcher/{exe_sha}.exe' "
                f"--s3-no-check-bucket --s3-acl public-read --header-upload 'Content-Type: application/octet-stream' "
                f"--header-upload 'Cache-Control: public, max-age=31536000, immutable, no-transform' && "
                f"rclone {cfg_flag}copyto '{dl_root}/R5M-Launcher.exe' '{rc_remote}/downloads/R5M-Launcher.exe' "
                f"--s3-no-check-bucket --s3-acl public-read --header-upload 'Content-Type: application/octet-stream' "
                f"--header-upload 'Cache-Control: public, max-age=300, no-transform' && "
                f"rclone {cfg_flag}copyto '{dl_root}/R5M-Launcher.exe.sha256' '{rc_remote}/downloads/R5M-Launcher.exe.sha256' "
                f"--s3-no-check-bucket --s3-acl public-read --header-upload 'Content-Type: text/plain; charset=utf-8' "
                f"--header-upload 'Cache-Control: public, max-age=300, no-transform' && echo COS_LAUNCHER_SYNC_OK",
            )

        if args.web_index:
            idx = Path(args.web_index).resolve()
            html = idx.read_text(encoding="utf-8")
            html_new = re.sub(r'(<code id="dl-launcher-sha"[^>]*>)[0-9a-f]{64}(</code>)', rf"\g<1>{exe_sha}\g<2>", html)
            html_new = re.sub(r'(<span class="dl-spec-val mono">)\d+\.\d{2}\s*MB(</span>)', rf"\g<1>{mb_str}\g<2>", html_new)
            html_new = re.sub(r'(R5M Launcher\.exe[（(])\d+\.\d{2}\s*MB([）)])', rf"\g<1>{mb_str}\g<2>", html_new)
            html_new = re.sub(r'(<span class="badge badge--solid mono">)v\d+\.\d+\.\d+(</span>)', rf"\g<1>v{args.version}\g<2>", html_new, count=1)
            if html_new != html:
                idx.write_text(html_new, encoding="utf-8")
                scp_retry(idx, f"{web_root}/public/index.html")

        if args.remote_db_path:
            su.upsert_sqlite_channel_file(target, args.ssh_key, args.remote_db_path, args.channel,
                                          "launcher.json", "application/json", manifest_bytes)
            su.upsert_sqlite_channel_file(target, args.ssh_key, args.remote_db_path, args.channel,
                                          "launcher.json.sig", "text/plain; charset=utf-8", sig_bytes)
        else:
            ch_remote = f"{web_root}/channel/{args.channel}"
            su.ssh_run_retry(target, args.ssh_key, f"mkdir -p '{ch_remote}'")
            su.ssh_run_retry(target, args.ssh_key, f"cat > '{ch_remote}/launcher.json'", stdin_bytes=manifest_bytes)
            su.ssh_run_retry(target, args.ssh_key, f"cat > '{ch_remote}/launcher.json.sig'", stdin_bytes=sig_bytes)

        req = urllib.request.Request(dl_url, headers={"User-Agent": su.UA, "Range": "bytes=0-1"})
        with urllib.request.urlopen(req, timeout=20) as r:
            if r.status != 206 or r.read() != b"MZ":
                raise RuntimeError(f"Unexpected range check result for {dl_url}: status={r.status}")

    print(f"LAUNCHER_HOTUPDATE_PUBLISHED_OK! version={args.version} sha256={exe_sha}")


if __name__ == "__main__":
    main()
