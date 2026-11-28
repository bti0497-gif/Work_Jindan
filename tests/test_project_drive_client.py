"""Offline regression for the operator's project desktop-client provisioning command."""
import json
import os
from pathlib import Path
import subprocess
import sys
import tempfile
import unittest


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


if __name__ == "__main__":
    unittest.main()
