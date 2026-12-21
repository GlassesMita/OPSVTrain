# RynthV C# edition

[简体中文](README.md) | **English** | [日本語](README.ja.md) | [한국어](README.ko.md)

The RynthV editor and command-line tools share OpenSV.Engine for .NET 10. The Windows desktop app uses WPF and the system audio APIs. Offline synthesis and preview work without Python, the original RynthV, or the Rust toolchain. Training uses a separate Python and PyTorch environment.

## Start and configure the editor

Run these PowerShell commands from the repository root. To build, install the .NET 10 SDK and the Windows Desktop targeting pack.

~~~powershell
dotnet build .\RynthV.CSharp\RynthV.slnx -c Release -warnaserror
.\RynthV.CSharp\Desktop\bin\Release\net10.0-windows\RynthV.exe
~~~

In **歌声合成** (Singing synthesis) on the right, select a readable SVPK, NOFS, or decoded DNNI directory under **声库** (Voicebank). Then choose **发音词典** (Pronunciation dictionary) and the default **语言** (Language). If you don't have a suitable dictionary, enter phonemes supported by the base model directly. Global settings are stored locally in `%LOCALAPPDATA%\RynthV.CSharp\synthesis.json`. The first launch can also use a local `voice.local.json`. Do not upload personal settings or voice files.

Use the folder button next to **声库** to select a DNNI directory. Under **语言**, choose a language supported by the base model. The options are **普通话** (Mandarin), **粤语** (Cantonese), **英语** (English), **日语** (Japanese), **西班牙语** (Spanish), and **韩语** (Korean).

- **Use different singers.** Set the voicebank, dictionary, and default language for each track, or clear the overrides to follow global settings. Before changing the default language, check whether notes and group instances already specify a language. Projects reference voicebanks, dictionaries, and WAV files by path. Keep those files available separately.
- **Enter pronunciations.** Explicit phonemes take precedence over project and external dictionaries. While editing, use `+` to assign the next syllable of a word to the next note and `-` to sustain the preceding vowel. Replace these markers with explicit lyrics or phonemes before training.
- **Edit a project.** Press Ctrl+O to open an SVP or Ctrl+I to import MIDI. Drag in a WAV for accompaniment. Draw notes with the pencil, drag an edge to change duration, or Alt-drag to copy. Double-click to edit lyrics, use Ctrl+L to enter lyrics in bulk, Ctrl+Z to undo, and Ctrl+Shift+S to save as a new file. You can switch between existing group instances and edit them. Edits to a shared group appear in all its references.
- **Draw parameter curves.** In **参数曲线** (Parameter curves), edit pitch deviation, vibrato envelope, loudness, voicing, tension, breathiness, and gender for the current group. Draw with the left mouse button, erase with the right, and press Esc to cancel. **自然** (Natural) includes pitch curves and vibrato. **平直** (Flat) starts from the pitches of the notes. Existing hand-drawn pitch and pitch deviation are supported.

## Real-time preview

| Control | Action |
| --- | --- |
| Space | Play or pause. Background synthesis prioritizes the playhead position. Playback can start as soon as the first segment is ready |
| Click the ruler or press Home | Seek or return to the beginning. Discard pending audio in the device buffers |
| L, Shift+L | Toggle looping or loop the range of the selected notes |
| M | Toggle the metronome. Accents follow project tempo and meter. Exports exclude the click |
| Esc | Stop playback or cancel an export in progress |
| Ctrl+E | Render a separate float32 WAV. Choose a new file to avoid overwriting an existing result |

An edit invalidates queued audio and restarts background synthesis from a new project snapshot. The cache can reuse a complete phrase when its acoustic inputs, retake state, effective pitch, and vocal parameters match. Mixing applies track gain, panning, and accompaniment. Completed phrases have a 128 MiB in-process cache budget, separate from the current song and model.

The acoustic model and vocoder produce audio in chunks. Each batch advances at most 96 vocoder frames, waits for right-hand convolution context, and retains filter overlap. The audio device uses four 10 ms stereo PCM16 buffers. If a buffer runs dry, the playhead pauses until data becomes available. Long phrases, complex projects, and slow devices can increase the wait. Device buffer length alone doesn't determine end-to-end latency. The metronome and keyboard audition affect only local preview.

## AI retakes

A retake changes the random seeds used for synthesis. It preserves the original notes and recordings and doesn't use the microphone.

1. Select notes and choose **所选音符** (Selected notes) under **AI 重录** (AI retakes). To change just one occurrence of a repeated passage, choose **当前组实例** (Current group instance). Other instances keep their own group settings.
2. Choose **音高** (Pitch), **音色** (Timbre), **时值** (Duration), or **音高 + 音色** (Pitch and timbre). Press Alt+T for all three. A new take keeps the seeds of unselected components. Duration changes move phoneme boundaries while preserving the overall phrase length.
3. Switch takes with the previous and next buttons, the list, or piano roll markers. For a multiple selection, the list shows only take numbers common to every target. Take 0 is the default. Mark favorites for comparison. Saving the project preserves the retake history and current selection.
4. Press Shift+Alt+T to **裁剪** (Prune) unused takes. Only the default and each target's current take remain. The editor warns you that unused favorites may also be removed. Save a copy of important projects first.

## Command line

These examples use your own files outside the repository. Set the actual voicebank and dictionary paths first. On Linux, build `RynthV.CSharp/Cli/RynthV.Cli.csproj` separately and run the CLI without the `.exe` suffix.

~~~powershell
$rv = '.\RynthV.CSharp\Cli\bin\Release\net10.0\rynthv-synth.exe'
$bank = '..\local-lab\base.nofs'
$dict = '..\local-lab\lexicon.json'
$song = '..\local-lab\scores\a.svp'
& $rv prepare-voice --voice $bank
& $rv plan-project --project $song
& $rv render-score --voice $bank --input .\RynthV.CSharp\Examples\tone.json --wav ..\local-lab\tone.wav
& $rv render-live --voice $bank --dictionary $dict --language mandarin --project $song --wav ..\local-lab\live.wav
& $rv render-project --voice $bank --dictionary $dict --project $song --language mandarin --wav ..\local-lab\mix.wav
& $rv retake --project $song --track 0 --group 0 --notes 0,1 --action both --svp ..\local-lab\take.svp
& $rv retake --project ..\local-lab\take.svp --track 0 --group 0 --notes 0,1 --action select --take 0 --svp ..\local-lab\original.svp
~~~

- `render-live` reads 48 kHz stereo audio from the real-time buffer and writes a WAV without requiring an audio device. Use `--seek` to set the start time in seconds. The report's `first_block_ms` measures time to the first readable buffer, which can include silence before the music starts. `render-project` renders offline using the project's channel layout and the vocoder sample rate. Center-panned mono vocals use equal-power distribution across stereo channels. Use voicebanks with the same sample rate within a project.
- `retake` uses zero-based indices. Group 0 is the main group. Omit `--notes` to act on the group instance. Supported actions are `pitch`, `timbre`, `duration`, `both`, `all`, `select`, `like`, `unlike`, and `prune`. CLI pruning also removes unused favorites and writes only to a new project file.
- `import-midi --input song.mid --svp song.svp` imports MIDI. Both `render-project` and `render-live` can also read MIDI directly. Add `--pcm16` for 16-bit audio. Commands print JSON to the terminal by default. Use `--output` to write a new report.
- `inspect-voice` shows the model tree. `prepare-voice` checks languages and loading. Look up a phoneme with `resolve-phone` and `--file 0 --tree 0 --language mandarin --phone a`. For `run-module`, supply a one-dimensional numeric array via `--input` and set `--file`, `--tree`, `--node`, and, if needed, `--channels`. Trees 0, 1, and 2 correspond to the acoustic model, duration model, and vocoder. Indices may differ from the original implementation.

## Current limitations

- Project format 196 is supported, with partial support for 105 and 153. The editor preserves unknown fields, though some have no effect on synthesis. MIDI support covers types 0 and 1 with PPQN timing. Put overlapping notes in a group on separate tracks. A note can last up to 30 seconds and a mix up to 10 minutes. WAV accompaniment supports mono, stereo, and linear resampling.
- The engine uses readable OpenSV models. Timbre retakes draw on SV1's noise context. Pitch retakes, duration variations, group retakes, and some expression parameters are adapted for OpenSV. Sample-for-sample agreement with the original is not guaranteed. The port omits the full proprietary second-generation model and licensing context, some phoneme properties and vocal modes, lip sync, register transitions, and creating or reordering group instances.
- Real-time preview targets 48 kHz. If the editor shows **缓冲中** (Buffering), wait for background synthesis or export offline. Offline WAV peaks may exceed full scale. Audio device output is limited. Leave headroom when layering tracks.

## Packaging

Run this command from the repository root on Windows to create a self-contained win-x64 build. The first publish requires .NET runtime packages. If you have a particular patch version cached, select it with `-RuntimeVersion`.

~~~powershell
& .\RynthV.CSharp\publish.ps1 -Zip
~~~

The output directory is `RynthV.CSharp\publish\win-x64`. The package includes `RynthV.exe`, `rynthv-synth.exe`, `opensv-cs.exe`, the shared runtime, C# sources, and license notices. Install the Python training environment separately from the source repository. RynthV-derived code retains the MIT notice. OpenSV-derived code uses GPL-3.0-only.
