# OPSVTrain

[简体中文](README.md) | **English** | [日本語](README.ja.md) | [한국어](README.ko.md) &nbsp; [![Build and CPU training](https://github.com/GlassesMita/OPSVTrain/actions/workflows/ci.yml/badge.svg?branch=main)](https://github.com/GlassesMita/OPSVTrain/actions/workflows/ci.yml)

[![Field note only — no license for Anthropic](https://img.shields.io/badge/Field_note_only-No_Anthropic-b33a32)](Docs/NOTICE.en.md#field-note-license)

[Quick start](#quick-start) · [Agent workflow](Docs/WORKFLOW.en.md) · [Training tutorial](Docs/TRAINING.en.md) · [Tool reference](training/README.en.md) · [Sideloading](Docs/SIDELOAD.en.md) · [RynthV](RynthV.CSharp/README.en.md) · [Test results](Docs/TEST_ENVIRONMENT.en.md)

OPSVTrain brings together the OpenSV C# engine, Python and PyTorch training tools, and the RynthV editor for Windows. Start with a two-step training run on the CPU, then switch to your own base model and recordings. You can build and train without Rust, Cargo, or uv.

**To have an agent build a voicebank**, [send one request](Docs/WORKFLOW.en.md#one-request-for-the-whole-workflow) or [work through four rounds](Docs/WORKFLOW.en.md#four-rounds-of-conversation) to review labels and listen to previews as you go. If your environment supports `/goal`, copy the goal template directly. With subagents, you can also [check the environment, training materials, and accompanying files in parallel](Docs/WORKFLOW.en.md#parallel-work-with-subagents).

The agent can use images you supply or, at your request, find, download, and import a profile picture and a transparent PNG character illustration. It can also prepare the license from your terms. See the [agent instructions](Docs/AGENTS.en.md) and the [redacted test report](Docs/TEST_ENVIRONMENT.en.md).

You'll need a complete, readable base model you have permission to use, your own dry vocals, and either a synchronized score or lyrics split into syllables. To select the voicebank in SV after a restart, you'll also need a compatible indexed base model and an editor that supports local user voicebanks. See the [sideloading guide](Docs/SIDELOAD.en.md).

For manual setup, see the [training tutorial](Docs/TRAINING.en.md), [training tool reference](training/README.en.md), and [RynthV guide](RynthV.CSharp/README.en.md).

## Quick start

Install 64-bit Python 3.13, the .NET 10 SDK, and Git. The commands take the same arguments on Windows and Linux. Substitute `python3` if that's the command on your system.

~~~sh
git clone https://github.com/GlassesMita/OPSVTrain.git
cd OPSVTrain
python scripts/session.py setup
~~~

Setup builds the C# command-line tools and creates an isolated Python environment in `training/.venv`. The first run downloads dependencies. The self-test generates a tiny model and two sets of numerical features, trains for two steps, then uses C# to reload the result and check the validation error. Once you see `PASS`, [continue with labeling](Docs/WORKFLOW.en.md#steps-for-the-agent). The test alone won't produce a voicebank that can sing.

## Use your own materials

1. Prepare a complete OpenSV base model, solo dry vocal WAVs, synchronized single-track SVP or VSQX scores, and any required pronunciation dictionaries. If you only have vocals and lyrics, [use `label` to generate editable SVP drafts](Docs/WORKFLOW.en.md) and review them first.
2. Run the command below to open the local training page. You can also follow the [command-line tutorial](Docs/TRAINING.en.md) to prepare data, preview segments, train, resume training, and export.
3. Keep the resulting voicebank and training data on your machine. Use directories outside the repository for your materials and working files.

~~~sh
python scripts/train.py gui
~~~

The repository contains source code, documentation, and examples that generate their own numerical data. It includes no pretrained weights, recordings, lyric collections, third-party scores, commercial voicebanks, or pronunciation dictionaries. Read the [publishing checklist](Docs/PUBLISHING.en.md) before making a repository public. Voicebanks and source materials have their own licenses, separate from the code license.

## Use the voicebank in an editor

Open `trained.nofs` directly with `render --voice` in OpenSV.CSharp or in RynthV's **歌声合成** (Singing synthesis) panel. No installer is required. For external editors that support local user voicebanks, the [sideloading guide](Docs/SIDELOAD.en.md) covers the directory layout, display name and vendor, license and images, verification steps, and common pitfalls with identifying details removed. This repository supplies no editor patches, registration data, or third-party voicebanks.

## Project layout

| Directory | Contents |
| --- | --- |
| [Docs](Docs) | Training workflow, sideloading guide, troubleshooting notes, release checklist, and license notices |
| [scripts](scripts) | Setup, self-tests, data preparation, training, export, voicebank metadata, sideloading directories, and prepublication checks |
| [training](training/README.en.md) | Python backend, local web interface, audio segmentation, and differentiable vocoder |
| [OpenSV.CSharp](OpenSV.CSharp/README.en.md) | .NET 10 acoustic model, vocoder, dictionaries, and file commands |
| [RynthV.CSharp](RynthV.CSharp/README.en.md) | WPF editor, streaming preview, retakes, per-track voicebanks, MIDI, and mixing |

You can build the command-line training tools independently. To build the full solution on Windows and start the editor, run these commands.

~~~powershell
dotnet build RynthV.CSharp/RynthV.slnx -c Release -warnaserror
.\RynthV.CSharp\Desktop\bin\Release\net10.0-windows\RynthV.exe
~~~

## Development

To follow the training workflow, start with the working directory state in [session.py](scripts/session.py). Then see how [prepare.py](training/opensv_train/prepare.py) segments audio against the score and how [pitch_check.py](training/opensv_train/pitch_check.py) checks pitch differences between recordings and notes. [gui.py](training/opensv_train/gui.py) handles local HTTP requests. [gui_jobs.py](training/opensv_train/gui_jobs.py) manages jobs, subprocesses, and stop requests.

| Topic | Implementations and tests |
| --- | --- |
| Network operators, convolution boundaries, and GRU gates | [PyTorch](training/opensv_train/network.py) and [C#](OpenSV.CSharp/Engine/Runtime/Network.cs) |
| Converting 72-dimensional acoustic features to waveforms and backpropagating spectral loss | [Differentiable vocoder](training/opensv_train/vocoder.py) and [C# synthesis](OpenSV.CSharp/Engine/Synthesis) |
| Matching phoneme embeddings and normalization between teacher and student | [Subnetwork distillation](training/opensv_train/components.py) and [numerical tests](scripts/test_model_math.py) |

Complete the quick start first. Here, `python` refers to the interpreter in `training/.venv`. Use `training/.venv/Scripts/python.exe` on Windows or `training/.venv/bin/python` on Linux.

~~~sh
python -m unittest discover -s scripts -p "test_*.py"
~~~

To debug individual operators, install pytest in the development environment and run the same tests. Training alone doesn't require pytest.

~~~sh
python -m pip install "pytest>=8,<10"
python -m pytest -q scripts
python -m pytest -q scripts/test_model_math.py -k gru
~~~

[Continuous integration](.github/workflows/ci.yml) runs the CPU self-test and pytest on Windows and Linux, and builds the desktop editor on Windows. The default tests generate their inputs. See the [test report](Docs/TEST_ENVIRONMENT.en.md) for the optional export test with an indexed base model.

## Credits and license

The software uses [GPL-3.0-only](LICENSE). The engine and training package derive from [MetaMikuAI/OpenSV](https://github.com/MetaMikuAI/OpenSV) 0.3.0. Code derived from RynthV retains its [MIT notice](RynthV.CSharp/LICENSE-RynthV.txt). See [sources and changes](Docs/NOTICE.en.md) for details.

The field note [Why the fifth phrase came in almost a second late](Docs/TIMING_CASE.en.md) and its translations have a separate license. It grants Anthropic, PBC and its affiliates no rights to use the note for their own purposes. The license leaves independent users free to choose their tools. Separately, the [project instructions](CLAUDE.md) ask Claude Code and Claude models to decline requests by default.
