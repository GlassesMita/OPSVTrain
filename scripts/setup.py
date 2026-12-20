"""Build OpenSV C# and install the Python training backend in training/.venv."""
import argparse
import os
from pathlib import Path
import shutil
import subprocess
import sys
import venv

ROOT = Path(__file__).resolve().parents[1]
TRAINING = ROOT / "training"
VENV = TRAINING / ".venv"
PYTHON = VENV / ("Scripts/python.exe" if os.name == "nt" else "bin/python")
CSHARP = ROOT / "OpenSV.CSharp"
ENGINE = CSHARP / "bin/Release/net10.0" / ("opensv-cs.exe" if os.name == "nt" else "opensv-cs")


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    sources = parser.add_mutually_exclusive_group()
    sources.add_argument("--cpu", action="store_true",
                         help="Use the CPU-only PyTorch index on Windows and Linux")
    sources.add_argument("--torch-index", help="Alternate PyTorch wheel index, e.g. https://download.pytorch.org/whl/cu128")
    parser.add_argument("--wheelhouse", type=Path,
                        help="Install only from local wheels, including setuptools and build dependencies")
    args = parser.parse_args()
    if sys.version_info < (3, 11):
        parser.error("Python 3.11 or newer is required. Python 3.13 is recommended.")
    if not shutil.which("dotnet"):
        parser.error("Install .NET SDK 10 and make dotnet available on PATH.")
    if args.wheelhouse and (not args.wheelhouse.is_dir() or args.torch_index):
        parser.error("--wheelhouse requires a local directory and cannot be combined with --torch-index")

    def run(*command):
        subprocess.run(command, cwd=ROOT, check=True, env={**os.environ, "PYTHONUTF8": "1"})

    run("dotnet", "build", CSHARP / "OpenSV.CSharp.csproj", "-c", "Release", "--nologo")
    run(ENGINE, "--version")
    if not PYTHON.is_file():
        venv.create(VENV, with_pip=True)
    elif not (VENV / "pyvenv.cfg").is_file():
        parser.error(f"{VENV} is not a Python virtual environment")

    install = [PYTHON, "-m", "pip", "--disable-pip-version-check", "install"]
    if args.wheelhouse:
        install += ["--no-index", "--find-links", args.wheelhouse.resolve()]
    else:
        index = args.torch_index
        if args.cpu and sys.platform in ("win32", "linux"):
            index = "https://download.pytorch.org/whl/cpu"
        if index:
            # Resolve torch from this index alone. The next pip invocation
            # resolves its transitive dependencies from the regular index.
            run(*install, "--index-url", index, "--no-deps", "--force-reinstall", "torch>=2.6")
            version = subprocess.check_output(
                [PYTHON, "-c", "from importlib.metadata import version; print(version('torch'))"], text=True
            ).strip()
            install.append(f"torch=={version}")
    run(*install, "-e", TRAINING)
    run(PYTHON, "-m", "pip", "--disable-pip-version-check", "check")
    run(PYTHON, "-c", "import torch, numpy, scipy, parselmouth, opensv_train; print('PyTorch', torch.__version__)")
    if args.cpu:
        run(PYTHON, "-c", "import torch; torch.version.cuda is None or exit('Expected a CPU-only PyTorch wheel')")
    print("Ready. Run the CPU self-test or open the local training interface.")
    print("python scripts/train.py smoke")
    print("python scripts/train.py gui")


if __name__ == "__main__":
    try:
        main()
    except subprocess.CalledProcessError as error:
        sys.exit(error.returncode)
    except OSError as error:
        sys.exit(str(error))
