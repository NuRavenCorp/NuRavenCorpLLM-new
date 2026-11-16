"""
Prepare the Reasoning dataset for training without launching training.
"""

from __future__ import annotations

import argparse
import os
import subprocess
import sys
from pathlib import Path


def _repo_root() -> Path:
    # .../NeuroCentricAI/training_data/raw/Reasoning/prepare_for_training.py
    return Path(__file__).resolve().parents[3]


def _pick_python(repo_root: Path) -> str:
    explicit = os.getenv("NEUROCENTRIC_PYTHON")
    if explicit and Path(explicit).is_file():
        return explicit
    venv_python = repo_root / ".venv" / "Scripts" / "python.exe"
    if venv_python.is_file():
        return str(venv_python)
    return sys.executable


def main() -> None:
    parser = argparse.ArgumentParser(description="Prepare Reasoning data for training.")
    parser.add_argument("--val-fraction", type=float, default=0.1, help="Validation token fraction.")
    parser.add_argument(
        "--dataset-file",
        default=None,
        help="Optional single dataset file inside this folder.",
    )
    parser.add_argument(
        "--work-root",
        default=None,
        help="Optional data root override. Defaults to training_data/reasoning_training.",
    )
    parser.add_argument(
        "--tokenizer-source",
        choices=("local", "folder"),
        default="local",
        help="Tokenizer source for prep.",
    )
    args = parser.parse_args()

    repo_root = _repo_root()
    python_exe = _pick_python(repo_root)
    train_py = Path(__file__).resolve().parent / "train.py"

    cmd = [python_exe, str(train_py), "--prepare-only", "--val-fraction", str(args.val_fraction)]
    if args.dataset_file:
        cmd.extend(["--dataset-file", args.dataset_file])
    if args.work_root:
        cmd.extend(["--work-root", args.work_root])
    if args.tokenizer_source:
        cmd.extend(["--tokenizer-source", args.tokenizer_source])

    print(f"Using python interpreter: {python_exe}")
    print(f"> {' '.join(cmd)}")
    subprocess.run(cmd, cwd=str(repo_root), check=True)


if __name__ == "__main__":
    main()
