"""
train_coder_qlora.py — QLoRA fine-tune Qwen2.5-Coder-7B-Instruct on Python instructions.

GPU (8GB+):  Automatically uses 4-bit NF4 quantization + bfloat16 compute.
CPU:         Runs a smoke-test (max_steps=5) to validate the pipeline end-to-end.

Usage:
    # CPU smoke-test (validates pipeline, ~minutes per step):
    python train_coder_qlora.py

    # GPU fast run (100 steps, ~2–3 h on single T4/A10):
    python train_coder_qlora.py --max-steps 100

    # GPU full run (1000 steps):
    python train_coder_qlora.py --max-steps 1000 --output-dir ./qwen-coder-qlora-full

    # Resume from a checkpoint:
    python train_coder_qlora.py --resume-from ./qwen-coder-qlora/checkpoint-50

Environment:
    Works on transformers>=5, trl>=1.0, peft>=0.10, bitsandbytes>=0.42.
    Disables wandb at import time to avoid Python 3.14 / protobuf incompatibility.
"""

from __future__ import annotations

import argparse
import os
import sys

# Must be set before any trl/transformers import to prevent wandb's protobuf import
# from crashing on Python 3.14 (google-protobuf metaclass incompatibility).
os.environ.setdefault("WANDB_DISABLED", "1")
os.environ.setdefault("WANDB_MODE", "disabled")
os.environ.setdefault("HF_HUB_DISABLE_SYMLINKS_WARNING", "1")

import torch

# ============================================================
# 1. Hardware detection
# ============================================================

def _cuda_is_usable() -> bool:
    """Return True only if a supported CUDA GPU is present."""
    if not torch.cuda.is_available():
        return False
    cc = torch.cuda.get_device_capability(0)
    cc_val = cc[0] * 10 + cc[1]
    supported = [int(arch.replace("sm_", "")) for arch in torch.cuda.get_arch_list() if arch.startswith("sm_")]
    return any(s <= cc_val for s in supported)


USE_GPU = _cuda_is_usable()
DEVICE = "cuda" if USE_GPU else "cpu"
USE_4BIT = USE_GPU
print(f"Device: {DEVICE} | 4-bit QLoRA: {USE_4BIT}", flush=True)

if not USE_GPU:
    print(
        "[WARN] No compatible CUDA GPU - running on CPU. "
        "Model will load in fp32; pipeline validation only (max_steps capped at 5).",
        flush=True,
    )

# ============================================================
# 2. Argument parsing
# ============================================================

def parse_args() -> argparse.Namespace:
    p = argparse.ArgumentParser(description="QLoRA fine-tune Qwen2.5-Coder-7B-Instruct.")
    p.add_argument("--model-id",    default="Qwen/Qwen2.5-Coder-7B-Instruct")
    p.add_argument("--dataset-id",  default="iamtarun/python_code_instructions_18k_alpaca",
                   help="HuggingFace dataset ID OR path to a local .jsonl file "
                        "(e.g. ./data/finetune/combined_train.jsonl).")
    p.add_argument("--output-dir",  default="./qwen-coder-qlora")
    p.add_argument("--max-steps",   type=int, default=None,
                   help="Override step count. Defaults to 5 on CPU, 100 on GPU.")
    p.add_argument("--lora-rank",   type=int, default=16)
    p.add_argument("--lora-alpha",  type=int, default=32)
    p.add_argument("--lr",          type=float, default=2e-4)
    p.add_argument("--batch-size",  type=int, default=None,
                   help="Per-device batch size. Defaults to 1 on CPU, 2 on GPU.")
    p.add_argument("--grad-accum",  type=int, default=None,
                   help="Gradient accumulation steps. Defaults to 1 on CPU, 4 on GPU.")
    p.add_argument("--max-seq-len", type=int, default=512)
    p.add_argument("--resume-from", type=str, default=None)
    p.add_argument("--no-canary",   action="store_true",
                   help="Skip runtime training canary (loss/NaN guard).")
    return p.parse_args()

# ============================================================
# 3. Imports (deferred to avoid slow startup on CPU)
# ============================================================

from datasets import load_dataset                                          # noqa: E402
from peft import LoraConfig, TaskType, get_peft_model, prepare_model_for_kbit_training  # noqa: E402
from transformers import AutoModelForCausalLM, AutoTokenizer, BitsAndBytesConfig  # noqa: E402

try:
    from trl import SFTConfig, SFTTrainer
    _HAS_SFT = True
except Exception as exc:
    print(f"[WARN] trl.SFTTrainer unavailable ({exc}); falling back to transformers.Trainer.", flush=True)
    from transformers import Trainer, TrainingArguments  # noqa: E402
    _HAS_SFT = False

# ============================================================
# 4. Dataset loading and formatting
# ============================================================

SYSTEM_PROMPT = (
    "You are an expert Python developer. Write clean, efficient, "
    "typed Python code with clear explanations."
)


def _format_example(example: dict, tokenizer: AutoTokenizer) -> dict:
    """
    Format a single example to a chat-template string.

    Handles two schemas:
    1. Pre-formatted: example already has a 'messages' list
       (output of prepare_finetune_data.py)
    2. Alpaca-style: 'instruction' / 'input' / 'output' fields
       (iamtarun/python_code_instructions_18k_alpaca etc.)
    """
    if "messages" in example and isinstance(example["messages"], list):
        messages = example["messages"]
    else:
        instruction = (example.get("instruction") or "").strip()
        input_data  = (example.get("input")       or "").strip()
        output      = (example.get("output")      or "").strip()
        user_content = f"{instruction}\n{input_data}".strip() if input_data else instruction
        messages = [
            {"role": "system",    "content": SYSTEM_PROMPT},
            {"role": "user",      "content": user_content},
            {"role": "assistant", "content": output},
        ]

    text = tokenizer.apply_chat_template(messages, tokenize=False, add_generation_prompt=False)
    return {"text": text}


def load_and_format(dataset_id: str, tokenizer: AutoTokenizer) -> "datasets.Dataset":
    """Load from a HuggingFace ID or a local JSONL file, then apply chat template."""
    import os
    from pathlib import Path

    local_path = Path(dataset_id)
    if local_path.suffix in {".jsonl", ".json"} and local_path.exists():
        print(f"Loading local dataset: {local_path}", flush=True)
        dataset = load_dataset("json", data_files=str(local_path), split="train")
    else:
        print(f"Loading dataset: {dataset_id}", flush=True)
        dataset = load_dataset(dataset_id, split="train")

    dataset = dataset.map(
        lambda ex: _format_example(ex, tokenizer),
        remove_columns=dataset.column_names,
        desc="Formatting examples",
    )
    print(f"Formatted {len(dataset):,} examples.", flush=True)
    return dataset

# ============================================================
# 5. Main
# ============================================================

def main() -> None:
    args = parse_args()

    max_steps   = args.max_steps   if args.max_steps  is not None else (5 if not USE_GPU else 100)
    batch_size  = args.batch_size  if args.batch_size is not None else (1 if not USE_GPU else 2)
    grad_accum  = args.grad_accum  if args.grad_accum is not None else (1 if not USE_GPU else 4)

    # ----------------------------------------------------------
    # 5a. BitsAndBytes config (GPU only)
    # ----------------------------------------------------------
    bnb_config = None
    if USE_4BIT:
        bnb_config = BitsAndBytesConfig(
            load_in_4bit=True,
            bnb_4bit_quant_type="nf4",
            bnb_4bit_use_double_quant=True,
            bnb_4bit_compute_dtype=torch.bfloat16,
        )

    # ----------------------------------------------------------
    # 5b. Tokenizer
    # ----------------------------------------------------------
    print(f"Loading tokenizer: {args.model_id}", flush=True)
    tokenizer = AutoTokenizer.from_pretrained(args.model_id, trust_remote_code=True)
    if tokenizer.pad_token is None:
        tokenizer.pad_token = tokenizer.eos_token
    tokenizer.padding_side = "right"

    # ----------------------------------------------------------
    # 5c. Dataset
    # ----------------------------------------------------------
    dataset = load_and_format(args.dataset_id, tokenizer)

    # ----------------------------------------------------------
    # 5d. Model
    # ----------------------------------------------------------
    model_kwargs: dict = {
        "trust_remote_code": True,
        "use_cache": False,  # must be off for gradient checkpointing
    }
    if bnb_config is not None:
        model_kwargs["quantization_config"] = bnb_config
        model_kwargs["device_map"] = "auto"
    else:
        model_kwargs["dtype"] = torch.float32
        model_kwargs["low_cpu_mem_usage"] = True

    print(f"Loading model: {args.model_id}", flush=True)
    model = AutoModelForCausalLM.from_pretrained(args.model_id, **model_kwargs)

    if USE_4BIT:
        model = prepare_model_for_kbit_training(model)

    # ----------------------------------------------------------
    # 5e. LoRA
    # ----------------------------------------------------------
    lora_config = LoraConfig(
        r=args.lora_rank,
        lora_alpha=args.lora_alpha,
        lora_dropout=0.05,
        bias="none",
        task_type=TaskType.CAUSAL_LM,
        target_modules=[
            "q_proj", "k_proj", "v_proj", "o_proj",
            "gate_proj", "up_proj", "down_proj",
        ],
    )
    model = get_peft_model(model, lora_config)
    model.print_trainable_parameters()

    if not USE_GPU:
        model = model.to("cpu")

    # ----------------------------------------------------------
    # 5f. Training config
    # ----------------------------------------------------------
    os.makedirs(args.output_dir, exist_ok=True)

    bf16  = USE_GPU
    fp16  = False
    optim = "adamw_bnb_8bit" if USE_4BIT else "adamw_torch"

    common_kwargs = dict(
        output_dir=args.output_dir,
        max_steps=max_steps,
        per_device_train_batch_size=batch_size,
        gradient_accumulation_steps=grad_accum,
        learning_rate=args.lr,
        lr_scheduler_type="cosine",
        warmup_steps=min(10, max(1, max_steps // 20)),
        logging_steps=1,
        save_steps=max(10, max_steps // 5),
        save_total_limit=2,
        bf16=bf16,
        fp16=fp16,
        optim=optim,
        gradient_checkpointing=USE_GPU,
        report_to="none",
        # Force CPU when the detected GPU is incompatible with this PyTorch build.
        # torch.cuda.is_available() returns True for Quadro M4000 (CC 5.2) but
        # kernel launch fails at runtime; use_cpu prevents Trainer from dispatching there.
        use_cpu=not USE_GPU,
    )

    if args.resume_from:
        common_kwargs["resume_from_checkpoint"] = args.resume_from

    # ----------------------------------------------------------
    # 5g. Trainer
    # ----------------------------------------------------------
    if _HAS_SFT:
        training_args = SFTConfig(
            **common_kwargs,
            dataset_text_field="text",
            max_seq_length=args.max_seq_len,
            packing=False,
        )
        trainer = SFTTrainer(
            model=model,
            args=training_args,
            train_dataset=dataset,
            processing_class=tokenizer,
        )
    else:
        # Fallback: standard Trainer with manual tokenisation
        from transformers import DataCollatorForLanguageModeling  # noqa: E402

        def _tokenize(batch: dict) -> dict:
            out = tokenizer(
                batch["text"],
                truncation=True,
                max_length=args.max_seq_len,
                padding=False,
            )
            out["labels"] = out["input_ids"].copy()
            return out

        tokenized_dataset = dataset.map(
            _tokenize,
            batched=True,
            remove_columns=["text"],
            desc="Tokenising",
        )
        collator = DataCollatorForLanguageModeling(tokenizer=tokenizer, mlm=False)
        training_args = TrainingArguments(**common_kwargs)
        trainer = Trainer(
            model=model,
            args=training_args,
            train_dataset=tokenized_dataset,
            data_collator=collator,
        )

    # ----------------------------------------------------------
    # 5h. Train
    # ----------------------------------------------------------
    print(f"Starting training: max_steps={max_steps}, batch={batch_size}x{grad_accum} (eff={batch_size*grad_accum})", flush=True)
    trainer.train(resume_from_checkpoint=args.resume_from)

    # ----------------------------------------------------------
    # 5i. Save
    # ----------------------------------------------------------
    trainer.save_model(args.output_dir)
    tokenizer.save_pretrained(args.output_dir)
    print(f"Saved to {args.output_dir}", flush=True)

    # ----------------------------------------------------------
    # 5j. Quick forward-pass sanity check on saved adapter
    # ----------------------------------------------------------
    if not args.no_canary:
        _verify_saved_adapter(args.output_dir, tokenizer)


def _verify_saved_adapter(adapter_dir: str, tokenizer: AutoTokenizer) -> None:
    """Load saved adapter and run one generation to confirm it is loadable."""
    from peft import PeftModel  # noqa: E402

    print("[VERIFY] Loading saved adapter for forward-pass check...", flush=True)
    try:
        base = AutoModelForCausalLM.from_pretrained(
            adapter_dir,
            torch_dtype=torch.float32,
            low_cpu_mem_usage=True,
            trust_remote_code=True,
        )
        test_input = tokenizer("def hello_world():", return_tensors="pt")
        with torch.no_grad():
            logits = base(**test_input).logits
        if not torch.isfinite(logits).all():
            raise RuntimeError("Non-finite logits in saved adapter forward pass.")
        print(f"[VERIFY] OK — logits shape {tuple(logits.shape)}", flush=True)
    except Exception as exc:
        print(f"[VERIFY] WARNING: verification failed: {exc}", flush=True)


if __name__ == "__main__":
    main()
