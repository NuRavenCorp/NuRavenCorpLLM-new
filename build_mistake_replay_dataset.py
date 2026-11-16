"""
Create a mistake-replay dataset from eval reports and optional manual feedback.

This lets the next SFT run explicitly learn from prior failures.
"""

from __future__ import annotations

import argparse
import glob
import json
from pathlib import Path
from typing import Any

SYSTEM_PROMPT = (
    "You are a reliable assistant. The previous answer was incorrect. "
    "Provide the corrected final answer only."
)


def _messages(prompt: str, bad_output: str, corrected_output: str) -> dict[str, Any]:
    user_content = prompt.strip()
    bad = (bad_output or "").strip()
    if bad:
        user_content = (
            f"{user_content}\n\n"
            f"Previous incorrect answer:\n{bad}\n\n"
            "Return the corrected answer."
        )
    return {
        "messages": [
            {"role": "system", "content": SYSTEM_PROMPT},
            {"role": "user", "content": user_content},
            {"role": "assistant", "content": corrected_output.strip()},
        ]
    }


def _extract_from_report(path: Path) -> list[dict[str, Any]]:
    obj = json.loads(path.read_text(encoding="utf-8"))
    details = obj.get("details", [])
    if not isinstance(details, list):
        return []

    out: list[dict[str, Any]] = []
    for row in details:
        if not isinstance(row, dict):
            continue
        prompt = str(row.get("prompt", "")).strip()
        reference = str(row.get("reference", "")).strip()
        generated = str(row.get("generated", "") or row.get("raw_output", "")).strip()
        if not prompt or not reference:
            continue

        had_error = row.get("error") is not None
        exact_match = bool(row.get("exact_match"))
        json_schema_ok = row.get("json_schema_ok")
        json_failed = (json_schema_ok is False)
        if not had_error and exact_match and not json_failed:
            continue

        out.append(_messages(prompt, generated, reference))
    return out


def _extract_manual_feedback(path: Path) -> list[dict[str, Any]]:
    out: list[dict[str, Any]] = []
    with path.open("r", encoding="utf-8") as f:
        for line in f:
            line = line.strip()
            if not line:
                continue
            row = json.loads(line)
            prompt = str(row.get("prompt", "")).strip()
            corrected = str(row.get("correct_output", "")).strip()
            bad = str(row.get("bad_output", "")).strip()
            if not prompt or not corrected:
                continue
            out.append(_messages(prompt, bad, corrected))
    return out


def _dedup(rows: list[dict[str, Any]]) -> list[dict[str, Any]]:
    seen: set[str] = set()
    out: list[dict[str, Any]] = []
    for row in rows:
        key = json.dumps(row, sort_keys=True, ensure_ascii=False)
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
    p = argparse.ArgumentParser(description="Build mistake-replay dataset from eval failures.")
    p.add_argument("--reports-glob", default="./eval/reports/eval-report-*.json")
    p.add_argument("--manual-feedback", default="", help="Optional JSONL with prompt/correct_output/bad_output.")
    p.add_argument("--out-dir", default="./data/finetune_mistake_replay")
    return p.parse_args()


def main() -> None:
    args = parse_args()
    rows: list[dict[str, Any]] = []
    report_paths = sorted(Path(p) for p in glob.glob(args.reports_glob))
    for report_path in report_paths:
        rows.extend(_extract_from_report(report_path))

    manual_path = Path(args.manual_feedback) if args.manual_feedback else None
    if manual_path and manual_path.exists():
        rows.extend(_extract_manual_feedback(manual_path))

    rows = _dedup(rows)
    out_dir = Path(args.out_dir)
    out_path = out_dir / "combined_train.jsonl"
    stats_path = out_dir / "stats.json"

    _write_jsonl(out_path, rows)
    stats = {
        "reports_scanned": len(report_paths),
        "manual_feedback_used": bool(manual_path and manual_path.exists()),
        "examples": len(rows),
        "output": str(out_path),
    }
    stats_path.write_text(json.dumps(stats, indent=2), encoding="utf-8")
    print(f"Wrote replay dataset: {out_path} ({len(rows)} examples)", flush=True)
    print(f"Wrote stats: {stats_path}", flush=True)


if __name__ == "__main__":
    main()

