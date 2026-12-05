#!/usr/bin/env python3
"""Publish signed mirrors.json + mirrors.json.sig for R5M Launcher high-speed HTTP download mirrors."""
from __future__ import annotations

import argparse
import hashlib
import json
import os
import sys
from pathlib import Path

sys.path.insert(0, str(Path(__file__).resolve().parent))
import signing_utils as su


def main() -> None:
    ap = argparse.ArgumentParser(description="Publish signed R5M mirrors.json")
    ap.add_argument("--config", default="", help="Optional path to mirrors config JSON (overrides --mirror-* options)")
    ap.add_argument("--tier", default="small")
    ap.add_argument("--version", default="1.0.0")
    ap.add_argument("--mirror-id", default="primary-cdn")
    ap.add_argument("--mirror-name", default="High-Speed Mirror")
    ap.add_argument("--mirror-base-url", default="", help="Base URL ending in /app/ e.g. https://<your-cdn-host>/p2p-v1/app/")
    ap.add_argument("--channel", default=os.environ.get("R5M_CHANNEL", "v1"))
    ap.add_argument("--key", default="", help="RSA private key path (PEM or XML) or env vars")
    ap.add_argument("--public-key", default=os.environ.get("R5M_PUBLIC_KEY_PATH", ""))
    ap.add_argument("--local-output", default="", help="Write channel/<ch>/mirrors.json(.sig) statically to this directory")
    ap.add_argument("--publish-ssh", action="store_true")
    ap.add_argument("--ssh-host", default=os.environ.get("R5M_PUBLISH_SSH_HOST", ""))
    ap.add_argument("--ssh-user", default=os.environ.get("R5M_PUBLISH_SSH_USER", ""))
    ap.add_argument("--ssh-key", default=os.environ.get("R5M_PUBLISH_SSH_KEY", ""))
    ap.add_argument("--remote-web-root", default=os.environ.get("R5M_REMOTE_WEB_ROOT", "/var/www/r5m"))
    ap.add_argument("--remote-db-path", default=os.environ.get("R5M_REMOTE_DB_PATH", ""))
    args = ap.parse_args()

    if args.config:
        manifest = json.loads(Path(args.config).resolve().read_text("utf-8"))
    else:
        if not args.mirror_base_url:
            raise ValueError("Pass either --config <mirrors.json> or --mirror-base-url <url>")
        manifest = {
            "schema": 1,
            "tier": args.tier,
            "version": args.version,
            "default_mode": "auto",
            "threads": 8,
            "chunk_mb": 8,
            "fallback_p2p_below_kbs": 512,
            "mirrors": [
                {
                    "id": args.mirror_id,
                    "name": args.mirror_name,
                    "base_url": args.mirror_base_url,
                    "bypass_proxy": True,
                    "max_threads": 8,
                    "weight": 100,
                }
            ],
        }

    raw = (json.dumps(manifest, ensure_ascii=False, indent=2) + "\n").encode("utf-8")
    key_xml = su.resolve_signing_key_xml(args.key or None)
    sig = su.sign_bytes_rsa_sha256(raw, key_xml)
    pub_xml = Path(args.public_key).read_text("utf-8") if args.public_key else su.extract_public_xml(key_xml)
    su.verify_bytes_rsa_sha256(raw, sig, pub_xml)

    if args.local_output:
        ch_dir = Path(args.local_output).resolve() / "channel" / args.channel
        ch_dir.mkdir(parents=True, exist_ok=True)
        (ch_dir / "mirrors.json").write_bytes(raw)
        (ch_dir / "mirrors.json.sig").write_bytes(sig)
        print(f"LOCAL_OUTPUT_OK: {ch_dir}")

    if args.publish_ssh:
        if not args.ssh_host:
            raise ValueError("--ssh-host or R5M_PUBLISH_SSH_HOST is required with --publish-ssh")
        target = su.ssh_target(args.ssh_host, args.ssh_user)
        if args.remote_db_path:
            su.upsert_sqlite_channel_file(target, args.ssh_key, args.remote_db_path, args.channel,
                                          "mirrors.json", "application/json", raw)
            su.upsert_sqlite_channel_file(target, args.ssh_key, args.remote_db_path, args.channel,
                                          "mirrors.json.sig", "text/plain; charset=utf-8", sig)
        else:
            ch_remote = f"{args.remote_web_root.rstrip('/')}/channel/{args.channel}"
            su.ssh_run_retry(target, args.ssh_key, f"mkdir -p '{ch_remote}'")
            su.ssh_run_retry(target, args.ssh_key, f"cat > '{ch_remote}/mirrors.json'", stdin_bytes=raw)
            su.ssh_run_retry(target, args.ssh_key, f"cat > '{ch_remote}/mirrors.json.sig'", stdin_bytes=sig)

    print(f"MIRRORS_PUBLISHED_OK! channel={args.channel} sha256={hashlib.sha256(raw).hexdigest()[:16]}")


if __name__ == "__main__":
    main()
