#!/usr/bin/env python3
"""
R5M Game Differential Hotfix Publisher (Sanitized Generic Toolchain).

Supports two output targets:
  1. `--local-output <dir>`: writes pure static artifacts (`channel/<ch>/hotfix.json(.sig)` and
     content-addressed blobs `downloads/hotfix/<sha256>` with st_nlink=1) ready for GitHub Releases,
     Cloudflare R2, S3, Tencent Cloud COS, or any HTTPS static host. Zero SSH required.
  2. `--publish-ssh`: uploads blobs and channel metadata to an origin server (and optional COS rclone
     remote with `--s3-acl public-read`) parameterized strictly via CLI flags or environment variables.
"""
from __future__ import annotations

import argparse
import hashlib
import io
import json
import os
import sys
import tarfile
from pathlib import Path

sys.path.insert(0, str(Path(__file__).resolve().parent))
import signing_utils as su

# Runtime-mutated files MUST never enter hotfix `files` or `delete`:
# client_s30.dll rewrites `mods/mods.vdf` on every game launch (e.g. 198 B -> 230 B),
# causing an infinite false-update loop if tracked, or deleting player load order if in `delete`.
RUNTIME_MANAGED_EXCLUSIONS = frozenset({"mods/mods.vdf"})


def is_runtime_managed_path(rel_path: str) -> bool:
    return rel_path.replace("\\", "/").lstrip("/").lower() in RUNTIME_MANAGED_EXCLUSIONS


def check_safe_rel_path(rel_path: str) -> str:
    norm = rel_path.replace("\\", "/").lstrip("/")
    if not norm or norm.startswith("../") or "/../" in f"/{norm}" or ":" in norm:
        raise ValueError(f"Unsafe relative path: {rel_path!r}")
    if is_runtime_managed_path(norm):
        raise ValueError(f"Refusing runtime-managed path in hotfix manifest: {norm}")
    return norm


def parse_file_spec(spec: str) -> tuple[Path, str, list[str] | None, str | None]:
    parts = spec.split("::")
    if len(parts) < 2 or len(parts) > 4:
        raise ValueError(f"Invalid --file spec (expected local::rel[::targets[::trust_mod_id]]): {spec}")
    local = Path(parts[0]).resolve()
    rel = parts[1].replace("\\", "/").lstrip("/")
    targets = [t.strip() for t in parts[2].split(",") if t.strip()] if len(parts) >= 3 and parts[2].strip() else None
    trust_mod = parts[3].strip() if len(parts) == 4 and parts[3].strip() else None
    return local, rel, targets, trust_mod


def load_base_manifest(base_spec: str) -> dict:
    if base_spec.startswith(("http://", "https://")):
        raw = su.http_get_bytes(base_spec)
    else:
        raw = Path(base_spec).resolve().read_bytes()
    return json.loads(raw.decode("utf-8"))


def main() -> None:
    ap = argparse.ArgumentParser(description="Publish signed R5M differential game hotfix")
    ap.add_argument("--id", required=True, help="Unique hotfix id (e.g. 20261205-hf1)")
    ap.add_argument("--version", required=True, help="SemVer version (e.g. 1.0.1)")
    ap.add_argument("--notes", default="", help="Release notes")
    ap.add_argument("--targets", help="Comma-separated editions (defaults to the base targets or neon-r3,full-s30)")
    ap.add_argument("--has-local-spire", action=argparse.BooleanOptionalAction,
                    help="Override the base Tournament Map Host's support for --local-spire")
    ap.add_argument("--base-hotfix", default="", help="Optional previous hotfix.json path or URL for incremental overlay")
    ap.add_argument("--patch-dir", help="Optional directory mirrored into hotfix entries")
    ap.add_argument("--file", action="append", default=[], help="Explicit file mapping: local::rel[::targets[::trust_mod_id]]")
    ap.add_argument("--delete", action="append", default=[], help="Relative path to remove from client game root")
    ap.add_argument("--channel", default=os.environ.get("R5M_CHANNEL", "v1"))
    ap.add_argument("--key", default="", help="RSA private key path (PEM or XML). Defaults to env R5M_SIGN_KEY_PATH / R5M_SIGNING_PRIVATE_KEY_PEM")
    ap.add_argument("--public-key", default=os.environ.get("R5M_PUBLIC_KEY_PATH", ""), help="Optional public.xml path to self-verify signature")
    ap.add_argument("--channel-base-url", default=os.environ.get("R5M_CHANNEL_BASE_URL", "https://r5mrvn.com"))
    ap.add_argument("--blob-base-url", default=os.environ.get("R5M_BLOB_BASE_URL", ""), help="Base URL for /downloads/hotfix/<sha256> (defaults to --channel-base-url)")
    ap.add_argument("--local-output", default="", help="Write complete static bundle to this directory (no SSH required)")
    ap.add_argument("--out-dir", default="", help="Optional receipt backup directory for hotfix.json(.sig)")
    ap.add_argument("--publish-ssh", action="store_true", help="Upload blobs & manifest via SSH (+ optional rclone COS sync)")
    ap.add_argument("--ssh-host", default=os.environ.get("R5M_PUBLISH_SSH_HOST", ""))
    ap.add_argument("--ssh-user", default=os.environ.get("R5M_PUBLISH_SSH_USER", ""))
    ap.add_argument("--ssh-key", default=os.environ.get("R5M_PUBLISH_SSH_KEY", ""))
    ap.add_argument("--remote-web-root", default=os.environ.get("R5M_REMOTE_WEB_ROOT", "/var/www/r5m"))
    ap.add_argument("--remote-db-path", default=os.environ.get("R5M_REMOTE_DB_PATH", ""))
    ap.add_argument("--rclone-remote", default=os.environ.get("R5M_RCLONE_REMOTE", ""), help="Optional rclone target prefix e.g. mycos:my-bucket")
    ap.add_argument("--rclone-config", default=os.environ.get("R5M_RCLONE_CONFIG", ""))
    ap.add_argument("--dry-run", action="store_true")
    args = ap.parse_args()

    blob_base = (args.blob_base_url or args.channel_base_url).rstrip("/")
    base = load_base_manifest(args.base_hotfix) if args.base_hotfix else {}
    default_targets = base.get("targets", ["neon-r3", "full-s30"])
    if args.targets is not None:
        default_targets = [t.strip() for t in args.targets.split(",") if t.strip()]
    has_local_spire = base.get("has_local_spire", False) if args.has_local_spire is None else args.has_local_spire

    # The Windows launcher compares install paths without regard to case.
    entries_map = {check_safe_rel_path(item["path"]).casefold(): item for item in base.get("files", [])}
    inherited_deletes = [check_safe_rel_path(rel) for rel in base.get("delete", [])]
    deletes = {rel.casefold(): rel for rel in inherited_deletes}

    overlay: list[tuple[Path, str, list[str] | None, str | None]] = []
    if args.patch_dir:
        root = Path(args.patch_dir).resolve()
        if not root.is_dir():
            raise NotADirectoryError(root)
        for p in sorted(root.rglob("*")):
            if not p.is_file():
                continue
            rel = p.relative_to(root).as_posix()
            if is_runtime_managed_path(rel):
                print(f"SKIPPED_RUNTIME_MANAGED {rel} (maintained by game client at runtime)")
                continue
            rel = check_safe_rel_path(rel)
            overlay.append((p, rel, None, None))

    for spec in args.file:
        local, rel, f_targets, trust_mod = parse_file_spec(spec)
        rel = check_safe_rel_path(rel)
        overlay.append((local, rel, f_targets, trust_mod))

    # Explicit --file mappings take precedence over the directory for the same path.
    replacements = {item[1].casefold(): item for item in overlay}
    for deletion in args.delete:
        rel = check_safe_rel_path(deletion)
        key = rel.casefold()
        if key in replacements:
            raise ValueError(f"Cannot both replace and delete {rel}")
        entries_map.pop(key, None)
        deletes[key] = rel

    unique_local: dict[str, tuple[Path, int, str]] = {}
    for key, (local, rel, f_targets, trust_mod) in replacements.items():
        if not local.is_file():
            raise FileNotFoundError(local)
        data = local.read_bytes()
        size = len(data)
        sha = hashlib.sha256(data).hexdigest()
        deletes.pop(key, None)
        previous = entries_map.get(key, {})
        if sha == previous.get("sha256", "").lower():
            # Its original URL, mirrors and compressed downloads still name these exact bytes.
            item = dict(previous)
        else:
            item = {"path": rel, "size": size, "sha256": sha, "url": f"{blob_base}/downloads/hotfix/{sha}"}
            for field in ("targets", "trust_mod_id"):
                if field in previous:
                    item[field] = previous[field]
            unique_local[sha] = (local, size, rel)
        if f_targets:
            item["targets"] = f_targets
        if trust_mod:
            item["trust_mod_id"] = trust_mod
        entries_map[key] = item

    files_json = list(entries_map.values())

    manifest_obj = {
        "schema": 1,
        "id": args.id,
        "version": args.version,
        "notes": args.notes,
        "targets": default_targets,
        "has_local_spire": has_local_spire,
        "files": files_json,
        "delete": list(deletes.values()),
    }
    manifest_bytes = (json.dumps(manifest_obj, ensure_ascii=False, indent=2) + "\n").encode("utf-8")
    print(f"Prepared hotfix {args.id} (v{args.version}): files={len(files_json)}, overlay_blobs={len(unique_local)}, deletes={len(deletes)}, notes={args.notes!r}")

    if args.dry_run:
        print("DRY_RUN_OK!")
        return

    key_xml = su.resolve_signing_key_xml(args.key or None)
    sig_bytes = su.sign_bytes_rsa_sha256(manifest_bytes, key_xml)
    pub_xml = Path(args.public_key).read_text("utf-8") if args.public_key else su.extract_public_xml(key_xml)
    su.verify_bytes_rsa_sha256(manifest_bytes, sig_bytes, pub_xml)
    print(f"RSA-2048 signature verified OK ({hashlib.sha256(manifest_bytes).hexdigest()[:16]}).")

    if args.local_output:
        loc = Path(args.local_output).resolve()
        ch_dir = loc / "channel" / args.channel
        blob_dir = loc / "downloads" / "hotfix"
        ch_dir.mkdir(parents=True, exist_ok=True)
        blob_dir.mkdir(parents=True, exist_ok=True)
        (ch_dir / "hotfix.json").write_bytes(manifest_bytes)
        (ch_dir / "hotfix.json.sig").write_bytes(sig_bytes)
        for sha, (src_p, _sz, _rel) in unique_local.items():
            su.copy_physical_no_hardlink(src_p, blob_dir / sha)
        print(f"LOCAL_OUTPUT_OK: {loc} (blobs={len(unique_local)})")

    if args.out_dir:
        od = Path(args.out_dir).resolve() / args.id
        od.mkdir(parents=True, exist_ok=True)
        (od / "hotfix.json").write_bytes(manifest_bytes)
        (od / "hotfix.json.sig").write_bytes(sig_bytes)

    if args.publish_ssh:
        if not args.ssh_host:
            raise ValueError("--ssh-host or R5M_PUBLISH_SSH_HOST is required with --publish-ssh")
        target = su.ssh_target(args.ssh_host, args.ssh_user)
        hotfix_dir = f"{args.remote_web_root.rstrip('/')}/downloads/hotfix"
        su.ssh_run_retry(target, args.ssh_key, f"mkdir -p '{hotfix_dir}'")
        existing = set(su.ssh_run_retry(target, args.ssh_key, f"ls -1 '{hotfix_dir}' 2>/dev/null || true").splitlines())
        need_up = [(sha, p) for sha, (p, _sz, _rel) in unique_local.items() if sha not in existing]
        if need_up:
            buf = io.BytesIO()
            with tarfile.open(fileobj=buf, mode="w:gz") as tf:
                for sha, lp in need_up:
                    data = lp.read_bytes()
                    ti = tarfile.TarInfo(name=sha)
                    ti.size = len(data)
                    ti.mode = 0o644
                    tf.addfile(ti, io.BytesIO(data))
            out = su.ssh_run_retry(target, args.ssh_key, f"tar -xzf - -C '{hotfix_dir}' && echo TAR_OK",
                                   stdin_bytes=buf.getvalue(), timeout=300).strip()
            if not out.endswith("TAR_OK"):
                raise RuntimeError(f"Remote tarball extract unexpected output: {out}")

        if args.rclone_remote and unique_local:
            cfg_flag = f"--config '{args.rclone_config}' " if args.rclone_config else ""
            rc_remote = args.rclone_remote.rstrip("/")
            cos_cmd = (
                "set -e\nfor s in " + " ".join(unique_local) + "; do\n"
                f"  rclone {cfg_flag}copyto '{hotfix_dir}/'$s '{rc_remote}/downloads/hotfix/'$s "
                "--s3-no-check-bucket --s3-acl public-read "
                "--header-upload 'Content-Type: application/octet-stream' "
                "--header-upload 'Cache-Control: public, max-age=31536000, immutable, no-transform'\n"
                "done\necho COS_HOTFIX_SYNC_OK\n"
            ).encode("utf-8")
            print(su.ssh_run_retry(target, args.ssh_key, "bash -s", stdin_bytes=cos_cmd, timeout=300).strip())

        if args.remote_db_path:
            su.upsert_sqlite_channel_file(target, args.ssh_key, args.remote_db_path, args.channel,
                                          "hotfix.json", "application/json", manifest_bytes)
            su.upsert_sqlite_channel_file(target, args.ssh_key, args.remote_db_path, args.channel,
                                          "hotfix.json.sig", "text/plain; charset=utf-8", sig_bytes)
        else:
            ch_dir_remote = f"{args.remote_web_root.rstrip('/')}/channel/{args.channel}"
            su.ssh_run_retry(target, args.ssh_key, f"mkdir -p '{ch_dir_remote}'")
            su.ssh_run_retry(target, args.ssh_key, f"cat > '{ch_dir_remote}/hotfix.json'", stdin_bytes=manifest_bytes)
            su.ssh_run_retry(target, args.ssh_key, f"cat > '{ch_dir_remote}/hotfix.json.sig'", stdin_bytes=sig_bytes)

    print(f"GAME_HOTFIX_PUBLISHED_OK! id={args.id} version={args.version} files={len(files_json)} sha256={hashlib.sha256(manifest_bytes).hexdigest()}")


if __name__ == "__main__":
    main()
