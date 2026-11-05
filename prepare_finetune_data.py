"""
prepare_finetune_data.py — Download, sample, and format multi-source datasets
for QLoRA fine-tuning of Qwen2.5-Coder-7B-Instruct.

Target mix (configurable via --max-per-source):
  1. Agentic Coding Dataset  — instruction/output pairs (coding + shell + review)
  2. SWE-smith (Python)      — repo-level task instances from real GitHub repos
  3. NIKA                    — network incident diagnosis reasoning traces
  4. CodeFeedback-Filtered   — 157k high-quality instruction/response pairs
  5. python_code_instructions — the baseline Alpaca-format Python dataset

All examples are formatted into Qwen's ChatML template and written as JSONL:
  data/finetune/combined_train.jsonl
  data/finetune/combined_val.jsonl
  data/finetune/stats.json          (per-source counts + quality stats)

Usage:
    # Default: 5k per source, 90/10 train/val split
    python prepare_finetune_data.py

    # Custom caps and output dir
    python prepare_finetune_data.py --max-per-source 2000 --out-dir ./data/finetune

    # Skip a source (e.g., skip SWE-smith if too slow)
    python prepare_finetune_data.py --skip swe-smith

    # Dry-run: show counts only, write nothing
    python prepare_finetune_data.py --dry-run

    # After this, run the dataset auditor:
    # python training/scratch_llm/crawl.py --phase dataset --dataset-kind sft \\
    #     --dataset-path data/finetune/combined_train.jsonl \\
    #     --tokenizer-file <your_tokenizer.json> --skip-eos-check
"""

from __future__ import annotations

import argparse
import hashlib
import json
import os
import random
import sys
from pathlib import Path
from typing import Iterator

os.environ.setdefault("HF_HUB_DISABLE_SYMLINKS_WARNING", "1")
os.environ.setdefault("WANDB_DISABLED", "1")

from datasets import load_dataset, Dataset  # noqa: E402

# ============================================================
# 1. System prompts per domain
# ============================================================

SYSTEM_PROMPTS = {
    "coding": (
        "You are an expert software engineer. Write clean, correct, well-structured code. "
        "Follow best practices for the language in use. Explain your reasoning where helpful."
    ),
    "swe": (
        "You are an expert software engineer working on a real codebase. "
        "Given a repository context and a task description, produce a precise code change "
        "that solves the task. Write only the minimal diff needed."
    ),
    "networking": (
        "You are a senior network engineer with deep expertise in TCP/IP, BGP, routing, "
        "VPNs, and network incident diagnosis. Reason step-by-step through the problem "
        "before giving your final recommendation."
    ),
}

# ============================================================
# 2. Per-source formatters
# ============================================================

def _hash(text: str) -> str:
    return hashlib.sha256(text.encode("utf-8")).hexdigest()[:16]


def _make_example(system: str, user: str, assistant: str) -> dict | None:
    user = (user or "").strip()
    assistant = (assistant or "").strip()
    if not user or not assistant:
        return None
    if len(assistant) < 10:  # filter trivially short responses
        return None
    return {
        "messages": [
            {"role": "system",    "content": system},
            {"role": "user",      "content": user},
            {"role": "assistant", "content": assistant},
        ],
        "_hash": _hash(user + assistant),
    }


# --- Agentic Coding Dataset ---
def format_agentic_coding(row: dict) -> dict | None:
    instruction = (row.get("instruction") or row.get("prompt") or "").strip()
    output      = (row.get("output")      or row.get("response") or "").strip()
    return _make_example(SYSTEM_PROMPTS["coding"], instruction, output)


# --- SWE-smith ---
def format_swe_smith(row: dict) -> dict | None:
    problem    = (row.get("problem_statement") or row.get("text") or "").strip()
    patch      = (row.get("patch") or row.get("solution") or "").strip()
    repo       = (row.get("repo") or "").strip()
    hints      = (row.get("hints_text") or "").strip()

    if not problem:
        return None

    user_parts = [f"Repository: {repo}" if repo else None,
                  f"Task:\n{problem}",
                  f"Hints:\n{hints}" if hints else None]
    user = "\n\n".join(p for p in user_parts if p)
    assistant = patch if patch else "No patch available."
    return _make_example(SYSTEM_PROMPTS["swe"], user, assistant)


# --- NIKA (Network Incident Diagnosis) ---
def format_nika(row: dict) -> dict | None:
    # NIKA has varied schemas; try common field names
    incident   = (row.get("incident") or row.get("problem") or row.get("query")
                  or row.get("input") or row.get("instruction") or "").strip()
    diagnosis  = (row.get("diagnosis") or row.get("reasoning") or row.get("output")
                  or row.get("response") or row.get("solution") or "").strip()
    return _make_example(SYSTEM_PROMPTS["networking"], incident, diagnosis)


# --- CodeFeedback-Filtered-Instruction ---
def format_codefeedback(row: dict) -> dict | None:
    query    = (row.get("query")    or row.get("instruction") or "").strip()
    answer   = (row.get("answer")   or row.get("output")      or "").strip()
    return _make_example(SYSTEM_PROMPTS["coding"], query, answer)


# --- python_code_instructions_18k_alpaca ---
def format_python_alpaca(row: dict) -> dict | None:
    instruction = (row.get("instruction") or "").strip()
    input_data  = (row.get("input")       or "").strip()
    output      = (row.get("output")      or "").strip()
    user = f"{instruction}\n{input_data}".strip() if input_data else instruction
    return _make_example(SYSTEM_PROMPTS["coding"], user, output)


# ============================================================
# 3. Source registry
# ============================================================

SOURCES: dict[str, dict] = {
    "agentic-coding": {
        "hf_id":     "mlabonne/agentic-coding-dataset",
        "split":     "train",
        "formatter": format_agentic_coding,
        "domain":    "coding",
        "notes":     "CodeAlpaca + Evol-CodeAlpaca + Code Review + APPS + Shell",
    },
    "swe-smith": {
        "hf_id":     "SWE-bench/SWE-smith",
        "split":     "train",
        "formatter": format_swe_smith,
        "domain":    "swe",
        "notes":     "50k task instances from 131 real GitHub repos",
    },
    "nika": {
        "hf_id":     "jmMeessen/NIKA",
        "split":     "train",
        "formatter": format_nika,
        "domain":    "networking",
        "notes":     "906 network incident diagnosis reasoning traces",
    },
    "codefeedback": {
        "hf_id":     "m-a-p/CodeFeedback-Filtered-Instruction",
        "split":     "train",
        "formatter": format_codefeedback,
        "domain":    "coding",
        "notes":     "157k high-quality code instruction/response pairs",
    },
    "python-alpaca": {
        "hf_id":     "iamtarun/python_code_instructions_18k_alpaca",
        "split":     "train",
        "formatter": format_python_alpaca,
        "domain":    "coding",
        "notes":     "18k Python Alpaca instructions (baseline)",
    },
}

# ============================================================
# 4. Download + sample + deduplicate
# ============================================================

def _stream_formatted(
    source_key: str,
    max_examples: int,
    seed: int,
) -> list[dict]:
    cfg = SOURCES[source_key]
    print(f"  Downloading {source_key} ({cfg['hf_id']})...", flush=True)

    try:
        ds = load_dataset(cfg["hf_id"], split=cfg["split"])
    except Exception as exc:
        print(f"  [WARN] Failed to load {source_key}: {exc}", flush=True)
        return []

    # Shuffle and cap before formatting to avoid loading entire dataset into memory
    rng = random.Random(seed)
    indices = list(range(len(ds)))
    rng.shuffle(indices)
    indices = indices[: min(max_examples * 3, len(ds))]  # oversample 3x then filter

    formatter = cfg["formatter"]
    examples: list[dict] = []
    seen_hashes: set[str] = set()

    for idx in indices:
        if len(examples) >= max_examples:
            break
        try:
            row = ds[idx]
        except Exception:
            continue
        ex = formatter(row)
        if ex is None:
            continue
        h = ex.pop("_hash")
        if h in seen_hashes:
            continue
        seen_hashes.add(h)
        ex["_source"] = source_key
        examples.append(ex)

    print(f"  {source_key}: {len(examples):,} examples (from {len(indices):,} sampled)", flush=True)
    return examples


# ============================================================
# 5. Global deduplication
# ============================================================

def _global_dedup(all_examples: list[dict]) -> list[dict]:
    seen: set[str] = set()
    deduped: list[dict] = []
    for ex in all_examples:
        msgs = ex["messages"]
        key = _hash(
            (msgs[1]["content"] if len(msgs) > 1 else "") +
            (msgs[2]["content"] if len(msgs) > 2 else "")
        )
        if key not in seen:
            seen.add(key)
            deduped.append(ex)
    return deduped


# ============================================================
# 6. Write JSONL
# ============================================================

def _write_jsonl(examples: list[dict], path: Path) -> None:
    path.parent.mkdir(parents=True, exist_ok=True)
    with path.open("w", encoding="utf-8") as f:
        for ex in examples:
            # Strip internal metadata before writing
            out = {k: v for k, v in ex.items() if not k.startswith("_")}
            f.write(json.dumps(out, ensure_ascii=False) + "\n")
    print(f"  Wrote {len(examples):,} examples -> {path}", flush=True)


# ============================================================
# 7. Stats
# ============================================================

def _compute_stats(
    train: list[dict],
    val: list[dict],
    per_source_raw: dict[str, int],
) -> dict:
    def _per_source_counts(lst: list[dict]) -> dict[str, int]:
        counts: dict[str, int] = {}
        for ex in lst:
            s = ex.get("_source", "unknown")
            counts[s] = counts.get(s, 0) + 1
        return counts

    return {
        "total_train": len(train),
        "total_val":   len(val),
        "train_per_source": _per_source_counts(train),
        "val_per_source":   _per_source_counts(val),
        "raw_downloaded":   per_source_raw,
    }


# ============================================================
# 8. Argument parsing + main
# ============================================================

def parse_args() -> argparse.Namespace:
    p = argparse.ArgumentParser(description="Prepare multi-source fine-tuning dataset.")
    p.add_argument("--out-dir",        default="./data/finetune",
                   help="Directory to write combined_train.jsonl, combined_val.jsonl, stats.json.")
    p.add_argument("--max-per-source", type=int, default=5000,
                   help="Maximum examples sampled per source dataset.")
    p.add_argument("--val-split",      type=float, default=0.05,
                   help="Fraction of combined data to hold out for validation (default: 5%%).")
    p.add_argument("--seed",           type=int, default=42)
    p.add_argument("--skip",           nargs="*", default=[],
                   help="Source keys to skip (e.g. --skip swe-smith nika).")
    p.add_argument("--only",           nargs="*", default=[],
                   help="Only process these source keys.")
    p.add_argument("--dry-run",        action="store_true",
                   help="Download and count; do not write output files.")
    return p.parse_args()


def main() -> None:
    args = parse_args()
    rng = random.Random(args.seed)

    active_sources = list(SOURCES.keys())
    if args.only:
        active_sources = [s for s in active_sources if s in args.only]
    if args.skip:
        active_sources = [s for s in active_sources if s not in args.skip]

    if not active_sources:
        print("No sources selected. Exiting.", flush=True)
        sys.exit(1)

    print(f"Sources: {active_sources}", flush=True)
    print(f"Max per source: {args.max_per_source:,}", flush=True)

    # ----------------------------------------------------------
    # Download + format
    # ----------------------------------------------------------
    all_examples: list[dict] = []
    per_source_raw: dict[str, int] = {}

    for source_key in active_sources:
        examples = _stream_formatted(source_key, args.max_per_source, args.seed)
        per_source_raw[source_key] = len(examples)
        all_examples.extend(examples)

    print(f"\nTotal before dedup: {len(all_examples):,}", flush=True)
    all_examples = _global_dedup(all_examples)
    print(f"Total after dedup:  {len(all_examples):,}", flush=True)

    if not all_examples:
        print("No examples produced. Check source availability.", flush=True)
        sys.exit(1)

    # ----------------------------------------------------------
    # Shuffle + train/val split
    # ----------------------------------------------------------
    rng.shuffle(all_examples)
    n_val = max(1, int(len(all_examples) * args.val_split))
    val_set   = all_examples[:n_val]
    train_set = all_examples[n_val:]

    print(f"\nTrain: {len(train_set):,}  |  Val: {len(val_set):,}", flush=True)

    if args.dry_run:
        print("\n[DRY RUN] No files written.", flush=True)
        # Still print per-source breakdown
        by_source: dict[str, int] = {}
        for ex in all_examples:
            s = ex.get("_source", "?")
            by_source[s] = by_source.get(s, 0) + 1
        for k, v in sorted(by_source.items()):
            print(f"  {k}: {v:,}", flush=True)
        return

    # ----------------------------------------------------------
    # Write
    # ----------------------------------------------------------
    out = Path(args.out_dir)
    _write_jsonl(train_set, out / "combined_train.jsonl")
    _write_jsonl(val_set,   out / "combined_val.jsonl")

    stats = _compute_stats(train_set, val_set, per_source_raw)
    stats_path = out / "stats.json"
    stats_path.write_text(json.dumps(stats, indent=2, ensure_ascii=False), encoding="utf-8")
    print(f"  Stats -> {stats_path}", flush=True)

    # ----------------------------------------------------------
    # Summary
    # ----------------------------------------------------------
    print("\n" + "=" * 55)
    print(f"Dataset ready in: {out.resolve()}")
    print(f"  combined_train.jsonl : {len(train_set):,} examples")
    print(f"  combined_val.jsonl   : {len(val_set):,} examples")
    print()
    print("Next steps:")
    print("  1. Audit:")
    print(f"     python training/scratch_llm/crawl.py --phase dataset \\")
    print(f"       --dataset-kind sft --dataset-path {out}/combined_train.jsonl")
    print()
    print("  2. Train (when GPU arrives):")
    print(f"     python train_coder_qlora.py --max-steps 500 \\")
    print(f"       --dataset-id {out}/combined_train.jsonl")
    print("=" * 55, flush=True)


if __name__ == "__main__":
    main()
