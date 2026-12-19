"""Exercise C# inference, two PyTorch CPU steps and DNNI export with synthetic data only."""

import argparse
import hashlib
import json
import math
import os
from pathlib import Path
import struct
import subprocess
import sys
import tempfile

import numpy as np


ROOT = Path(__file__).resolve().parents[1]
RELEASE = ROOT / "OpenSV.CSharp/bin/Release/net10.0"
ENGINE = RELEASE / ("opensv-cs.exe" if os.name == "nt" else "opensv-cs")
SYMBOLS = ("sil", "m", "a")


def node(kind, *children, payload=b""):
    """DNNI v1 stores an eight-byte ASCII tag and a preorder list of children."""
    header = struct.pack("<I8sII", 0x7FCA40FF, kind.encode("ascii"), len(children), len(payload))
    return header + payload + b"".join(children)


def tensor(values):
    data = np.asarray(values, dtype="<f4")
    shape = struct.pack("<" + "I" * data.ndim, *data.shape)
    return node("prim1" if data.ndim == 1 else "prim2", payload=shape + data.tobytes())


def synthetic_model():
    rng = np.random.default_rng(5489)

    def random_tensor(*shape):
        return tensor(rng.normal(0, 0.04, shape))

    def layer(inputs, outputs, convolution=False):
        weights, bias = random_tensor(outputs, inputs), random_tensor(outputs)
        if convolution:
            return node("modl1", weights, bias, payload=struct.pack("<5i", 1, 1, 0, 1, 1))
        return node("modl0", weights, bias)

    def gate(inputs, conditioning):
        # Both input and condition projections participate in the loss.
        width = 8
        return node("_gnc1v0", layer(inputs, 2 * width, True), layer(conditioning, 2 * width, True),
                    payload=struct.pack("<3i", inputs, width, conditioning))

    def text(value):
        data = value.encode("utf8")
        return struct.pack("<I", len(data)) + data

    def strings(values):
        return struct.pack("<I", len(values)) + b"".join(map(text, values))

    def identity(width):
        return node("cmpu0", tensor(np.zeros(width)), tensor(np.ones(width)), tensor([0, 1]))

    phones = node("_psv2", payload=text("synthetic") + strings(SYMBOLS)
                  + strings(("silence", "consonant", "vowel")) + strings(SYMBOLS) + strings(()))
    features = node("_ftmfv2", node("cmpg1", phones), phones, node("cmpg1"),
                    identity(4), identity(1), identity(71), payload=struct.pack("<3I12xf4x", 4, 1, 71, 0.005))
    context = node("_vqctx1", layer(4, 64), layer(144, 8), layer(144, 256),
                   node("modl4", random_tensor(8, 1)))
    latent = node("_didsv0", layer(8, 8), gate(8, 388), layer(8, 4), payload=struct.pack("<IIf", 4, 64, 64.0))
    core = node("_rldms0", features, random_tensor(32), context, latent,
                gate(256, 4), layer(8, 64), gate(256, 64), layer(8, 7))
    styles = node("_stbkv1", node("cmpg1", random_tensor(32)), node("cmpg1"))
    return struct.pack("<II", 0x7FCA00FF, 1) + node("_rldtg0", core, styles)


def run(engine, output):
    def invoke(*args):
        # Prefer the checkout's backend, including when the caller has an older install.
        training = ROOT / "training"
        subprocess.run([engine, *args], check=True, cwd=training if training.is_dir() else ROOT,
                       env={**os.environ, "PYTHONDONTWRITEBYTECODE": "1"})

    def infer(model, request, seed, directory):
        invoke("acoustic-features", "--model", model, "--input", request, "--language", "synthetic",
               "--seed", str(seed), "--output", directory)
        return np.fromfile(directory / "target.f32", dtype="<f4").reshape(-1, 71)

    source = output / "base_model.dnni"
    source.write_bytes(synthetic_model())
    samples = []
    for split, lengths, midi, seed in [("train", [2, 3, 6], 60, 17), ("validation", [3, 2, 8], 64, 23)]:
        request = output / f"{split}.json"
        request.write_text(json.dumps({"phonemes": [
            {"symbol": s, "frames": length, "midi": midi} for s, length in zip(SYMBOLS, lengths)
        ]}), encoding="utf8")
        directory = output / split
        baseline = infer(source, request, seed, directory)
        # Give both splits the same small, learnable channel offset. The held-out
        # sample has different durations, F0 and Gaussian noise.
        target = baseline + np.linspace(-0.25, 0.25, 71, dtype=np.float32)
        counts = np.array(lengths, dtype=np.int64)
        phones = np.column_stack((np.eye(3), np.log(counts * 0.005 + 0.05))).astype(np.float32)
        pitch = np.full((sum(lengths), 1), math.log(440) + (midi - 69) * math.log(2) / 12, dtype=np.float32)
        noise = np.fromfile(directory / "noise.f32", dtype="<f4").reshape(-1, 4)
        sample = output / f"{split}.npz"
        np.savez(sample, phones=phones, counts=counts, languages=np.zeros_like(counts),
                 pitch=pitch, noise=noise, target=target)
        samples.append({"id": split, "split": split, "features": sample.name})
        if split == "validation":
            validation = (request, seed, baseline, target)

    dataset = output / "dataset.json"
    dataset.write_text(json.dumps({"version": 1, "supervision": "features", "samples": samples,
                                   "model_sha256": hashlib.sha256(source.read_bytes()).hexdigest()},
                                  indent=2), encoding="utf8")
    job = output / "run"
    invoke("train", "--python", sys.executable, "--model", source, "--dataset", dataset,
           "--output", job, "--device", "cpu", "--scope", "acoustic", "--threads", "1",
           "--lr", "0.001", "--steps", "2", "--save-every", "1")

    report = json.loads((job / "report.json").read_text(encoding="utf8"))
    trained = job / "trained-base.dnni"
    if not (report["complete"] and report["step"] == 2 and report["best_step"] > 0
            and report["device"] == "cpu" and report["backend"] == "pytorch"
            and report["gradient_tensors"] > 0 and (job / "latest.pt").stat().st_size > 0
            and trained.read_bytes() != source.read_bytes()):
        raise RuntimeError(f"Training did not produce an updated model: {report}")
    request, seed, baseline, target = validation
    prediction = infer(trained, request, seed, output / "after")
    before = float(np.mean((baseline - target) ** 2))
    after = float(np.mean((prediction - target) ** 2))
    if not (after < before and math.isclose(after, report["validation_mse"], rel_tol=1e-4, abs_tol=1e-7)):
        raise RuntimeError(f"Validation mismatch: before={before}, C#={after}, PyTorch={report['validation_mse']}")
    print(f"PASS: 2 CPU training steps, held-out feature MSE {before:.7f} -> {after:.7f}")


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--engine", type=Path, default=ENGINE, help="Path to the opensv-cs executable")
    parser.add_argument("--output", type=Path, help="Keep fixtures and training results in a new or empty directory")
    args = parser.parse_args()
    engine = args.engine.resolve()
    if not engine.is_file():
        parser.error(f"Missing {engine}. Build with dotnet build OpenSV.CSharp -c Release")
    if args.output is None:
        with tempfile.TemporaryDirectory(prefix="opensv-training-") as temp:
            run(engine, Path(temp))
    else:
        output = args.output.resolve()
        output.mkdir(parents=True, exist_ok=True)
        if any(output.iterdir()):
            parser.error("--output must be a new or empty directory")
        run(engine, output)
        print(f"Training results: {output / 'run'}")


if __name__ == "__main__":
    main()
