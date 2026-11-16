"""
Prepare NeuroCentricAI reasoning data for NuRavenCorpLLM training.

Input (default):
  ./Reasoning

Output:
  ./data/finetune_neurocentric_reasoning/combined_train.jsonl
  ./data/finetune_neurocentric_reasoning/combined_val.jsonl
  ./data/finetune_neurocentric_reasoning/stats.json
"""

from __future__ import annotations

import argparse
import csv
import json
import random
from pathlib import Path
from typing import Any


SYSTEM_PROMPT = (
    "You are a rigorous reasoning assistant. "
    "Show concise, step-by-step logic and provide a correct final answer."
)

DATA_GLOBS = ("*.jsonl", "*.json", "*.csv", "*.txt", "*.md")
SKIP_FILE_NAMES = {
    "adapter_config.json",
    "loss.json",
    "gitattributes",
    ".gitattributes",
    "train.py",
    "prepare_for_training.py",
}


def _clean_text(value: Any) -> str:
    if value is None:
        return ""
    if isinstance(value, str):
        return value.strip()
    return str(value).strip()


def _first_non_empty(row: dict[str, Any], keys: list[str]) -> str:
    for key in keys:
        if key in row:
            text = _clean_text(row.get(key))
            if text:
                return text
    return ""


def _normalize_messages(messages: Any) -> list[dict[str, str]]:
    if not isinstance(messages, list):
        return []

    cleaned: list[dict[str, str]] = []
    for item in messages:
        if not isinstance(item, dict):
            continue
        role = _clean_text(item.get("role")).lower()
        content = _clean_text(item.get("content"))
        if role not in {"system", "user", "assistant"} or not content:
            continue
        cleaned.append({"role": role, "content": content})
    return cleaned


def _row_to_example(row: Any, brain_region: str, brain_function: str) -> dict[str, Any] | None:
    if not isinstance(row, dict):
        return None

    normalized = _normalize_messages(row.get("messages"))
    if normalized:
        has_user = any(m["role"] == "user" for m in normalized)
        has_assistant = any(m["role"] == "assistant" for m in normalized)
        if has_user and has_assistant:
            if not any(m["role"] == "system" for m in normalized):
                normalized.insert(0, {"role": "system", "content": SYSTEM_PROMPT})
            return {
                "brain_region": brain_region,
                "brain_function": brain_function,
                "messages": normalized,
            }

    prompt = _first_non_empty(
        row,
        [
            "instruction",
            "prompt",
            "question",
            "query",
            "problem",
            "input",
            "task",
        ],
    )
    answer = _first_non_empty(
        row,
        [
            "answer",
            "output",
            "response",
            "completion",
            "target",
            "solution",
        ],
    )
    reasoning = _first_non_empty(
        row,
        ["reasoning", "rationale", "chain_of_thought", "cot", "steps", "explanation"],
    )

    if prompt and answer:
        assistant = answer
        if reasoning:
            assistant = f"{reasoning}\n\nFinal answer: {answer}"
        return {
            "brain_region": brain_region,
            "brain_function": brain_function,
            "messages": [
                {"role": "system", "content": SYSTEM_PROMPT},
                {"role": "user", "content": prompt},
                {"role": "assistant", "content": assistant},
            ]
        }

    return None


def _iter_rows_from_json(path: Path):
    payload = json.loads(path.read_text(encoding="utf-8"))
    if isinstance(payload, list):
        for row in payload:
            yield row
    else:
        yield payload


def _iter_rows_from_jsonl(path: Path):
    with path.open("r", encoding="utf-8") as f:
        for line in f:
            line = line.strip()
            if not line:
                continue
            yield json.loads(line)


def _iter_rows_from_csv(path: Path):
    with path.open("r", encoding="utf-8", newline="") as f:
        reader = csv.DictReader(f)
        for row in reader:
            yield dict(row)


def _iter_rows_from_text(path: Path):
    content = path.read_text(encoding="utf-8")
    for block in content.split("\n\n"):
        block = block.strip()
        if not block:
            continue
        yield {"prompt": block, "answer": block}


def _iter_rows(path: Path):
    suffix = path.suffix.lower()
    if suffix == ".json":
        yield from _iter_rows_from_json(path)
    elif suffix == ".jsonl":
        yield from _iter_rows_from_jsonl(path)
    elif suffix == ".csv":
        yield from _iter_rows_from_csv(path)
    elif suffix in {".txt", ".md"}:
        yield from _iter_rows_from_text(path)


def _discover_input_files(source_dir: Path) -> list[Path]:
    files: list[Path] = []
    for pattern in DATA_GLOBS:
        for path in sorted(source_dir.rglob(pattern)):
            if not path.is_file():
                continue
            if path.name in SKIP_FILE_NAMES:
                continue
            files.append(path)
    return files


def _write_jsonl(path: Path, rows: list[dict[str, Any]]) -> None:
    path.parent.mkdir(parents=True, exist_ok=True)
    with path.open("w", encoding="utf-8") as f:
        for row in rows:
            f.write(json.dumps(row, ensure_ascii=False) + "\n")


def parse_args() -> argparse.Namespace:
    p = argparse.ArgumentParser(description="Prepare NeuroCentricAI reasoning data.")
    p.add_argument("--source-dir", default="./Reasoning")
    p.add_argument("--out-dir", default="./data/finetune_neurocentric_reasoning")
    p.add_argument("--val-split", type=float, default=0.05)
    p.add_argument("--seed", type=int, default=42)
    p.add_argument("--brain-region", default="prefrontal_cortex")
    p.add_argument("--brain-function", default="reasoning")
    p.add_argument("--allow-empty", action="store_true")
    return p.parse_args()


def main() -> None:
    args = parse_args()
    source_dir = Path(args.source_dir)
    out_dir = Path(args.out_dir)
    rng = random.Random(args.seed)

    if not source_dir.is_dir():
        raise FileNotFoundError(f"Source directory not found: {source_dir}")

    files = _discover_input_files(source_dir)
    if not files:
        present_files = sorted(str(p.relative_to(source_dir)) for p in source_dir.rglob("*") if p.is_file())
        raise FileNotFoundError(
            f"No training files found in {source_dir}. "
            "Expected .jsonl/.json/.csv/.txt/.md files containing prompt/answer style rows. "
            f"Found files: {present_files}"
        )

    rows_scanned = 0
    rows_kept = 0
    rows_skipped = 0
    seen: set[str] = set()
    converted: list[dict[str, Any]] = []

    for file_path in files:
        for row in _iter_rows(file_path):
            rows_scanned += 1
            example = _row_to_example(
                row,
                brain_region=args.brain_region,
                brain_function=args.brain_function,
            )
            if not example:
                rows_skipped += 1
                continue

            key = json.dumps(example, ensure_ascii=False, sort_keys=True)
            if key in seen:
                continue
            seen.add(key)
            converted.append(example)
            rows_kept += 1

    if not converted and not args.allow_empty:
        raise RuntimeError(
            "No trainable examples were produced from the source files. "
            "This usually means the folder contains adapter artifacts, not raw training samples."
        )

    rng.shuffle(converted)
    val_count = max(1, int(len(converted) * args.val_split)) if converted else 0
    val_rows = converted[:val_count]
    train_rows = converted[val_count:]

    train_path = out_dir / "combined_train.jsonl"
    val_path = out_dir / "combined_val.jsonl"
    stats_path = out_dir / "stats.json"

    _write_jsonl(train_path, train_rows)
    _write_jsonl(val_path, val_rows)
    stats = {
        "source_dir": str(source_dir.resolve()),
        "input_files": [str(p.resolve()) for p in files],
        "rows_scanned": rows_scanned,
        "rows_kept": rows_kept,
        "rows_skipped": rows_skipped,
        "train_count": len(train_rows),
        "val_count": len(val_rows),
        "val_split": args.val_split,
        "brain_region": args.brain_region,
        "brain_function": args.brain_function,
    }
    stats_path.write_text(json.dumps(stats, indent=2), encoding="utf-8")

    print(f"Wrote train: {train_path}", flush=True)
    print(f"Wrote val:   {val_path}", flush=True)
    print(f"Wrote stats: {stats_path}", flush=True)


if __name__ == "__main__":
    main()
