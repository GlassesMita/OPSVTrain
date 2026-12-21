# OpenSV C# engine

[简体中文](README.md) | **English** | [日本語](README.ja.md) | [한국어](README.ko.md)

The command-line tool and [RynthV](../RynthV.CSharp/README.en.md) share OpenSV.Engine for .NET 10. Training uses the [Python and PyTorch backend](../training/README.en.md). Start with the [training tutorial](../Docs/TRAINING.en.md) to install the tools and verify your setup.

## Commands

~~~sh
dotnet build OpenSV.CSharp/OpenSV.CSharp.csproj -c Release
dotnet OpenSV.CSharp/bin/Release/net10.0/opensv-cs.dll --help
~~~

| Subcommand | Purpose |
| --- | --- |
| `inspect`, `dnni-run` | Inspect a model or run an individual network |
| `acoustic-features`, `vocoder` | Generate acoustic features or synthesize audio from 72-channel input |
| `dataset check` | Check the basic formats of an SVP or VSQX score and a WAV recording |
| `dataset condition`, `dataset capture` | Generate model and conditioning data for the backend to prepare training inputs |
| `train`, `train-components` | Start the Python backend with the interpreter selected by `--python` |
| `voice-export`, `render` | Write a new NOFS or mono floating-point WAV. The destination file must not already exist |

The engine handles only models it can read directly. The training and mono rendering commands work best with monophonic projects where referenced groups have been merged and panning is centered. Use RynthV for per-track voicebanks, mixing, parameter curves, and real-time preview.

With a readable NOFS or SVPK template, `voice-export` replaces the weights in the original acoustic model records, preserves record order and any existing index, and adjusts offsets for changes in length. With a DNNI directory, it creates a flat NOFS. See the [sideloading guide](../Docs/SIDELOAD.en.md) to install a voicebank in a user database.

## Code layout

`Program.cs` and `Options.cs` in this directory provide the command-line interface. `Engine/OpenSV.Engine.csproj` builds the assembly shared by the CLI and RynthV.

| Directory | Where to start |
| --- | --- |
| [Engine/IO](Engine/IO) | `Voice.cs` reads and writes voicebanks. `Samples.cs` generates training inputs. `Wave.cs` and `TensorFile.cs` handle file I/O |
| [Engine/Linguistics](Engine/Linguistics) | `Score.cs` reads scores. `Pronunciation.cs`, `Phones.cs`, and `Timing.cs` handle pronunciation and duration |
| [Engine/Runtime](Engine/Runtime) | [Network.cs](Engine/Runtime/Network.cs) runs the network. `FrameStream.cs` tracks state across chunks. Bidirectional recurrent layers need the full context |
| [Engine/Synthesis](Engine/Synthesis) | `Acoustic.cs` generates acoustic features and `Vocoder.cs` produces the waveform. The matching `*Stream.cs` files retain history across chunks and handle segment boundaries on the last chunk |

When changing inference operators, compare the [PyTorch network](../training/opensv_train/network.py) and [vocoder](../training/opensv_train/vocoder.py). If you add an engine subdirectory, also check the source file list in the [Windows packaging script](../RynthV.CSharp/publish.ps1).

This directory retains the [GPL-3.0-only license](LICENSE). The repository includes no third-party models or training data.
