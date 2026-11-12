"""
Train entrypoint for the Reasoning dataset folder.

Pipeline:
1. Build a text corpus from dataset files in this folder.
2. Tokenize + split into train/val bins using prepare_tokens.py.
3. Launch Tier2-Scripts-and-Utilities/train.py with an isolated data root.
"""

from __future__ import annotations

import argparse
import json
import os
import shutil
import subprocess
import sys
from pathlib import Path

SKIP_JSON_NAMES = {
    "tokenizer.json",
    "tokenizer_config.json",
    "special_tokens_map.json",
    "added_tokens.json",
    "vocab.json",
    "config.json",
    "adapter_config.json",
    "loss.json",
}
TOKENIZER_FILE_NAMES = {
    "tokenizer.json",
    "tokenizer_config.json",
    "special_tokens_map.json",
    "added_tokens.json",
    "vocab.json",
    "merges.txt",
}
DATASET_PATTERNS = ("*.json", "*.jsonl", "*.txt", "*.md")


def _repo_root() -> Path:
    # .../NeuroCentricAI/training_data/raw/Reasoning/train.py
    return Path(__file__).resolve().parents[3]


def _pick_python(repo_root: Path) -> str:
    explicit = os.getenv("NEUROCENTRIC_PYTHON")
    if explicit and Path(explicit).is_file():
        return explicit
    venv_python = repo_root / ".venv" / "Scripts" / "python.exe"
    if venv_python.is_file():
        return str(venv_python)
    return sys.executable


def _run_cmd(command: list[str], cwd: Path, env: dict[str, str] | None = None) -> None:
    print(f"\n> {' '.join(command)}")
    subprocess.run(command, cwd=str(cwd), env=env, check=True)


def _copy_folder_tokenizer(dataset_dir: Path, dst_tokenizer_dir: Path) -> bool:
    files = [p for p in dataset_dir.iterdir() if p.is_file() and p.name in TOKENIZER_FILE_NAMES]
    if not files:
        return False
    if dst_tokenizer_dir.exists():
        shutil.rmtree(dst_tokenizer_dir)
    dst_tokenizer_dir.mkdir(parents=True, exist_ok=True)
    for src in files:
        shutil.copy2(src, dst_tokenizer_dir / src.name)
    return True


def _copy_repo_tokenizer(repo_root: Path, dst_tokenizer_dir: Path) -> None:
    src = repo_root / "training_data" / "tokenizer"
    if not src.is_dir():
        raise FileNotFoundError(f"Tokenizer directory not found: {src}")
    if dst_tokenizer_dir.exists():
        shutil.rmtree(dst_tokenizer_dir)
    shutil.copytree(src, dst_tokenizer_dir)


def _discover_dataset_files(dataset_dir: Path, dataset_file: str | None) -> list[Path]:
    if dataset_file:
        explicit = dataset_dir / dataset_file
        if not explicit.is_file():
            raise FileNotFoundError(f"Dataset file not found: {explicit}")
        return [explicit]

    discovered: list[Path] = []
    for pattern in DATASET_PATTERNS:
        for path in sorted(dataset_dir.glob(pattern)):
            if not path.is_file():
                continue
            name = path.name
            if name in SKIP_JSON_NAMES:
                continue
            if name.lower().startswith("training_args"):
                continue
            discovered.append(path)

    if not discovered:
        raise FileNotFoundError(
            "No reasoning dataset files found. Add one or more of: *.json, *.jsonl, *.txt, *.md "
            f"under {dataset_dir}"
        )
    return discovered


def _flatten_messages(messages: object) -> str:
    if not isinstance(messages, list):
        return ""
    parts: list[str] = []
    for entry in messages:
        if not isinstance(entry, dict):
            continue
        role = str(entry.get("role", "")).strip()
        content = str(entry.get("content", "")).strip()
        if not content:
            continue
        if role:
            parts.append(f"{role}: {content}")
        else:
            parts.append(content)
    return "\n".join(parts).strip()


def _row_to_sample(row: object) -> str | None:
    if isinstance(row, str):
        text = row.strip()
        return text or None
    if not isinstance(row, dict):
        return None

    messages_text = _flatten_messages(row.get("messages"))
    if messages_text:
        return messages_text

    prompt = ""
    for key in ("instruction", "prompt", "question", "input", "query", "problem"):
        value = row.get(key)
        if isinstance(value, str) and value.strip():
            prompt = value.strip()
            break

    response = ""
    for key in ("output", "response", "completion", "answer", "target", "solution"):
        value = row.get(key)
        if isinstance(value, str) and value.strip():
            response = value.strip()
            break

    reasoning = ""
    for key in ("reasoning", "rationale", "chain_of_thought", "cot"):
        value = row.get(key)
        if isinstance(value, str) and value.strip():
            reasoning = value.strip()
            break

    if prompt and reasoning and response:
        return f"### Problem\n{prompt}\n\n### Reasoning\n{reasoning}\n\n### Answer\n{response}"
    if prompt and response:
        return f"### Problem\n{prompt}\n\n### Answer\n{response}"
    if reasoning and response:
        return f"### Reasoning\n{reasoning}\n\n### Answer\n{response}"
    if response:
        return response
    if prompt:
        return prompt

    for key in ("text", "content", "body"):
        value = row.get(key)
        if isinstance(value, str) and value.strip():
            return value.strip()

    text_values = [v.strip() for v in row.values() if isinstance(v, str) and v.strip()]
    if text_values:
        return "\n".join(text_values)
    return None


def _iter_samples_from_json(path: Path):
    payload = json.loads(path.read_text(encoding="utf-8"))
    if isinstance(payload, list):
        for row in payload:
            sample = _row_to_sample(row)
            if sample:
                yield sample
    elif isinstance(payload, dict):
        sample = _row_to_sample(payload)
        if sample:
            yield sample
    else:
        sample = _row_to_sample(payload)
        if sample:
            yield sample


def _iter_samples_from_jsonl(path: Path):
    with path.open("r", encoding="utf-8") as f:
        for line in f:
            line = line.strip()
            if not line:
                continue
            row = json.loads(line)
            sample = _row_to_sample(row)
            if sample:
                yield sample


def _iter_samples_from_txt(path: Path):
    with path.open("r", encoding="utf-8") as f:
        for line in f:
            text = line.strip()
            if text:
                yield text


def _iter_samples_from_md(path: Path):
    text = path.read_text(encoding="utf-8").strip()
    if text:
        yield text


def _iter_samples(path: Path):
    suffix = path.suffix.lower()
    if suffix == ".json":
        yield from _iter_samples_from_json(path)
    elif suffix == ".jsonl":
        yield from _iter_samples_from_jsonl(path)
    elif suffix == ".txt":
        yield from _iter_samples_from_txt(path)
    elif suffix == ".md":
        yield from _iter_samples_from_md(path)


def _build_corpus(dataset_files: list[Path], output_text_path: Path) -> tuple[int, int]:
    output_text_path.parent.mkdir(parents=True, exist_ok=True)
    total = 0
    kept = 0
    seen: set[str] = set()

    with output_text_path.open("w", encoding="utf-8") as out:
        for source in dataset_files:
            for sample in _iter_samples(source):
                total += 1
                dedupe_key = " ".join(sample.split())
                if dedupe_key in seen:
                    continue
                seen.add(dedupe_key)
                out.write(sample)
                out.write("\n\n")
                kept += 1

    return total, kept


def main() -> None:
    parser = argparse.ArgumentParser(description="Train on reasoning dataset files.")
    parser.add_argument("--val-fraction", type=float, default=0.1, help="Validation token fraction.")
    parser.add_argument(
        "--dataset-file",
        default=None,
        help="Optional single dataset file inside this folder. Defaults to auto-discovered files.",
    )
    parser.add_argument(
        "--work-root",
        default=None,
        help="Optional data root override. Defaults to training_data/reasoning_training.",
    )
    parser.add_argument(
        "--prepare-only",
        action="store_true",
        help="Only build corpus and token bins, do not launch trainer.",
    )
    parser.add_argument(
        "--tokenizer-source",
        choices=("local", "folder"),
        default="local",
        help="Tokenizer source: local training_data/tokenizer (default) or folder tokenizer artifacts.",
    )
    args = parser.parse_args()

    dataset_dir = Path(__file__).resolve().parent
    repo_root = _repo_root()
    python_exe = _pick_python(repo_root)
    dataset_files = _discover_dataset_files(dataset_dir, args.dataset_file)

    print(f"Using python interpreter: {python_exe}")

    default_work_root = repo_root / "training_data" / "reasoning_training"
    work_root = Path(args.work_root).resolve() if args.work_root else default_work_root

    raw_dir = work_root / "raw"
    processed_dir = work_root / "processed"
    tokenizer_dir = work_root / "tokenizer"

    raw_dir.mkdir(parents=True, exist_ok=True)
    processed_dir.mkdir(parents=True, exist_ok=True)

    if args.tokenizer_source == "folder":
        used_folder = _copy_folder_tokenizer(dataset_dir, tokenizer_dir)
        if not used_folder:
            raise FileNotFoundError(
                f"No tokenizer assets found in {dataset_dir}. "
                "Use --tokenizer-source local or add tokenizer files to this folder."
            )
    else:
        _copy_repo_tokenizer(repo_root, tokenizer_dir)

    corpus_path = raw_dir / "fineweb_sample.txt"
    total_rows, kept_rows = _build_corpus(dataset_files, corpus_path)
    print(f"Corpus built: {corpus_path}")
    print(f"Dataset files: {', '.join(p.name for p in dataset_files)}")
    print(f"Rows scanned: {total_rows:,} | Rows kept: {kept_rows:,}")

    prepare_tokens_py = repo_root / "Tier2-Scripts-and-Utilities" / "prepare_tokens.py"
    tokens_path = processed_dir / "tokens.bin"
    _run_cmd(
        [
            python_exe,
            str(prepare_tokens_py),
            "--text-path",
            str(corpus_path),
            "--tokenizer-dir",
            str(tokenizer_dir),
            "--output-path",
            str(tokens_path),
            "--val-fraction",
            str(args.val_fraction),
        ],
        cwd=repo_root,
    )

    if args.prepare_only:
        print("\nPreparation complete (prepare-only mode).")
        return

    train_py = repo_root / "Tier2-Scripts-and-Utilities" / "train.py"
    env = os.environ.copy()
    env["NEUROCENTRIC_DATA_DIR"] = str(work_root)
    _run_cmd([python_exe, str(train_py)], cwd=work_root, env=env)


if __name__ == "__main__":
    main()
