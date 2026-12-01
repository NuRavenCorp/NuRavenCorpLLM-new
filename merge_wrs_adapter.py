"""
merge_wrs_adapter.py — Merge qwen-agent-wiseravenshare PEFT adapter into base model.

Outputs a full model that can be:
  1. Served directly via Transformers (for eval/testing)
  2. Converted to GGUF for Ollama:
       pip install llama-cpp-python
       python -m llama_cpp.server.convert --model ./merged-wrs-agent --outfile ./gguf/wrs-agent.gguf --outtype q4_k_m

Usage:
    python merge_wrs_adapter.py [--adapter-dir ./qwen-agent-wiseravenshare]
                                [--output-dir ./merged-wrs-agent]
"""

from __future__ import annotations

import argparse
import json
import os
import sys
from pathlib import Path

os.environ.setdefault("WANDB_DISABLED", "1")
os.environ.setdefault("WANDB_MODE", "disabled")

import torch
from peft import PeftModel  # type: ignore[import]
from transformers import AutoModelForCausalLM, AutoTokenizer

BASE_MODEL_ID = "Qwen/Qwen2.5-Coder-7B-Instruct"


def parse_args() -> argparse.Namespace:
    p = argparse.ArgumentParser()
    p.add_argument("--adapter-dir", default="./qwen-agent-wiseravenshare")
    p.add_argument("--base-model-id", default=BASE_MODEL_ID)
    p.add_argument("--output-dir", default="./merged-wrs-agent")
    return p.parse_args()


def main() -> None:
    args = parse_args()
    adapter_path = Path(args.adapter_dir)
    output_path = Path(args.output_dir)

    if not adapter_path.exists():
        print(f"ERROR: adapter not found at {adapter_path}")
        sys.exit(1)

    device = "cuda" if torch.cuda.is_available() else "cpu"
    dtype = torch.bfloat16 if device == "cuda" else torch.float32
    print(f"Device: {device}  dtype: {dtype}", flush=True)

    print(f"Loading base: {args.base_model_id}", flush=True)
    base = AutoModelForCausalLM.from_pretrained(
        args.base_model_id,
        torch_dtype=dtype,
        device_map=None,
        low_cpu_mem_usage=True,
        trust_remote_code=True,
    ).to(device)

    print(f"Loading PEFT adapter: {adapter_path}", flush=True)
    model = PeftModel.from_pretrained(base, str(adapter_path))

    print("Merging adapter into base weights...", flush=True)
    model = model.merge_and_unload()

    print(f"Saving merged model to {output_path}", flush=True)
    output_path.mkdir(parents=True, exist_ok=True)
    model.save_pretrained(str(output_path))

    print("Saving tokenizer...", flush=True)
    tokenizer = AutoTokenizer.from_pretrained(str(adapter_path), trust_remote_code=True)
    tokenizer.save_pretrained(str(output_path))

    # Write a provenance manifest next to the merged model
    manifest = {
        "base_model_id": args.base_model_id,
        "adapter_dir": str(adapter_path.resolve()),
        "output_dir": str(output_path.resolve()),
        "eval_report": "eval/reports/eval-wrs-agent-compare-20261201-071319.json",
        "eval_summary": {
            "baseline_name_match_rate": 0.125,
            "adapter_name_match_rate": 0.625,
            "adapter_keyword_recall": 0.875,
            "verdict": "ADAPTER_WINS",
        },
        "merge_notes": (
            "To serve via Ollama: convert to GGUF with llama.cpp convert-hf-to-gguf.py "
            "then `ollama create wrs-agent -f Modelfile` where Modelfile points to the GGUF."
        ),
    }
    (output_path / "merge_manifest.json").write_text(
        json.dumps(manifest, indent=2), encoding="utf-8"
    )
    print("Done. Merged model saved.", flush=True)
    print(f"  Path: {output_path.resolve()}", flush=True)
    print("  To use with Ollama: convert to GGUF (see merge_manifest.json).", flush=True)


if __name__ == "__main__":
    main()
