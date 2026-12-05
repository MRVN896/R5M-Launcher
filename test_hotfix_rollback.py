r"""Run end-to-end tests for R5M Launcher hotfix rollback & skip against disposable fixtures.

From the repository root: py -3.12 native/r5m_launcher/test_hotfix_rollback.py
For another Windows development machine: add --work-root D:\r5m-scratch
"""

import argparse
import hashlib
from http.server import BaseHTTPRequestHandler, ThreadingHTTPServer
import json
import locale
import os
from pathlib import Path
import shutil
import stat
import subprocess
import sys
import tempfile
import threading
import time
from urllib.parse import quote


HERE = Path(__file__).resolve().parent


def require(condition, message):
    if not condition:
        raise AssertionError(message)


def sha_bytes(data):
    return hashlib.sha256(data).hexdigest()


def sha_file(path):
    h = hashlib.sha256()
    with path.open("rb") as f:
        while True:
            chunk = f.read(1 << 20)
            if not chunk:
                break
            h.update(chunk)
    return h.hexdigest()


def assert_physical_single_link(path):
    st = path.lstat()
    require(not (st.st_file_attributes & stat.FILE_ATTRIBUTE_REPARSE_POINT),
            f"Expected non-reparse physical file: {path}")
    require(st.st_nlink == 1, f"Expected st_nlink == 1 (no hardlinks), got {st.st_nlink}: {path}")


class HotfixServer(ThreadingHTTPServer):
    def __init__(self, initial_routes):
        super().__init__(("127.0.0.1", 0), HotfixHandler)
        self.routes = dict(initial_routes)
        self.source = f"http://127.0.0.1:{self.server_port}/catalog.json"

    def set_routes(self, routes):
        self.routes = dict(routes)

    def __enter__(self):
        self.thread = threading.Thread(target=self.serve_forever, daemon=True)
        self.thread.start()
        return self

    def __exit__(self, _kind, _value, _traceback):
        self.shutdown()
        self.server_close()
        self.thread.join()


class HotfixHandler(BaseHTTPRequestHandler):
    def log_message(self, *_):
        pass

    def do_GET(self):
        data = self.server.routes.get(self.path)
        if data is None:
            self.send_error(404)
            return
        self.send_response(200)
        self.send_header("Content-Length", str(len(data)))
        self.end_headers()
        try:
            self.wfile.write(data)
            self.wfile.flush()
        except (BrokenPipeError, ConnectionResetError):
            pass


def sign_json_blob(ps, ps_env, secret_xml, doc_dict):
    raw_json = (json.dumps(doc_dict, ensure_ascii=False, separators=(",", ":")) + "\n").encode("utf-8")
    with tempfile.NamedTemporaryFile(delete=False, suffix=".json") as tf:
        tf.write(raw_json)
        tmp_path = Path(tf.name)
    try:
        ps_cmd = (
            "$ErrorActionPreference='Stop';"
            "$bytes=[IO.File]::ReadAllBytes($env:R5M_SIGN_IN);"
            "$rsa=New-Object System.Security.Cryptography.RSACryptoServiceProvider;"
            "try{$rsa.FromXmlString([IO.File]::ReadAllText($env:R5M_SIGN_KEY,[Text.Encoding]::UTF8));"
            "$oid=[Security.Cryptography.CryptoConfig]::MapNameToOID('SHA256');"
            "[Convert]::ToBase64String($rsa.SignData($bytes,$oid))"
            "}finally{$rsa.Dispose()}"
        )
        env = dict(ps_env)
        env["R5M_SIGN_IN"] = str(tmp_path)
        env["R5M_SIGN_KEY"] = str(secret_xml)
        res = subprocess.run(
            [str(ps), "-NoLogo", "-NoProfile", "-NonInteractive", "-Command", ps_cmd],
            capture_output=True, text=True, encoding="utf-8", errors="replace", env=env,
            creationflags=subprocess.CREATE_NO_WINDOW,
        )
        require(res.returncode == 0, f"RSA sign failed: {res.stderr}")
        sig_bytes = (res.stdout.strip() + "\n").encode("utf-8")
        return raw_json, sig_bytes
    finally:
        tmp_path.unlink(missing_ok=True)


def build_hotfix_payload(ps, ps_env, secret_xml, hf_id, version, notes, file_blobs, deletes):
    routes = {}
    files_meta = []
    for rel_path, content in file_blobs.items():
        url = f"hotfixes/{hf_id}/{rel_path}"
        routes[quote("/" + url, safe="/")] = content
        files_meta.append({
            "path": rel_path,
            "size": len(content),
            "sha256": sha_bytes(content),
            "url": url,
        })
    manifest_doc = {
        "schema": 1,
        "id": hf_id,
        "version": version,
        "notes": notes,
        "targets": ["all"],
        "has_local_spire": False,
        "files": files_meta,
    }
    if deletes:
        manifest_doc["delete"] = list(deletes)
    raw_mf, raw_sig = sign_json_blob(ps, ps_env, secret_xml, manifest_doc)
    routes["/hotfix.json"] = raw_mf
    routes["/hotfix.json.sig"] = raw_sig
    return routes, raw_mf, raw_sig


def snapshot_tree(root, exclude_prefixes=()):
    snap = {}
    for p in sorted(root.rglob("*")):
        rel = p.relative_to(root).as_posix()
        if any(rel == pref or rel.startswith(pref + "/") for pref in exclude_prefixes):
            continue
        if p.is_file():
            snap[rel] = (p.stat().st_size, sha_file(p))
    return snap


def exercise_rollback(work, report):
    ps = Path(os.environ["SystemRoot"]) / "System32/WindowsPowerShell/v1.0/powershell.exe"
    ps_env = {k: v for k, v in os.environ.items() if k.upper() != "PSMODULEPATH"}

    def record(label, result, expected):
        row = {
            "check": label,
            "exit": result.returncode,
            "expectedExit": expected,
            "stdout": result.stdout.strip(),
            "stderr": result.stderr.strip(),
        }
        report["commands"].append(row)
        require(result.returncode == expected, f"{label}: {row}")
        return result.stdout.strip()

    def run_cmd(label, argv, expected=0, encoding="utf-8"):
        res = subprocess.run(
            list(map(str, argv)),
            cwd=work,
            stdin=subprocess.DEVNULL,
            capture_output=True,
            text=True,
            encoding=encoding,
            errors="replace",
            timeout=45,
            creationflags=subprocess.CREATE_NO_WINDOW,
        )
        return record(label, res, expected)

    def run_ps(label, script_name, *args):
        return run_cmd(
            label,
            [ps, "-NoLogo", "-NoProfile", "-NonInteractive", "-ExecutionPolicy", "Bypass",
             "-File", HERE / script_name, *args],
            encoding=locale.getpreferredencoding(False),
        )

    keys = work / "keys"
    secret = keys / "private.xml"
    public = keys / "public.xml"
    run_ps("generate ephemeral test trust", "publish.ps1", "-GenerateKey", "-KeyDirectory", keys, "-LabRoot", work)

    small_src = work / "small_src"
    small_src.mkdir(parents=True)
    (small_src / "dummy.txt").write_bytes(b"small-catalog-base\n")
    feed_dir = work / "feed"
    try:
        run_ps("publish minimal catalog", "publish.ps1", "-Output", feed_dir,
               "-SigningKey", secret, "-TrustedPublicKey", public, "-LabRoot", work,
               "-Channel", "test", "-Small", small_src, "-SmallVersion", "1.0.0")
        run_ps("build real launcher EXE", "build.ps1", "-OutputDirectory", work / "build", "-PublicKeyFile", public)

        cat_routes = {
            "/catalog.json": (feed_dir / "catalog.json").read_bytes(),
            "/catalog.json.sig": (feed_dir / "catalog.json.sig").read_bytes(),
        }

        # Authored payloads
        base_a = b"a.nut base v0\n"
        hf1_a = b"a.nut hf-001 v1\n" * 64
        hf1_extra = b"new_v1.nut content\n"

        hf2_a = b"a.nut hf-002 v2\n" * 128
        hf2_created = b"created_v2.nut content\n"

        hf3_a = b"a.nut hf-003 v3\n" * 96
        hf3_extra = b"extra_v3.nut content\n"

        old_asset_bytes = b"legacy-pak-to-delete-v0\n" * 32

        r1, mf1_bytes, sig1_bytes = build_hotfix_payload(
            ps, ps_env, secret, "hf-001", "1.0.1", "First hotfix",
            {"scripts/vscripts/a.nut": hf1_a, "mods/extra/new_v1.nut": hf1_extra},
            deletes=[],
        )
        r2, mf2_bytes, sig2_bytes = build_hotfix_payload(
            ps, ps_env, secret, "hf-002", "1.0.2", "Second hotfix (overwrite + create + delete)",
            {"scripts/vscripts/a.nut": hf2_a, "mods/r5m_test/sub/created_v2.nut": hf2_created},
            deletes=["paks/Win64/old_asset.rpak"],
        )
        r3, mf3_bytes, sig3_bytes = build_hotfix_payload(
            ps, ps_env, secret, "hf-003", "1.0.3", "Third newer hotfix",
            {"scripts/vscripts/a.nut": hf3_a, "mods/r5m_test/extra_v3.nut": hf3_extra},
            deletes=[],
        )
    finally:
        if secret.exists():
            assert_physical_single_link(secret)
            secret.unlink()

    exe = work / "build/R5M Launcher.exe"

    def cli(label, *args, expected=0):
        return run_cmd(label, [exe, *args], expected=expected)

    # Create disposable physical game directory
    game = work / "game"
    (game / "scripts/vscripts").mkdir(parents=True)
    (game / "paks/Win64").mkdir(parents=True)
    (game / "reaper").mkdir(parents=True)
    (game / "r5apex_dx12.exe").write_bytes(b"MZ-TEST-EXE")
    (game / "scripts/vscripts/a.nut").write_bytes(base_a)
    (game / "paks/Win64/old_asset.rpak").write_bytes(old_asset_bytes)
    trust_base = b'{"schema":1,"trusted":[{"id":"base.mod","sha256":"' + (b"0" * 64) + b'"}]}\n'
    (game / "reaper/trust.json").write_bytes(trust_base)

    # Also test a game root WITHOUT prior trust.json or receipt -> apply hf-001 -> rollback cleanly!
    no_trust_game = work / "game_notrust"
    (no_trust_game / "scripts/vscripts").mkdir(parents=True)
    (no_trust_game / "r5apex_dx12.exe").write_bytes(b"MZ-TEST-EXE")
    (no_trust_game / "scripts/vscripts/a.nut").write_bytes(base_a)

    require(cli("initial rollback-status is NONE", "--rollback-status", game) == "NONE", "Expected NONE initially")

    with HotfixServer({**cat_routes, **r1}) as srv:
        # Sub-test A0: pre-hotfix baseline (had_prev_manifest=False, had_prev_trust=False) -> hf-001 -> rollback removes manifest & trust
        out0 = cli("apply hf-001 on clean root", "--apply-hotfix", srv.source, no_trust_game)
        require(out0 == "HOTFIX_APPLIED\t1.0.1\thf-001\t2", out0)
        # Simulate hotfix tool having created reaper/trust.json after apply
        (no_trust_game / "reaper").mkdir(exist_ok=True)
        (no_trust_game / "reaper/trust.json").write_bytes(b'{"created":true}\n')
        rb0 = cli("rollback hf-001 to base", "--rollback-hotfix", no_trust_game)
        require(rb0 == "HOTFIX_ROLLED_BACK\t\t\t1.0.1\thf-001\t2", f"Unexpected rb0: {rb0}")
        require((no_trust_game / "scripts/vscripts/a.nut").read_bytes() == base_a, "Base a.nut not restored")
        require(not (no_trust_game / "mods/extra/new_v1.nut").exists(), "Created v1 file still exists")
        require(not (no_trust_game / "mods").exists(), "Empty mods parent dir was not pruned")
        require(not (no_trust_game / ".r5m-hotfix/manifest.json").exists(), "Receipt should be absent when !had_prev_manifest")
        require(not (no_trust_game / ".r5m-hotfix/manifest.json.sig").exists(), "Receipt sig should be absent")
        require(not (no_trust_game / "reaper/trust.json").exists(), "trust.json created post-baseline should be removed")

        # Main suite (a): apply hf-001 on game with trust_base -> then apply hf-002 (overwrite + create + delete)
        out1 = cli("apply hf-001", "--apply-hotfix", srv.source, game)
        require(out1 == "HOTFIX_APPLIED\t1.0.1\thf-001\t2", out1)
        require((game / ".r5m-hotfix/manifest.json").read_bytes() == mf1_bytes, "hf-001 receipt mismatch")
        require((game / ".r5m-hotfix/manifest.json.sig").read_bytes() == sig1_bytes, "hf-001 sig mismatch")

        trust_v1 = b'{"schema":1,"trusted":[{"id":"base.mod"},{"id":"hf1.mod"}]}\n'
        (game / "reaper/trust.json").write_bytes(trust_v1)

        srv.set_routes({**cat_routes, **r2})
        chk2 = cli("check hf-002 before apply", "--check-hotfix", srv.source, game)
        require(chk2.startswith("UPDATE\t1.0.2\thf-002\t"), chk2)
        out2 = cli("apply hf-002 (overwrite+create+delete)", "--apply-hotfix", srv.source, game)
        require(out2 == "HOTFIX_APPLIED\t1.0.2\thf-002\t3", out2)

        # Simulate native trust update that occurred during hf-002
        (game / "reaper/trust.json").write_bytes(b'{"schema":1,"trusted":[{"id":"hf2.mod"}]}\n')

        # Verify persistent snapshot schema, physical links, and single snapshot retention
        last_dir = game / ".r5m-hotfix/rollback/last"
        snap_path = last_dir / "snapshot.json"
        require(snap_path.is_file(), "Missing snapshot.json")
        snap_doc = json.loads(snap_path.read_text(encoding="utf-8"))
        require(snap_doc["schema"] == "r5m-hotfix-rollback/v1", snap_doc)
        require(snap_doc["from_id"] == "hf-001" and snap_doc["from_version"] == "1.0.1", snap_doc)
        require(snap_doc["to_id"] == "hf-002" and snap_doc["to_version"] == "1.0.2", snap_doc)
        require(snap_doc["had_prev_manifest"] is True and snap_doc["had_prev_sig"] is True and snap_doc["had_prev_trust"] is True, snap_doc)
        require([r["path"] for r in snap_doc["overwritten_files"]] == ["scripts/vscripts/a.nut"], snap_doc)
        require([r["path"] for r in snap_doc["deleted_files"]] == ["paks/Win64/old_asset.rpak"], snap_doc)
        require(snap_doc["created_files"] == ["mods/r5m_test/sub/created_v2.nut"], snap_doc)
        for bak in (last_dir / "files").glob("*.bak"):
            assert_physical_single_link(bak)
        rb_children = [p.name for p in (game / ".r5m-hotfix/rollback").iterdir()]
        require(rb_children == ["last"], f"Expected only single snapshot 'last', got {rb_children}")

        st = cli("rollback-status shows hf-002 -> hf-001", "--rollback-status", game)
        require(st.startswith("AVAILABLE\t1.0.1\thf-001\t1.0.2\thf-002\t3\t1\t1\t1\t"), st)

        # Verify --optimize-disk cleanup NEVER deletes rollback\last or rollback\skip.json
        stale_rb = game / ".r5m-hotfix/rollback-staging-stale01"
        stale_bak = game / ".r5m-hotfix/backup-stale01"
        stale_rb.mkdir()
        (stale_rb / "junk.txt").write_bytes(b"stale")
        stale_bak.mkdir()
        (stale_bak / "junk.txt").write_bytes(b"stale")
        cli("optimize-disk preserves rollback snapshot", "--optimize-disk", game)
        require(last_dir.is_dir() and snap_path.is_file(), "--optimize-disk deleted rollback\\last!")
        require(not stale_rb.exists() and not stale_bak.exists(), "Stale dirs were not cleaned")

        # Execute RollbackLast (hf-002 -> hf-001)
        rb2 = cli("rollback hf-002 to hf-001", "--rollback-hotfix", game)
        require(rb2 == "HOTFIX_ROLLED_BACK\t1.0.1\thf-001\t1.0.2\thf-002\t3", rb2)

        # Verify restored payloads, deleted created files, pruned dirs, receipt, trust, nlink=1
        restored_a = game / "scripts/vscripts/a.nut"
        restored_old_pak = game / "paks/Win64/old_asset.rpak"
        restored_trust = game / "reaper/trust.json"
        restored_mf = game / ".r5m-hotfix/manifest.json"
        restored_sig = game / ".r5m-hotfix/manifest.json.sig"
        for p in (restored_a, restored_old_pak, restored_trust, restored_mf, restored_sig):
            require(p.is_file(), f"Missing restored file: {p}")
            assert_physical_single_link(p)
        require(restored_a.read_bytes() == hf1_a, "a.nut not restored to hf-001")
        require(restored_old_pak.read_bytes() == old_asset_bytes, "deleted file not restored")
        require(restored_trust.read_bytes() == trust_v1, "reaper/trust.json not restored")
        require(restored_mf.read_bytes() == mf1_bytes, "manifest.json not restored to hf-001")
        require(restored_sig.read_bytes() == sig1_bytes, "manifest.json.sig not restored to hf-001")
        require(not (game / "mods/r5m_test/sub/created_v2.nut").exists(), "created_v2.nut not deleted")
        require(not (game / "mods/r5m_test").exists(), "empty mods/r5m_test not pruned")
        require(not last_dir.exists(), "consumed rollback\\last should be deleted")

        # Main suite (b): Skip mechanism
        skip_path = game / ".r5m-hotfix/rollback/skip.json"
        require(skip_path.is_file(), "skip.json not created after rollback")
        skip_doc = json.loads(skip_path.read_text(encoding="utf-8"))
        require(skip_doc["skipped_id"] == "hf-002" and skip_doc["skipped_version"] == "1.0.2", skip_doc)
        require(skip_doc["rolled_back_to_id"] == "hf-001" and skip_doc["rolled_back_to_version"] == "1.0.1", skip_doc)

        st_after = cli("rollback-status after rollback reports NONE + SKIP", "--rollback-status", game).splitlines()
        require(len(st_after) == 2 and st_after[0] == "NONE" and st_after[1].startswith("SKIP\t1.0.2\thf-002\t1.0.1\thf-001\t"), st_after)

        # Second rollback attempt must cleanly fail
        cli("repeat rollback fails cleanly", "--rollback-hotfix", game, expected=1)

        # --optimize-disk must ALSO preserve skip.json
        cli("optimize-disk preserves skip.json", "--optimize-disk", game)
        require(skip_path.is_file(), "--optimize-disk deleted skip.json!")

        # Check/apply same skipped hf-002 under auto/respect-skip mode
        chk_skip = cli("check-hotfix reports SKIPPED for hf-002", "--check-hotfix", srv.source, game)
        require(chk_skip.startswith("SKIPPED\t1.0.2\thf-002\t"), chk_skip)
        app_skip = cli("apply-hotfix --respect-skip does not overwrite", "--apply-hotfix", srv.source, game, "--respect-skip")
        require(app_skip == "HOTFIX_SKIPPED\t1.0.2\thf-002\t1.0.1\thf-001", app_skip)
        require(restored_a.read_bytes() == hf1_a, "Skipped hf-002 overwrote disk!")

        # Publish newer hf-003 -> automatic check & --respect-skip immediately allow hf-003 & clear skip.json
        srv.set_routes({**cat_routes, **r3})
        chk3 = cli("check-hotfix surfaces newer hf-003", "--check-hotfix", srv.source, game)
        require(chk3.startswith("UPDATE\t1.0.3\thf-003\t"), chk3)
        out3 = cli("apply-hotfix --respect-skip applies newer hf-003", "--apply-hotfix", srv.source, game, "--respect-skip")
        require(out3 == "HOTFIX_APPLIED\t1.0.3\thf-003\t2", out3)
        require(not skip_path.exists(), "Applying newer hotfix should clear skip.json")
        require((game / "scripts/vscripts/a.nut").read_bytes() == hf3_a, "hf-003 not applied")

        # Roll back hf-003 -> hf-001, then verify manual re-apply (without --respect-skip) clears skip & restores hf-003
        rb3 = cli("rollback hf-003 to hf-001", "--rollback-hotfix", game)
        require(rb3 == "HOTFIX_ROLLED_BACK\t1.0.1\thf-001\t1.0.3\thf-003\t2", rb3)
        require(cli("check-hotfix reports SKIPPED for hf-003", "--check-hotfix", srv.source, game).startswith("SKIPPED\t1.0.3\thf-003\t"),
                "Expected SKIPPED for hf-003")
        reapp3 = cli("manual re-apply hf-003", "--apply-hotfix", srv.source, game)
        require(reapp3 == "HOTFIX_APPLIED\t1.0.3\thf-003\t2", reapp3)
        require(not skip_path.exists(), "Manual re-apply should clear skip.json")
        require(cli("check-hotfix reports CURRENT after manual re-apply", "--check-hotfix", srv.source, game).startswith("CURRENT\t1.0.3\thf-003\t"),
                "Expected CURRENT after manual re-apply")

    # Main suite (c): Corrupt .bak SHA-256 rejection & zero file pollution
    require(last_dir.is_dir(), "Expected valid rollback\\last after re-applying hf-003")
    bak0 = last_dir / "files/0000.bak"
    require(bak0.is_file(), "Missing 0000.bak")
    before_tree = snapshot_tree(game, exclude_prefixes=(".r5m-hotfix/rollback/last",))

    # Flip 1 byte preserving exact size
    orig_bak_bytes = bak0.read_bytes()
    tampered_bak = bytes([orig_bak_bytes[0] ^ 0x01]) + orig_bak_bytes[1:]
    bak0.write_bytes(tampered_bak)
    cli("reject corrupt .bak hash with exit code 1", "--rollback-hotfix", game, expected=1)
    require("SHA-256" in report["commands"][-1]["stderr"] or "校验" in report["commands"][-1]["stderr"],
            report["commands"][-1])
    after_tree = snapshot_tree(game, exclude_prefixes=(".r5m-hotfix/rollback/last",))
    require(after_tree == before_tree, "Zero file pollution violated on corrupt .bak!")
    require(last_dir.is_dir() and not skip_path.exists(), "Failed rollback should not consume last or write skip.json")

    # Restore valid bak0, then test path traversal rejection in snapshot.json
    bak0.write_bytes(orig_bak_bytes)
    orig_snap_text = snap_path.read_text(encoding="utf-8")
    bad_snap = json.loads(orig_snap_text)
    bad_snap["created_files"] = ["../escaped_outside_game.txt"]
    snap_path.write_text(json.dumps(bad_snap), encoding="utf-8")
    cli("reject path traversal in snapshot.json", "--rollback-hotfix", game, expected=1)
    require(snapshot_tree(game, exclude_prefixes=(".r5m-hotfix/rollback/last",)) == before_tree,
            "Zero file pollution violated on bad path!")
    require(not (work / "escaped_outside_game.txt").exists(), "Path traversal touched outside file!")
    snap_path.write_text(orig_snap_text, encoding="utf-8")


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--work-root", type=Path, default=Path(os.environ.get("R5M_WORK_ROOT", tempfile.gettempdir())))
    args = parser.parse_args()
    if os.name != "nt":
        parser.error("Windows is required.")
    parent = args.work_root.absolute()
    parent.mkdir(parents=True, exist_ok=True)
    for folder in (*reversed(parent.parents), parent):
        require(folder.is_dir() and not (folder.lstat().st_file_attributes & stat.FILE_ATTRIBUTE_REPARSE_POINT),
                f"Physical work directory required: {folder}")
        managed = (".git", ".r5m-owner-v1-7e2042a7", "catalog.json.sig")
        require(not any((folder / marker).exists() for marker in managed),
                f"Work directory overlaps a repository, managed installation or signed feed: {folder}")
    work = Path(tempfile.mkdtemp(prefix="r5m-rollback-", dir=parent))
    report_path = work / "test-hotfix-rollback-report.json"
    print(f"Evidence: {report_path}", flush=True)
    report = {"passed": False, "commands": []}
    started = time.monotonic()
    try:
        exercise_rollback(work, report)
        report["passed"] = True
    except Exception as error:
        report["failure"] = str(error)
        raise
    finally:
        report["seconds"] = round(time.monotonic() - started, 3)
        report_path.write_text(json.dumps(report, ensure_ascii=False, indent=2) + "\n", encoding="utf-8")
    print(f"PASS: {len(report['commands'])} rollback & skip checks in {report['seconds']} s")
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
