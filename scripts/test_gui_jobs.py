"""Exercise GUI jobs without an HTTP server, training process or installed voice."""
import json
from pathlib import Path
import sys
from tempfile import TemporaryDirectory
import threading
import unittest
from unittest import mock

sys.path.insert(0, str(Path(__file__).resolve().parents[1] / "training"))
from opensv_train.gui import Jobs, configuration


class GuiJobTests(unittest.TestCase):
    def test_stop_busy_job_still_exports(self):
        with TemporaryDirectory() as tmp:
            root = Path(tmp).resolve()
            output = root / "job"
            for name in ("voice.nofs", "base_model.dnni", "pitch_model.dnni", "features.npy", "audio.wav"):
                (root / name).touch()
            dataset = root / "dataset.json"
            samples = [dict(split=split, features="features.npy", audio="audio.wav")
                       for split in ("train", "train", "validation")]
            dataset.write_text(json.dumps(dict(version=1, supervision="audio", samples=samples)), encoding="utf-8")
            values = dict(output=str(output), dataset=str(dataset), engine=sys.executable,
                          voice=str(root / "voice.nofs"), epochs=1.2)
            jobs = Jobs()
            release = threading.Event()

            def command(args, phase):
                if phase == "training":
                    release.wait(5)
                    return 130
                return 0

            with mock.patch.object(jobs, "command", side_effect=command) as invoke:
                jobs.start(values)
                try:
                    with self.assertRaisesRegex(ValueError, "已有任务运行中"):
                        jobs.start(values)
                    jobs.stop()
                    self.assertTrue((output / "stop.request").is_file())
                    self.assertTrue(jobs.snapshot()["stop_requested"])
                finally:
                    release.set()
                    jobs.worker.join(5)
                self.assertEqual([call.args[1] for call in invoke.call_args_list], ["training", "export"])
                args = invoke.call_args_list[0].args[0]
                self.assertEqual(args[args.index("--steps") + 1], "3")
                self.assertEqual(args[args.index("--stop-file") + 1], str(output / "stop.request"))
            state = jobs.snapshot()
            self.assertEqual(state["phase"], "stopped")
            self.assertFalse(state["busy"])
            self.assertTrue(state["artifacts"][0].endswith(".nofs"))

    def test_failure_releases_job_without_export(self):
        jobs = Jobs()
        jobs.update(busy=True)
        with mock.patch.object(jobs, "command", side_effect=RuntimeError("failed")) as invoke:
            jobs.run(configuration(dict(output="job")), resume=True)
            invoke.assert_called_once()
            self.assertIn("--resume", invoke.call_args.args[0])
        state = jobs.snapshot()
        self.assertFalse(state["busy"])
        self.assertEqual(state["phase"], "error")
        self.assertEqual(state["error"], "failed")
        self.assertEqual(state["artifacts"], [])

    def test_resume_rewinds_loss_and_history_without_changing_snapshot(self):
        jobs = Jobs()
        jobs.log('{"event":"step","step":1,"loss":4}')
        jobs.log('{"event":"checkpoint","step":1,"validation_loss":5}')
        jobs.log('{"event":"step","step":2,"loss":10}')
        before = jobs.snapshot()
        jobs.log('{"event":"ready","step":1}')
        jobs.log('{"event":"step","step":2,"loss":2}')
        after = jobs.snapshot()
        self.assertEqual(before["metrics"]["loss_average"], 7)
        self.assertEqual(after["metrics"]["loss_average"], 3)
        self.assertEqual([p.get("loss") for p in after["history"]], [4, None, 2])


if __name__ == "__main__":
    unittest.main()
