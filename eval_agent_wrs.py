"""
eval_agent_wrs.py — Evaluate a WiseRavenShare agent adapter on tool-call tasks.

Metrics:
    name_match          fraction where the model chose the correct tool name
    keyword_recall      fraction of reference keywords present in output
    json_valid          fraction of outputs that parse as valid JSON objects
    json_schema_pass    fraction with required keys {name, arguments} present

Usage:
    # Adapter eval (compare against reference):
    python eval_agent_wrs.py --adapter-dir ./qwen-agent-wiseravenshare

    # Baseline (no adapter):
    python eval_agent_wrs.py --no-adapter

    # Compare both and write report:
    python eval_agent_wrs.py --compare
"""

from __future__ import annotations

import argparse
import ast
import json
import os
import re
import sys
import time
from pathlib import Path
from typing import Any

os.environ.setdefault("WANDB_DISABLED", "1")
os.environ.setdefault("WANDB_MODE", "disabled")
os.environ.setdefault("HF_HUB_DISABLE_SYMLINKS_WARNING", "1")

import torch
from transformers import AutoModelForCausalLM, AutoTokenizer

GOLDEN_SET = Path(__file__).parent / "eval" / "golden_set_wiseravenshare_tools.jsonl"
BASE_MODEL_ID = "Qwen/Qwen2.5-Coder-7B-Instruct"
SYSTEM_PROMPT = (
    "You are the WiseRavenShare AI control plane. "
    "When the user requests an action, return ONLY strict JSON "
    "with keys 'name' and 'arguments' matching one available tool. "
    "Do not add any explanation or prose."
)
REQUIRED_KEYS = ["name", "arguments"]


# ============================================================
# 1. CLI
# ============================================================

def parse_args() -> argparse.Namespace:
    p = argparse.ArgumentParser()
    p.add_argument("--adapter-dir", default="./qwen-agent-wiseravenshare")
    p.add_argument("--base-model-id", default=BASE_MODEL_ID)
    p.add_argument("--no-adapter", action="store_true",
                   help="Evaluate raw base model without adapter.")
    p.add_argument("--compare", action="store_true",
                   help="Run both baseline and adapter and emit delta report.")
    p.add_argument("--max-new-tokens", type=int, default=256)
    p.add_argument("--temperature", type=float, default=0.1)
    p.add_argument("--output-dir", default="eval/reports")
    return p.parse_args()


# ============================================================
# 2. Dataset
# ============================================================

def load_golden(path: Path) -> list[dict[str, Any]]:
    rows = []
    with path.open("r", encoding="utf-8") as fh:
        for line in fh:
            line = line.strip()
            if line:
                rows.append(json.loads(line))
    if not rows:
        raise ValueError(f"Golden set empty: {path}")
    return rows


# ============================================================
# 3. Scoring helpers
# ============================================================

def normalize(text: str) -> str:
    return re.sub(r"\s+", " ", text.lower().strip())


def extract_json(text: str) -> dict | None:
    """Extract the first JSON object from text, tolerating markdown fences."""
    # 1. Try markdown fence
    fence = re.search(r"```(?:json)?\s*(.*?)```", text, re.DOTALL | re.IGNORECASE)
    candidate = fence.group(1).strip() if fence else text.strip()

    # 2. Try braces span
    if not (candidate.startswith("{") and candidate.endswith("}")):
        first = candidate.find("{")
        last = candidate.rfind("}")
        if first != -1 and last > first:
            candidate = candidate[first:last + 1]

    try:
        parsed = json.loads(candidate)
        return parsed if isinstance(parsed, dict) else None
    except json.JSONDecodeError:
        return None


def score_row(generated: str, row: dict[str, Any]) -> dict[str, Any]:
    reference = row.get("reference", "")
    keywords = row.get("keywords", [])
    ref_obj = extract_json(reference)
    ref_name = (ref_obj or {}).get("name", "").lower()

    gen_obj = extract_json(generated)
    gen_name = (gen_obj or {}).get("name", "").lower() if gen_obj else ""

    # keyword_recall on raw text
    haystack = normalize(generated)
    kw_recall = sum(1 for kw in keywords if normalize(kw) in haystack) / len(keywords) if keywords else 1.0

    name_match = int(gen_name == ref_name) if ref_name else None
    json_valid = int(gen_obj is not None)
    schema_ok = int(all(k in (gen_obj or {}) for k in REQUIRED_KEYS))

    return {
        "id": row["id"],
        "prompt": row["prompt"],
        "reference": reference,
        "generated": generated,
        "ref_name": ref_name,
        "gen_name": gen_name,
        "name_match": name_match,
        "json_valid": json_valid,
        "json_schema_pass": schema_ok,
        "keyword_recall": round(kw_recall, 4),
    }


# ============================================================
# 4. Model loading
# ============================================================

def _cuda_ok() -> bool:
    if not torch.cuda.is_available():
        return False
    cc = torch.cuda.get_device_capability(0)
    cc_val = cc[0] * 10 + cc[1]
    supported = [int(a.replace("sm_", "")) for a in torch.cuda.get_arch_list() if a.startswith("sm_")]
    return any(s <= cc_val for s in supported)


def load_model_and_tokenizer(adapter_dir: str | None, base_model_id: str, device: str):
    """
    If adapter_dir contains adapter_config.json → load as PEFT adapter over base.
    Otherwise → load adapter_dir directly (merged model).
    No adapter → load base_model_id only.
    """
    use_peft = False
    if adapter_dir:
        cfg_path = Path(adapter_dir) / "adapter_config.json"
        use_peft = cfg_path.exists()

    dtype = torch.bfloat16 if device == "cuda" else torch.float32

    if adapter_dir and use_peft:
        print(f"  Loading base: {base_model_id}", flush=True)
        from peft import PeftModel  # type: ignore[import]
        base = AutoModelForCausalLM.from_pretrained(
            base_model_id,
            torch_dtype=dtype,
            device_map=None,
            low_cpu_mem_usage=True,
            trust_remote_code=True,
        ).to(device)
        print(f"  Loading PEFT adapter: {adapter_dir}", flush=True)
        model = PeftModel.from_pretrained(base, adapter_dir)
        tokenizer = AutoTokenizer.from_pretrained(adapter_dir, trust_remote_code=True)
    elif adapter_dir and not use_peft:
        print(f"  Loading merged model: {adapter_dir}", flush=True)
        model = AutoModelForCausalLM.from_pretrained(
            adapter_dir,
            torch_dtype=dtype,
            device_map=None,
            low_cpu_mem_usage=True,
            trust_remote_code=True,
        ).to(device)
        tokenizer = AutoTokenizer.from_pretrained(adapter_dir, trust_remote_code=True)
    else:
        print(f"  Loading base (no adapter): {base_model_id}", flush=True)
        model = AutoModelForCausalLM.from_pretrained(
            base_model_id,
            torch_dtype=dtype,
            device_map=None,
            low_cpu_mem_usage=True,
            trust_remote_code=True,
        ).to(device)
        tokenizer = AutoTokenizer.from_pretrained(base_model_id, trust_remote_code=True)

    if tokenizer.pad_token is None:
        tokenizer.pad_token = tokenizer.eos_token

    model.eval()
    return model, tokenizer


# ============================================================
# 5. Inference
# ============================================================

def run_inference(model, tokenizer, row: dict, device: str, max_new_tokens: int, temperature: float) -> tuple[str, float]:
    messages = [
        {"role": "system", "content": SYSTEM_PROMPT},
        {"role": "user", "content": row["prompt"]},
    ]

    # Use apply_chat_template if available (Qwen2.5-Instruct supports it)
    try:
        text = tokenizer.apply_chat_template(
            messages,
            tokenize=False,
            add_generation_prompt=True,
        )
    except Exception:
        text = f"[INST] {SYSTEM_PROMPT}\n\n{row['prompt']} [/INST]"

    inputs = tokenizer(text, return_tensors="pt").to(device)
    t0 = time.monotonic()
    with torch.no_grad():
        output_ids = model.generate(
            **inputs,
            max_new_tokens=max_new_tokens,
            temperature=temperature,
            do_sample=temperature > 0,
            pad_token_id=tokenizer.eos_token_id,
            eos_token_id=tokenizer.eos_token_id,
        )
    elapsed = time.monotonic() - t0

    # Decode only the new tokens
    new_ids = output_ids[0][inputs["input_ids"].shape[1]:]
    generated = tokenizer.decode(new_ids, skip_special_tokens=True)
    return generated.strip(), round(elapsed, 2)


# ============================================================
# 6. Full evaluation run
# ============================================================

def evaluate(
    adapter_dir: str | None,
    base_model_id: str,
    golden_rows: list[dict],
    max_new_tokens: int,
    temperature: float,
    label: str,
) -> dict[str, Any]:
    device = "cuda" if _cuda_ok() else "cpu"
    print(f"\n[{label}] Device: {device}", flush=True)

    model, tokenizer = load_model_and_tokenizer(adapter_dir, base_model_id, device)

    results = []
    for i, row in enumerate(golden_rows):
        print(f"  [{i+1}/{len(golden_rows)}] {row['id']} ...", end=" ", flush=True)
        generated, elapsed = run_inference(model, tokenizer, row, device, max_new_tokens, temperature)
        scored = score_row(generated, row)
        scored["elapsed_s"] = elapsed
        results.append(scored)

        status = "NAME_OK" if scored["name_match"] else ("JSON_OK" if scored["json_valid"] else "FAIL")
        print(f"{status}  ({elapsed:.1f}s)", flush=True)

    del model
    if device == "cuda":
        torch.cuda.empty_cache()

    n = len(results)
    name_matches = [r["name_match"] for r in results if r["name_match"] is not None]
    summary = {
        "label": label,
        "n": n,
        "name_match_rate": round(sum(name_matches) / len(name_matches), 4) if name_matches else None,
        "json_valid_rate": round(sum(r["json_valid"] for r in results) / n, 4),
        "json_schema_pass_rate": round(sum(r["json_schema_pass"] for r in results) / n, 4),
        "avg_keyword_recall": round(sum(r["keyword_recall"] for r in results) / n, 4),
    }

    print(f"\n[{label}] Summary:")
    for k, v in summary.items():
        if k not in ("label", "n"):
            print(f"  {k}: {v}")

    return {"summary": summary, "details": results}


# ============================================================
# 7. Main
# ============================================================

def main() -> None:
    args = parse_args()
    golden = load_golden(GOLDEN_SET)
    print(f"Loaded {len(golden)} golden cases from {GOLDEN_SET}")

    out_dir = Path(args.output_dir)
    out_dir.mkdir(parents=True, exist_ok=True)
    ts = time.strftime("%Y%m%d-%H%M%S")

    if args.compare:
        # Run baseline first (lighter), then adapter
        baseline = evaluate(
            adapter_dir=None,
            base_model_id=args.base_model_id,
            golden_rows=golden,
            max_new_tokens=args.max_new_tokens,
            temperature=args.temperature,
            label="baseline",
        )
        adapter = evaluate(
            adapter_dir=args.adapter_dir,
            base_model_id=args.base_model_id,
            golden_rows=golden,
            max_new_tokens=args.max_new_tokens,
            temperature=args.temperature,
            label="adapter",
        )

        # Delta
        b = baseline["summary"]
        a = adapter["summary"]
        delta = {
            "name_match_rate_delta": round((a["name_match_rate"] or 0) - (b["name_match_rate"] or 0), 4),
            "json_valid_rate_delta": round(a["json_valid_rate"] - b["json_valid_rate"], 4),
            "json_schema_pass_rate_delta": round(a["json_schema_pass_rate"] - b["json_schema_pass_rate"], 4),
            "avg_keyword_recall_delta": round(a["avg_keyword_recall"] - b["avg_keyword_recall"], 4),
            "verdict": "ADAPTER_WINS" if (a["name_match_rate"] or 0) > (b["name_match_rate"] or 0) else
                       "TIE" if (a["name_match_rate"] or 0) == (b["name_match_rate"] or 0) else "BASELINE_WINS",
        }

        print("\n=== DELTA (adapter - baseline) ===")
        for k, v in delta.items():
            print(f"  {k}: {v}")

        report = {
            "timestamp": ts,
            "adapter_dir": args.adapter_dir,
            "base_model_id": args.base_model_id,
            "baseline": baseline,
            "adapter": adapter,
            "delta": delta,
        }
        out_path = out_dir / f"eval-wrs-agent-compare-{ts}.json"

    else:
        label = "baseline" if args.no_adapter else "adapter"
        adapter_dir = None if args.no_adapter else args.adapter_dir
        result = evaluate(
            adapter_dir=adapter_dir,
            base_model_id=args.base_model_id,
            golden_rows=golden,
            max_new_tokens=args.max_new_tokens,
            temperature=args.temperature,
            label=label,
        )
        report = {"timestamp": ts, "adapter_dir": adapter_dir, **result}
        out_path = out_dir / f"eval-wrs-agent-{label}-{ts}.json"

    out_path.write_text(json.dumps(report, indent=2), encoding="utf-8")
    print(f"\nReport written to {out_path}")


if __name__ == "__main__":
    main()
