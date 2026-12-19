"""Resolve the C# apphost built by scripts/setup.py."""
import os
from pathlib import Path
import shutil


def default_engine():
    configured = os.environ.get("OPENSV_ENGINE")
    if configured:
        return str(Path(configured).expanduser().resolve())
    name = "opensv-cs.exe" if os.name == "nt" else "opensv-cs"
    local = Path(__file__).resolve().parents[2] / "OpenSV.CSharp/bin/Release/net10.0" / name
    return str(local) if local.is_file() else shutil.which(name) or str(local)
