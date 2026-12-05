r"""Run the launcher update CLI against an offline, disposable authored package.

From the repository root: python native/r5m_launcher/test_update.py
For another Windows development machine: add --work-root D:\r5m-scratch
The work root must exist. The run directory retains the test report and fixtures.
"""

import argparse
import hashlib
from http.server import BaseHTTPRequestHandler, ThreadingHTTPServer
import json
import locale
import os
from pathlib import Path
import re
import signal
import stat
import subprocess
import sys
import tempfile
import threading
import time
from urllib.parse import quote


HERE = Path(__file__).resolve().parent
BLOCK = 1024 * 1024
PAYLOAD_PATH = "assets/demo.bin"
MANUAL = b"Original authored launcher update test.\n"


def require(condition, message):
    if not condition:
        raise AssertionError(message)


def sha(path):
    return hashlib.sha256(path.read_bytes()).hexdigest()


class Mirror(ThreadingHTTPServer):
    def __init__(self, manifest, target):
        super().__init__(("127.0.0.1", 0), MirrorHandler)
        self.source = f"http://127.0.0.1:{self.server_port}/catalog.json"
        self.files = {
            "/catalog.json": manifest.read_bytes(),
            "/catalog.json.sig": manifest.with_suffix(".json.sig").read_bytes(),
        }
        catalog = json.loads(self.files["/catalog.json"])
        for release in catalog["releases"]:
            for file in release["files"]:
                relative = file["url"]
                self.files[quote("/" + relative, safe="/")] = (manifest.parent / relative).read_bytes()
        self.target = quote("/" + target, safe="/")
        self.mode = "range"
        self.ranges = []
        self.held = threading.Event()
        self.release = threading.Event()

    def __enter__(self):
        self.thread = threading.Thread(target=self.serve_forever, daemon=True)
        self.thread.start()
        return self

    def __exit__(self, _kind, _value, _traceback):
        self.release.set()
        self.shutdown()
        self.server_close()
        self.thread.join()


class MirrorHandler(BaseHTTPRequestHandler):
    def log_message(self, *_):
        pass

    def do_GET(self):
        server = self.server
        data = server.files.get(self.path)
        if data is None:
            self.send_error(404)
            return
        mode = server.mode if self.path == server.target else "range"
        header = self.headers.get("Range")
        if self.path == server.target:
            server.ranges.append(header)
        match = re.fullmatch(r"bytes=([0-9]+)-", header or "")
        if header and (not match or int(match[1]) >= len(data)):
            self.send_error(416)
            return
        offset = int(match[1]) if match else 0
        self.send_response(206 if match else 200)
        if match:
            start = offset + (1 if mode == "bad-range" else 0)
            self.send_header("Content-Range", f"bytes {start}-{len(data) - 1}/{len(data)}")
        self.send_header("Content-Length", str(len(data) - offset))
        self.end_headers()
        body = data[offset:]
        if mode == "drop":
            body = body[:BLOCK]
        if mode == "hold":
            body = body[:2 * BLOCK]
        if mode == "tamper":
            body = bytes([body[0] ^ 1]) + body[1:]
        try:
            self.wfile.write(body)
            self.wfile.flush()
            if mode == "hold":
                server.held.set()
                server.release.wait(20)
        except (BrokenPipeError, ConnectionResetError):
            pass


def fixture_source(path, payload):
    payload_path = path / PAYLOAD_PATH
    payload_path.parent.mkdir(parents=True)
    payload_path.write_bytes(payload)
    (path / "manual.txt").write_bytes(MANUAL)
    return payload_path


def exercise_update(work, report):
    powershell = Path(os.environ["SystemRoot"]) / "System32/WindowsPowerShell/v1.0/powershell.exe"
    powershell_env = {key: value for key, value in os.environ.items() if key.upper() != "PSMODULEPATH"}

    def record(label, result, expected):
        row = {"check": label, "exit": result.returncode, "expectedExit": expected,
               "stdout": result.stdout.strip(), "stderr": result.stderr.strip()}
        report["commands"].append(row)
        require(result.returncode == expected, f"{label}: {row}")
        return result.stdout.strip()

    def command(label, argv, expected=0, env=None, encoding="utf-8"):
        result = subprocess.run(
            list(map(str, argv)), cwd=work, stdin=subprocess.DEVNULL, capture_output=True,
            text=True, encoding=encoding, errors="replace", timeout=45, env=env,
            creationflags=subprocess.CREATE_NO_WINDOW)
        return record(label, result, expected)

    def script(label, name, *args):
        return command(label, [powershell, "-NoLogo", "-NoProfile", "-NonInteractive", "-ExecutionPolicy",
                               "Bypass", "-File", HERE / name, *args],
                       env=powershell_env, encoding=locale.getpreferredencoding(False))

    keys = work / "keys"
    secret = keys / "private.xml"
    public = keys / "public.xml"
    script("generate test trust", "publish.ps1", "-GenerateKey", "-KeyDirectory", keys, "-LabRoot", work)
    old_bytes = b"Original managed version; preserve these bytes.\n"
    new_bytes = bytes(range(251)) * 20889
    old_input = fixture_source(work / "first", old_bytes)
    new_input = fixture_source(work / "second", new_bytes)
    trust = ["-SigningKey", secret, "-TrustedPublicKey", public, "-LabRoot", work, "-Channel", "test"]
    feed1 = work / "feed-1/catalog.json"
    feed2 = work / "feed-2/catalog.json"
    try:
        script("publish Small 1.0.0", "publish.ps1", "-Output", feed1.parent, *trust, "-Small",
               old_input.parents[1], "-SmallVersion", "1.0.0")
        script("publish Standard 2.0.0", "publish.ps1", "-Output", feed2.parent, *trust, "-PreviousCatalog",
               feed1, "-Standard", new_input.parents[1], "-StandardVersion", "2.0.0")
        script("build real EXE with test public key", "build.ps1", "-OutputDirectory", work / "build",
               "-PublicKeyFile", public)
    finally:
        if secret.exists():
            require(secret.is_file() and not secret.is_symlink() and secret.stat().st_nlink == 1,
                    "Expected a physically owned ephemeral key file.")
            secret.unlink()
    exe = work / "build/R5M Launcher.exe"
    report["sha256"] = {"launcher": sha(exe), "publicKey": sha(public), "firstCatalog": sha(feed1),
                        "secondCatalog": sha(feed2)}
    input_dirs = [old_input.parents[1], new_input.parents[1], feed1.parent, feed2.parent]
    pinned_inputs = [public, exe, *(file for folder in input_dirs for file in folder.rglob("*") if file.is_file())]
    before = [sha(path) for path in pinned_inputs]

    def cli(label, *args, expected=0):
        return command(label, [exe, *args], expected)

    def detached_cli(label, *args, expected=0):
        wrapper = """
import ctypes, subprocess, sys
kernel = ctypes.windll.kernel32
kernel.FreeConsole()
if kernel.GetConsoleProcessList((ctypes.c_uint32 * 1)(), 1):
    raise RuntimeError("The detached test helper still has a console.")
result = subprocess.run(sys.argv[1:], capture_output=True, timeout=15)
sys.stdout.buffer.write(result.stdout)
sys.stderr.buffer.write(result.stderr)
raise SystemExit(result.returncode)
"""
        return command(label, [sys.executable, "-c", wrapper, exe, *args], expected)

    for tier, version, payload in [("small", "1.0.0", old_bytes), ("standard", "2.0.0", new_bytes)]:
        entry = cli("catalog " + tier, "--catalog", feed2, tier)
        require(entry == f"{tier}\t{version}\t2\t{len(payload) + len(MANUAL)}", entry)
    unmanaged = work / "unmanaged"
    unmanaged.mkdir()
    sentinel = unmanaged / "original.bin"
    sentinel.write_bytes(old_bytes)
    original_identity = sentinel.stat().st_ino
    cli("preserve unmanaged original", "--apply", feed1, "small", unmanaged, expected=1)
    require(list(unmanaged.iterdir()) == [sentinel] and sentinel.read_bytes() == old_bytes
            and sentinel.stat().st_ino == original_identity, "The unmanaged original changed.")

    root = work / "installed"
    pointer = root / ".r5m-managed/active"
    old = Path(cli("apply first version", "--apply", feed1, "small", root))
    old_id = pointer.read_bytes()
    require(old.is_dir() and (old / PAYLOAD_PATH).read_bytes() == old_bytes, "Wrong active first payload.")
    require(cli("verify first version", "--verify", feed1, "small", root) == "VERIFIED 1.0.0", "Wrong verify output.")

    def old_is_active():
        require(pointer.read_bytes() == old_id and (old / PAYLOAD_PATH).read_bytes() == old_bytes,
                "An incomplete transfer replaced the old active version.")

    forged = work / "forged"
    forged.mkdir()
    altered = forged / "catalog.json"
    altered.write_bytes(feed2.read_bytes() + b" ")
    altered.with_suffix(".json.sig").write_bytes(feed2.with_suffix(".json.sig").read_bytes())
    cli("reject changed signed catalog", "--catalog", altered, "standard", expected=1)
    signed_error = report["commands"][-1]["stderr"]
    detached = detached_cli("catalog stdout without a console", "--catalog", feed2, "standard")
    require(detached == f"standard\t2.0.0\t2\t{len(new_bytes) + len(MANUAL)}", "Detached stdout was not preserved.")
    detached_cli("catalog error stderr without a console", "--catalog", altered, "standard", expected=1)
    require(signed_error and report["commands"][-1]["stderr"] == signed_error, "Detached stderr was not preserved.")
    cli("authenticate before modifying install", "--apply", altered, "standard", root, expected=1)
    old_is_active()

    with Mirror(feed2, "versions/standard/2.0.0/" + PAYLOAD_PATH) as mirror:
        transfer = ("--apply", mirror.source, "standard", root)
        mirror.mode = "tamper"
        cli("reject changed payload bytes", *transfer, expected=1)
        require("SHA-256" in report["commands"][-1]["stderr"], "A payload digest failure was expected.")
        old_is_active()
        mirror.mode = "drop"
        cli("interrupt HTTP body mid-file", *transfer, expected=1)
        parts = list(root.glob(".r5m-managed/staging/*/parts/*.part"))
        require(len(parts) == 1 and parts[0].read_bytes() == new_bytes[:BLOCK],
                "HTTP interruption did not retain the exact prefix.")
        part = parts[0]
        old_is_active()

        mirror.mode = "bad-range"
        cli("reject inconsistent Content-Range", *transfer, expected=1)
        require(mirror.ranges[-1] == f"bytes={BLOCK}-" and part.read_bytes() == new_bytes[:BLOCK]
                and "Unexpected range" in report["commands"][-1]["stderr"], "Bad range altered the persisted prefix.")
        old_is_active()

        mirror.mode = "hold"
        args = [str(exe), *map(str, transfer)]
        with subprocess.Popen(args, cwd=work, stdin=subprocess.DEVNULL, stdout=subprocess.PIPE, stderr=subprocess.PIPE,
                              text=True, encoding="utf-8", errors="replace",
                              creationflags=subprocess.CREATE_NEW_PROCESS_GROUP) as process:
            try:
                require(mirror.held.wait(12), "HTTP fixture did not reach the active transfer.")
                time.sleep(0.3)
                process.send_signal(signal.CTRL_BREAK_EVENT)
                stdout, stderr = process.communicate(timeout=8)
                record("pause CLI with console control event",
                       subprocess.CompletedProcess(args, process.returncode, stdout, stderr), 3)
            finally:
                mirror.release.set()
                if process.poll() is None:
                    process.kill()
                    process.communicate()
        paused = part.read_bytes()
        require(BLOCK < len(paused) <= 3 * BLOCK and paused == new_bytes[:len(paused)],
                "Pause did not persist the partial transfer.")
        old_is_active()

        mirror.mode = "range"
        new = Path(cli("restart launcher and resume the paused range", *transfer))
        require(mirror.ranges[-1] == f"bytes={len(paused)}-" and not part.exists(), "Wrong resumed range or stale part.")
        report["http"] = {"attemptedRanges": mirror.ranges, "firstPartialBytes": BLOCK, "pausedBytes": len(paused)}

    require(pointer.read_bytes() != old_id and new != old and (new / PAYLOAD_PATH).read_bytes() == new_bytes
            and (old / PAYLOAD_PATH).read_bytes() == old_bytes, "Commit did not preserve the old managed generation.")
    qualifiers = (feed2, "standard", root)
    require(cli("verify resumed version", "--verify", *qualifiers) == "VERIFIED 2.0.0", "Wrong verify version.")
    damaged = new / PAYLOAD_PATH
    damaged.write_bytes(old_bytes + new_bytes[len(old_bytes):])
    require(cli("verify detects local damage", "--verify", *qualifiers, expected=2) == PAYLOAD_PATH,
            "The damaged managed file was not identified.")
    repaired = Path(cli("repair signed files", "--repair", *qualifiers))
    require(repaired != new and (repaired / PAYLOAD_PATH).read_bytes() == new_bytes
            and damaged.read_bytes() != new_bytes and (old / PAYLOAD_PATH).read_bytes() == old_bytes,
            "Repair did not stage a new verified generation.")
    require(cli("verify repaired version", "--verify", *qualifiers) == "VERIFIED 2.0.0", "Repair verification failed.")
    require([sha(path) for path in pinned_inputs] == before, "A source payload or signed input changed.")


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--work-root", type=Path, default=Path(os.environ.get("R5M_WORK_ROOT", tempfile.gettempdir())))
    parser.add_argument("--console-worker", action="store_true", help=argparse.SUPPRESS)
    args = parser.parse_args()
    if os.name != "nt":
        parser.error("Windows with Windows PowerShell and the .NET Framework compiler is required.")
    if not args.console_worker:
        # A dedicated headless console lets the worker signal only its own launcher process group.
        worker = subprocess.run([sys.executable, "-u", str(HERE / "test_update.py"), "--work-root",
                                 str(args.work_root), "--console-worker"], capture_output=True,
                                creationflags=subprocess.CREATE_NO_WINDOW)
        sys.stdout.buffer.write(worker.stdout)
        sys.stderr.buffer.write(worker.stderr)
        return worker.returncode
    parent = args.work_root.absolute()
    for folder in (*reversed(parent.parents), parent):
        require(folder.is_dir() and not folder.lstat().st_file_attributes & stat.FILE_ATTRIBUTE_REPARSE_POINT,
                f"Physical work directory required: {folder}")
        managed = (".git", ".r5m-owner-v1-7e2042a7", "catalog.json.sig")
        require(not any((folder / marker).exists() for marker in managed),
                f"Work directory overlaps a repository, managed installation or signed feed: {folder}")
    work = Path(tempfile.mkdtemp(prefix="r5m-update-", dir=parent))
    report_path = work / "test-update-report.json"
    print(f"Evidence: {report_path}", flush=True)
    report = {"passed": False, "scope": "Managed files with authored fixtures and loopback HTTP", "commands": []}
    started = time.monotonic()
    try:
        exercise_update(work, report)
        report["passed"] = True
    except Exception as error:
        report["failure"] = str(error)
        raise
    finally:
        report["seconds"] = round(time.monotonic() - started, 3)
        report_path.write_text(json.dumps(report, ensure_ascii=False, indent=2) + "\n", encoding="utf-8")
    print(f"PASS: {len(report['commands'])} CLI and build/publish checks in {report['seconds']} s")
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
