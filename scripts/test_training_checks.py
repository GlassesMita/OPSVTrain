"""Fast checks for pitch diagnostics and the public training CLI's warm-up rules."""
import argparse
from pathlib import Path
import sys
import unittest

import numpy as np

sys.path.insert(0, str(Path(__file__).resolve().parent))
import session
from train import training_options
from opensv_train.pitch_check import compare_notes
from opensv_train.prepare import alignment


class PitchChecks(unittest.TestCase):
    def test_one_vote_per_note_ignores_silence_and_one_long_outlier(self):
        times = np.arange(300) * .01
        notes = [(0, .3, 69), (.3, .6, 69), (.6, .9, 69), (.9, 2.6, 69), (2.6, 3, 69)]
        for hz, delta in ((220., -12.), (440., 0.), (880., 12.)):
            with self.subTest(frequency=hz):
                data = np.where(times < .9, hz, np.where(times < 2.6, 440., 0.))
                result = compare_notes(times, data, notes, 0.)
                self.assertEqual(result["measured_notes"], 4)
                self.assertEqual(result["total_notes"], 5)
                self.assertAlmostEqual(result["median_semitones"], delta)
                self.assertEqual(result["possible_octave"], delta != 0.)

    def test_too_few_notes_and_opposite_errors_are_not_octave_shifts(self):
        times = np.arange(200) * .01
        notes = [(0, .5, 69), (.5, 1, 69), (1, 1.5, 69), (1.5, 2, 69)]
        self.assertIsNone(compare_notes(times, np.zeros(200), notes, 0.))
        hz = np.where(times < 1, 220., 880.)
        for intervals in (notes[:2], notes):
            self.assertFalse(compare_notes(times, hz, intervals, 0.)["possible_octave"])

    def test_wav_offset_precedes_score_comparison(self):
        times = np.arange(200) * .01
        hz = np.where(times < 1., 220., 440.)
        notes = [(0, .3, 69), (.3, .6, 69), (.6, .9, 69)]
        self.assertTrue(compare_notes(times, hz, notes, 0.)["possible_octave"])
        self.assertFalse(compare_notes(times, hz, notes, 1.)["possible_octave"])

    def test_matching_timing_does_not_hide_octave_error(self):
        rate = 16000
        sound = (.2 * np.sin(2 * np.pi * 220 * np.arange(rate) / rate)).astype(np.float32)
        notes = [(0, .3, 69), (.3, .6, 69), (.6, 1, 69)]
        warnings, errors, metrics = alignment(sound, rate, notes, 0.)
        self.assertFalse(errors)
        self.assertEqual(metrics["audio_coverage"], 1.)
        self.assertTrue(metrics["pitch"]["possible_octave"])
        self.assertTrue(any("八度" in w for w in warnings))


class WarmupTests(unittest.TestCase):
    def plan(self, *args, saved=None):
        opts = session.parser().parse_args(["train", *args])
        prepared = argparse.Namespace(**vars(opts), prepared=not opts.resume, embed_lr=None)
        return training_options(prepared, saved or {})

    def test_auto_only_when_requested_and_never_all_steps(self):
        for steps, warmup in [(1, 0), (2, 1), (5, 1), (20, 2), (100, 10), (500, 10)]:
            with self.subTest(steps=steps):
                args = ["--steps", str(steps)]
                self.assertEqual(self.plan(*args)["embed_steps"], 0)
                self.assertEqual(self.plan(*args, "--embed-steps", "auto")["embed_steps"], warmup)
        self.assertEqual(self.plan("--scope", "embeddings", "--embed-steps", "auto")["embed_steps"], 0)

    def test_resume_does_not_recompute_auto_or_replace_explicit_value(self):
        config = self.plan("--steps", "5", "--embed-steps", "auto")
        for extra in ([], ["--embed-steps", "auto"]):
            resumed = self.plan("--resume", "--steps", "100", *extra, saved=config)
            self.assertEqual(resumed["embed_steps"], 1)
        with self.assertRaisesRegex(ValueError, "Resume requires"):
            self.plan("--resume", "--steps", "100", "--embed-steps", "10", saved=config)

    def test_invalid_manual_warmup_remains_an_error(self):
        with self.assertRaisesRegex(ValueError, "--embed-steps auto"):
            self.plan("--steps", "5", "--embed-steps", "10")


if __name__ == "__main__":
    unittest.main()
