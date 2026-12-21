# Train an OpenSV voicebank with your own recordings

[简体中文](README.md) | **English** | [日本語](README.ja.md) | [한국어](README.ko.md)

Run all commands from the repository root. The C# engine prepares the acoustic conditioning inputs, exports the voicebank and renders previews. Python and PyTorch split and align the dry vocals, train and validate the model, and save checkpoints.

Training requires a compatible base model. This repository includes no voicebanks, recordings or pronunciation dictionaries. Test your setup with synthetic data first, then supply a base model and recordings you have permission to use.

Before changing the code, see the [development guide and test commands](../README.en.md#development). For an example of a short CPU run, see [training setup and timings](../Docs/TEST_ENVIRONMENT.en.md#training-setup-and-timings).

## Installation and checks

Install the .NET 10 SDK and 64-bit Python with `venv` and `pip`. We recommend Python 3.13. The minimum version is 3.11. If your system only provides `python3`, use it in place of `python` below.

~~~sh
python scripts/setup.py --cpu
python scripts/train.py smoke
~~~

The setup script builds `opensv-cs` in Release mode and installs the local Python package and its dependencies in `training/.venv`. You can run the commands without activating the virtual environment. The first installation downloads dependencies. The `smoke` test trains a small, randomly generated model on the CPU for two steps. C# then loads the exported model to check the validation error. This tests the installation and model I/O. Training on real dry vocals also depends on your base model and source material.

`PASS: 2 CPU training steps` means the small model passed training, export and validation. The test removes the synthetic data by default. To inspect the reports and intermediate files, run `python scripts/train.py smoke --output runs/smoke`. The output directory must be empty or absent.

Choose the installation method that matches your environment.

| Environment | Installation command | Training option |
| --- | --- | --- |
| Windows or Linux, CPU only | `python scripts/setup.py --cpu` | `--device cpu` |
| NVIDIA GPU, using CUDA 12.8 wheels in this example | `python scripts/setup.py --torch-index https://download.pytorch.org/whl/cu128` | `--device cuda` |
| Apple Silicon with Metal support in PyTorch | `python scripts/setup.py` | `--device mps` |
| All required wheels available locally | `python scripts/setup.py --wheelhouse ./wheels` | Depends on your local PyTorch build |

Running `setup.py` without options uses the default pip package index. When specifying a PyTorch index, choose a build compatible with your GPU driver, OS and Python version. With `--cpu` or `--torch-index`, the script installs PyTorch from the specified index first, then installs the remaining dependencies while keeping that PyTorch version. It checks the dependencies and prints the PyTorch version when finished.

For offline installation, the directory must contain wheels for `torch`, `numpy`, `scipy`, `praat-parselmouth` and all transitive and build dependencies for the target platform and Python version. Include `setuptools` 77.0.3 or later, `wheel` and `packaging`. The `--wheelhouse` option only affects pip. You still need the full .NET 10 SDK. The repository retains `uv.lock` for uv users. Pip installs from `pyproject.toml`.

## Prepare your materials

1. Use an SVPK or NOFS containing a decoded model, or a directory with all three files `base_model.dnni`, `timing_model.dnni` and `pitch_model.dnni`. Encrypted SVDB files are unsupported.
2. Record a single singer's dry vocals as WAV, preferably in mono. Avoid backing tracks, reverb, harmonies and clipping. The tools accept 8 to 192 kHz audio and average stereo channels. Each WAV can be up to 11 minutes long.
3. Use an SVP or VSQX 3/4 project that matches the recording. Keep one vocal track enabled, merge referenced groups into the main note group and remove overlapping notes. The last note must end by 599.9 seconds. Provide at least two distinct, non-duplicate clips with audible singing, separated by rests, so training and validation can use separate clips.
4. Enter phonemes supported by the base model for each note, or supply a pronunciation dictionary. Add lyrics or phonemes wherever a note contains only a slur or sustain marker. The language must match the base model. The default is `mandarin`. For projects with lyrics, use `--dictionary` to specify a custom JSON file or a compatible dictionary directory.

The following JSON maps each Chinese character to one syllable. Spaces separate phonemes within a syllable. Adjust the entries to match your base model's phoneme inventory.

~~~json
{"languages":{"mandarin":{"妈":["m a"],"啊":["a"]}}}
~~~

### How projects and dictionaries are read

- Save SVP files in UTF-8. The first position in `time.tempo` must be 0, all subsequent positions must increase strictly, and tempos must be positive. Each note in `mainGroup.notes` needs a valid `onset`, a positive `duration`, a `pitch` from 0 to 127, and either `lyrics` or `phonemes`. A quarter note spans 705600000 time units. The engine applies the main group's offset and transposition.
- VSQX conversion reads tempo, pre-measures, notes and lyrics. Supply a dictionary as well. A separate preview project must be an SVP file.
- You need a dictionary if even one note lacks explicit phonemes. A note's own `phonemes` take precedence over dictionary entries. Each JSON entry maps to a nonempty array of syllables, with one string per syllable. To extend an existing dictionary, add `"base": "lexicon"` at the top level of the JSON. The directory is resolved relative to the JSON file.
- Set `--language` to the base model's language ID. The browser offers Mandarin and Japanese. The command line also accepts other languages supported by your base model. Adding a dictionary alone cannot add languages or phonemes to the model.

The table describes the file layout for directory-based dictionaries. You can also use explicit phonemes or a standalone JSON dictionary that references no directory.

| Language ID | Files and entry conventions |
| --- | --- |
| `mandarin` | `mandarin-xsampa-dict.txt` and `cedict.txt`. Pinyin may include tone numbers. |
| `japanese` | `japanese-romaji-dict.txt`. Hiragana and katakana conversion tables are optional. |
| `english` | `english-arpabet-phones.txt` and `cmudict-07b.txt`. Enter phonemes explicitly for ambiguous pronunciations. |
| `cantonese` | `cantonese-xsampa-phones.txt`, `cantonese-xsampa-dict.txt` and `cedict-canto.txt`. Use Jyutping or Chinese characters in the dictionary. |
| `spanish` | `spanish-xsampa-phones.txt` and `spanish-xsampa-dict.txt`. The parser takes the longest match at each position. |
| `korean` | `korean-xsampa-phones.txt` and `korean-xsampa-dict.txt`. Separate romanized syllables with spaces. |

## Train in the browser

~~~sh
python scripts/train.py gui
~~~

The server listens only on your machine. Use `--no-browser` to copy the URL from the terminal or `--port` to choose the port. Keep the temporary token in the URL when opening it. Leave it out of public logs. Select **EN** on the page to use the following labels.

1. Select **Dry WAV + SVP / VSQX score** and enter the path to the base model. For each pair, specify the dry vocals, matching project and offset. Use **+ Add pair** to add more. Relative paths start from the directory where you launched the script. Leave quotation marks out of path fields.
2. Choose a working directory that does not yet exist, such as `runs/gui-session`. Keep your source files outside it. Expand **Engine and pronunciation dictionary**, verify the automatically detected engine and click **Check engine**. Enter the dictionary path if your project needs one.
3. Choose the language of your materials and the training device. For a first test, open **Advanced settings**, set **Training target unit** to **Steps** and run two steps. With **Epochs**, one epoch covers every training clip once. The total step target is the number of epochs times the number of training clips, rounded up. Validation clips are excluded.
4. Click **Check and split**. Read the warnings and listen to the first and last clips and each flagged clip. Check for cut-off syllable onsets, missing endings and mismatched lyrics. Correct the recording, project or offset as needed and check again.
5. Tick the box confirming that the materials match, then click **Start training**. For a separate preview, supply an SVP project before starting. You can choose a separate preview language and dictionary. When training finishes, the working directory contains a timestamped NOFS file. If you provided a preview project and rendering succeeds, a WAV with the same base name appears alongside it.
6. To stop early, click **Save and stop** and wait for the status to update before leaving. Closing the page leaves the job running. After the job stops, press Ctrl+C in the terminal to shut down the server. To resume, enter the original working directory, increase the total steps or epochs, and choose **Resume training**.

If you already have a dataset, choose **Prepared dry-audio dataset**. Select `dataset.json`, use the same base model that generated the manifest and choose a new, separate working directory. The manifest must describe a version 1 `audio` dataset with at least one training clip and one validation clip. Keep `base_model.dnni`, `pitch_model.dnni` and every referenced feature and audio file in the dataset directory. A standalone checkpoint or a feature dataset from `smoke` cannot serve as input here.

This mode reads aligned clips directly. Each clip must be a mono RIFF WAV at the vocoder's sample rate, encoded as float32, PCM16 or PCM24. The sample count must equal the number of pitch frames multiplied by the vocoder's samples per frame. If you have only raw dry vocals, start with material preparation. Replacing individual clips with entire recordings will break the alignment.

## Train from the command line

### Check the clips before training

Replace the example paths with your own. You can omit `--dictionary` if every note already has phonemes. Enclose paths containing spaces in double quotes on the command line.

~~~sh
python scripts/train.py prepare --voice data/base.nofs --project data/song.svp --audio data/song.wav --dictionary data/phones.json --language mandarin --output runs/review --align
~~~

`prepare` processes the materials without optimizing or exporting the model. Open `runs/review/dataset/preparation.json`, read `warnings` and `errors`, and verify that `train_samples` and `validation_samples` are both greater than zero. Use the IDs in `segments` to play the corresponding files, such as `segment-0001.wav`. For multiple pairs, look in subdirectories such as `source-001`. If you hear misalignment, correct it and prepare again in a new working directory.

For multiple pairs, validation clips are assigned only after the sources are combined. Individual source reports may show zero `validation_samples`. See `dataset/preparation.json` for final counts and `dataset/dataset.json` for each clip's final assignment.

Once the clips pass review, start training in the same working directory. The command checks the original base model, the prepared acoustic model, the vocoder and the dataset manifest. You can start without a checkpoint or resupplying the project, recording or dictionary.

~~~sh
python scripts/train.py run --prepared --voice data/base.nofs --output runs/review --steps 100 --device cpu
~~~

Use `--prepared` only for a prepared job where optimization has yet to begin. If `run/latest.pt` exists, use `--resume`. The training options passed to `prepare` become the defaults for the first run. You can change the learning rate, device and training scope with `run --prepared`. To split the recordings again, start with `prepare` in a new directory.

### Run all stages once you trust the inputs

The following command uses a new directory to prepare the data, train, export and render a preview in one run. Set `--steps` to 2 for an initial test. Two steps are useful only for checking your setup.

~~~sh
python scripts/train.py run --voice data/base.nofs --project data/song.svp --audio data/song.wav --dictionary data/phones.json --language mandarin --output runs/song --steps 100 --device cpu
~~~

### Optional two-stage training

This example trains the speaker and style vectors for 20 steps, then fine-tunes the acoustic network for the remaining 80 steps. `--steps` sets the total target across both stages. The first stage uses `--embed-lr`. The acoustic stage switches to `--lr`. Both stages share the validation set and checkpoint history. These values illustrate the options. Adjust them based on validation results and listening tests.

~~~sh
python scripts/train.py run --voice data/base.nofs --project data/song.svp --audio data/song.wav --dictionary data/phones.json --output runs/staged --scope acoustic --steps 100 --embed-steps 20 --embed-lr 0.003 --lr 0.000001
~~~

If you have already run `prepare`, add the same stage options to your first `run --prepared` command. To train only the vectors throughout the run, use `--scope embeddings` and omit `--embed-steps`. Both the command line and browser default to single-stage acoustic training.

### Command-line reference

| Option | Usage |
| --- | --- |
| `--voice` | Compatible base model file or decoded model directory. Required for both initial and resumed runs. |
| `--project` and `--audio` | Project and WAV for one recording. Supply both together. |
| `--pairs` | UTF-8 JSON manifest for 1 to 100 pairs. Replaces the single-pair options and `--offset`. |
| `--output` | New working directory for preparation or a full run. Use the existing directory to reuse clips or resume. |
| `--language` and `--dictionary` | Language and dictionary for both preparation and preview. |
| `--offset 0.35` | Singing in the WAV starts 0.35 seconds later than in the project. Negative values mean earlier. Defaults to 0, with a range of −600 to 600 seconds. |
| `--align` | Refine phoneme boundaries with DTW. Enabled by default in the browser. |
| `--scope embeddings` | Fine-tune only speaker and style vectors. The default `acoustic` scope fine-tunes the acoustic network. |
| `--steps 100 --seconds 1800` | Stop at the total step target or the time limit in seconds for this run, whichever comes first. |
| `--device cpu` | Choose `cpu`, `cuda` or `mps`. On MPS, the differentiable vocoder loss is computed on the CPU. |
| `--threads 4` | Number of PyTorch CPU threads, at least 1. |
| `--save-every 25` | Validate and save every 25 steps. Validation also runs at the start and end of training. |
| `--lr` | Learning rate strictly between 0 and 1. For dry vocals, the defaults are 0.000001 for `acoustic` and 0.003 for `embeddings`. |
| `--embed-steps` | Embedding warm-up steps, default 0. Both `scripts/train.py` and `scripts/session.py` accept `auto` to choose up to 10 steps based on the budget. Resumed runs keep the original value. See the [training guide](../Docs/TRAINING.en.md#5-train-on-your-own-recordings) for details. |
| `--embed-lr` | First-stage learning rate, default 0.003, strictly between 0 and 1. Omit when embedding warm-up is disabled, including when resuming. |
| `--prepared` | Start training from the output of `prepare` without a checkpoint. |
| `--resume` | Load the saved inputs, dataset and latest checkpoint from the original working directory. |
| `--preview data/other.svp` | Preview a different SVP. By default, the engine renders the normalized project for the first pair. |
| `--no-preview` | Skip the preview after NOFS export. |
| `--engine PATH` | Select another `opensv-cs` executable. You can also set `OPENSV_ENGINE`. |
| `--python PATH` | Select a Python interpreter with all training dependencies installed. |

### Multiple recordings

Save the pairs in a file such as `data/pairs.json`. Relative paths start from the manifest's directory. For multiple recordings, the split is by source, with roughly the last fifth of the sources reserved for validation. Keep copies of the same recording in the same split.

~~~json
{
  "pairs": [
    {"project": "first.svp", "audio": "first.wav", "offset": 0},
    {"project": "second.svp", "audio": "second.wav", "offset": 0.1}
  ]
}
~~~

~~~sh
python scripts/train.py run --voice data/base.nofs --pairs data/pairs.json --dictionary data/phones.json --output runs/multi --align
~~~

## Read the preparation and training logs

The command line prints one JSON event per line. On your first run, keep the terminal open until export finishes. These events appear in roughly the following order.

| Event | What to check |
| --- | --- |
| `source`, `segment` | Which pair is being processed and how many usable clips have been retained. |
| `aligned` | Number of clips aligned so far when DTW is enabled. |
| `prepared` | Read `warnings` and `errors`. Errors stop the job before training. |
| `ready` | PyTorch reports the device, training scope, trainable parameter count, and training and validation clip counts. |
| `step` | Total steps so far and the loss for this clip. Consecutive steps may use different clips. |
| `checkpoint` | Latest validation loss and best step so far. Step 0 of the initial run is the baseline. |
| `complete` | The current training stage has ended. `validation_loss` is the best value across all validations. Check `step`, `best_step`, `complete` and `interrupted`. |

Preparation checks the recording against the project timing and offset. `audio_coverage` measures the fraction of detected vocal activity near notes. `note_coverage` measures the fraction of the expected singing region with detectable vocals. If the first is low, check for extra sounds, an intro or a global timing mismatch. If the second is low, check for missing vocals or an incorrect start time. Preparation stops if less than 20% of the expected region contains detectable vocals. For multiple pairs, see the reports in subdirectories such as `source-001` for detailed metrics.

The engine estimates each phoneme's boundaries. Python resamples the dry vocals to the vocoder's sample rate and extracts the fundamental frequency and features in 5 ms frames. Clips may be skipped if they are shorter than 0.1 seconds, nearly silent, duplicate another waveform or have a pitch that is hard to detect. For a single pair, the split is chronological. Roughly the last 20% of usable clips go to validation, with overlapping clips at the boundary excluded. With multiple pairs, entire pairs are assigned together. Pay special attention to very short clips and the boundaries between clips when listening.

Each step updates parameters using one training clip. Validation averages the loss over all validation clips. Dry-vocal training reconstructs audio through a fixed differentiable vocoder and compares spectra at several time resolutions. Use validation loss to choose a checkpoint within a run. To compare the sound of different models, render the same project excluded from training with identical settings.

## Inspect results and resume training

| Command-line output | Contents |
| --- | --- |
| `inputs.json` | Source paths, offsets, language, dictionary, alignment options, training settings and model summary. |
| `dataset/preparation.json` | Clip details, alignment messages and counts for training and validation. |
| `dataset/dataset.json` | Training manifest referencing the audio and features in the dataset directory. |
| `dataset/base_model.dnni` and `dataset/pitch_model.dnni` | Original acoustic model and vocoder saved during preparation. |
| `dataset/segment-*.npz` and matching WAV files | Phonemes, durations, language, noise and pitch features, and the corresponding dry vocals. Multiple sources have separate subdirectories. |
| `run/latest.pt` | Latest checkpoint and optimizer state. |
| `run/report.json` | Actual step count, lowest validation loss so far, best step and completion flag. `gradient_tensors` counts distinct parameter tensors that have ever received a nonzero gradient. |
| `run/trained-base.dnni` | Acoustic model with the lowest validation loss. |
| `trained.nofs` | Voicebank exported by C# using the original base model as a template. |
| `preview.wav` | Preview audio. |

A `best_step` of 0 means validation never improved on the initial model. If `complete` is `false`, check the time limit and interruption status. To interrupt training, press Ctrl+C once and wait for the checkpoint to finish saving. To continue, use the same base model, working directory and training parameters, and raise the total step target.

When the command line handles an interruption during optimization, it saves the latest checkpoint and best acoustic model, skips voicebank export and preview for this run, and exits with status code 130. If `run` exists but `latest.pt` is missing, make sure the job has ended. Keep the directory intact and prepare again in a new working directory.

~~~sh
python scripts/train.py run --voice data/base.nofs --output runs/song --steps 200 --device cpu --resume
~~~

Resuming reuses the original clips and pronunciation settings. By default, `--scope`, `--threads`, `--lr`, `--embed-steps` and `--embed-lr` come from the first run. If you set them explicitly, they must match the original values. You can change the device, save interval, time limit for this run and preview options. Subsequent exports and previews have numbered filenames to preserve earlier files. The browser and command line keep separate working directory records. Resume through the same interface you used to start training.

For example, if you completed 100 steps and resume with a target of 200, training runs for 100 more steps. Increasing only the time limit while leaving the step target at the completed count yields no new optimization steps. If you change the recording, project, dictionary, language or segmentation method, prepare again in a new working directory. Resuming does not split the updated source files again.

## Troubleshooting

- If `opensv-cs` cannot be found, rerun setup from the repository root and check whether `OPENSV_ENGINE` points to an outdated path. Windows executables end in `.exe`.
- For `No matching distribution found`, check that the Python version, system architecture, PyTorch index and offline wheels are compatible. Run `dotnet --list-sdks` and look for a 10.x SDK. The runtime alone cannot build the engine.
- If the engine reports an unsupported model structure, check that OpenSV can read the base model and that it contains the required acoustic model, duration model and vocoder. Renaming a file extension cannot convert the format.
- If there are too few clips, check whether the dry vocals are too short, silent or lack detectable pitch. Add different recordings or insert matching rests in the project and recording.
- If a pronunciation is missing, first check the base model's language and phoneme inventory. Then check the language name, lyrics and syllable spelling in the JSON. You can enter phonemes directly on the affected notes.
- If memory runs out, shorten the recordings and split them into pairs, or try `--scope embeddings`. If CUDA is unavailable, try `--device cpu` to check for data problems first.
- If the working directory already exists, choose a new one. To continue the existing job when `run/latest.pt` is available, use `--resume`. Checkpoints, clips, models and path records may contain private data. Keep them on your machine.
- If `run.lock` conflicts, check whether another training job is using the directory. After an unexpected interruption, back up the entire working directory and verify that the training process has exited before dealing with a stale lock file. Never write to the same working directory from concurrent jobs.
- If export succeeds but preview fails, keep the NOFS file. Check the preview project for referenced groups, nonzero panning, overlapping notes or a missing dictionary. Use an SVP with merged note groups and centered panning. You can keep the export and checkpoint separately.

The Python training code comes from [OpenSV](https://github.com/MetaMikuAI/OpenSV/tree/96ac72f5da6a7777897f9e02df63fcb04cf0dfc0/training) under GPL-3.0-only. This directory retains the original training computations and adapts the C# engine entry point, UI messages and build dependencies.
