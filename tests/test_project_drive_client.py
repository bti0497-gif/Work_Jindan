"""Offline regression for the operator's project desktop-client provisioning command."""
import json
import os
from pathlib import Path
import subprocess
import sys
import tempfile
import unittest
from unittest.mock import patch

sys.path.insert(0, str(Path(__file__).resolve().parents[1] / "tools"))
import release


class DesktopClientConfigTest(unittest.TestCase):
    def test_provisions_only_interactive_client_fields(self):
        with tempfile.TemporaryDirectory() as temp:
            root = Path(temp)
            source = root / "download.json"
            client = {"client_id": "test.apps.googleusercontent.com", "client_secret": "fixture-secret"}
            source.write_text(json.dumps({"installed": {**client, "refresh_token": "must-not-ship"},
                                          "account": "must-not-ship"}), encoding="utf-8")
            result = subprocess.run([sys.executable, str(Path(__file__).resolve().parents[1] / "tools/release.py"),
                                     "drive-client-config", "--client-json", str(source)],
                                    env={**os.environ, "LOCALAPPDATA": temp}, capture_output=True, check=True)
            installed = root / "Deojon/Jindan/config/project-drive.json"
            self.assertEqual(json.loads(installed.read_text(encoding="utf-8")), client)
            self.assertNotIn(b"fixture-secret", result.stdout + result.stderr)


    def test_installer_stages_client_only_and_cleans_up_on_compiler_failure(self):
        with tempfile.TemporaryDirectory() as temp:
            root = Path(temp)
            source, image = root / "desktop.json", root / "image"
            client = {"client_id": "demo.apps.googleusercontent.com", "client_secret": "fixture"}
            source.write_text(json.dumps({"installed": client, "refresh_token": "never-package"}))
            config = image / "config/project-drive.json"
            def fake_compiler(payload, output):
                self.assertEqual(payload, image)
                self.assertEqual(json.loads(config.read_text(encoding="utf-8")), client)
                raise OSError("synthetic compiler failure")
            with patch.object(release, "installer", fake_compiler), self.assertRaises(OSError):
                release.installer_with_project_client(image, root / "setup.exe", source)
            self.assertFalse(config.exists())


if __name__ == "__main__":
    unittest.main()
