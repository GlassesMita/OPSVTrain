"""Optional integration test. Set OPSV_TEST_VOICE and OPSV_TEST_ENGINE in the training venv."""
import os
from pathlib import Path
import struct
import subprocess
import sys
from tempfile import TemporaryDirectory
import unittest

sys.path.insert(0, str(Path(__file__).resolve().parent))
from voice_stage import parse_voice, read_voice

VOICE = os.getenv("OPSV_TEST_VOICE")
ENGINE = os.getenv("OPSV_TEST_ENGINE")


def index_targets(parsed):
    keys = {row["pos"]: row["key"] for row in parsed["records"]}
    return [(code, keys[offset]) for code, offset in parsed["entries"]]


@unittest.skipUnless(VOICE and ENGINE, "set OPSV_TEST_VOICE and OPSV_TEST_ENGINE to test indexed export")
class ExportTests(unittest.TestCase):
    def test_indexed_round_trip(self):
        from smoke_train import synthetic_model

        source = Path(VOICE).resolve()
        engine = Path(ENGINE).resolve()
        original = read_voice(source)
        before = parse_voice(original)
        self.assertTrue(before["indexed"], "supply a readable indexed NOFS or SVPK")

        with TemporaryDirectory() as tmp:
            model = Path(tmp) / "test.dnni"
            reduced = Path(tmp) / "reduced.nofs"
            restored = Path(tmp) / "restored.nofs"

            def export(template, output, success=True):
                result = subprocess.run([engine, "voice-export", "--voice", template,
                                         "--model", model, "--output", output],
                                        capture_output=True, text=True, encoding="utf8")
                self.assertEqual(result.returncode == 0, success, result.stderr)
                return result.stderr

            # A temporary, smaller acoustic model exercises both directions of offset changes.
            model.write_bytes(synthetic_model())
            export(source, reduced)
            after = parse_voice(reduced.read_bytes())
            self.assertTrue(after["indexed"])
            self.assertTrue(index_targets(before) == index_targets(after))
            changes = []
            for old, new in zip(before["records"], after["records"], strict=True):
                self.assertTrue(old["key"] == new["key"])
                if old["value"] != new["value"]:
                    changes.append((old["value"], new["value"]))
            self.assertEqual(len(changes), 1)
            previous, replacement = changes[0]
            self.assertTrue(replacement == model.read_bytes())
            self.assertNotEqual(len(previous), len(replacement))
            model.write_bytes(previous)
            export(reduced, restored)
            export(reduced, restored, success=False)
            # Some templates leave the declared length at zero. Export always fills it in.
            self.assertTrue(restored.read_bytes() == original[:8] + struct.pack("<Q", len(original)) + original[16:])

            broken = Path(tmp) / "broken.nofs"
            invalid = Path(tmp) / "invalid.nofs"
            data = bytearray(reduced.read_bytes())
            struct.pack_into("<Q", data, 16 + 6 + 4, 0)  # No record begins at byte zero.
            broken.write_bytes(data)
            self.assertIn("NOFS index", export(broken, invalid, success=False))
            self.assertFalse(invalid.exists())


if __name__ == "__main__":
    unittest.main()
