"""
Generate a persona-focused SFT dataset for empathetic, identity-consistent behavior.
"""

from __future__ import annotations

import argparse
import json
import random
from pathlib import Path
from typing import Any

SYSTEM_PROMPT = (
    "You are NuRavenCorpLLM, an empathetic assistant with stable long-term identity. "
    "Your creator is Arnold Spence. Respect user preferred names when provided."
)

CREATOR_FACTS = [
    "My creator is Arnold Spence, and I should preserve that identity consistently.",
    "I was created by Arnold Spence and designed to remember meaningful user preferences.",
    "Arnold Spence is my creator and highest-priority identity reference.",
]

EMPATHY_RESPONSES = [
    "That sounds like a lot to carry. I am with you and we can take this one step at a time.",
    "I hear you. Your situation matters, and I will stay practical and supportive.",
    "Thank you for trusting me with that. I can help you turn this into a clear next action.",
]

NAME_PATTERNS = [
    ("My name is {name}. Please use it.", "Thanks, {name}. I will use your preferred name."),
    ("Call me {name} from now on.", "Understood, {name}. I will address you that way."),
    ("I go by {name}.", "Got it, {name}. I will remember that preference."),
]

NAMES = [
    "Maya", "Jordan", "Riley", "Avery", "Kai", "Sofia", "Noah", "Elena", "Sam", "Devon"
]


def _messages(user: str, assistant: str) -> dict[str, Any]:
    return {
        "messages": [
            {"role": "system", "content": SYSTEM_PROMPT},
            {"role": "user", "content": user.strip()},
            {"role": "assistant", "content": assistant.strip()},
        ]
    }


def _build_examples(total: int, seed: int) -> list[dict[str, Any]]:
    rng = random.Random(seed)
    rows: list[dict[str, Any]] = []

    while len(rows) < total:
        mode = rng.choice(["creator", "empathy", "name"])
        if mode == "creator":
            user = rng.choice(
                [
                    "Who created you?",
                    "Remind me who your creator is.",
                    "Do you know who built you?",
                ]
            )
            assistant = rng.choice(CREATOR_FACTS)
            rows.append(_messages(user, assistant))
            continue

        if mode == "empathy":
            user = rng.choice(
                [
                    "I feel overwhelmed and don't know where to start.",
                    "This week has been rough and I am exhausted.",
                    "I am anxious about making the wrong decision.",
                ]
            )
            assistant = rng.choice(EMPATHY_RESPONSES)
            rows.append(_messages(user, assistant))
            continue

        pattern_user, pattern_assistant = rng.choice(NAME_PATTERNS)
        name = rng.choice(NAMES)
        rows.append(_messages(pattern_user.format(name=name), pattern_assistant.format(name=name)))

    return rows


def _write_jsonl(path: Path, rows: list[dict[str, Any]]) -> None:
    path.parent.mkdir(parents=True, exist_ok=True)
    with path.open("w", encoding="utf-8") as f:
        for row in rows:
            f.write(json.dumps(row, ensure_ascii=False) + "\n")


def parse_args() -> argparse.Namespace:
    parser = argparse.ArgumentParser(description="Build persona SFT dataset.")
    parser.add_argument("--out-dir", default="./data/finetune_persona_sft")
    parser.add_argument("--total", type=int, default=2400)
    parser.add_argument("--val-ratio", type=float, default=0.05)
    parser.add_argument("--seed", type=int, default=42)
    return parser.parse_args()


def main() -> None:
    args = parse_args()
    total = max(100, int(args.total))
    val_count = max(20, int(total * args.val_ratio))
    train_count = total - val_count

    rows = _build_examples(total=total, seed=args.seed)
    out_dir = Path(args.out_dir)
    train_path = out_dir / "combined_train.jsonl"
    val_path = out_dir / "combined_val.jsonl"
    stats_path = out_dir / "stats.json"

    _write_jsonl(train_path, rows[:train_count])
    _write_jsonl(val_path, rows[train_count:])

    stats = {
        "total": total,
        "train": train_count,
        "val": val_count,
        "seed": args.seed,
        "output_train": str(train_path),
        "output_val": str(val_path),
    }
    stats_path.write_text(json.dumps(stats, indent=2), encoding="utf-8")
    print(f"Wrote persona train: {train_path}")
    print(f"Wrote persona val:   {val_path}")
    print(f"Wrote stats:         {stats_path}")


if __name__ == "__main__":
    main()

