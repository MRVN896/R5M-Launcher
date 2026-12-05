"""Offline regression for publishing a cumulative hotfix over an existing channel."""
import hashlib
import json
from pathlib import Path
import subprocess
import sys
import tempfile
import unittest


TOOLS = Path(__file__).resolve().parents[1] / "tools"


def digest(data):
    return hashlib.sha256(data).hexdigest()


def entry(path, data):
    sha = digest(data)
    return {
        "path": path, "size": len(data), "sha256": sha,
        "url": "https://old.invalid/" + sha,
        "mirror_url": "https://mirror.invalid/" + sha,
        "gz_url": "https://old.invalid/" + sha + ".gz",
        "gz_sha256": digest(b"compressed"), "gz_size": 10,
    }


class GameHotfixPublisherTest(unittest.TestCase):
    @classmethod
    def setUpClass(cls):
        keys = tempfile.TemporaryDirectory()
        cls.addClassCleanup(keys.cleanup)
        cls.keys = Path(keys.name)
        subprocess.run([sys.executable, str(TOOLS / "generate_signing_keypair.py"),
                        "--out-dir", str(cls.keys)], check=True, capture_output=True)

    def setUp(self):
        temp = tempfile.TemporaryDirectory()
        self.addCleanup(temp.cleanup)
        self.root = Path(temp.name)
        self.patch = self.root / "patch"
        self.patch.mkdir()
        self.output = self.root / "output"

    def publish(self, *flags, base=None, check=True):
        command = [sys.executable, str(TOOLS / "publish_game_hotfix.py"),
                   "--id", "test", "--version", "1.0.2", "--channel", "v1",
                   "--key", str(self.keys / "private.xml"), "--public-key", str(self.keys / "public.xml"),
                   "--local-output", str(self.output), "--blob-base-url", "https://new.invalid",
                   "--patch-dir", str(self.patch)]
        if base is not None:
            manifest = self.root / "base.json"
            manifest.write_text(json.dumps(base), encoding="utf-8")
            command.extend(["--base-hotfix", str(manifest)])
        return subprocess.run(command + list(flags), capture_output=True, text=True, check=check)

    def manifest(self):
        return json.loads((self.output / "channel/v1/hotfix.json").read_text(encoding="utf-8"))

    def test_incremental_package_preserves_baseline_and_emits_only_changed_blobs(self):
        retained = entry("retained.txt", b"old")
        identical = entry("same.txt", b"same")
        identical["sha256"] = identical["sha256"].upper()
        changed = dict(entry("plugin.dll", b"old plugin"), targets=["standard"], trust_mod_id="test.mod")
        base = {"targets": ["standard"], "has_local_spire": True, "delete": ["RETURNED.txt", "gone.txt"],
                "files": [retained, identical, changed, entry("retired.txt", b"retired")]}
        (self.patch / "same.txt").write_bytes(b"same")
        (self.patch / "plugin.dll").write_bytes(b"new plugin")
        (self.patch / "returned.txt").write_bytes(b"returned")
        self.publish("--delete", "RETIRED.txt", base=base)
        result = self.manifest()
        self.assertEqual(["standard"], result["targets"])
        self.assertTrue(result["has_local_spire"])
        self.assertEqual(["gone.txt", "RETIRED.txt"], result["delete"])
        files = {item["path"]: item for item in result["files"]}
        self.assertEqual({"retained.txt", "same.txt", "plugin.dll", "returned.txt"}, set(files))
        self.assertEqual(retained, files["retained.txt"])
        self.assertEqual(identical, files["same.txt"])
        sha = digest(b"new plugin")
        self.assertEqual({"path": "plugin.dll", "size": 10, "sha256": sha,
                          "url": "https://new.invalid/downloads/hotfix/" + sha,
                          "targets": ["standard"], "trust_mod_id": "test.mod"}, files["plugin.dll"])
        blobs = {p.name: p.read_bytes() for p in (self.output / "downloads/hotfix").iterdir()}
        self.assertEqual({sha: b"new plugin", digest(b"returned"): b"returned"}, blobs)

    def test_explicit_overrides_and_case_insensitive_file_mapping(self):
        base = {"targets": ["old"], "has_local_spire": True, "files": [entry("old.dll", b"same")]}
        file = self.patch / "old.dll"
        file.write_bytes(b"same")
        self.publish("--no-has-local-spire", "--targets", "new", "--file",
                     f"{file}::OLD.dll::new::new.mod", base=base)
        result = self.manifest()
        self.assertFalse(result["has_local_spire"])
        self.assertEqual(["new"], result["targets"])
        self.assertEqual([dict(base["files"][0], targets=["new"], trust_mod_id="new.mod")], result["files"])
        self.assertEqual([], list((self.output / "downloads/hotfix").iterdir()))

    def test_overlay_and_explicit_deletion_of_same_file_rejected(self):
        (self.patch / "present.dat").write_bytes(b"x")
        failed = self.publish("--delete", "PRESENT.dat", base={"files": []}, check=False)
        self.assertNotEqual(0, failed.returncode)
        self.assertIn("Cannot both replace and delete", failed.stderr)
        self.assertFalse(self.output.exists())

    def test_fresh_channel_defaults(self):
        self.publish()
        self.assertFalse(self.manifest()["has_local_spire"])
        self.assertEqual(["neon-r3", "full-s30"], self.manifest()["targets"])


if __name__ == "__main__":
    unittest.main()
