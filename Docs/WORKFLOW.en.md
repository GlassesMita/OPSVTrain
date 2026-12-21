# Create a NOFS voicebank you can preview in one session

[简体中文](WORKFLOW.md) | **English** | [日本語](WORKFLOW.ja.md) | [한국어](WORKFLOW.ko.md)

Replace the text in square brackets with your details, or attach the files directly in the conversation. Ask an agent that can run local commands to start from the [OPSVTrain repository](https://github.com/GlassesMita/OPSVTrain) and use one working directory for setup, labeling, training and sideloading.

- If you have all the materials and know the process, send [one request for the whole workflow](#one-request-for-the-whole-workflow). You can use goal mode if your environment supports `/goal`.
- If you want to check the labels and listen to a preview before deciding whether to continue, use [four rounds of conversation](#four-rounds-of-conversation).
- Either approach can include [parallel work with subagents](#parallel-work-with-subagents) if your environment supports them.

This workflow uses the C# engine and Python / PyTorch to fine-tune an existing model. Supply a complete, readable base model you have permission to use, solo dry vocals, and a score or lyrics. The repository includes no base models or dictionaries. For SV, you need your own indexed NOFS file compatible with the target editor, or a readable SVPK containing one. Read about the [test environment and what was verified](TEST_ENVIRONMENT.en.md) first.

## One request for the whole workflow

Copy the entire block and send it to the agent in one message. If your environment does not support `/goal`, remove the leading `/goal`. For images, specify local paths or ask the agent to find, download and import a particular character's profile image and full-body artwork.

~~~text
/goal Set up the environment, label the data, train, export, sideload and verify the voicebank.
Continue as soon as each step passes its checks. Ask me only if required materials are
missing or the target is unclear.

Clone or reuse the following repository and read AGENTS.md and Docs/WORKFLOW.en.md first.
https://github.com/GlassesMita/OPSVTrain

Base model [path to a readable, SV-compatible NOFS or SVPK file]
Training materials [dry vocals directory], [matching scores or syllable-by-syllable lyrics],
[dictionary or annotated phonemes], [language]
Training settings [device, training budget and preview score, or use the tutorial defaults]
Voicebank details [display name], [vendor], [numeric version]
Install location [SV user database directory, or auto-detect if there is only one candidate]
Images [paths to a profile image and transparent PNG character artwork, or search instructions]
License [original license text or explicit terms of use]

Create a working directory outside the repository and make sure the self-test passes.
Keep the original materials and check the labels, pitch and alignment.
If you see a possible octave mismatch, check the original audio. Do not transpose
automatically or use mismatched materials for the full training run.
Start training once both the training and validation sets are usable.
Export the NOFS and WAV files using the weights with the best validation result.
Verify that the weights changed. Listen to high and low notes, sustained notes and
syllable onsets. Sideload only after confirming that SV is closed and the destination
has no conflicts.
Import the profile image and original transparent PNG artwork directly, and prepare
LICENSE.txt according to my terms. If you source images, check permitted uses and
attribution requirements and include links to the sources.
Report the best step, output paths, install location, accompanying files and the result
of synthesizing a short score. Report the local engine preview and actual synthesis
in SV separately. List anything you could not verify.
~~~

## Parallel work with subagents

If your environment supports subagents, add the following block to any prompt. For a single request covering the entire workflow, the agent can prepare materials for later stages in advance. For separate requests, the agent should handle only the stages you have requested so far. Without subagents, one agent can follow the same sequence.

~~~text
If this environment supports subagents, divide the work within this request as needed.
1. Check the development environment, base model compatibility and candidate databases.
2. Check the dry vocals, matching scores or lyrics, dictionary and vocal range.
3. Check the image sources and license materials according to my instructions.
The lead agent should consolidate the results and carry out the requested steps
in dependency order. Do not let multiple agents modify the same working directory,
checkpoint or voicebank database at the same time.
~~~

## Four rounds of conversation

Copy the prompts you need into the same conversation. You can skip completed steps. Ask the agent to check progress with `status` first.

### Round 1. Clone the repository and set up the environment

~~~text
Clone the following repository and read AGENTS.md and Docs/WORKFLOW.en.md.
https://github.com/GlassesMita/OPSVTrain

Check Git, 64-bit Python 3.13, the .NET 10 SDK and the runtime.
Set up a local CPU environment and make sure the self-test passes.
Keep the working directory outside the repository, remember its location
and list anything still needed for labeling.
~~~

### Round 2. Label and review the data

~~~text
Use [base model] and [dry vocals directory] to make a Mandarin voicebank for SV.
Use [matching scores or syllable-by-syllable lyrics] and [dictionary or annotated phonemes].
Check the base model first, then label and align the data automatically.
Check the clips, lyrics, pitch, onsets and endings, paying special attention to high notes.
Report how many pairs are usable and how many clips are in the training and validation sets.
Keep the original files. Diagnose problems before taking action and do not discard
recordings without my permission.
~~~

### Round 3. Train and export

~~~text
Train on the data we just reviewed. Keep the weights with the best validation result
and export the NOFS and WAV files.
Verify that the weights changed. Use the same score to compare low, middle and high notes,
sustained notes and syllable onsets.
Tell me the best step, how the preview sounds and where the files are. Do not install yet.
~~~

### Round 4. Sideload and add the accompanying files

~~~text
Sideload this run's voicebank into my SV user database using [display name], [vendor]
and [numeric version].
Use the profile image and original transparent PNG character artwork I supplied.
Prepare LICENSE.txt using [original license text or my terms of use].
Import all three files yourself without using the training script.
Check the final directory and preview, and tell me which voicebank name I should see
after restarting SV.
~~~

To have the agent find images for you, replace the line about images in round 4 with the following block.

~~~text
Find, download and import two images for [character or theme]. Use a portrait for
Profile and transparent PNG character artwork for Background.
Prefer the original creator's page or an official asset page. Check permitted uses,
attribution requirements and sources, and send me the original links.
Use the original transparent character artwork for the background without adding
a solid color or making a collage.
~~~

If you only need one image, ask the agent to find just that one. Check the image sources and the voicebank license separately. See the [detailed steps for round 4](SIDELOAD.en.md).

## Steps for the agent

For the first clone, start in the parent directory where the repository should go. Then run the scripts from the repository root. The examples use `../local-lab/` alongside the repository, but the materials can be elsewhere. The default working directory is `../local-lab/session/`, and `session.json` there stores progress. When working on multiple voicebanks, give each project its own directory and pass the same `--work "../local-lab/project-name"` to every subcommand for that project. Run `status` first when resuming. The state file contains local paths. Keep it private.

### 1. Initialize the workspace

~~~sh
git clone https://github.com/GlassesMita/OPSVTrain.git
cd OPSVTrain
python scripts/session.py setup
python scripts/session.py status
~~~

If the repository is already cloned, run just the last two commands from its root. If multiple Python versions are installed on Windows, use `py -3.13`. On Linux, you can use `python3.13`. The first setup downloads dependencies, creates the environment in `training/.venv` and builds the C# engine. There is no need to activate the virtual environment. The self-test trains for two steps on synthetic data, then the engine loads the resulting model. Continue only when you see `PASS` and the command exits successfully.

- If the engine is built and the environment is ready, run `setup --reuse-env` to repeat the self-test while keeping existing progress.
- For offline installation, put the dependencies in the directory specified by `setup --wheelhouse ../local-lab/wheels`. For hardware acceleration, see the [training tools manual](../training/README.en.md).
- `setup` requires no real base model. Check early that the target editor supports local voicebanks and confirm the location of a usable user database.

### 2. Label, segment and review the data

~~~sh
python scripts/session.py label --voice ../local-lab/base.nofs --for-sv --data ../local-lab/vocals --language mandarin --dictionary ../local-lab/lexicon.json
~~~

The script searches `vocals` recursively for 1 to 100 WAV files. Each recording should share a base name with its score or lyrics, such as `a.wav` and `a.svp`, or `a.wav` and `a.txt`. For separate directories, add `--scores ../local-lab/scores` and mirror the subdirectory structure. Include several independent phrases covering the usual vocal range and the high notes if possible.

| Available materials | How to use them |
| --- | --- |
| Synchronized single-track SVP or VSQX | The script prefers a score when available. Check coverage of voiced regions and notes. You can omit the dictionary if every note has explicit phonemes. |
| UTF-8 TXT with syllable-by-syllable lyrics | The script estimates notes from voiced regions, pitch transitions and changes in energy. It reads Mandarin characters individually. Separate syllables with whitespace in other text. |
| UTF-8 TXT with timestamps | On each line, enter the start time in seconds, end time in seconds, lyric and optional phonemes, separated by actual tabs. The script estimates pitch from the dry vocals. |
| Existing list of pairs | Replace `--data` and `--scores` with `--pairs ../local-lab/pairs.json`. This works well for manually verified offsets. See the [pair format](TRAINING.en.md#multiple-pairs). |
| WAV files only | Obtain accurate lyrics split into syllables or a synchronized project first. Pitch detection cannot determine the lyrics. |

This timestamp example uses one syllable per line.

~~~text
0.20	0.65	啊
0.90	1.45	咿
~~~

- `--for-sv` checks the index and display fields first. For OpenSV or RynthV alone, the flag is optional and a complete DNNI directory is also a valid input. If you have a separate score for previewing high and low notes, add `--preview ../local-lab/listen.svp` at this stage.
- With `--data`, inspect `labels/labels.json`, `labels/pairs.json` and `labels/drafts/` in the working directory. If the syllable count, pitch stability or coverage fails a check, processing stops and the list of pairs no longer contains the previous run's usable results. If audio coverage is below 75% or note coverage is below 55%, check for timing offsets, rests and omitted notes first.
- Correct the draft SVP or supply an accurate score, then repeat the same `label` command. Manual edits are preserved for unchanged inputs. If a recording, the lyrics or the language changes, initialize a separate working directory in the same conversation with `setup --reuse-env --work "../local-lab/new-project"`. Keep using that `--work` value to avoid reusing old drafts. Check both the automatically detected notes and the DTW phoneme boundaries. Prefer a synchronized score for legato, pitch slides and syllables sung over several notes.
- Find the current `job` in the `status` output. Check its `dataset/preparation.json` and WAV clips. Verify that the training and validation sets both contain clips, then listen to a sample of syllable onsets, endings, high notes and low notes. For multiple pairs, clips are in the respective `source-*` subdirectories. Each new run of `label` creates a numbered job and leaves earlier outputs in place.
- **Check pitch even if pairing succeeds.** The `pitch_review` field in `status` lists possible octave mismatches. The signed offset `median_semitones` measures the dry vocal pitch relative to the score. A value near `-12` means the recording is an octave below the score. Listen to the original and check the key, timing offset and extracted pitch. If the score is wrong, correct a copy and repeat labeling. Keep the original. See [pitch diagnostics](TRAINING.en.md#pitch-diagnostics).

### 3. Train or resume training

~~~sh
python scripts/session.py train --device cpu --threads 4 --steps 100 --embed-steps auto --save-every 10 --strict-pitch
python scripts/session.py status
~~~

Use the command above for a full training run. With `--strict-pitch`, a suspected octave mismatch stops the process before training begins. By default, the script issues a warning so you can test the export process with data that has known pitch differences. If you suspect a detection error, review the recording and score before deciding whether to use them.

To test the process on the CPU, you can run this shorter five-step trial instead. Choose one of the two training commands.

~~~sh
python scripts/session.py train --device cpu --threads 4 --steps 5 --embed-steps auto --save-every 1
~~~

`--embed-steps auto` adjusts the embedding warmup to the total number of steps. A 5-step run uses 1 warmup step, a 100-step run uses 10, and a 1-step run skips warmup. Omitting the option also skips warmup by default. Resuming training keeps the original warmup length. See the [timings for each stage on the development machine](TEST_ENVIRONMENT.en.md#training-setup-and-timings).

Check `run/report.json`, `export.json`, `trained.nofs` and `preview.wav`. The preview uses the first normalized project by default. Use a separate short score to test high notes outside the training set. Listen for clear high notes and consistent vocal tone, and check for clipping or obvious dropouts.

~~~sh
python scripts/session.py train --resume --steps 200
~~~

When resuming, specify the cumulative target step count. Keep the same base model, labels and training settings. Subsequent exports use numbered names such as `trained-2.nofs` and `preview-2.wav`. The script finds the current files through this run's `export.json`. If the status is `unchanged`, the selected acoustic weights have not changed and deployment is blocked. Review the data and settings before resuming. If `complete=false`, the run reached its time limit. Check the actual step count and best result before deciding whether to resume.

### 4. Install and verify the voicebank

~~~sh
python scripts/session.py sideload --name "Example Voicebank" --vendor "Example Studio" --version 100
python scripts/session.py status
~~~

Save the project and close SV first. The script reads back the internal name, vendor and version, renders the same score again and compares the WAV files. It writes only `voice.100.nofs` to the database. On Windows, the script selects a user database automatically only if it finds exactly one known candidate. If the location is ambiguous, add `--database "confirmed path to the user database"` with the verified path. For local verification only, add `--stage-only`.

The agent then adds the accompanying files directly as described in the [sideloading guide](SIDELOAD.en.md). The `staged` status confirms only that the file is ready for installation. The `deployed` status confirms only that the NOFS file was written. Record separately whether all accompanying files are present, whether SV recognizes the voicebank and whether the file exported from a short score in SV contains audible vocals. If you cannot operate the target editor, explicitly mark the corresponding checks as unverified.
