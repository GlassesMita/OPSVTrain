# Your first training run from a clean source tree

[简体中文](TRAINING.md) | **English** | [日本語](TRAINING.ja.md) | [한국어](TRAINING.ko.md)

To have an agent label your data, train a voicebank and sideload it, [describe the whole job in one request or work through it in four rounds](WORKFLOW.en.md). This tutorial covers the underlying commands so you can check the parameters and training results yourself. Automatic labeling uses stricter coverage checks. Review the results before proceeding if audio coverage falls below 75% or note coverage falls below 55%.

Follow the steps in order and run all commands from the repository root. The file names, paths and numbers are examples. The first two sections require no recordings. Even if you prefer the web interface, finish section 2 before going to [Train in the browser](../training/README.en.md#train-in-the-browser).

## 1. Set up your environment

| Requirement | Purpose | What to check |
| --- | --- | --- |
| 64-bit Python 3.13 | Runs the installer and training backend | Run `python --version`. The project supports Python 3.11 and later. Choose a version with compatible wheels for PyTorch and the scientific Python packages. |
| .NET 10 SDK | Builds the C# engine | Check that `dotnet --list-sdks` lists 10.x. The runtime alone cannot build the engine. |
| A writable local directory | Holds dependencies, caches and training results | Allow space for the Python environment and temporary files, plus extra space for models, clips and optimizer state. |

~~~sh
python --version
python -c "import sys, struct; print(sys.executable, 8*struct.calcsize('P'))"
dotnet --list-sdks
python scripts/setup.py --cpu
~~~

On Windows with multiple Python installations, replace `python` in the script commands below with `py -3.13`. On Linux, you can use `python3.13`. Make sure the system Python has both `venv` and `pip`. Quote paths that contain spaces.

The installer builds OpenSV.CSharp, creates `training/.venv` and installs PyTorch, NumPy, SciPy, Praat-Parselmouth and the local training package. It then runs `pip check` and verifies that the modules import successfully. The commands below run training in the repository’s virtual environment automatically. You do not need to activate it manually.

- Start with the CPU installation to isolate data issues from GPU configuration issues.
- If you have confirmed that PyTorch is compatible with your GPU driver, select the appropriate wheel index under [Installation and checks](../training/README.en.md#installation-and-checks). Pass `--device cuda` when training.
- For offline installation, use `python scripts/setup.py --wheelhouse ../wheels`. The wheels must match the operating system, CPU architecture and Python minor version on the target machine. Include transitive dependencies and build dependencies. Copying a virtual environment between machines can leave broken paths.
- If you recreate the virtual environment, rerun the installation command in this section. Keep the installed environment out of Git.

## 2. Run two steps on synthetic data

~~~sh
python scripts/train.py smoke
~~~

To inspect every intermediate file, specify a new, empty directory for this run.

~~~sh
python scripts/train.py smoke --output ../local-lab/smoke-01
~~~

The [smoke test](../scripts/smoke_train.py) runs four checks in sequence.

1. It sets a fixed random seed and creates a tiny DNNI v1 acoustic model. The program generates the input phonemes, durations, pitch and noise.
2. It runs the initial model in C# and prepares two different short sequences, one for training and one for validation. To create target features, it adds a learnable numerical offset to the initial output.
3. The C# `train` command starts the Python backend in the current virtual environment. PyTorch computes gradients on the CPU, updates the model and saves checkpoints.
4. C# reloads the exported model and checks that the validation mean squared error decreased, that it agrees with the Python report and that the weights changed.

When the terminal prints `PASS`, the pipeline works end to end. If you kept the output, inspect `run/report.json`, `run/latest.pt` and `run/trained-base.dnni`. The smoke test covers only acoustic training with feature targets. For actual training, you need a complete base model that includes a duration model and a vocoder.

### 2.1 Compare your results with a successful smoke test

These numbers come from a CPU run on Windows x64 with Python 3.13. The test passed with both PyTorch 2.16.0+cpu from the default online installation and 2.11.0+cpu from local wheels. The installer resolves available versions for your platform. The last few digits can vary across environments.

| Event | Sample output | Meaning |
| --- | --- | --- |
| `ready` | `train_samples 1`, `validation_samples 1` | Two different numerical sequences loaded successfully. |
| `checkpoint`, step 0 | 0.0214286 | Validation error before any updates. |
| `checkpoint`, step 1 | 0.0206474 | The first update and validation pass are complete. |
| `checkpoint`, step 2 | 0.0198405 | The second update and validation pass are complete. |
| `complete` | `best_step 2`, `gradient_tensors 29` | Step 2 produced the best checkpoint. A total of 29 parameter tensors received a nonzero gradient. |
| `PASS` | `2 CPU training steps` | C# reloaded the updated model and confirmed that the validation error decreased and matched the Python result. |

Training on real dry vocals uses an audio loss, so the values above do not apply as targets. When comparing results across machines, record the source revision and the environment details from the following commands. They print only versions, so you can avoid sharing full installation logs containing local paths.

~~~powershell
dotnet --version
./training/.venv/Scripts/python.exe -c "import platform,importlib.metadata as m; print(platform.python_version()); print({p:m.version(p) for p in ['torch','numpy','scipy','praat-parselmouth','opensv-train']})"
~~~

On Linux, use the same arguments with `./training/.venv/bin/python` as the interpreter. If you cloned the repository with Git, run `git rev-parse --short HEAD` to record the revision.

## 3. Keep your recordings and scores outside the repository

The full workflow fine-tunes a compatible base model. Supply a base model you have permission to train, solo recordings whose singer has explicitly agreed to this use, your own melodies and annotations, and a dictionary you are allowed to use. Publishing the code gives no automatic right to distribute the materials or the results of training. You can follow the examples entirely on your computer without uploading any materials.

Keep the source tree and training materials in sibling directories. That way, Git commands run from the repository root cannot stage the training materials by accident.

~~~text
workspace/
  OPSVTrain/                    Source code. Run the commands here.
  local-lab/
    base.nofs                   Your readable base model
    lexicon.json                Optional if all phonemes are explicit
    scores/
      a.svp
      b.svp
      listen.svp                Preview only. Use a different melody from the training scores.
    vocals/
      a.wav
      b.wav
    pairs.json                  Manifest for multiple score and audio pairs
    jobs/                       You can create this parent directory. The tool creates each job directory.
~~~

### 3.1 Check the base model first

Use a readable NOFS file, an SVPK package containing a readable model, or a directory with `base_model.dnni`, `timing_model.dnni` and `pitch_model.dnni`. Models with the same extension can have different network architectures. First, use the base model to render a short score you wrote. This can reveal issues with the phoneme set, pronunciation dictionary or model architecture early.

This example uses Windows PowerShell. On Linux, replace `opensv-cs.exe` with `opensv-cs` and invoke the executable directly.

~~~powershell
$engine = "./OpenSV.CSharp/bin/Release/net10.0/opensv-cs.exe"
& $engine dataset check --project ../local-lab/scores/a.svp --audio ../local-lab/vocals/a.wav --json
& $engine render --voice ../local-lab/base.nofs --project ../local-lab/scores/listen.svp --dictionary ../local-lab/lexicon.json --language mandarin --pitch-mode natural --seed 5489 --output ../local-lab/before.wav
~~~

`dataset check` only tests whether the project and audio are readable. Even after a successful check, it always prints `training_ready: false` and “当前不可直接训练” (“not ready for direct training”). Check the track count, sample rate, peak level and start of the recording. Then use `prepare` in section 4 to split the audio and extract features.

Give `render` a new path for the output WAV. Save the preview from the base model. Later, compare it with the new model using the same score, seed and volume.

### 3.2 Recordings, projects and pronunciation

- **Recordings.** Use a WAV with no backing track, harmony vocals, reverb or mastering effects. Mono is preferable. Stereo channels are averaged, so signals with opposite polarity can cancel out. Listen to the mono mix first. The tool accepts WAVs at 8–192 kHz up to 11 minutes long and resamples them to the model’s sample rate during preparation.
- **Projects.** Keep one vocal track with a monophonic main note group. Notes may not overlap or exceed 30 seconds each. Merge any referenced SVP groups into the main group. Start the tempo map at position 0 and end the last note by 599.9 seconds. Split longer pieces at phrase boundaries and export the project and dry vocals from the same starting point.
- **VSQX.** Versions 3 and 4 are supported. The converter reads every singing track with notes, including muted tracks. To avoid multi-track errors, keep only the training track in a copy. Conversion uses only the lyrics on the notes for pronunciation and discards the original phonemes. Supply a dictionary.
- **Lyrics and phonemes.** Provide a dictionary if the score has lyrics only. Separate explicit phonemes with spaces and use symbols the base model recognizes. Fill in empty lyrics and replace standalone sustain marks before training. You may omit `--dictionary` if every note has explicit phonemes. Use a language identifier the base model recognizes, such as `mandarin` or `japanese`. Fix pronunciation errors in the score or dictionary first.
- **Rests.** Connected notes form a continuous region. A single long legato phrase may leave no separate clip for validation. Keep natural rests between phrases and make sure they line up with the rests in the score.
- **Check three points.** Compare a clear syllable onset with the corresponding note near the start, middle and end of the recording. A consistent difference at all three points suggests a global offset. If the difference grows over time, check the tempo, tempo changes, edits and export length.

### 3.3 Determine the sign of the offset

Measure the same syllable onset in your audio editor and on the score timeline. The offset in seconds equals the onset time in the WAV minus the onset time of the corresponding note in the project.

| Project time | WAV time | Argument |
| ---: | ---: | --- |
| 1.20 s | 1.45 s | `--offset 0.25` |
| 1.20 s | 1.05 s | `--offset -0.15` |
| 1.20 s | 1.20 s | `--offset 0` |

A positive value samples the WAV later. Correct the global offset before deciding whether to use `--align` to refine phoneme boundaries. Dynamic time warping (DTW) adds computation and cannot recover missing audio or fix an incorrect tempo throughout the song.

## 4. Prepare and review the data before training

### One pair

~~~sh
python scripts/train.py prepare --voice ../local-lab/base.nofs --project ../local-lab/scores/a.svp --audio ../local-lab/vocals/a.wav --language mandarin --dictionary ../local-lab/lexicon.json --offset 0 --output ../local-lab/jobs/first
~~~

The tool reads the project, checks the usable vocal regions and asks the C# engine to generate phoneme and duration information. It then organizes speech features into frames spaced 5 ms apart, extracts the measured fundamental frequency (F0) and writes NPZ files and WAV clips. With one pair, it tries to reserve the last fifth of the usable clips for validation. You need at least two separate, usable clips with no overlap.

### Multiple pairs

Save a manifest like this one outside the repository at `../local-lab/pairs.json`. Relative paths in the file resolve from the manifest’s directory. Each pair can have its own offset.

~~~json
{
  "pairs": [
    {"project": "scores/a.svp", "audio": "vocals/a.wav", "offset": 0},
    {"project": "scores/b.svp", "audio": "vocals/b.wav", "offset": 0.12}
  ]
}
~~~

~~~sh
python scripts/train.py prepare --voice ../local-lab/base.nofs --pairs ../local-lab/pairs.json --language mandarin --dictionary ../local-lab/lexicon.json --align --output ../local-lab/jobs/multi
~~~

With multiple pairs, the split is by source recording. The tool reserves roughly the last 20% of the pairs for validation, with a minimum of one pair. With two pairs, the first goes to training and the second to validation. Use different recordings of the same singer. Keep all edits of a given recording in the same split. A manifest can contain up to 100 pairs. The rest of this tutorial uses the `first` directory for a single pair. Substitute the appropriate paths if you use multiple pairs.

### Decide whether to proceed

In the job directory, open `dataset/preparation.json` and `dataset/dataset.json` and listen to a few `dataset/segment-*.wav` clips. For multiple pairs, also check the reports and audio in subdirectories such as `dataset/source-001`.

**For multiple pairs, check the split in the report at the root of `dataset`.** The tool creates the subdirectories before it combines the results. All clips in a subdirectory may be labeled `train` and `validation_samples` may be 0. This is expected. The top-level `dataset.json` records the final validation groups.

| Observation | What to do |
| --- | --- |
| `errors` is nonempty | Resolve the errors first. Prepare the clips again in a new directory to avoid mixing in old files. |
| `train_samples` or `validation_samples` is zero | Check recording length, detectable pitch, phrase boundaries, rests and duplicate clips. |
| Low `audio_coverage` | Check for unannotated vocals, backing tracks, noise and global misalignment. Values below 75% trigger a warning. |
| Low `note_coverage` | Check for missed notes, excessively long notes, incorrect start points and misalignment. Values below 55% trigger a warning and values below 20% trigger an error. |
| Clips cut off at either end | Compare the note boundaries with the dry vocals and adjust them. Check initial consonants and breathy endings, then prepare the data again. |
| Large pitch deviation warning | Check for transposition by semitones or octaves, bleed from the backing track and timing errors. Keep the clip only after confirming a pitch extraction error. |

The tool may skip clips under 0.1 seconds, nearly silent clips or clips with too few detectable voiced frames. Coverage is an energy-based estimate and cannot guarantee alignment for every phoneme. When reviewing clips, include loud, soft, high, low and sustained notes.

### Pitch diagnostics

You can find the same checks in `items[].pitch` in `labels.json`, `metrics.pitch` in `preparation.json` for one pair, and `source_metrics[].pitch` for multiple pairs. The script uses the recording offset to locate each note in the audio. It skips 20 ms at both ends and measures pitch every 10 ms. Only notes with at least 5 voiced frames count. Each note contributes one median pitch, giving long and short notes equal weight. The result is empty if no notes qualify.

- `median_semitones` is the median difference in semitones (measured pitch minus notated pitch). A negative value means the recording is lower than the score. `median_abs_semitones` is the median of the absolute deviations for individual notes.
- `possible_octave` flags a potential octave mismatch when at least 3 notes qualify, the absolute value of the median deviation is 9 to 15 semitones and at least 75% of the notes deviate by 6 semitones or more in the same direction. These thresholds help you spot problems. They cannot tell you whether to transpose the score up or down.
- `segments[].f0_tail_fill_seconds` measures how long the tool carries the last voiced frame’s F0 into the rest of the clip. If the tail lasts at least 0.2 seconds and the last voiced frame is off by at least 9 semitones, check for breath noise, silence and timing errors. If interpolation extends a high F0 into silence, do not interpret it as a high note the singer actually sang.

Listen to the original audio and the corresponding clips first. If spoken dialogue cannot be aligned note by note with an approximate melody, use a synchronized singing performance for the full training run. `session.py train --strict-pitch` prevents jobs with a potential octave mismatch from starting. Rerun `label` for older jobs that lack a review record. Calling `train.py` directly only reports diagnostics by default. The tools leave the original audio unchanged and never transpose automatically.

## 5. Train on your own recordings

Start with a short run to verify preprocessing, backpropagation, saving, export and preview rendering in sequence. This command reuses the data you reviewed in section 4.

~~~sh
python scripts/train.py run --prepared --voice ../local-lab/base.nofs --output ../local-lab/jobs/first --device cpu --threads 4 --scope acoustic --steps 2 --embed-steps 1 --save-every 1 --preview ../local-lab/scores/listen.svp
~~~

The first step updates only the speaker and style vectors. The second trains the acoustic network. These two steps test the workflow. To compare training strategies, keep the data split and preview score fixed and use a separate output directory for each run.

| Option | How to choose |
| --- | --- |
| `--scope embeddings` | Updates only the speaker and style vectors. Try this for a quick check of how well the base model adapts. The default learning rate with audio supervision is 0.003. |
| `--scope acoustic` | The default scope trains the acoustic network. The default learning rate with audio supervision is 0.000001. The loss calculation uses the vocoder with its weights frozen. |
| `--embed-steps auto` | For acoustic training, take 10% of the total steps, round down and clamp to 1–10 steps. A one-step run or an embeddings-only run uses 0 warm-up steps. You can also specify a nonnegative integer below the total step count. The default is 0. Resuming preserves the original value. |
| `--steps 100` | Sets the cumulative target for optimization steps. Each step samples one training clip, runs a forward and backward pass and updates the parameters. Divide the cumulative step count by the number of training clips to estimate epochs. |
| `--seconds 1800` | Sets the time budget for this run, 1800 seconds by default. Allow time for checkpointing and export as well. If time runs out, review the report before deciding whether to resume. |
| `--save-every 25` | Runs validation and saves a checkpoint every 25 steps by default. A shorter interval makes changes easier to see in early experiments. More frequent saves add overhead. |
| `--threads 4` | Uses 4 CPU threads by default. If memory is tight, try shorter continuous clips first, then consider training only the embeddings. |
| `--device cpu` | Defaults to the CPU. Choose `cuda` or `mps` if your installation supports it. Test an accelerator with a short run first and check `device` and `loss_device` in the report. |
| `--preview` | Specifies a separate short SVP score for previews. The default is the first normalized project. Use `--no-preview` to export the NOFS without a preview. |

To start an independent job from scratch, the following command prepares the data and trains in a new directory. The 100 total steps and 10 embedding warm-up steps are starting values for an experiment.

~~~sh
python scripts/train.py run --voice ../local-lab/base.nofs --project ../local-lab/scores/a.svp --audio ../local-lab/vocals/a.wav --language mandarin --dictionary ../local-lab/lexicon.json --output ../local-lab/jobs/experiment-02 --scope acoustic --steps 100 --embed-steps 10 --embed-lr 0.003 --lr 0.000001 --save-every 10 --preview ../local-lab/scores/listen.svp
~~~

With 40 training clips, 100 steps cover about 2.5 epochs. With 10 clips, the same 100 steps cover about 10 epochs. Reusing a step count on a smaller dataset can quickly lead to overfitting. Change one major parameter at a time and keep previews rendered from the same score for comparison.

## 6. Read the output

The tool creates the job directory. These are the main files, all of which stay on your computer.

~~~text
first/
  inputs.json                 Input paths, base model digest, pronunciation and training options
  dataset/
    preparation.json          Errors, warnings, clip statistics and split counts
    dataset.json              Manifest of training and validation inputs
    base_model.dnni           Initial acoustic model
    pitch_model.dnni          Frozen vocoder
    segment-*.wav             Audio clips
    segment-*.npz             Conditioning data, including phonemes, frame counts and measured F0
  run/
    latest.pt                 Latest state for resuming training
    report.json               Progress, best validation result, device and other details
    trained-base.dnni         Acoustic model with the best validation result
  trained.nofs                Complete exported voicebank
  preview.wav                 Preview, omitted with --no-preview
  export.json                 Last successful export’s file name, hash, preview name, step count and completion status
~~~

For multiple pairs, each pair’s clips are in its own `source-*` directory. `inputs.json` contains local paths. Keep this file, the reports, NPZ files, WAVs and models out of source uploads.

A local experiment log helps you decide which parameter to change next. Copy this table for your jobs. Use IDs for the materials and keep the mapping to singers, songs and file paths separate.

| Job ID | Training / validation clips | Scope and warm-up steps | Learning rate | Target / completed steps | Best step and loss | Listening notes for the same score |
| --- | --- | --- | --- | --- | --- | --- |
| 01 |  |  |  |  |  |  |
| 02 |  |  |  |  |  |  |

Print a few quality metrics in the terminal to avoid sharing the entire local report.

~~~sh
python -c "import json,pathlib; r=json.loads(pathlib.Path('../local-lab/jobs/first/run/report.json').read_text(encoding='utf-8')); print({k:r[k] for k in ['step','best_step','complete','interrupted','validation_loss','loss_kind','gradient_tensors']})"
~~~

- **`step`** counts completed optimization steps. When `complete` is true, the run reached its target. `interrupted` indicates a user interruption. If time ran out before the target step, check that `latest.pt` was saved.
- **`loss`** in the terminal’s `step` event is the loss for the current training clip. It can jump as the clip changes. `report.json` omits this field.
- **`validation_loss`** in a `checkpoint` event is the mean loss on the validation set at that checkpoint. In the `complete` event and `report.json`, it is the lowest validation loss so far. Record each checkpoint’s value to spot recent overfitting. Compare values only when the validation material and loss function are the same.
- **`best_step`** can be 0. The tool evaluates the base model before training and may export it unchanged if later steps fail to improve on it. Check clip quality and validation material before increasing the step count.
- **`gradient_tensors`** counts distinct parameter tensors that have received a nonzero gradient at least once during training. A low count is normal during the embedding stage. This count cannot measure timbre similarity.

## 7. Interrupt, resume and compare previews

During the optimization loop in the terminal, press Ctrl+C once and wait for the current step and save operation to finish. A clean interruption exits with status code 130, keeps `latest.pt` and `trained-base.dnni` and skips NOFS export and preview rendering for this run. If you interrupt data preparation or model initialization, there may be no checkpoint yet. For browser jobs, select **Save and stop** (保存并停止). Resume through the same interface that created the job.

~~~sh
python scripts/train.py run --resume --voice ../local-lab/base.nofs --output ../local-lab/jobs/first --steps 50 --seconds 1800
~~~

If the previous run completed 2 steps, a target of 50 steps allows up to 48 more. Resume with the original base model, original dataset and latest checkpoint. The command inherits the training scope, thread count, learning rates and embedding warm-up settings from `inputs.json`. It is safest to omit these arguments. Start a new job if you change the base model, training data or optimization strategy. Keep the original dictionary and preview score at their existing paths for future exports.

| What you have | Next step |
| --- | --- |
| No job directory yet | Use `prepare` first or go straight to `run`. |
| `dataset/dataset.json` and `inputs.json` but no `run` directory yet | Use `run --prepared`. |
| `run/latest.pt` | Use `run --resume` with a higher cumulative target. |
| A `run` directory without `latest.pt` | Make sure the job has stopped. Keep the failed job directory and restart from `prepare` in a new one. |
| Only partial preparation files after an error | Fix the source materials and run `prepare` again in a new output directory. |

When you resume, exports get numbered names such as `trained-2.nofs` and `preview-2.wav`. `latest.pt` contains the latest optimizer state. `trained-base.dnni` and the exported voicebank use the best validation result on record. Keep the entire job directory.

Finally, compare `before.wav` and `preview.wav` rendered from the same `listen.svp`. Match their loudness, then listen for consonant clarity, vowel timbre, sustained-note stability and breaths. Ideally, set aside one more score for a final check of generalization. Keep it out of training, validation and tuning. If validation loss keeps falling but articulation gets worse, keep the numbered version that sounds better and check the dictionary and alignment first.

## 8. What to include in a problem report

Include your operating system, Python and .NET SDK versions, device type, the step you reached and the shortest error message that shows the issue with personal paths removed. Smoke test results can help show whether the environment works. Leave out full access URLs, original recordings, lyrics, dictionaries, models, checkpoints, input manifests and unredacted terminal output.

You can audition the exported `trained.nofs` directly in this repository’s engine and in RynthV. The [sideloading guide](SIDELOAD.en.md) explains how to prepare the directory, display name, vendor, license and artwork for an external editor. It also lists common pitfalls with identifying details removed.

For more options, see the [training tools manual](../training/README.en.md). Before publishing code, follow the [pre-publication checklist](PUBLISHING.en.md).
