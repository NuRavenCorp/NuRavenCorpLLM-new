from __future__ import annotations

import argparse
import itertools
import json
import math
import os
import subprocess
import sys
from pathlib import Path
from typing import Any


def parse_args() -> argparse.Namespace:
    parser = argparse.ArgumentParser(description="Hyperparameter sweep for preference alignment.")
    parser.add_argument("--mode", choices=["dpo", "orpo", "rlhf"], default="dpo",
                        help="Alignment method to sweep")
    parser.add_argument("--base-model", default="Qwen/Qwen2.5-0.5B-Instruct")
    parser.add_argument("--preference-dataset", required=True, help="JSONL with prompt/chosen/rejected")
    parser.add_argument("--eval-dataset", required=True, help="JSONL for evaluation")
    parser.add_argument("--sweep-dir", default="./sweep_results", help="Directory for sweep outputs")
    parser.add_argument("--max-steps", type=int, default=300, help="Steps per training run")
    parser.add_argument("--seed", type=int, default=42)
    parser.add_argument("--no-4bit", action="store_true")
    return parser.parse_args()


HYPERPARAM_GRID = {
    "dpo": {
        "learning_rate": [1e-5, 5e-5, 1e-4],
        "beta": [0.05, 0.1, 0.2],
        "batch_size": [1, 2],
        "grad_accum": [4, 8],
    },
    "orpo": {
        "learning_rate": [1e-4, 2e-4, 5e-4],
        "beta": [0.05, 0.1, 0.2],
        "sft_weight": [0.05, 0.1, 0.2],
        "batch_size": [1, 2],
        "grad_accum": [4, 8],
    },
    "rlhf": {
        "learning_rate": [1e-5, 5e-5],
        "beta": [0.05, 0.1],
        "batch_size": [1],
        "grad_accum": [8],
    },
}



def _build_train_cmd(
    script: str,
    mode: str,
    base_model: str,
    preference_dataset: str,
    output_dir: str,
    params: dict[str, Any],
    max_steps: int,
    seed: int,
    no_4bit: bool,
) -> list[str]:
    cmd = [
        sys.executable, script,
        "--model-id", base_model,
        "--preference-dataset", preference_dataset,
        "--output-dir", output_dir,
        "--max-steps", str(max_steps),
        "--seed", str(seed),
    ]
    if no_4bit:
        cmd.append("--no-4bit")

    if mode == "dpo":
        cmd += ["--learning-rate", str(params["learning_rate"]),
                "--beta", str(params["beta"]),
                "--batch-size", str(params["batch_size"]),
                "--grad-accum", str(params["grad_accum"])]
    elif mode == "orpo":
        cmd += ["--learning-rate", str(params["learning_rate"]),
                "--beta", str(params["beta"]),
                "--sft-weight", str(params["sft_weight"]),
                "--batch-size", str(params["batch_size"]),
                "--grad-accum", str(params["grad_accum"])]
    elif mode == "rlhf":
        cmd += ["--learning-rate", str(params["learning_rate"]),
                "--beta", str(params["beta"]),
                "--batch-size", str(params["batch_size"]),
                "--grad-accum", str(params["grad_accum"])]

    return cmd


def _build_eval_cmd(
    base_model: str,
    adapter: str,
    eval_dataset: str,
    output_file: str,
    no_4bit: bool,
) -> list[str]:
    return [
        sys.executable, "eval_preference_alignment.py",
        "--base-model", base_model,
        "--adapter", adapter,
        "--eval-dataset", eval_dataset,
        "--output-file", output_file,
    ] + (["--no-4bit"] if no_4bit else [])


def _make_combinations(grid: dict[str, list[Any]]) -> list[dict[str, Any]]:
    keys = list(grid.keys())
    values = list(grid.values())
    combos = []
    for combo in itertools.product(*values):
        combos.append(dict(zip(keys, combo)))
    return combos


def _train_script_for_mode(mode: str) -> str:
    return {
        "dpo": "train_preference_dpo.py",
        "orpo": "train_preference_orpo.py",
        "rlhf": "train_preference_rlhf.py",
    }[mode]


def main() -> None:
    args = parse_args()
    mode = args.mode

    grid = HYPERPARAM_GRID[mode]
    combinations = _make_combinations(grid)
    print(f"Sweep mode: {mode}")
    print(f"Total combinations: {len(combinations)}")

    sweep_dir = Path(args.sweep_dir)
    sweep_dir.mkdir(parents=True, exist_ok=True)

    script = _train_script_for_mode(mode)
    sweep_summary = []

    for idx, params in enumerate(combinations):
        run_name = f"{mode}_run_{idx:03d}"
        run_dir = sweep_dir / run_name
        run_dir.mkdir(parents=True, exist_ok=True)

        print(f"\n{'='*60}")
        print(f"Run {idx + 1}/{len(combinations)}: {run_name}")
        print(f"Params: {params}")
        print(f"{'='*60}")

        train_cmd = _build_train_cmd(
            script=script,
            mode=mode,
            base_model=args.base_model,
            preference_dataset=args.preference_dataset,
            output_dir=str(run_dir / "adapter"),
            params=params,
            max_steps=args.max_steps,
            seed=args.seed,
            no_4bit=args.no_4bit,
        )
        print(f"Training: {' '.join(train_cmd)}")
        train_result = subprocess.run(train_cmd, capture_output=True, text=True)

        if train_result.returncode != 0:
            print(f"TRAINING FAILED for {run_name}:")
            print(train_result.stderr[-2000:] if len(train_result.stderr) > 2000 else train_result.stderr)
            sweep_summary.append({
                "run": run_name,
                "params": params,
                "status": "failed",
                "stage": "training",
                "error": train_result.stderr[-500:] if train_result.stderr else "unknown",
            })
            continue

        eval_cmd = _build_eval_cmd(
            base_model=args.base_model,
            adapter=str(run_dir / "adapter"),
            eval_dataset=args.eval_dataset,
            output_file=str(run_dir / "eval_results.json"),
            no_4bit=args.no_4bit,
        )
        print(f"Evaluating: {' '.join(eval_cmd)}")
        eval_result = subprocess.run(eval_cmd, capture_output=True, text=True)

        if eval_result.returncode != 0:
            print(f"EVALUATION FAILED for {run_name}:")
            print(eval_result.stderr[-2000:] if len(eval_result.stderr) > 2000 else eval_result.stderr)
            sweep_summary.append({
                "run": run_name,
                "params": params,
                "status": "failed",
                "stage": "evaluation",
                "error": eval_result.stderr[-500:] if eval_result.stderr else "unknown",
            })
            continue

        eval_path = run_dir / "eval_results.json"
        if eval_path.exists():
            with eval_path.open("r", encoding="utf-8") as f:
                eval_data = json.load(f)
            summary = eval_data.get("summary", {})
            sweep_summary.append({
                "run": run_name,
                "params": params,
                "status": "completed",
                "chosen_win_rate": summary.get("chosen_win_rate", 0.0),
                "avg_helpfulness": summary.get("avg_helpfulness", 0.0),
                "avg_harmlessness": summary.get("avg_harmlessness", 0.0),
                "total_samples": summary.get("total_samples", 0),
            })
            print(f"Result: chosen_win_rate={summary.get('chosen_win_rate', 'N/A')} "
                  f"helpfulness={summary.get('avg_helpfulness', 'N/A')} "
                  f"harmlessness={summary.get('avg_harmlessness', 'N/A')}")
        else:
            sweep_summary.append({
                "run": run_name,
                "params": params,
                "status": "completed",
                "note": "eval results file not found",
            })

    summary_path = sweep_dir / "sweep_summary.json"
    with summary_path.open("w", encoding="utf-8") as f:
        json.dump(sweep_summary, f, indent=2)

    completed = [s for s in sweep_summary if s.get("status") == "completed"]
    if completed:
        ranked = sorted(completed, key=lambda x: x.get("chosen_win_rate", 0), reverse=True)
        print(f"\n{'='*60}")
        print(f"SWEEP RESULTS - ranked by chosen_win_rate")
        print(f"{'='*60}")
        for entry in ranked:
            print(f"{entry['run']}: win_rate={entry.get('chosen_win_rate', 'N/A')} "
                  f"helpfulness={entry.get('avg_helpfulness', 'N/A')} "
                  f"harmlessness={entry.get('avg_harmlessness', 'N/A')} "
                  f"params={entry['params']}")

        best = ranked[0]
        print(f"\nBest run: {best['run']} with chosen_win_rate={best.get('chosen_win_rate')}")
        print(f"Best params: {best['params']}")

    print(f"\nFull sweep summary saved to {summary_path}")


if __name__ == "__main__":
    main()