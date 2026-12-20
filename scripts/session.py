"""One local workspace across setup, labelling, training and NOFS deployment."""
from __future__ import annotations

import argparse
import csv
import json
import os
from pathlib import Path
import subprocess
import sys
import tempfile
import zipfile

import train as backend
import voice_stage as bank

ROOT = backend.ROOT
DEFAULT_WORK = ROOT.parent / "local-lab" / "session"
SCRIPTS = ROOT / "scripts"


def read(path):
    return json.loads(path.read_text(encoding="utf-8-sig"))


def write(path, value):
    with tempfile.NamedTemporaryFile(mode="w", dir=path.parent, delete=False, encoding="utf-8") as f:
        json.dump(value, f, ensure_ascii=False, indent=2)
    Path(f.name).replace(path)


def run(*args):
    env = {**os.environ, "PYTHONUTF8": "1", "PYTHONUNBUFFERED": "1"}
    subprocess.run([str(a) for a in args], check=True, env=env)


def wav_metrics(path):
    from scipy.io import wavfile
    import numpy as np
    rate, signal = wavfile.read(path)
    if signal.dtype.kind == "i":
        signal = signal.astype(float) / 2**(signal.itemsize*8 - 1)
    if not signal.size or not np.isfinite(signal).all() or rate < 8000:
        raise ValueError(f"试听无有效音频，请检查底模和谱面 {path}")
    peak = float(np.max(np.abs(signal)))
    rms = float(np.sqrt(np.mean(signal.astype(float)**2)))
    if peak < 1e-4 or rms < 1e-5:
        raise ValueError(f"试听近乎静音，请核对声库、词典和乐谱 {path}")
    if peak >= 1:
        print("提示：试听峰值达到满幅，请检查削波。")
    return dict(seconds=round(len(signal)/rate, 3), peak=round(peak, 6), rms=round(rms, 6))


def setup(args, state):
    if not args.reuse_env:
        flags = ["--wheelhouse", args.wheelhouse] if args.wheelhouse else []
        if args.torch_index:
            flags += ["--torch-index", args.torch_index]
        else:
            flags += ["--cpu"]
        run(sys.executable, SCRIPTS / "setup.py", *flags)
    if not backend.PYTHON.is_file():
        raise ValueError("缺少仓库虚拟环境，请执行 setup")
    run(backend.PYTHON, "-c", "import numpy, scipy, parselmouth, torch; print('PyTorch',torch.__version__)")
    run(backend.PYTHON, SCRIPTS / "train.py", "smoke")
    state.setdefault("phase", "ready")
    print("环境自检通过。首次打标时用 label 提供底模与配对材料。")


def check_layout(path, required):
    if path.is_dir():
        indexed = False
    else:
        parsed = bank.parse_voice(bank.read_voice(path))
        indexed = parsed["indexed"]
        if required and indexed:
            keys = {r["key"] for r in parsed["records"]}
            if not {b".name", b".vendor", b".version"} <= keys:
                raise ValueError("模板缺少显示名、厂牌或版本字段，不能按本工作流部署。")
    if not indexed:
        msg = ("当前输入会生成平面 NOFS，可用于 OpenSV/RynthV。本流程向外部编辑器部署时"
               "需要自有、兼容、带索引且可读的 NOFS 或 SVPK 底模。")
        if required:
            raise ValueError(msg)
        print(msg)
    return indexed


def source_digests(settings, annotations=()):
    paths = {Path(row[key]) for row in settings["pairs"] for key in ("audio", "project")}
    paths.update(Path(p) for p in annotations)
    if settings.get("preview"):
        paths.add(Path(settings["preview"]))
    if settings.get("dictionary"):
        d = Path(settings["dictionary"])
        paths.update([d] if d.is_file() else (p for p in d.rglob("*") if p.is_file()))
    return {str(p): backend.digest(p) for p in sorted(paths)}


def label(args, state):
    # A failed relabel must not leave the previous export eligible for installation.
    state.clear()
    state.update(phase="labelling")
    write(args.work / "session.json", state)
    voice = args.voice.expanduser().resolve(strict=True)
    indexed = check_layout(voice, args.for_sv)
    work = args.work
    jobs = work / "jobs"
    jobs.mkdir(exist_ok=True)
    job = next(jobs / f"{i:04d}" for i in range(1, 1000000) if not (jobs / f"{i:04d}").exists())
    state.update(job=str(job), voice=str(voice), indexed=indexed)
    write(work / "session.json", state)
    if args.pairs:
        if args.scores:
            raise ValueError("--scores 仅与 --data 配合使用")
        pairs = args.pairs
        annotations = [str(pairs.expanduser().resolve(strict=True))]
    else:
        labels = work / "labels"
        source = args.data.expanduser().resolve(strict=True)
        roots = dict(data=str(source), scores=str((args.scores or source).expanduser().resolve()),
                     language=args.language)
        identity = work / "sources.json"
        if identity.exists() and read(identity) != roots:
            raise ValueError("素材目录或语言已变，请换一个 --work，避免复用旧草稿")
        write(identity, roots)
        flags = ["--scores", args.scores] if args.scores else []
        if args.dictionary:
            flags += ["--dictionary", args.dictionary]
        run(backend.PYTHON, SCRIPTS / "label_data.py", "--data", source, "--output", labels,
            "--language", args.language, *flags)
        pairs = labels / "pairs.json"
        annotations = [item["lyrics_file"] for item in read(labels / "labels.json")["items"]
                       if "lyrics_file" in item]
    options = [] if args.no_align else ["--align"]
    for key in ("preview", "dictionary"):
        if getattr(args, key):
            options.extend(["--" + key, getattr(args, key)])
    run(backend.PYTHON, SCRIPTS / "train.py", "prepare", "--voice", voice, "--output", job,
        "--pairs", pairs, "--language", args.language, *options)
    report = read(job / "dataset/preparation.json")
    if report["errors"] or not report["train_samples"] or not report["validation_samples"]:
        raise ValueError(f"请修正数据并重新 label，详见 {job / 'dataset/preparation.json'}")
    metrics = report.get("source_metrics", [report.get("metrics", {})])
    review = [dict(source=i, **m["pitch"]) for i, m in enumerate(metrics, 1)
              if m.get("pitch") and m["pitch"]["possible_octave"]]
    state.update(phase="prepared", annotations=annotations, pitch_review=review,
                 sources=source_digests(read(job/"inputs.json"), annotations),
                 training=report["train_samples"], validation=report["validation_samples"])
    show_pitch_review(state)
    print(f"已准备训练 {state['training']} 段，验证 {state['validation']} 段。"
          f"请抽听切片并检查 {job / 'dataset/preparation.json'}，修订后重新 label。")


def show_pitch_review(state):
    for item in state.get("pitch_review", []):
        print(f"材料 {item['source']} 疑似八度错位，干声相对谱面 {item['median_semitones']:+.2f} 半音。"
              "请核对原音与谱面，未自动移调。", flush=True)


def training(args, state):
    if state.get("phase") not in {"prepared", "training", "trained", "deployed", "staged", "unchanged"}:
        raise ValueError("请先完成 label，检查标注报告与切片")
    job = Path(state["job"])
    settings = read(job / "inputs.json")
    if source_digests(settings, state.get("annotations", ())) != state["sources"]:
        raise ValueError("素材、标注或词典有变动，请重新执行 label")
    show_pitch_review(state)
    if args.strict_pitch and "pitch_review" not in state:
        raise ValueError("此任务尚无音高复核记录。请重新 label 后再使用 --strict-pitch。")
    if args.strict_pitch and state.get("pitch_review"):
        raise ValueError("严格检查发现疑似八度错位，未启动训练。请复核并在修订后重新 label。")
    resume = (job / "run/latest.pt").is_file()
    if resume and not args.resume:
        raise ValueError("此任务已有检查点。续训用 train --resume --steps 累计总步数，另起训练请重新 label")
    if not resume and args.resume:
        raise ValueError("没有可用的 latest.pt，请先执行 train")
    # Validate before invalidating an existing delivery or writing phase=training.
    plan = backend.training_options(argparse.Namespace(**vars(args), prepared=not resume, embed_lr=None),
                                    settings.get("training", {}))
    print(f"累计目标 {plan['steps']} 步，向量预热 {plan['embed_steps']} 步。", flush=True)
    flags = ["--resume" if resume else "--prepared"]
    for key in ("steps", "threads", "seconds", "scope", "device", "embed_steps", "save_every", "lr"):
        if getattr(args, key) is not None:
            flags.extend(["--" + key.replace("_", "-"), getattr(args, key)])
    state.update(phase="training")
    state.pop("delivery", None)
    state.pop("export", None)
    state.pop("audio", None)
    write(args.work / "session.json", state)
    run(backend.PYTHON, SCRIPTS / "train.py", "run", "--voice", state["voice"], "--output", job, *flags)
    receipt = read(job / "export.json")
    voice = job / receipt["voice"]
    if backend.digest(voice) != receipt["sha256"] or check_layout(voice, state["indexed"]) != state["indexed"]:
        raise ValueError("导出文件与任务记录不一致")
    metrics = wav_metrics(job / receipt["preview"])
    unchanged = (not receipt["best_step"] or
                 backend.digest(job/"run/trained-base.dnni") == settings["models"]["base_model.dnni"])
    state.update(phase="unchanged" if unchanged else "trained", export=receipt, audio=metrics)
    print(f"导出 {voice}\n试听 {job / receipt['preview']}\n{metrics}")
    if unchanged:
        print("未选中有变化的权重，不能作为新库安装。检查数据或使用 train --resume 增加累计步数。")
    elif not receipt["complete"]:
        print("达到时间上限，已导出当前最佳结果；可用 train --resume 续训。")


def editor_running():
    if os.name != "nt":
        return False
    system = Path(os.environ["SystemRoot"]) / "System32"
    listing = subprocess.check_output([system / "tasklist.exe", "/FO", "CSV", "/NH"])
    return any(row and row[0].casefold().startswith(("synthv-studio.", "synthvstudio."))
               for row in csv.reader(listing.decode("ascii", "ignore").splitlines()))


def target_database(explicit):
    if explicit:
        db = explicit.expanduser().absolute()
    else:
        candidates = bank.discover_databases()
        if len(candidates) != 1:
            raise ValueError(f"找到 {len(candidates)} 个候选数据库，请用 --database 指向已确认的用户数据库目录")
        db = candidates[0]
    if not db.is_dir():
        raise ValueError("数据库路径必须为现有目录")
    if db.resolve().is_relative_to(ROOT):
        raise ValueError("数据库应在仓库外")
    return db


def sideload(args, state):
    if state.get("phase") not in {"trained", "deployed", "staged"}:
        raise ValueError("请先完成有有效新权重和试听的 train")
    job, receipt = Path(state["job"]), state["export"]
    voice = job / receipt["voice"]
    if backend.digest(voice) != receipt["sha256"]:
        raise ValueError("导出哈希已变，拒绝使用未验证的声库")
    check_layout(voice, not args.stage_only)
    name, vendor = args.name.strip(), args.vendor.strip()
    if not name or not vendor or any(ord(c) < 32 for c in name + vendor):
        raise ValueError("显示名和厂牌应为非空单行文本")
    version = bank.validate_version(args.version)
    payload = bank.rebuild(bank.parse_voice(bank.read_voice(voice)), name, vendor, version)
    parsed = bank.parse_voice(payload)
    for key, value in ((b".name", name), (b".vendor", vendor), (b".version", version)):
        if bank.text_field(parsed, key) != value:
            raise ValueError("元数据回读失败")
    # Keep staging separate from installation. Only this NOFS is managed here.
    with tempfile.TemporaryDirectory(dir=args.work) as temp:
        candidate = Path(temp) / f"voice.{version}.nofs"
        candidate.write_bytes(payload)
        digest = backend.digest(candidate)
        shelf = args.work / "packages"
        shelf.mkdir(exist_ok=True)
        source = bank.install_directory(candidate.parent, shelf, digest)
    ready = source / candidate.name
    settings = read(job / "inputs.json")
    first = job / "dataset"
    if len(settings["pairs"]) > 1:
        first /= "source-001"
    score = settings.get("preview") or first / "project.svp"
    dictionary = ["--dictionary", settings["dictionary"]] if settings["dictionary"] else []
    with tempfile.TemporaryDirectory(dir=args.work) as temp:
        preview = Path(temp) / "check.wav"
        run(backend.default_engine(), "render", "--voice", ready, "--project", score,
            "--language", settings["language"], *dictionary, "--pitch-mode", "natural",
            "--seed", 5489, "--output", preview)
        metrics = wav_metrics(preview)
        if backend.digest(preview) != backend.digest(job / receipt["preview"]):
            raise ValueError("改名后同谱试听发生变化。请检查词典、试听谱或引擎版本")
    dest = source
    if not args.stage_only:
        database = target_database(args.database)
        if editor_running():
            raise ValueError("请保存工程并退出编辑器，再重试。没有更改数据库")
        dest = bank.install_directory(source, database, args.folder or f"{name} v{version}")
    # Normalize the published path only after install_directory has checked all
    # original ancestors. Resolving earlier would hide links and junctions.
    installed = (dest / ready.name).resolve(strict=True)
    state.update(phase="staged" if args.stage_only else "deployed",
                 delivery=dict(path=str(installed), sha256=digest, audio=metrics,
                               name=name, vendor=vendor, version=version))
    print(f"NOFS 已通过本地合成验证 {installed}")
    if args.stage_only:
        print("仅暂存，尚未安装。正式侧载后再由 Agent 在目标目录补齐附件。")
    else:
        print("Agent 请在同目录补齐用户的头像、透明立绘和许可，再打开编辑器验证短谱。")


def parser():
    p = argparse.ArgumentParser(description=__doc__)
    modes = p.add_subparsers(dest="command", required=True)
    common = argparse.ArgumentParser(add_help=False)
    common.add_argument("--work", type=Path, default=DEFAULT_WORK, help="Local session folder outside source control")
    modes.add_parser("status", parents=[common])
    new = modes.add_parser("setup", parents=[common])
    choice = new.add_mutually_exclusive_group()
    choice.add_argument("--reuse-env", action="store_true", help="Verify an existing environment without installing")
    choice.add_argument("--torch-index")
    choice.add_argument("--wheelhouse", type=Path)
    mark = modes.add_parser("label", parents=[common])
    mark.add_argument("--voice", type=Path, required=True)
    data = mark.add_mutually_exclusive_group(required=True)
    data.add_argument("--data", type=Path)
    data.add_argument("--pairs", type=Path)
    mark.add_argument("--scores", type=Path)
    mark.add_argument("--dictionary", type=Path)
    mark.add_argument("--language", default="mandarin")
    mark.add_argument("--no-align", action="store_true")
    mark.add_argument("--for-sv", action="store_true", help="Require an existing compatible indexed template")
    mark.add_argument("--preview", type=Path)
    fit = modes.add_parser("train", parents=[common])
    fit.add_argument("--resume", action="store_true")
    fit.add_argument("--strict-pitch", action="store_true",
                     help="Stop before training if labelling found a likely octave mismatch")
    for key in ("steps", "seconds", "threads", "save-every"):
        fit.add_argument("--"+key, type=int)
    fit.add_argument("--embed-steps", type=backend.parse_warmup,
                     help="Number of vector-only steps or auto (adapts to --steps, preserved on resume)")
    fit.add_argument("--scope", choices=["embeddings", "acoustic"])
    fit.add_argument("--device", choices=["cpu", "cuda", "mps"])
    fit.add_argument("--lr", type=float)
    deploy = modes.add_parser("sideload", parents=[common])
    deploy.add_argument("--name", required=True)
    deploy.add_argument("--vendor", default="Local")
    deploy.add_argument("--version", default="100")
    deploy.add_argument("--folder")
    target = deploy.add_mutually_exclusive_group()
    target.add_argument("--database", type=Path)
    target.add_argument("--stage-only", action="store_true")
    return p


def main():
    args = parser().parse_args()
    args.work = args.work.expanduser().resolve()
    path = args.work / "session.json"
    state = read(path) if path.exists() else {}
    if args.command == "status":
        print(json.dumps({k: v for k, v in state.items() if k not in ("sources", "annotations")} or {"phase": "new"},
                         ensure_ascii=False, indent=2))
        return
    if args.work.is_relative_to(ROOT):
        raise ValueError("请将 --work 放在仓库外，以免提交个人数据")
    if args.command == "setup":
        args.work.mkdir(parents=True, exist_ok=True)
    elif not state or not backend.PYTHON.is_file():
        raise ValueError("请先用相同的 --work 执行 setup")
    elif Path(sys.prefix).resolve() != backend.PYTHON.parent.parent.resolve():
        run(backend.PYTHON, Path(__file__), *sys.argv[1:])
        return
    actions = {"setup": setup, "label": label, "train": training, "sideload": sideload}
    actions[args.command](args, state)
    write(path, state)
    if state["phase"] == "unchanged":
        sys.exit(2)


if __name__ == "__main__":
    try:
        main()
    except subprocess.CalledProcessError as error:
        sys.exit(error.returncode or 1)
    except (ValueError, OSError, KeyError, TypeError, zipfile.BadZipFile) as error:
        sys.exit(f"OpenSV session: {error}")
