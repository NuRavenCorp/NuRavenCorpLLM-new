"""
Prepare the "practical dataset mix" for coding fine-tuning.

Mix lanes:
1) General code instruction following:
   - Preferred: mlabonne/agentic-coding-dataset
   - Fallback:  sahil2801/CodeAlpaca-20k
2) Real-world software engineering:
   - Preferred: SWE-rebench V2 (candidate IDs configurable)
   - Fallback:  SWE-bench/SWE-smith
3) Front-end coding:
   - Preferred: MYRIAD-1S (candidate IDs configurable)
   - Fallback:  gokaygokay/frontend-coding-dataset

Output:
  data/finetune_practical/combined_train.jsonl
  data/finetune_practical/combined_val.jsonl
  data/finetune_practical/stats.json
"""

from __future__ import annotations

import argparse
import hashlib
import json
import os
import random
from pathlib import Path
from typing import Any

from datasets import Dataset, load_dataset

os.environ.setdefault("HF_HUB_DISABLE_SYMLINKS_WARNING", "1")


SYSTEM_PROMPTS = {
    "coding": (
        "You are an expert software engineer. Write clean, correct, production-ready code. "
        "Use clear reasoning and include only necessary explanation."
    ),
    "swe": (
        "You are an expert software engineer working in a real repository. "
        "Given a task and context, produce a precise code change or patch."
    ),
    "frontend": (
        "You are a senior front-end engineer specializing in React, TypeScript, and Tailwind CSS. "
        "Implement robust UI changes and preserve existing app behavior."
    ),
}


LANES: dict[str, dict[str, Any]] = {
    "agentic": {
        "domain": "coding",
        "brain_region": "prefrontal_cortex",
        "brain_function": "planning_and_problem_solving",
        "candidates": [
            "mlabonne/agentic-coding-dataset",
            "sahil2801/CodeAlpaca-20k",
        ],
    },
    "swe": {
        "domain": "swe",
        "brain_region": "frontal_cortex",
        "brain_function": "execution_and_debugging",
        "candidates": [
            "nebius/SWE-rebench-V2",
            "nebius/SWE-rebench",
            "SWE-bench/SWE-smith",
        ],
    },
    "frontend": {
        "domain": "frontend",
        "brain_region": "parietal_cortex",
        "brain_function": "spatial_ui_composition",
        "candidates": [
            "Reubencf/frontend-coding",
        ],
    },
}


def _pick_split(ds: Dataset | dict[str, Dataset]) -> Dataset:
    if isinstance(ds, Dataset):
        return ds
    for split_name in ("train", "training", "default"):
        if split_name in ds:
            return ds[split_name]
    first_key = next(iter(ds.keys()))
    return ds[first_key]


def _load_first_available(candidates: list[str]) -> tuple[str, Dataset]:
    errors: list[str] = []
    for dataset_id in candidates:
        try:
            loaded = load_dataset(dataset_id)
            return dataset_id, _pick_split(loaded)
        except Exception as exc:  # pragma: no cover - network/runtime variability
            errors.append(f"{dataset_id}: {exc}")
    raise RuntimeError("No candidate dataset could be loaded:\n" + "\n".join(errors))


def _field(row: dict, keys: list[str]) -> str:
    for key in keys:
        value = row.get(key)
        if value is not None:
            text = str(value).strip()
            if text:
                return text
    return ""


def _messages_from_row(row: dict, lane: str) -> list[dict[str, str]] | None:
    domain = LANES[lane]["domain"]
    system = SYSTEM_PROMPTS[domain]

    messages = row.get("messages")
    if isinstance(messages, list) and messages:
        cleaned: list[dict[str, str]] = []
        for item in messages:
            if not isinstance(item, dict):
                continue
            role = str(item.get("role", "")).strip().lower()
            content = str(item.get("content", "")).strip()
            if role in {"system", "user", "assistant"} and content:
                cleaned.append({"role": role, "content": content})
        has_user = any(m["role"] == "user" for m in cleaned)
        has_assistant = any(m["role"] == "assistant" for m in cleaned)
        if has_user and has_assistant:
            if not any(m["role"] == "system" for m in cleaned):
                cleaned.insert(0, {"role": "system", "content": system})
            return cleaned

    prompt = _field(row, ["instruction", "prompt", "query", "question", "problem_statement", "task", "input"])
    response = _field(row, ["output", "response", "answer", "solution", "patch", "completion", "code"])
    extra_input = _field(row, ["context", "hints_text", "repo", "repository", "file_path", "previous_code", "reasoning"])

    if not prompt or not response:
        return None
    if extra_input:
        prompt = f"{prompt}\n\nContext:\n{extra_input}"

    return [
        {"role": "system", "content": system},
        {"role": "user", "content": prompt},
        {"role": "assistant", "content": response},
    ]


def _dedup_key(messages: list[dict[str, str]]) -> str:
    text = "\n".join(f"{m['role']}::{m['content']}" for m in messages)
    return hashlib.sha256(text.encode("utf-8")).hexdigest()


def _sample_lane(lane: str, max_examples: int, seed: int) -> tuple[str, list[dict[str, Any]]]:
    dataset_id, ds = _load_first_available(LANES[lane]["candidates"])
    rng = random.Random(seed)
    indexes = list(range(len(ds)))
    rng.shuffle(indexes)
    indexes = indexes[: min(len(indexes), max_examples * 4)]

    out: list[dict[str, Any]] = []
    seen: set[str] = set()
    for idx in indexes:
        if len(out) >= max_examples:
            break
        row = ds[idx]
        messages = _messages_from_row(row, lane)
        if not messages:
            continue
        key = _dedup_key(messages)
        if key in seen:
            continue
        seen.add(key)
        out.append({
            "messages": messages,
            "_lane": lane,
            "_dataset": dataset_id,
            "brain_region": LANES[lane]["brain_region"],
            "brain_function": LANES[lane]["brain_function"],
        })

    return dataset_id, out


def _write_jsonl(path: Path, rows: list[dict[str, Any]]) -> None:
    path.parent.mkdir(parents=True, exist_ok=True)
    with path.open("w", encoding="utf-8") as f:
        for row in rows:
            payload = {"messages": row["messages"]}
            if row.get("brain_region"):
                payload["brain_region"] = row["brain_region"]
            if row.get("brain_function"):
                payload["brain_function"] = row["brain_function"]
            f.write(json.dumps(payload, ensure_ascii=False) + "\n")


def parse_args() -> argparse.Namespace:
    p = argparse.ArgumentParser(description="Build practical coding dataset mix.")
    p.add_argument("--out-dir", default="./data/finetune_practical")
    p.add_argument("--max-per-lane", type=int, default=3000)
    p.add_argument("--val-split", type=float, default=0.05)
    p.add_argument("--seed", type=int, default=42)
    p.add_argument("--allow-missing-lane", action="store_true")
    p.add_argument("--dry-run", action="store_true")
    return p.parse_args()


def main() -> None:
    args = parse_args()
    rng = random.Random(args.seed)

    all_rows: list[dict[str, Any]] = []
    stats: dict[str, Any] = {
        "max_per_lane": args.max_per_lane,
        "val_split": args.val_split,
        "lanes": {},
    }

    for lane in ("agentic", "swe", "frontend"):
        dataset_id, rows = _sample_lane(lane, args.max_per_lane, args.seed)
        stats["lanes"][lane] = {
            "dataset_id": dataset_id,
            "count": len(rows),
            "brain_region": LANES[lane]["brain_region"],
            "brain_function": LANES[lane]["brain_function"],
        }
        all_rows.extend(rows)
        print(f"{lane}: {len(rows)} examples from {dataset_id}", flush=True)

    missing = [lane for lane in ("agentic", "swe", "frontend") if stats["lanes"].get(lane, {}).get("count", 0) == 0]
    if missing and not args.allow_missing_lane:
        raise RuntimeError(
            "One or more required lanes produced 0 examples: "
            + ", ".join(missing)
            + ". Re-run with --allow-missing-lane to proceed anyway."
        )

    global_seen: set[str] = set()
    deduped: list[dict[str, Any]] = []
    for row in all_rows:
        key = _dedup_key(row["messages"])
        if key in global_seen:
            continue
        global_seen.add(key)
        deduped.append(row)

    rng.shuffle(deduped)
    n_val = max(1, int(len(deduped) * args.val_split))
    val_rows = deduped[:n_val]
    train_rows = deduped[n_val:]

    stats["total_after_dedup"] = len(deduped)
    stats["train_count"] = len(train_rows)
    stats["val_count"] = len(val_rows)

    out_dir = Path(args.out_dir)
    if args.dry_run:
        print(json.dumps(stats, indent=2), flush=True)
        return

    _write_jsonl(out_dir / "combined_train.jsonl", train_rows)
    _write_jsonl(out_dir / "combined_val.jsonl", val_rows)
    (out_dir / "stats.json").write_text(json.dumps(stats, indent=2), encoding="utf-8")

    print(f"Wrote train: {out_dir / 'combined_train.jsonl'}", flush=True)
    print(f"Wrote val:   {out_dir / 'combined_val.jsonl'}", flush=True)
    print(f"Wrote stats: {out_dir / 'stats.json'}", flush=True)


if __name__ == "__main__":
    main()
