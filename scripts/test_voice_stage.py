"""Exercise metadata and installation with synthetic records and disposable paths."""

import contextlib
import io
import struct
import tempfile
import unittest
from pathlib import Path
from unittest import mock

if __package__:
    from . import voice_stage as stage
else:
    import voice_stage as stage


def voice(*records, indexed=False):
    """Use opaque, out-of-order test IDs to make accidental index changes observable."""
    size = 128 if indexed else 12
    raw = bytearray(struct.pack("<IIQIHH", stage.MAGIC, 10, 0, size, stage.CONTROL, 0))
    raw.extend(bytes(size - 12) + struct.pack("<I", size))
    for index, (key, value) in enumerate(records):
        if indexed:
            slot = len(records) - index - 1
            struct.pack_into("<IQ", raw, 22 + 12 * slot, 101 + index, len(raw))
        length = 16 + len(key) + len(value)
        raw.extend(struct.pack("<IHH", length, 1, len(key)) + key)
        raw.extend(struct.pack("<I", len(value)) + value + struct.pack("<I", length))
    struct.pack_into("<Q", raw, 8, len(raw))
    return bytes(raw)


def run_command(*argv):
    args = stage.build_parser().parse_args(list(map(str, argv)))
    with contextlib.redirect_stdout(io.StringIO()):
        return args.func(args)


class StageTests(unittest.TestCase):
    def setUp(self):
        tmp = tempfile.TemporaryDirectory()
        self.addCleanup(tmp.cleanup)
        self.root = Path(tmp.name).resolve()
        self.database = self.root / "databases"
        self.source = self.root / "local"
        self.database.mkdir()
        self.source.mkdir()
        self.bank = self.source / "voice.105.nofs"
        self.bank.write_bytes(voice((b".version", b"105"), (b".name", b"test")))

    def install(self, folder="Example 105"):
        return stage.install_directory(self.source, self.database, folder)

    def test_set_adds_display_metadata_to_flat_voice(self):
        model = (b"\xfe", b"\x00\x01\x02")
        raw = voice(model)
        self.bank.write_bytes(raw)
        output = self.root / "changed.nofs"
        run_command("set", "--voice", self.bank, "--output", output, "--name", "测试",
                    "--vendor", "示例", "--version", "123")
        result = stage.parse_voice(output.read_bytes())
        self.assertEqual(stage.text_field(result, b".name"), "测试")
        self.assertEqual(stage.text_field(result, b".vendor"), "示例")
        self.assertEqual(stage.text_field(result, b".version"), "123")
        self.assertEqual(result["records"][0]["value"], model[1])
        self.assertFalse(result["indexed"])
        self.assertEqual(self.bank.read_bytes(), raw)
        with self.assertRaises(FileExistsError):
            run_command("set", "--voice", self.bank, "--output", output, "--version", "106")

    def test_stage_only_writes_versioned_voice(self):
        output = self.root / "stage"
        args = ["stage", "--voice", self.bank, "--output", output,
                "--vendor", "Example", "--version", "8"]
        run_command(*args)
        parsed = stage.parse_voice((output / "voice.8.nofs").read_bytes())
        self.assertEqual(stage.text_field(parsed, b".version"), "8")
        self.assertEqual(list(output.iterdir()), [output / "voice.8.nofs"])
        with self.assertRaises(stage.FormatError):
            run_command(*args)
        self.bank.write_bytes(voice((b".version", b"1.0")))
        legacy = self.root / "legacy"
        run_command("stage", "--voice", self.bank, "--output", legacy)
        self.assertEqual((legacy / "voice.1.0.nofs").read_bytes(), self.bank.read_bytes())

    def test_index_owns_its_ids_and_record_layout(self):
        raw = voice((b".name", b"a"), (b".version", b"1"), (b"\xfd", b"test"), indexed=True)
        parsed = stage.parse_voice(raw)
        updated = stage.rebuild(parsed, "示例声库", None, "200")
        after = stage.parse_voice(updated)
        self.assertTrue(after["indexed"])
        self.assertEqual([code for code, _ in after["entries"]], [103, 102, 101])
        self.assertEqual([offset for _, offset in after["entries"]],
                         [block["pos"] for block in reversed(after["records"])])
        self.assertEqual(after["records"][-1]["raw"], parsed["records"][-1]["raw"])
        with self.assertRaisesRegex(stage.FormatError, "vendor"):
            stage.rebuild(parsed, None, "Example")

    def test_invalid_index_cannot_be_mistaken_for_a_flat_voice(self):
        raw = bytearray(voice((b".version", b"123"), indexed=True))
        struct.pack_into("<Q", raw, 26, 99)
        with self.assertRaises(stage.FormatError):
            stage.parse_voice(bytes(raw))
        with self.assertRaises(stage.FormatError):
            stage.parse_voice(voice((b".name", b"x"), (b".name", b"y")))

    def test_invalid_version_or_folder(self):
        parsed = stage.parse_voice(self.bank.read_bytes())
        for version in ("", "4/2", "+1", " 2", "23.1", "３", "1\n"):
            with self.subTest(version=version), self.assertRaises(stage.FormatError):
                stage.rebuild(parsed, None, None, version)
        for name in ("", "..", ".", "../x", "a/b", "a\\b", "a:", "Nul.txt", "LPT1", "X.", "x ", "x*"):
            with self.subTest(name=name), self.assertRaises(stage.FormatError):
                self.install(name)
        self.assertEqual(list(self.database.iterdir()), [])

    def test_install_only_the_voice_and_keep_local_edits(self):
        (self.source / "profile.png").write_bytes(b"source")
        out = self.install()
        self.assertEqual(list(out.iterdir()), [out / self.bank.name])
        self.assertEqual((out / self.bank.name).read_bytes(), self.bank.read_bytes())
        (out / "LICENSE.txt").write_bytes(b"custom")
        (out / "profile.png").write_bytes(b"user")
        self.assertEqual(self.install(), out)
        self.assertEqual((out / "LICENSE.txt").read_bytes(), b"custom")
        self.assertEqual((out / "profile.png").read_bytes(), b"user")
        old = self.bank.read_bytes()
        self.bank.write_bytes(voice((b".version", b"105"), (b".name", b"other")))
        with self.assertRaises(stage.FormatError):
            self.install()
        self.assertEqual((out / self.bank.name).read_bytes(), old)

    def test_mismatched_or_multiple_banks_and_invalid_database(self):
        extra = self.bank.with_name("voice.106.nofs")
        extra.write_bytes(self.bank.read_bytes())
        with self.assertRaises(stage.FormatError):
            self.install()
        self.bank.unlink()
        with self.assertRaises(stage.FormatError):
            self.install()
        self.assertEqual(list(self.database.iterdir()), [])
        self.database.rmdir()
        with self.assertRaises(stage.FormatError):
            self.install()
        self.assertFalse(self.database.exists())

    def test_conflicts_and_links_are_never_replaced(self):
        (self.database / "empty").mkdir()
        with self.assertRaises(stage.FormatError):
            self.install("empty")
        with mock.patch.object(stage, "_linked", side_effect=lambda p: p == self.bank):
            with self.assertRaises(stage.FormatError):
                self.install()
        out = self.install()
        with mock.patch.object(stage, "_linked", side_effect=lambda p: p == out):
            with self.assertRaises(stage.FormatError):
                self.install()

    def test_copy_check_and_rollback(self):
        with mock.patch.object(stage, "_digest", return_value=b"changed"):
            with self.assertRaisesRegex(stage.FormatError, "does not match"):
                self.install()
        self.assertEqual(list(self.database.iterdir()), [])

    def test_discovery_is_bounded_and_handles_ambiguity(self):
        docs = self.root / "redirected"
        suffix = Path("Dreamtonics") / "Synthesizer V Studio" / "databases"
        one = docs / "OPSV" / suffix
        two = self.root / suffix
        with mock.patch.object(stage, "_windows_roots", return_value=[docs, self.root, docs]):
            self.assertEqual(stage.discover_databases(), [])
            one.mkdir(parents=True)
            self.assertEqual(stage.discover_databases(), [one])
            two.mkdir(parents=True)
            self.assertEqual(stage.discover_databases(), [one, two])


if __name__ == "__main__":
    unittest.main()
