#!/usr/bin/env python3
"""Build a signed R5M P2P channel (catalog.json + catalog.json.sig + torrents/*.torrent).

Never copies or uploads private keys. Uses r5m_p2p.exe to create standard v1 .torrent
files with root_name="app" so completed managed installs can seed directly with zero
duplicated disk space.
"""

import argparse
import hashlib
import json
import os
import pathlib
import subprocess
import sys


DEFAULT_TRACKERS = [
    "udp://tracker.opentrackr.org:1337/announce",
    "udp://open.stealth.si:80/announce",
    "udp://tracker.torrent.eu.org:451/announce",
    "udp://exodus.desync.com:6969/announce",
    "https://tracker.tamersunion.org:443/announce",
]


def sha256_file(path: pathlib.Path) -> str:
    h = hashlib.sha256()
    with path.open("rb") as f:
        while True:
            chunk = f.read(1024 * 1024)
            if not chunk:
                break
            h.update(chunk)
    return h.hexdigest()


def sign_with_dotnet(catalog_path: pathlib.Path, private_key_path: pathlib.Path, sig_path: pathlib.Path) -> None:
    ps = r"""
param([string]$CatalogPath, [string]$PrivateKeyPath, [string]$SigPath)
$ErrorActionPreference = 'Stop'
$data = [IO.File]::ReadAllBytes($CatalogPath)
$keyXml = [IO.File]::ReadAllText($PrivateKeyPath, [Text.Encoding]::UTF8)
$csp = New-Object System.Security.Cryptography.CspParameters(24)
$csp.Flags = [System.Security.Cryptography.CspProviderFlags]::CreateEphemeralKey
$rsa = New-Object System.Security.Cryptography.RSACryptoServiceProvider($csp)
try {
    $rsa.FromXmlString($keyXml)
    if ($rsa.KeySize -lt 2048) { throw 'RSA key must be >= 2048 bits.' }
    $sig = $rsa.SignData($data, [System.Security.Cryptography.CryptoConfig]::MapNameToOID('SHA256'))
    $b64 = [Convert]::ToBase64String($sig)
    [IO.File]::WriteAllText($SigPath, $b64, (New-Object System.Text.UTF8Encoding($false)))
} finally {
    $rsa.Dispose()
}
"""
    cmd = [
        "powershell.exe", "-NoProfile", "-ExecutionPolicy", "Bypass",
        "-Command", ps,
        "-CatalogPath", str(catalog_path),
        "-PrivateKeyPath", str(private_key_path),
        "-SigPath", str(sig_path),
    ]
    # Invoke via script block with parameters cleanly
    wrapper = (
        f"& {{ {ps} }} "
        f"-CatalogPath '{str(catalog_path).replace(chr(39), chr(39)*2)}' "
        f"-PrivateKeyPath '{str(private_key_path).replace(chr(39), chr(39)*2)}' "
        f"-SigPath '{str(sig_path).replace(chr(39), chr(39)*2)}'"
    )
    res = subprocess.run(
        ["powershell.exe", "-NoProfile", "-ExecutionPolicy", "Bypass", "-Command", wrapper],
        capture_output=True, text=True, check=False
    )
    if res.returncode != 0:
        raise RuntimeError(f"Offline RSA signing failed:\n{res.stdout}\n{res.stderr}")


def collect_files(payload_dir: pathlib.Path) -> list:
    items = []
    for p in sorted(payload_dir.rglob("*")):
        if not p.is_file():
            continue
        rel = p.relative_to(payload_dir).as_posix()
        items.append({
            "path": rel,
            "size": p.stat().st_size,
            "sha256": sha256_file(p),
        })
    if not items:
        raise RuntimeError(f"No files found in payload dir: {payload_dir}")
    return items


def main() -> int:
    ap = argparse.ArgumentParser(description="Publish a signed R5M P2P catalog + .torrent metadata bundle.")
    ap.add_argument("--p2p-exe", required=True, help="Path to r5m_p2p.exe")
    ap.add_argument("--channel", required=True, help="Channel name, e.g. p2p-test")
    ap.add_argument("--tier", required=True, choices=["small", "standard", "full", "c2", "lite"])
    ap.add_argument("--version", required=True, help="Semver version, e.g. 2.0.0-p2p-test")
    ap.add_argument("--payload-dir", required=True, help="Directory containing release payload files")
    ap.add_argument("--out-dir", required=True, help="Output directory for metadata (catalog.json, .sig, torrents/)")
    ap.add_argument("--private-key", required=True, help="Offline RSA private.xml path (never copied or uploaded)")
    ap.add_argument("--root-name", default="app", help="Root folder name inside .torrent (default: app)")
    ap.add_argument("--piece-kb", type=int, default=0, help="Override piece size in KB (0=auto)")
    ap.add_argument("--tracker", action="append", default=[], help="Tracker URL (repeatable)")
    ap.add_argument("--no-default-trackers", action="store_true")
    ap.add_argument("--webseed", action="append", default=[], help="BEP 19 webseed URL (repeatable)")
    ap.add_argument("--peer", action="append", default=[], help="Bootstrap peer ip:port (repeatable)")
    args = ap.parse_args()

    payload_dir = pathlib.Path(args.payload_dir).resolve()
    out_dir = pathlib.Path(args.out_dir).resolve()
    torrents_dir = out_dir / "torrents"
    torrents_dir.mkdir(parents=True, exist_ok=True)

    trackers = list(args.tracker) if args.no_default_trackers else (list(args.tracker) + [t for t in DEFAULT_TRACKERS if t not in args.tracker])
    torrent_name = f"{args.tier}-{args.version}.torrent"
    torrent_rel = f"torrents/{torrent_name}"
    torrent_path = torrents_dir / torrent_name

    create_cmd = [
        str(pathlib.Path(args.p2p_exe).resolve()),
        "create",
        "--source", str(payload_dir),
        "--out", str(torrent_path),
        "--name", args.root_name,
    ]
    if args.piece_kb > 0:
        create_cmd += ["--piece-kb", str(args.piece_kb)]
    for tr in trackers:
        create_cmd += ["--tracker", tr]
    for ws in args.webseed:
        create_cmd += ["--webseed", ws]

    proc = subprocess.run(create_cmd, capture_output=True, text=True, check=False)
    if proc.returncode != 0:
        sys.stderr.write(f"r5m_p2p create failed:\n{proc.stdout}\n{proc.stderr}\n")
        return 1
    meta = json.loads(proc.stdout.strip().splitlines()[-1])

    files = collect_files(payload_dir)
    catalog = {
        "schema": 1,
        "channel": args.channel,
        "releases": [
            {
                "tier": args.tier,
                "version": args.version,
                "files": files,
                "p2p": {
                    "torrent_url": torrent_rel,
                    "torrent_sha256": meta["torrent_sha256"],
                    "infohash": meta["infohash"],
                    "root_name": args.root_name,
                    "trackers": trackers,
                    "webseeds": list(args.webseed),
                    "peers": list(args.peer),
                },
            }
        ],
    }

    catalog_path = out_dir / "catalog.json"
    sig_path = out_dir / "catalog.json.sig"
    catalog_path.write_text(json.dumps(catalog, indent=2, ensure_ascii=False) + "\n", encoding="utf-8")
    sign_with_dotnet(catalog_path, pathlib.Path(args.private_key).resolve(), sig_path)

    print(json.dumps({
        "ok": True,
        "channel": args.channel,
        "catalog": str(catalog_path),
        "sig": str(sig_path),
        "torrent": str(torrent_path),
        "torrent_bytes": meta["torrent_bytes"],
        "torrent_sha256": meta["torrent_sha256"],
        "infohash": meta["infohash"],
        "total_bytes": meta["total_bytes"],
        "file_count": len(files),
        "piece_length": meta["piece_length"],
    }, ensure_ascii=False, indent=2))
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
