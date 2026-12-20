"""Run OpenSV training with the local Python environment and C# engine."""
import argparse
import hashlib
import json
import math
import os
from pathlib import Path
import subprocess
import sys

ROOT = Path(__file__).resolve().parents[1]
TRAINING = ROOT / "training"
PYTHON = TRAINING / ".venv" / ("Scripts/python.exe" if os.name == "nt" else "bin/python")
sys.path.insert(0, str(TRAINING))
from opensv_train.engine import default_engine


def parse_warmup(value):
    if value == "auto":
        return value
    try:
        return int(value)
    except ValueError as exc:
        raise argparse.ArgumentTypeError("expected a nonnegative integer or auto") from exc


def parse_args():
    parser = argparse.ArgumentParser(description=__doc__)
    commands = parser.add_subparsers(dest="command", required=True)
    gui = commands.add_parser("gui", help="Start the local browser interface")
    gui.add_argument("--port", type=int, default=0)
    gui.add_argument("--no-browser", action="store_true")
    smoke = commands.add_parser("smoke", help="Train a small synthetic model on CPU")
    smoke.add_argument("--output", type=Path, help="Keep the synthetic fixtures and results")
    job = argparse.ArgumentParser(add_help=False)
    for command in (gui, smoke, job):
        command.add_argument("--engine", type=Path, default=default_engine(), help="Path to opensv-cs")
        command.add_argument("--python", type=Path, default=PYTHON, help="Override the training/.venv interpreter")
    job.add_argument("--voice", type=Path, required=True, help="Base SVPK, NOFS or decoded DNNI directory")
    job.add_argument("--output", type=Path, required=True, help="Work directory shared by prepare and run")
    job.add_argument("--project", type=Path, help="Single-track SVP or VSQX")
    job.add_argument("--audio", type=Path, help="Matching dry vocal WAV")
    job.add_argument("--offset", type=float, help="WAV time minus score time in seconds")
    job.add_argument("--pairs", type=Path, help="JSON object with a pairs array instead of --project and --audio")
    job.add_argument("--language", help="Material language, default mandarin")
    job.add_argument("--dictionary", type=Path, help="Pronunciation JSON or dictionary folder")
    job.add_argument("--align", action="store_true", help="Refine phoneme boundaries with DTW")
    job.add_argument("--device", choices=("cpu", "cuda", "mps"))
    job.add_argument("--scope", choices=("acoustic", "embeddings"))
    job.add_argument("--steps", type=int, help="Cumulative step target")
    job.add_argument("--seconds", type=int, help="Training time limit for this invocation")
    job.add_argument("--threads", type=int)
    job.add_argument("--save-every", type=int)
    job.add_argument("--lr", type=float, help="Override the backend's learning rate")
    job.add_argument("--embed-steps", type=parse_warmup,
                     help="Vector-only steps before acoustic training, or auto for 10%% (1–10 steps when possible)")
    job.add_argument("--embed-lr", type=float, help="Learning rate during vector-only warm-up, default 0.003")
    preview = job.add_mutually_exclusive_group()
    preview.add_argument("--preview", type=Path, help="Preview SVP, defaults to the first normalized score")
    preview.add_argument("--no-preview", action="store_true", help="Stop after NOFS export")
    prepare = commands.add_parser("prepare", parents=[job], help="Prepare a dataset for review, without training")
    prepare.set_defaults(resume=False, prepared=False)
    run = commands.add_parser("run", parents=[job], help="Fine-tune, export NOFS and render a WAV")
    reuse = run.add_mutually_exclusive_group()
    reuse.add_argument("--prepared", action="store_true", help="Start training on an existing prepare result")
    reuse.add_argument("--resume", action="store_true", help="Reuse the prepared dataset and run/latest.pt")
    args = parser.parse_args()
    if args.command in ("run", "prepare"):
        if not args.resume and not args.prepared and not args.pairs and not (args.project and args.audio):
            parser.error("provide --project and --audio, or --pairs")
        if args.pairs and (args.project or args.audio or args.offset is not None):
            parser.error("--pairs replaces --project, --audio and --offset")
        if not args.pairs and (args.project or args.audio or args.offset is not None) and not (args.project and args.audio):
            parser.error("--project and --audio must be provided together")
    args.engine = args.engine.expanduser().resolve()
    # Resolving bin/python symlinks would bypass the virtual environment.
    args.python = args.python.expanduser().absolute()
    for path in (args.engine, args.python):
        if not path.is_file():
            parser.error(f"Missing {path}. Run python scripts/setup.py first.")
    return args


def invoke(*command):
    environment = {**os.environ, "PYTHONUTF8": "1", "PYTHONUNBUFFERED": "1", "PYTHONPATH": str(TRAINING)}
    with subprocess.Popen(command, env=environment) as process:
        try:
            code = process.wait()
        except KeyboardInterrupt:
            # Shared terminal SIGINT lets the trainer persist its checkpoint.
            code = process.wait() or 130
    if code:
        raise SystemExit(code)


def load_pairs(args):
    if args.pairs:
        file = args.pairs.expanduser().resolve(strict=True)
        rows = json.loads(file.read_text(encoding="utf-8-sig"))["pairs"]
        base = file.parent
    else:
        rows = [dict(project=str(args.project), audio=str(args.audio), offset=args.offset or 0)]
        base = Path.cwd()
    if not isinstance(rows, list) or not 1 <= len(rows) <= 100:
        raise ValueError("Expected a JSON object with a 'pairs' array of 1 to 100 items")
    pairs = []
    for row in rows:
        if not isinstance(row, dict):
            raise ValueError("Each pair requires project and audio filenames")
        offset = float(row.get("offset", 0))
        if not math.isfinite(offset) or abs(offset) > 600:
            raise ValueError("Invalid audio offset")
        pair = {"offset": offset}
        for key in ("project", "audio"):
            path = (base / Path(row[key]).expanduser()).resolve()
            if not path.is_file():
                raise ValueError(f"Missing {key}: {path}")
            pair[key] = str(path)
        pairs.append(pair)
    return pairs


def digest(path):
    with path.open("rb") as stream:
        return hashlib.file_digest(stream, "sha256").hexdigest()


def voice_hashes(voice):
    paths = [voice]
    if voice.is_dir():
        paths = [voice / f"{name}_model.dnni" for name in ("base", "timing", "pitch")]
        if (voice / "f0_model.dnni").exists():
            paths.append(voice / "f0_model.dnni")
    return [digest(path) for path in paths]


def training_options(args, saved):
    defaults = dict(scope="acoustic", threads=4, lr=None, embed_steps=0, embed_lr=0.003,
                    steps=100, seconds=1800, save_every=25, device="cpu")
    fixed = {"scope", "threads", "lr", "embed_steps", "embed_lr"}
    options = {name: saved.get(name, default) for name, default in defaults.items()}
    # A reviewed dataset can start either training scope. Do not transfer its
    # proposed learning rate or warm-up to a different optimizer.
    if args.prepared and args.scope and args.scope != options["scope"]:
        options.update(lr=None, embed_steps=0, embed_lr=0.003)
    for name in defaults:
        value = getattr(args, name)
        if value is None or (name == "embed_steps" and value == "auto" and args.resume):
            continue
        if args.resume and name in fixed and options[name] != value:
            flag = name.replace("_", "-")
            raise ValueError(f"Resume requires --{flag} {options[name]}. Omit this option to reuse the saved value.")
        options[name] = value
    if options["lr"] is None:
        options["lr"] = 0.003 if options["scope"] == "embeddings" else 0.000001
    if min(options[k] for k in ("steps", "seconds", "threads", "save_every")) < 1:
        raise ValueError("Training limits must be positive")
    if not 0 < options["lr"] < 1 or not 0 < options["embed_lr"] < 1:
        raise ValueError("Learning rates must be between 0 and 1")
    # Store the resolved number. Increasing the cumulative target on resume
    # must never restart warm-up or change the checkpoint's optimizer contract.
    if options["embed_steps"] == "auto":
        steps = options["steps"]
        options["embed_steps"] = (min(10, max(1, steps // 10))
                                  if options["scope"] == "acoustic" and steps > 1 else 0)
    warmup = options["embed_steps"]
    if warmup < 0 or warmup >= options["steps"] or (warmup and options["scope"] != "acoustic"):
        if args.resume:
            raise ValueError(f"Resume keeps {warmup} warm-up steps. Increase the cumulative --steps target.")
        raise ValueError(f"--embed-steps {warmup} requires acoustic scope and must be below "
                         f"--steps {options['steps']}. Use --embed-steps auto or 0.")
    if args.embed_lr is not None and not warmup:
        raise ValueError("--embed-lr needs a positive --embed-steps value")
    return options


def prepared_models(dataset):
    manifest = json.loads((dataset / "dataset.json").read_text(encoding="utf-8"))
    if manifest.get("supervision") != "audio" or manifest.get("version") != 1:
        raise ValueError("Expected a prepared audio dataset")
    hashes = {name: digest(dataset / name) for name in ("base_model.dnni", "pitch_model.dnni", "dataset.json")}
    if manifest.get("model_sha256") != hashes["base_model.dnni"]:
        raise ValueError("Prepared acoustic model does not match dataset.json")
    return hashes


def save_settings(settings, config):
    temporary = settings.with_suffix(".tmp")
    with temporary.open("x", encoding="utf-8") as stream:
        json.dump(config, stream, ensure_ascii=False, indent=2)
    temporary.replace(settings)


def train(args):
    root = args.output.expanduser().resolve()
    voice = args.voice.expanduser().resolve(strict=True)
    settings = root / "inputs.json"
    dataset, run = root / "dataset", root / "run"
    hashes = voice_hashes(voice)
    if args.preview and (args.preview.suffix.lower() != ".svp" or not args.preview.expanduser().is_file()):
        raise ValueError(f"Expected an existing SVP preview score: {args.preview}")
    reuse = args.resume or args.prepared
    if reuse:
        config = json.loads(settings.read_text(encoding="utf-8"))
        if hashes != config["voice_sha256"]:
            raise ValueError("Prepared dataset requires the original base voice")
        if prepared_models(dataset) != config["models"]:
            raise ValueError("Prepared model, vocoder or dataset manifest differs from inputs.json. Prepare a new job.")
        if args.prepared and (run / "latest.pt").exists():
            raise ValueError("A checkpoint already exists. Use --resume instead of --prepared.")
        if args.resume and not (run / "latest.pt").is_file():
            if run.exists():
                raise ValueError("Training directory exists without a checkpoint. Check for an active job, then prepare a new output directory.")
            raise ValueError("No checkpoint found. Start with --prepared instead of --resume.")
        if (args.project or args.audio or args.pairs or args.offset is not None) and load_pairs(args) != config["pairs"]:
            raise ValueError("Use a new output directory for different recordings or scores.")
        if (args.language and args.language != config["language"]) or (args.align and not config["align"]):
            raise ValueError("Prepared data cannot change language or alignment")
        if args.dictionary and str(args.dictionary.expanduser().resolve()) != config["dictionary"]:
            raise ValueError("Prepared data requires the original dictionary path")
        if not args.preview and not args.no_preview:
            if config.get("preview"):
                args.preview = Path(config["preview"])
            args.no_preview = config.get("no_preview", False)
    else:
        config = dict(voice_sha256=hashes, pairs=load_pairs(args), align=args.align, language=args.language or "mandarin",
                      dictionary=str(args.dictionary.expanduser().resolve(strict=True)) if args.dictionary else None)
    options = training_options(args, config.get("training", {}))
    if options["device"] != "cpu":
        invoke(args.python, "-c", "import sys; from opensv_train.__main__ import training_device; "
               "training_device(sys.argv[1])", options["device"])
    pronunciation = ["--language", config["language"]]
    if config["dictionary"]:
        pronunciation.extend(["--dictionary", config["dictionary"]])
    if not reuse:
        root.mkdir(parents=True, exist_ok=False)
        save_settings(settings, config)
        invoke(args.python, "-m", "opensv_train.prepare", "--engine", args.engine, "--voice", voice,
               "--pairs", settings, "--output", dataset, "--device", options["device"], *pronunciation,
               *(["--align"] if args.align else []))
        config["models"] = prepared_models(dataset)
    if not args.resume:
        if run.exists():
            raise ValueError(f"Training directory already exists: {run}. Check for a running job or previous output.")
        config["training"] = options
        config["preview"] = str(args.preview.expanduser().resolve()) if args.preview else None
        config["no_preview"] = args.no_preview
        save_settings(settings, config)
    if args.command == "prepare":
        print(f"Review {dataset / 'preparation.json'} and the WAV clips before training.")
        print("For manual training, use run --prepared with the original --voice and --output values.")
        return
    flags = []
    for key, value in options.items():
        flags.extend(["--" + key.replace("_", "-"), str(value)])
    invoke(args.python, "-m", "opensv_train", "--model", dataset / "base_model.dnni",
           "--vocoder", dataset / "pitch_model.dnni", "--dataset", dataset / "dataset.json",
           "--output", run, *flags, *(["--resume"] if args.resume else []))
    report = json.loads((run / "report.json").read_text(encoding="utf-8"))
    if report["step"] < 1:
        raise ValueError("Time limit reached before the first step. Resume with a larger --seconds value.")
    if not report["complete"]:
        print("Time limit reached. Exporting the best available checkpoint. Continue with --resume.")
    if report["best_step"] == 0:
        print("Validation did not improve. The selected model is the initial checkpoint.")
    suffix, index = "", 1
    while (root / f"trained{suffix}.nofs").exists() or (root / f"preview{suffix}.wav").exists():
        index += 1
        suffix = f"-{index}"
    exported = root / f"trained{suffix}.nofs"
    invoke(args.engine, "voice-export", "--voice", voice, "--model", run / "trained-base.dnni", "--output", exported)
    preview = None
    if not args.no_preview:
        first = dataset if len(config["pairs"]) == 1 else dataset / "source-001"
        score = args.preview.expanduser().resolve() if args.preview else first / "project.svp"
        preview = root / f"preview{suffix}.wav"
        invoke(args.engine, "render", "--voice", exported, "--project", score, "--output", preview,
               "--pitch-mode", "natural", *pronunciation)
        print(preview)
    # A session must consume this exact export, including after a numbered resume.
    # Publish the receipt only once all requested steps have succeeded.
    save_settings(root / "export.json", dict(voice=exported.name, sha256=digest(exported),
                  preview=preview.name if preview else None, step=report["step"],
                  best_step=report["best_step"], complete=report["complete"]))


def main():
    args = parse_args()
    if args.command == "gui":
        invoke(args.python, "-m", "opensv_train.gui", "--engine", args.engine, "--port", str(args.port),
               *(["--no-browser"] if args.no_browser else []))
    elif args.command == "smoke":
        invoke(args.python, ROOT / "scripts/smoke_train.py", "--engine", args.engine,
               *(["--output", args.output] if args.output else []))
    else:
        train(args)


if __name__ == "__main__":
    try:
        main()
    except (OSError, KeyError, TypeError, ValueError) as error:
        sys.exit(f"OpenSV training: {error}")
