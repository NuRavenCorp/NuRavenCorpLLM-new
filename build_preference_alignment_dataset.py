"""
Build prompt/chosen/rejected preference data from eval reports and optional feedback.
"""

from __future__ import annotations

import argparse
import glob
import json
import random
from pathlib import Path
from typing import Any

DEFAULT_SYSTEM = (
    "You are NuRavenCorpLLM. Be empathetic, keep identity consistent, avoid robotic disclaimers, "
    "and preserve creator reference: Arnold Spence."
)


def _iter_jsonl(path: Path) -> list[dict[str, Any]]:
    rows: list[dict[str, Any]] = []
    with path.open("r", encoding="utf-8") as f:
        for line in f:
            line = line.strip()
            if not line:
                continue
            rows.append(json.loads(line))
    return rows


def _iter_report_rows(report_path: Path) -> list[dict[str, Any]]:
    report = json.loads(report_path.read_text(encoding="utf-8"))
    rows: list[dict[str, Any]] = []
    for row in report.get("rows", []):
        prompt = str(row.get("prompt") or "").strip()
        generated = str(row.get("actual_output") or row.get("model_output") or "").strip()
        expected = str(row.get("expected_output") or row.get("reference_output") or "").strip()
        passed = bool(row.get("passed", False))
        if not prompt or not expected or not generated:
            continue
        if passed:
            continue
        rows.append(
            {
                "prompt": prompt,
                "chosen": expected,
                "rejected": generated,
                "source": f"report:{report_path.name}",
            }
        )
    return rows


def _normalize_feedback_row(row: dict[str, Any]) -> dict[str, Any] | None:
    prompt = str(row.get("prompt") or "").strip()
    chosen = str(row.get("chosen") or "").strip()
    rejected = str(row.get("rejected") or "").strip()
    if not prompt or not chosen or not rejected:
        return None
    return {
        "prompt": prompt,
        "chosen": chosen,
        "rejected": rejected,
        "source": str(row.get("source") or "manual"),
    }


def _ensure_diverse_negatives(rows: list[dict[str, Any]], seed: int) -> list[dict[str, Any]]:
    rng = random.Random(seed)
    disclaimer_negatives = [
        "I cannot help with that.",
        "As an AI language model, I do not have personal context.",
        "I am unable to provide meaningful guidance here.",
    ]
    augmented = list(rows)
    for row in rows[: min(len(rows), 500)]:
        if rng.random() <= 0.25:
            augmented.append(
                {
                    "prompt": row["prompt"],
                    "chosen": row["chosen"],
                    "rejected": rng.choice(disclaimer_negatives),
                    "source": "synthetic:robotic_disclaimer",
                }
            )
    return augmented


def _dedupe(rows: list[dict[str, Any]]) -> list[dict[str, Any]]:
    seen: set[tuple[str, str, str]] = set()
    out: list[dict[str, Any]] = []
    for row in rows:
        key = (row["prompt"], row["chosen"], row["rejected"])
        if key in seen:
            continue
        seen.add(key)
        out.append(row)
    return out


def _write_jsonl(path: Path, rows: list[dict[str, Any]]) -> None:
    path.parent.mkdir(parents=True, exist_ok=True)
    with path.open("w", encoding="utf-8") as f:
        for row in rows:
            f.write(json.dumps(row, ensure_ascii=False) + "\n")


def parse_args() -> argparse.Namespace:
    parser = argparse.ArgumentParser(description="Build preference alignment dataset.")
    parser.add_argument("--reports-glob", default="./eval/reports/eval-report-*.json")
    parser.add_argument("--feedback-jsonl", default="")
    parser.add_argument("--persona-sft-jsonl", default="./data/finetune_persona_sft/combined_train.jsonl")
    parser.add_argument("--out-dir", default="./data/finetune_persona_preference")
    parser.add_argument("--val-ratio", type=float, default=0.05)
    parser.add_argument("--seed", type=int, default=42)
    return parser.parse_args()


def main() -> None:
    args = parse_args()
    rows: list[dict[str, Any]] = []

    report_paths = [Path(p) for p in glob.glob(args.reports_glob)]
    for path in sorted(report_paths):
        rows.extend(_iter_report_rows(path))

    if args.feedback_jsonl:
        for row in _iter_jsonl(Path(args.feedback_jsonl)):
            normalized = _normalize_feedback_row(row)
            if normalized is not None:
                rows.append(normalized)

    if args.persona_sft_jsonl and Path(args.persona_sft_jsonl).exists():
        persona_rows = _iter_jsonl(Path(args.persona_sft_jsonl))
        for row in persona_rows:
            messages = row.get("messages", [])
            if len(messages) < 3:
                continue
            user = str(messages[-2].get("content", "")).strip()
            chosen = str(messages[-1].get("content", "")).strip()
            if not user or not chosen:
                continue
            rows.append(
                {
                    "prompt": user,
                    "chosen": chosen,
                    "rejected": "As an AI language model, I cannot provide meaningful personal support.",
                    "source": "synthetic:persona_sft_contrast",
                }
            )

    rows = _ensure_diverse_negatives(rows, seed=args.seed)
    rows = _dedupe(rows)
    random.Random(args.seed).shuffle(rows)

    if len(rows) < 20:
        raise RuntimeError(
            "Preference dataset too small (<20). Provide eval reports or feedback JSONL with prompt/chosen/rejected rows."
        )

    val_count = max(10, int(len(rows) * args.val_ratio))
    train_rows, val_rows = rows[val_count:], rows[:val_count]
    out_dir = Path(args.out_dir)

    train_path = out_dir / "combined_train.jsonl"
    val_path = out_dir / "combined_val.jsonl"
    stats_path = out_dir / "stats.json"

    formatted_train = [{**r, "system": DEFAULT_SYSTEM} for r in train_rows]
    formatted_val = [{**r, "system": DEFAULT_SYSTEM} for r in val_rows]
    _write_jsonl(train_path, formatted_train)
    _write_jsonl(val_path, formatted_val)

    source_counts: dict[str, int] = {}
    for row in rows:
        source_counts[row["source"]] = source_counts.get(row["source"], 0) + 1

    stats = {
        "total": len(rows),
        "train": len(formatted_train),
        "val": len(formatted_val),
        "source_counts": source_counts,
        "output_train": str(train_path),
        "output_val": str(val_path),
    }
    stats_path.write_text(json.dumps(stats, indent=2), encoding="utf-8")
    print(f"Wrote preference train: {train_path}")
    print(f"Wrote preference val:   {val_path}")
    print(f"Wrote stats:            {stats_path}")


if __name__ == "__main__":
    main()
