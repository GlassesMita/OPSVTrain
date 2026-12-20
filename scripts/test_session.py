"""Exercise session gates without running a trainer, editor or installed voice."""
import contextlib
import io
from pathlib import Path
import sys
import tempfile
import unittest
from unittest import mock

import numpy as np
from scipy.io import wavfile

sys.path.insert(0, str(Path(__file__).resolve().parent))
import session
from test_voice_stage import voice


class SessionTests(unittest.TestCase):
    def setUp(self):
        stack = contextlib.ExitStack()
        self.addCleanup(stack.close)
        root = Path(stack.enter_context(tempfile.TemporaryDirectory())).resolve()
        stack.enter_context(contextlib.redirect_stdout(io.StringIO()))
        self.work = root / "work"
        self.job = self.work / "jobs/0001"
        (self.job / "run").mkdir(parents=True)
        self.database = root / "databases"
        self.database.mkdir()
        self.discover = stack.enter_context(mock.patch.object(
            session.bank, "discover_databases", return_value=[self.database]))
        self.editor = stack.enter_context(mock.patch.object(session, "editor_running", return_value=False))
        stack.enter_context(mock.patch.object(session.backend, "default_engine", return_value="test-engine"))
        self.run = stack.enter_context(mock.patch.object(session, "run", side_effect=self.simulate_command))

        audio, score, preview, dictionary = (root / name for name in (
            "vocal.wav", "song.svp", "preview.svp", "dictionary.json"))
        for path in (score, preview, dictionary):
            path.write_bytes(b"{}")
        self.samples = np.tile(np.array([0, 800, 0, -800], dtype=np.int16), 4000)
        wavfile.write(audio, 16000, self.samples)
        self.model = self.job / "run/trained-base.dnni"
        self.model.write_bytes(b"original")
        settings = dict(pairs=[dict(audio=str(audio), project=str(score))],
                        language="mandarin", preview=str(preview), dictionary=str(dictionary),
                        models={"base_model.dnni": session.backend.digest(self.model)})
        session.write(self.job / "inputs.json", settings)
        self.sources = [audio, score, preview, dictionary]
        self.model.write_bytes(b"trained")
        template = root / "base.nofs"
        fields = ((b".name", b"Demo"), (b".vendor", b"Test"), (b".version", b"100"))
        template.write_bytes(voice(*fields, (b"model", b"original"), indexed=True))
        self.export = self.job / "trained.nofs"
        self.export.write_bytes(voice(*fields, (b"model", b"trained"), indexed=True))
        wavfile.write(self.job / "preview.wav", 16000, self.samples)
        self.receipt = dict(voice=self.export.name, sha256=session.backend.digest(self.export),
                            preview="preview.wav", step=2, best_step=1, complete=True)
        self.state = dict(phase="prepared", job=str(self.job), voice=str(template),
                          indexed=True, sources=session.source_digests(settings))

    def simulate_command(self, *args):
        if args[1] == "render":
            wavfile.write(args[args.index("--output") + 1], 16000, self.samples)
        else:
            self.assertEqual(args[2], "run")
            session.write(self.job / "export.json", self.receipt)

    def args(self, command, *options):
        return session.parser().parse_args([command, "--work", str(self.work), *options])

    def sideload(self, *options):
        args = self.args("sideload", "--name", "样例", "--vendor", "Local", "--version", "105", *options)
        session.sideload(args, self.state)

    def test_train_stage_deploy_and_repeat_preserves_manual_files(self):
        session.training(self.args("train"), self.state)
        self.assertEqual(self.state["phase"], "trained")
        self.sideload("--stage-only")
        self.assertEqual(self.state["phase"], "staged")
        staged = Path(self.state["delivery"]["path"])
        self.assertTrue(staged.is_relative_to(self.work))
        self.discover.assert_not_called()
        self.editor.assert_not_called()
        self.sideload()
        self.assertEqual(self.state["phase"], "deployed")
        installed = Path(self.state["delivery"]["path"])
        self.assertTrue(installed.is_relative_to(self.database))
        self.assertEqual(installed.name, "voice.105.nofs")
        self.assertEqual(list(installed.parent.iterdir()), [installed])
        self.assertEqual(installed.read_bytes(), staged.read_bytes())
        self.assertEqual(session.backend.digest(installed), self.state["delivery"]["sha256"])
        parsed = session.bank.parse_voice(installed.read_bytes())
        for key, value in ((b".name", "样例"), (b".vendor", "Local"), (b".version", "105")):
            self.assertEqual(session.bank.text_field(parsed, key), value)
        manual = installed.parent / "LICENSE.txt"
        manual.write_bytes(b"manual")
        self.sideload("--database", str(self.database))
        self.assertEqual(manual.read_bytes(), b"manual")

    def test_rejects_replaced_export_before_render(self):
        self.state.update(phase="trained", export=self.receipt)
        self.export.write_bytes(Path(self.state["voice"]).read_bytes())
        with self.assertRaises(ValueError):
            self.sideload()
        self.run.assert_not_called()
        self.assertEqual(list(self.database.iterdir()), [])

    def test_flat_voice_can_only_be_staged(self):
        self.export.write_bytes(voice((b"model", b"trained")))
        self.receipt["sha256"] = session.backend.digest(self.export)
        self.state.update(phase="trained", indexed=False, export=self.receipt)
        self.sideload("--stage-only")
        self.assertTrue(Path(self.state["delivery"]["path"]).is_file())
        with self.assertRaises(ValueError):
            self.sideload()
        self.assertEqual(self.state["phase"], "staged")
        self.assertEqual(list(self.database.iterdir()), [])

    def test_different_render_cannot_reach_database(self):
        self.state.update(phase="trained", export=self.receipt)
        self.samples *= 2
        with self.assertRaises(ValueError):
            self.sideload()
        self.run.assert_called_once()
        self.assertEqual(list(self.database.iterdir()), [])

    def test_running_editor_blocks_even_explicit_database(self):
        self.state.update(phase="trained", export=self.receipt)
        self.editor.return_value = True
        with self.assertRaises(ValueError):
            self.sideload("--database", str(self.database))
        self.editor.assert_called_once()
        self.assertEqual(list(self.database.iterdir()), [])
        self.assertNotIn("delivery", self.state)

    def test_automatic_database_requires_exactly_one_candidate(self):
        self.state.update(phase="trained", export=self.receipt)
        other = self.database.with_name("other")
        other.mkdir()
        for choices in ([], [self.database, other]):
            with self.subTest(count=len(choices)):
                self.discover.return_value = choices
                with self.assertRaisesRegex(ValueError, "--database"):
                    self.sideload()
                self.assertEqual(list(self.database.iterdir()), [])
                self.assertEqual(list(other.iterdir()), [])

    def test_delivery_is_normalized_after_checking_original_database(self):
        self.state.update(phase="trained", export=self.receipt)
        target = self.work / ".." / self.database.name
        self.sideload("--database", str(target))
        self.assertEqual(Path(self.state["delivery"]["path"]).parent.parent, self.database)
        with mock.patch.object(session.bank, "_linked", side_effect=lambda p: p == self.work):
            with self.assertRaises(session.bank.FormatError):
                self.sideload("--database", str(target))

    def test_pitch_check_and_invalid_warmup_never_start_training(self):
        for review in (None, [dict(source=1, median_semitones=-11.0)]):
            if review:
                self.state["pitch_review"] = review
            with self.assertRaises(ValueError):
                session.training(self.args("train", "--strict-pitch"), self.state)
        with self.assertRaisesRegex(ValueError, "embed-steps"):
            session.training(self.args("train", "--steps", "5", "--embed-steps", "10"), self.state)
        self.assertEqual(self.state["phase"], "prepared")
        self.run.assert_not_called()
        session.training(self.args("train", "--steps", "5", "--embed-steps", "auto"), self.state)
        self.assertEqual(self.state["phase"], "trained")

    def test_train_requires_completed_label_and_current_materials(self):
        args = self.args("train")
        with self.assertRaises(ValueError):
            session.training(args, {"phase": "labelling"})
        for path in self.sources:
            with self.subTest(path=path.name):
                original = path.read_bytes()
                path.write_bytes(original + b"changed")
                with self.assertRaises(ValueError):
                    session.training(args, self.state)
                path.write_bytes(original)
        self.run.assert_not_called()

    def test_change_in_the_original_lyrics_blocks_training(self):
        lyrics = self.work / "input.txt"
        lyrics.write_bytes(b"la")
        self.state["annotations"] = [str(lyrics)]
        self.state["sources"][str(lyrics)] = session.backend.digest(lyrics)
        lyrics.write_bytes(b"do")
        with self.assertRaisesRegex(ValueError, "label"):
            session.training(self.args("train"), self.state)
        self.run.assert_not_called()

    def test_invalid_relabel_revokes_previous_delivery(self):
        self.state.update(phase="trained", export=self.receipt)
        args = self.args("label", "--voice", str(self.work / "missing.nofs"), "--data", str(self.work))
        with self.assertRaises(FileNotFoundError):
            session.label(args, self.state)
        self.assertEqual(session.read(self.work / "session.json"), {"phase": "labelling"})
        with self.assertRaises(ValueError):
            self.sideload()
        self.run.assert_not_called()

    def test_unchanged_weights_cannot_be_installed(self):
        for best, model in ((0, b"trained"), (1, b"original")):
            with self.subTest(best_step=best):
                self.receipt["best_step"] = best
                self.model.write_bytes(model)
                session.training(self.args("train"), self.state)
                self.assertEqual(self.state["phase"], "unchanged")
                with self.assertRaises(ValueError):
                    self.sideload()
        self.assertEqual(list(self.database.iterdir()), [])

    def test_training_rejects_silent_preview(self):
        wavfile.write(self.job / "preview.wav", 16000, np.zeros_like(self.samples))
        with self.assertRaises(ValueError):
            session.training(self.args("train"), self.state)
        self.run.assert_called_once()
        self.assertNotIn("export", self.state)
        with self.assertRaises(ValueError):
            self.sideload()

    def test_failed_resume_invalidates_previous_delivery_on_disk(self):
        self.state.update(phase="deployed", export=self.receipt, delivery={"path": "old"})
        (self.job / "run/latest.pt").touch()
        with self.assertRaises(ValueError):
            session.training(self.args("train"), self.state)
        self.run.assert_not_called()
        self.run.side_effect = OSError("interrupted")
        with self.assertRaises(OSError):
            session.training(self.args("train", "--resume"), self.state)
        saved = session.read(self.work / "session.json")
        self.assertEqual(saved["phase"], "training")
        self.assertNotIn("delivery", saved)
        self.assertNotIn("export", saved)


if __name__ == "__main__":
    unittest.main()
