"""Pair dry WAVs with scores or draft an editable SVP from aligned syllables."""
import argparse
import hashlib
import json
import os
from pathlib import Path
import re
import subprocess
import sys
import tempfile
from uuid import uuid4
from xml.etree.ElementTree import ParseError

TRAINING = Path(__file__).resolve().parents[1] / "training"
PYTHON = TRAINING / ".venv" / ("Scripts/python.exe" if os.name == "nt" else "bin/python")
FORMAT = "opensv-label-data-v1"
sys.path.insert(0, str(TRAINING))
from opensv_train.score import QUARTER, load_score
from opensv_train.segments import note_regions


def syllables(text, language, duration):
    """Accept one lyric per measured note, or explicit tab-separated onset/end rows."""
    lines = [line.strip() for line in text.splitlines() if line.strip()]
    if not lines:
        raise ValueError("歌词为空，请提供逐音节文本或同步的单轨工程")
    if any("\t" in line for line in lines):
        words, bounds = [], []
        for i, line in enumerate(lines, 1):
            cells = [s.strip() for s in line.split("\t")]
            if len(cells) not in (3, 4) or not cells[2]:
                raise ValueError(f"第 {i} 行需要用 TAB 分隔起始秒、结束秒、歌词和可选的音素")
            start, end = map(float, cells[:2])
            if not (0 <= start < end <= duration) or (bounds and start < bounds[-1][1]):
                raise ValueError(f"第 {i} 行的时间越界或重叠")
            bounds.append((start, end))
            words.append((cells[2], cells[3] if len(cells) == 4 else ""))
        return words, bounds
    words = []
    for token in re.split(r"[\s，。！？、；：,.!?;:]+", " ".join(lines)):
        if not token:
            continue
        if language in ("mandarin", "cantonese") and re.fullmatch(r"[\u3400-\u9fff]+", token):
            words.extend((c, "") for c in token)
        else:
            words.append((token, ""))
    if not words or any(w in ("-", "+") for w, _ in words):
        raise ValueError("每个音节都需要实际歌词，请勿单独使用延音符号")
    return words, None


def detected_bounds(times, midi, rms, duration):
    """Use voiced islands, energy dips and sustained pitch steps, never a uniform grid."""
    import numpy as np
    from scipy.signal import find_peaks

    frames = np.flatnonzero(np.isfinite(midi))
    if not len(frames):
        return []
    result = []
    for island in np.split(frames, np.flatnonzero(np.diff(frames) > 5) + 1):
        if len(island) < 6:
            continue
        start, stop = island[0], island[-1]
        grid = np.arange(start, stop + 1)
        pitch = np.interp(grid, island, midi[island])
        db = 20 * np.log10(np.maximum(rms[grid], 1e-8))
        cuts = []
        if len(grid) >= 19:
            # At 10 ms per frame, compare stable 70 ms neighbourhoods around a transition.
            window = np.lib.stride_tricks.sliding_window_view
            pitch_windows = window(pitch, 17)
            left, right = pitch_windows[:, :7], pitch_windows[:, -7:]
            jump = abs(np.median(left, axis=1) - np.median(right, axis=1))
            jump[(left.std(axis=1) > .4) | (right.std(axis=1) > .4)] = 0
            levels = window(db, 17)
            dip = np.minimum(levels[:, :7].mean(1), levels[:, -7:].mean(1)) - levels[:, 8]
            strength = np.maximum(jump / 1.25, dip / 10)
            peaks, _ = find_peaks(strength, height=1, distance=10)
            cuts = [float(times[start + 8 + k]) for k in peaks]
        # Include a short unvoiced attack, without consuming the preceding note or its rest.
        floor = max(.0001, float(rms[island].max()) * .04)
        first = start
        while first > max(0, start - 9) and rms[first - 1] >= floor:
            first -= 1
        limit = result[-1][1] + .005 if result else 0.
        ends = [max(limit, float(times[first]) - .025), *cuts, min(duration, float(times[stop]) + .025)]
        result.extend(zip(ends, ends[1:]))
    return result


def draft(text, language, audio, rate, item):
    import numpy as np
    import parselmouth

    duration = len(audio) / rate
    words, bounds = syllables(text, language, duration)
    track = parselmouth.Sound(audio, rate).to_pitch_ac(
        time_step=.01, pitch_floor=50, pitch_ceiling=1600, silence_threshold=.02)
    times, hz = track.xs(), track.selected_array["frequency"]
    centers = np.rint(times * rate).astype(int)
    width = round(.01 * rate)
    power = np.cumsum(np.r_[0., np.square(audio)], dtype=np.float64)
    rms = np.sqrt((power[centers + width] - power[centers - width]) / (2 * width))
    midi = 69 + 12 * np.log2(np.maximum(hz, 1.) / 440.)
    midi[(hz == 0) | (rms < max(.0001, np.percentile(rms, 95) * .035))] = np.nan
    if bounds is None:
        bounds = detected_bounds(times, midi, rms, duration)
    item["intervals"] = [[round(a, 4), round(b, 4)] for a, b in bounds]
    if len(words) != len(bounds):
        raise ValueError(f"歌词 {len(words)} 个音节，检测到 {len(bounds)} 个音段。"
                         "请按实际演唱提供 TAB 分隔的起始秒、结束秒、歌词，或提供同名 SVP")
    notes = []
    for i, ((lyric, phones), (start, end)) in enumerate(zip(words, bounds), 1):
        frames = midi[(times >= start) & (times < end)]
        voiced = frames[np.isfinite(frames)]
        if len(voiced) < max(5, .35 * len(frames)):
            raise ValueError(f"第 {i} 个音节有声帧不足，请核对字头与音长")
        pitch = round(float(np.median(voiced)))
        if np.percentile(abs(voiced - pitch), 75) > 1.5:
            raise ValueError(f"第 {i} 个音节音高不稳定，连音或滑音请改用已标注的工程")
        if end - start > 30 or end > 599.9:
            raise ValueError("单音不能超过 30 秒，工程最后一个音符不能超过 599.9 秒")
        onset = round(start * 2 * QUARTER)
        notes.append(dict(lyrics=lyric, phonemes=phones, pitch=pitch, onset=onset,
                          duration=round(end * 2 * QUARTER) - onset))
    uid = str(uuid4())
    return dict(version=153, library=[], time=dict(tempo=[dict(position=0, bpm=120)],
                meter=[dict(index=0, numerator=4, denominator=4)]), tracks=[dict(
                    name="Vocal", mainGroup=dict(name="main", uuid=uid, notes=notes, parameters={}),
                    mainRef=dict(groupID=uid, blickOffset=0, pitchOffset=0, isInstrumental=False),
                    groups=[], mixer=dict(gainDecibel=0., mute=False, solo=False, pan=0.))])


def fingerprint(path):
    with path.open("rb") as stream:
        return hashlib.file_digest(stream, "sha256").hexdigest()


def label_one(wav, relative, args, item, previous):
    from opensv_train.prepare import alignment, read_audio

    base = args.scores / relative
    matches = [f for f in base.parent.glob("*") if f.is_file() and f.stem.casefold() == base.stem.casefold()]
    scores = [f for f in matches if f.suffix.lower() in (".svp", ".vsqx")]
    texts = [f for f in matches if f.suffix.lower() == ".txt"]
    if len(scores) > 1 or (not scores and len(texts) > 1):
        raise ValueError("同名标注有多份，请只保留一份 SVP、VSQX 或 TXT")
    project = scores[0] if scores else args.output / "drafts" / relative.with_suffix(".svp")
    if not scores and not project.exists() and not texts:
        raise ValueError(f"缺少同名 SVP、VSQX 或逐音节 TXT，预期目录为 {base.parent}")
    rate, audio, warnings = read_audio(wav)
    if len(audio) < .1 * rate:
        raise ValueError("录音不足 0.1 秒")
    item.update(seconds=len(audio) / rate, project=str(project), warnings=warnings, kind="score")
    if not scores:
        if not project.resolve().is_relative_to(args.output):
            raise ValueError("草稿路径超出了输出目录")
        item["kind"] = "draft"
        if texts:
            item["lyrics_file"] = str(texts[0])
        current = dict(audio=fingerprint(wav), text=fingerprint(texts[0]) if texts else None,
                       language=args.language)
        if project.exists():
            # Keep the original fingerprints even if a retry fails. A changed recording must
            # never silently pick up old timestamps just because the name stayed the same.
            item["inputs"] = previous.get("inputs")
            if item["inputs"] != current:
                raise ValueError("草稿生成后干声、歌词或语言有变化，请备份并移走旧草稿再重试，或提供同名正式谱")
        else:
            doc = draft(texts[0].read_text(encoding="utf-8-sig"), args.language, audio, rate, item)
            project.parent.mkdir(parents=True, exist_ok=True)
            with project.open("x", encoding="utf-8") as stream:
                json.dump(doc, stream, ensure_ascii=False, indent=2)
            item["inputs"] = current
        warnings.append("草稿须试听检查音节、音高和休止，重跑会保留手动修改")
    doc, intervals = load_score(project)
    if any(end - start > 30 for start, end, _ in intervals):
        raise ValueError("单音最长 30 秒")
    item.update(notes=len(intervals), regions=len(note_regions(intervals)))
    checks, errors, metrics = alignment(audio, rate, intervals, 0.)
    item.update(metrics)
    warnings.extend(checks)
    if errors or metrics["audio_coverage"] < .75 or metrics["note_coverage"] < .55:
        raise ValueError(" ".join(errors + checks) + " 请校准起点或提供已校正偏移的配对清单")
    if not args.dictionary and any(not n.get("phonemes", "").strip()
                                   for n in doc["tracks"][0]["mainGroup"]["notes"]):
        raise ValueError("缺少 --dictionary，请提供发音词典或为每个音符填写音素")
    return dict(project=str(project), audio=str(wav), offset=0.)


def save(path, payload):
    with tempfile.NamedTemporaryFile("w", dir=path.parent, encoding="utf-8", delete=False) as f:
        json.dump(dict(generated_by=FORMAT, **payload), f, ensure_ascii=False, indent=2)
    Path(f.name).replace(path)


def run(args):
    data, out = args.data, args.output
    if not data.is_dir() or not args.scores.is_dir():
        raise ValueError("干声和标注根目录必须已存在")
    if any(out.is_relative_to(p) for p in (data, args.scores)):
        raise ValueError("输出目录须放在素材目录之外")
    out.mkdir(parents=True, exist_ok=True)
    labels, pairs = out / "labels.json", out / "pairs.json"
    previous = {}
    for path in (labels, pairs):
        if path.exists():
            prior = json.loads(path.read_text(encoding="utf-8-sig"))
            if not isinstance(prior, dict) or prior.get("generated_by") != FORMAT:
                raise ValueError(f"不会覆盖已有文件 {path}，请换一个输出目录")
            if path == labels:
                previous = {item["audio"]: item for item in prior["items"]}
    # Publish an empty manifest before the scan so interrupted retries cannot reuse stale rows.
    save(pairs, dict(pairs=[]))
    waves = sorted(f for f in data.rglob("*") if f.suffix.lower() == ".wav" and f.is_file())
    items, rows, errors = [], [], []
    if not 1 <= len(waves) <= 100:
        errors.append(f"训练清单需要 1 至 100 组录音，当前发现 {len(waves)} 组")
    elif args.dictionary and not args.dictionary.exists():
        errors.append(f"找不到发音词典 {args.dictionary}")
    else:
        for wav in waves:
            item = dict(audio=str(wav))
            items.append(item)
            try:
                row = label_one(wav, wav.relative_to(data), args, item, previous.get(str(wav), {}))
                rows.append(row)
            except (OSError, ValueError, RuntimeError, TypeError, KeyError, IndexError, AttributeError,
                    OverflowError, ParseError, EOFError) as error:
                item["error"] = str(error)
                if "inputs" in previous.get(str(wav), {}):
                    item.setdefault("inputs", previous[str(wav)]["inputs"])
                errors.append(f"{wav.relative_to(data)} — {error}")
    if len(waves) == len(rows) == 1 and items[0]["regions"] < 2:
        items[0]["warnings"].append("单组短录音至少需要两个独立片段，请检查休止或再补一组素材")
    report = dict(ready=not errors, language=args.language, items=items, errors=errors,
                  total=len(waves), matched=len(rows), drafts=sum(i.get("kind") == "draft" for i in items))
    save(labels, report)
    if not errors:
        save(pairs, dict(pairs=rows))
    return report


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--data", type=Path, required=True, help="Dry WAV folder, searched recursively")
    parser.add_argument("--scores", type=Path, help="Mirrored SVP/VSQX/TXT folder, defaults to --data")
    parser.add_argument("--output", type=Path, required=True, help="Dedicated directory outside the inputs")
    parser.add_argument("--language", default="mandarin")
    parser.add_argument("--dictionary", type=Path, help="Dictionary JSON or folder for lyrics without phonemes")
    parser.add_argument("--python", type=Path, default=PYTHON, help="Training environment interpreter")
    args = parser.parse_args()
    python = args.python.expanduser().absolute()
    if not python.is_file():
        parser.error("请先运行 python scripts/setup.py --cpu 或指定 --python")
    if Path(sys.executable) != python and os.environ.get("OPSV_LABEL_PYTHON") != str(python):
        return subprocess.call([python, "-B", __file__, *sys.argv[1:]],
                               env={**os.environ, "PYTHONUTF8": "1", "OPSV_LABEL_PYTHON": str(python)})
    args.scores = args.scores or args.data
    for key in ("data", "scores", "output", "dictionary"):
        if path := getattr(args, key):
            setattr(args, key, path.expanduser().resolve())
    try:
        result = run(args)
    except (ValueError, OSError) as error:
        parser.error(str(error))
    print(f"{result['matched']}/{result['total']} 组完成配对，{result['drafts']} 份草稿。详见 {args.output / 'labels.json'}")
    for item in result["items"]:
        for warning in item.get("warnings", []):
            print(f"{Path(item['audio']).name} — {warning}", file=sys.stderr)
    for error in result["errors"]:
        print(error, file=sys.stderr)
    if not result["ready"]:
        return 1
    print(args.output / "pairs.json")
    return 0


if __name__ == "__main__":
    sys.exit(main())
