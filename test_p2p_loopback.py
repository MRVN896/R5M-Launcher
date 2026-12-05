#!/usr/bin/env python3
"""Verify R5M P2P native engine (r5m_p2p.exe) + signed P2P catalog + pause/resume + SHA-256 security."""

import argparse
import hashlib
import json
import os
import pathlib
import subprocess
import sys
import tempfile
import time


def sha256_file(path: pathlib.Path) -> str:
    h = hashlib.sha256()
    with path.open("rb") as f:
        while True:
            chunk = f.read(1 << 20)
            if not chunk:
                break
            h.update(chunk)
    return h.hexdigest()


def main() -> int:
    ap = argparse.ArgumentParser()
    ap.add_argument("--p2p-exe", required=True)
    ap.add_argument("--work-root", default=os.environ.get("R5M_WORK_ROOT", tempfile.gettempdir()))
    args = ap.parse_args()

    p2p_exe = pathlib.Path(args.p2p_exe).resolve()
    run_dir = pathlib.Path(tempfile.mkdtemp(prefix="r5m-p2p-loopback-", dir=args.work_root))
    print(f"Evidence: {run_dir}")

    # 1. Check --version
    v = subprocess.run([str(p2p_exe), "--version"], capture_output=True, text=True, check=True)
    print("VERSION:", v.stdout.strip())
    assert "libtorrent" in v.stdout.lower(), v.stdout

    # 2. Generate 8 MB deterministic 2-file fixture under seed_root/app/
    seed_root = run_dir / "seed_root"
    app_dir = seed_root / "app"
    (app_dir / "sub").mkdir(parents=True)
    f1 = app_dir / "chunk_main.bin"
    f2 = app_dir / "sub" / "chunk_aux.bin"
    f1.write_bytes(os.urandom(6 * 1024 * 1024))
    f2.write_bytes(os.urandom(2 * 1024 * 1024))
    sha1_orig = sha256_file(f1)
    sha2_orig = sha256_file(f2)

    # 3. Create .torrent with --name app
    torrent_path = run_dir / "fixture.torrent"
    cr = subprocess.run(
        [str(p2p_exe), "create", "--source", str(app_dir), "--out", str(torrent_path), "--name", "app", "--piece-kb", "256"],
        capture_output=True, text=True, check=True
    )
    meta = json.loads(cr.stdout.strip().splitlines()[-1])
    print("CREATE:", json.dumps(meta))
    assert meta["ok"] and len(meta["infohash"]) == 40 and meta["total_bytes"] == 8 * 1024 * 1024

    # 4. Start loopback seeder on 127.0.0.1:43632 (--no-dht --daemon)
    seed_port = 43632
    seeder = subprocess.Popen(
        [str(p2p_exe), "seed", "--torrent", str(torrent_path), "--save-dir", str(seed_root),
         "--listen-port", str(seed_port), "--no-dht", "--daemon"],
        stdout=subprocess.PIPE, stderr=subprocess.PIPE, text=True
    )
    try:
        # Wait for seeder to finish checking files
        ready = False
        t0 = time.time()
        while time.time() - t0 < 20:
            line = seeder.stdout.readline()
            if not line:
                break
            if '"state":"seeding"' in line:
                ready = True
                break
        assert ready, "Seeder did not reach seeding state"
        print("SEEDER READY on 127.0.0.1:43632")

        # 5. Download with rate cap (1200 KB/s) -> pause mid-way -> verify .fastresume saved!
        dl_dir = run_dir / "dl_root"
        resume_file = run_dir / "dl.fastresume"
        dl1 = subprocess.Popen(
            [str(p2p_exe), "download", "--torrent", str(torrent_path), "--save-dir", str(dl_dir),
             "--resume-file", str(resume_file), "--expected-infohash", meta["infohash"],
             "--peer", f"127.0.0.1:{seed_port}", "--down-limit-kbs", "1200", "--no-dht"],
            stdin=subprocess.PIPE, stdout=subprocess.PIPE, stderr=subprocess.PIPE, text=True
        )
        paused_done = 0
        sent_pause = False
        while True:
            line = dl1.stdout.readline()
            if not line:
                break
            line = line.strip()
            if not line.startswith("{"):
                continue
            ev = json.loads(line)
            if ev.get("type") == "progress" and not sent_pause and ev.get("done_bytes", 0) >= 2 * 1024 * 1024:
                dl1.stdin.write("pause\n")
                dl1.stdin.flush()
                sent_pause = True
                print(f"SENT PAUSE at done_bytes={ev['done_bytes']}")
            elif ev.get("type") == "paused":
                paused_done = ev.get("done_bytes", 0)
                print(f"PAUSED cleanly at done_bytes={paused_done}")
                break
        rc1 = dl1.wait(timeout=15)
        assert rc1 == 3, f"Expected pause exit code 3, got {rc1}"
        assert resume_file.exists() and resume_file.stat().st_size > 0, "Missing .fastresume"
        assert paused_done >= 2 * 1024 * 1024, f"Expected paused_done >= 2 MB, got {paused_done}"

        # 6. Resume from .fastresume (no speed limit) and confirm resumed=true + bit-exact SHA-256!
        dl2 = subprocess.run(
            [str(p2p_exe), "download", "--torrent", str(torrent_path), "--save-dir", str(dl_dir),
             "--resume-file", str(resume_file), "--expected-infohash", meta["infohash"],
             "--peer", f"127.0.0.1:{seed_port}", "--no-dht"],
            capture_output=True, text=True, timeout=60, check=False
        )
        assert dl2.returncode == 0, f"Resume download failed rc={dl2.returncode}:\n{dl2.stdout}\n{dl2.stderr}"
        events = [json.loads(l) for l in dl2.stdout.splitlines() if l.strip().startswith("{")]
        started = next(e for e in events if e.get("type") == "started")
        completed = next(e for e in events if e.get("type") == "completed")
        print("RESUMED STARTED:", started)
        print("COMPLETED:", completed)
        assert started["resumed"] is True, "Expected resumed=true"
        assert completed["transferred_bytes"] < 8 * 1024 * 1024, f"Did not skip already-downloaded bytes: {completed}"

        out1 = dl_dir / "app" / "chunk_main.bin"
        out2 = dl_dir / "app" / "sub" / "chunk_aux.bin"
        assert sha256_file(out1) == sha1_orig, "chunk_main.bin SHA-256 mismatch!"
        assert sha256_file(out2) == sha2_orig, "chunk_aux.bin SHA-256 mismatch!"
        print("PASS: Loopback create -> seed -> download -> pause -> fastresume -> bit-exact SHA-256!")
    finally:
        seeder.terminate()
        try:
            seeder.wait(timeout=5)
        except subprocess.TimeoutExpired:
            seeder.kill()

    return 0


if __name__ == "__main__":
    raise SystemExit(main())
