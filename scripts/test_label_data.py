"""Exercise the label workflow using temporary synthetic tones and no voice model."""
import argparse
import json
import os
from pathlib import Path
import subprocess
import sys
import tempfile
import unittest

sys.path.insert(0, str(Path(__file__).resolve().parent))
import label_data as labels
from train import load_pairs

if __name__ == "__main__" and Path(sys.prefix).resolve() != labels.PYTHON.parent.parent.resolve():
    if not labels.PYTHON.is_file():
        sys.exit("Run python scripts/setup.py --cpu first.")
    sys.exit(subprocess.call([labels.PYTHON, "-B", __file__, *sys.argv[1:]],
                             env={**os.environ, "PYTHONUTF8": "1"}))

import numpy as np
from scipy.io import wavfile


class LabelTests(unittest.TestCase):
    def setUp(self):
        tmp = tempfile.TemporaryDirectory()
        self.addCleanup(tmp.cleanup)
        root = Path(tmp.name).resolve()
        self.audio = root / "audio"
        self.audio.mkdir()
        self.scores = root / "scores"
        self.scores.mkdir()
        self.output = root / "labels"
        self.pairs = self.output / "pairs.json"
        self.draft = self.output / "drafts/a.svp"
        self.txt = self.audio / "a.txt"
        self.args = argparse.Namespace(data=self.audio, output=self.output, scores=self.audio,
                                       language="mandarin", dictionary=None)
        self.rate = 16000
        self.wav = self.audio / "a.wav"
        self.record()

    def record(self, pause=.25):
        def tone(hz, seconds):
            return .2 * np.sin(2 * np.pi * hz * np.arange(round(self.rate * seconds)) / self.rate)
        wav = np.concatenate([tone(0, .2), tone(220, .3), tone(0, pause), tone(440, .6), tone(0, .12)])
        wavfile.write(self.wav, self.rate, wav.astype("float32"))

    def test_draft_pitch_timing_and_edit_preservation(self):
        self.txt.write_text("甲，乙。", encoding="utf-8-sig")
        self.assertFalse(labels.run(self.args)["ready"])  # Edit explicit phonemes in the draft.
        doc = json.loads(self.draft.read_bytes())
        notes = doc["tracks"][0]["mainGroup"]["notes"]
        self.assertEqual([(n["lyrics"], n["pitch"]) for n in notes], [("甲", 57), ("乙", 69)])
        for note, start, length in zip(notes, (.2, .75), (.3, .6)):
            self.assertAlmostEqual(note["onset"] / (2 * labels.QUARTER), start, delta=.05)
            self.assertAlmostEqual(note["duration"] / (2 * labels.QUARTER), length, delta=.08)
            note["phonemes"] = "a"
        edit = json.dumps(doc, ensure_ascii=False).encode()
        self.draft.write_bytes(edit)
        self.assertTrue(labels.run(self.args)["ready"])
        self.assertEqual(load_pairs(argparse.Namespace(pairs=self.pairs)),
                         [dict(project=str(self.draft), audio=str(self.wav), offset=0.)])
        self.assertEqual(self.draft.read_bytes(), edit)
        self.record(.31)
        for _ in range(2):
            self.assertFalse(labels.run(self.args)["ready"])
            self.assertEqual(json.loads(self.pairs.read_bytes())["pairs"], [])
        self.assertEqual(self.draft.read_bytes(), edit)

    def test_pitch_step_without_pause_and_time_columns(self):
        self.record(0)
        self.args.language = "english"
        self.args.dictionary = self.scores
        self.txt.write_text("la do", encoding="utf-8")
        result = labels.run(self.args)
        self.assertTrue(result["ready"], result["errors"])
        self.assertEqual(result["items"][0]["notes"], 2)
        self.args.output = self.output / "manual"
        self.args.dictionary = None
        self.txt.write_text("0.2\t0.5\tla\tl a\n0.5\t1.1\tdo\td o", encoding="utf-8")
        result = labels.run(self.args)
        self.assertTrue(result["ready"], result["errors"])
        doc, times = labels.load_score(result["items"][0]["project"])
        self.assertEqual(doc["tracks"][0]["mainGroup"]["notes"][0]["phonemes"], "l a")
        self.assertEqual(times, [(.2, .5, 57), (.5, 1.1, 69)])

    def test_source_score_is_never_modified(self):
        self.args.scores = self.scores
        (self.audio / "nested").mkdir()
        (self.scores / "nested").mkdir()
        self.wav.rename(self.audio / "nested/a.WAV")
        path = self.scores / "nested/a.SVP"
        notes = [dict(onset=int(a * labels.QUARTER), duration=int(d * labels.QUARTER),
                      pitch=p, phonemes="a") for a, d, p in ((.4, .6, 57), (1.5, 1.2, 69))]
        old = json.dumps(dict(time=dict(tempo=[dict(position=0, bpm=120)]),
                              tracks=[dict(mainGroup=dict(notes=notes))])).encode() + b"\0"
        path.write_bytes(old)
        self.assertTrue(labels.run(self.args)["ready"])
        self.assertEqual(load_pairs(argparse.Namespace(pairs=self.pairs))[0]["project"], str(path))
        self.assertEqual(path.read_bytes(), old)
        path.with_suffix(".vsqx").write_text("<bad/>")
        self.assertFalse(labels.run(self.args)["ready"])
        self.assertEqual(json.loads(self.pairs.read_bytes())["pairs"], [])

    def test_vsqx_needs_a_dictionary_and_is_reused(self):
        path = self.wav.with_suffix(".vsqx")
        path.write_text("""<vsq4><masterTrack><resolution>500</resolution>
            <timeSig><m>0</m><nu>4</nu><de>4</de></timeSig><tempo><t>0</t><v>12000</v></tempo>
            </masterTrack><vsTrack><vsPart><t>0</t>
            <note><t>200</t><dur>300</dur><n>57</n><y>la</y></note>
            <note><t>750</t><dur>600</dur><n>69</n><y>do</y></note>
            </vsPart></vsTrack></vsq4>""", encoding="utf-8")
        self.assertIn("--dictionary", labels.run(self.args)["errors"][0])
        self.args.dictionary = self.scores
        self.assertTrue(labels.run(self.args)["ready"])
        self.assertEqual(load_pairs(argparse.Namespace(pairs=self.pairs))[0]["project"], str(path))

    def test_silence_and_duplicate_names_in_different_folders(self):
        self.txt.write_text("甲乙", encoding="utf-8")
        self.args.dictionary = self.scores
        self.wav = self.audio / "nested/a.wav"
        self.wav.parent.mkdir()
        self.wav.with_suffix(".txt").write_text("丙丁", encoding="utf-8")
        wavfile.write(self.wav, self.rate, np.zeros(self.rate, dtype="int16"))
        self.assertFalse(labels.run(self.args)["ready"])
        self.assertEqual(json.loads(self.pairs.read_bytes())["pairs"], [])
        self.record(.4)
        self.assertTrue(labels.run(self.args)["ready"])
        rows = load_pairs(argparse.Namespace(pairs=self.pairs))
        self.assertEqual(len(rows), 2)
        self.assertNotEqual(rows[0]["project"], rows[1]["project"])

    def test_missing_and_mismatched_lyrics_do_not_make_a_score(self):
        result = labels.run(self.args)
        self.assertFalse(result["ready"])
        self.assertIn("a.wav", result["errors"][0])
        self.txt.write_text("甲乙丙", encoding="utf-8")
        result = labels.run(self.args)
        self.assertFalse(result["ready"])
        self.assertEqual(len(result["items"][0]["intervals"]), 2)
        self.assertFalse(self.draft.exists())
        self.txt.write_text("0.2\t0.6\tA\ta\n0.4\t0.8\tB\tb", encoding="utf-8")
        self.assertFalse(labels.run(self.args)["ready"])
        self.assertFalse(self.draft.exists())

    def test_protect_sources_and_foreign_manifests(self):
        self.output.mkdir()
        self.pairs.write_text('{"pairs": []}', encoding="utf-8")
        with self.assertRaises(ValueError):
            labels.run(self.args)
        self.assertEqual(self.pairs.read_text(), '{"pairs": []}')
        self.args.output = self.audio / "labels"
        with self.assertRaises(ValueError):
            labels.run(self.args)
        self.assertFalse(self.args.output.exists())


if __name__ == "__main__":
    unittest.main()
