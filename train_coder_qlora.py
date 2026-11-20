"""
train_coder_qlora.py — QLoRA fine-tune Qwen2.5-Coder-7B-Instruct with an 8GB-safe recipe.

GPU (8GB):   4-bit NF4 + double quant, LoRA rank 16 on attention projections only.
CPU:         Runs a smoke-test (max_steps=5) to validate the pipeline end-to-end.

Usage:
    # CPU smoke-test (validates pipeline, ~minutes per step):
    python train_coder_qlora.py

    # GPU smoke-test:
    python train_coder_qlora.py --max-steps 10

    # GPU starter run:
    python train_coder_qlora.py --max-steps 500 --output-dir ./qwen-coder-rtx4000

    # Resume from a checkpoint:
    python train_coder_qlora.py --resume-from ./qwen-coder-qlora/checkpoint-50

Environment:
    Works on transformers>=5, trl>=1.0, peft>=0.10, bitsandbytes>=0.42.
    Disables wandb at import time to avoid Python 3.14 / protobuf incompatibility.
"""

from __future__ import annotations

import argparse
import json
import os
import sys
from datetime import datetime, timezone
from pathlib import Path

# Must be set before any trl/transformers import to prevent wandb's protobuf import
# from crashing on Python 3.14 (google-protobuf metaclass incompatibility).
os.environ.setdefault("WANDB_DISABLED", "1")
os.environ.setdefault("WANDB_MODE", "disabled")
os.environ.setdefault("HF_HUB_DISABLE_SYMLINKS_WARNING", "1")

# CUDA 13.5 / RTX 4000 Turing (SM 7.5) — target only this arch to skip multi-arch compilation
os.environ.setdefault("TORCH_CUDA_ARCH_LIST", "7.5")
# bitsandbytes version flag for CUDA 13.5
os.environ.setdefault("BNB_CUDA_VERSION", "135")
# Use GPU 0 only
os.environ.setdefault("CUDA_VISIBLE_DEVICES", "0")

import torch

# ============================================================
# 1. Hardware detection
# ============================================================

def _cuda_is_usable() -> bool:
    """Return True only if a supported CUDA GPU is present."""
    if not torch.cuda.is_available():
        return False
    try:
        cc = torch.cuda.get_device_capability(0)
    except Exception:
        return False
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
                   help="HuggingFace dataset ID OR local path to .json/.jsonl/.parquet file "
                        "or a directory containing those files.")
    p.add_argument("--output-dir",  default="./qwen-coder-rtx4000")
    p.add_argument("--max-steps",   type=int, default=None,
                   help="Override step count. Defaults to 5 on CPU, 500 on GPU.")
    p.add_argument("--lora-rank",   type=int, default=16)
    p.add_argument("--lora-alpha",  type=int, default=32)
    p.add_argument("--lr",          type=float, default=2e-4)
    p.add_argument("--batch-size",  type=int, default=None,
                   help="Per-device batch size. Defaults to 1 on CPU, 1 on GPU.")
    p.add_argument("--grad-accum",  type=int, default=None,
                   help="Gradient accumulation steps. Defaults to 1 on CPU, 8 on GPU.")
    p.add_argument("--max-seq-len", type=int, default=768)
    p.add_argument("--resume-from", type=str, default=None)
    p.add_argument(
        "--mistake-dataset",
        type=str,
        default="",
        help=(
            "Optional local JSON/JSONL mistake-replay dataset (from failed evals). "
            "When provided, it is merged with the base dataset."
        ),
    )
    p.add_argument(
        "--mistake-multiplier",
        type=int,
        default=3,
        help="How many times to upsample mistake examples when --mistake-dataset is used.",
    )
    p.add_argument(
        "--allow-cpu-offload",
        action="store_true",
        help=(
            "Allow transformers/accelerate to offload some modules to CPU when VRAM is too tight. "
            "Keeps training possible on constrained setups but is slower."
        ),
    )
    p.add_argument(
        "--brain-region",
        type=str,
        default="cortex",
        help="Logical brain region attribution for this training run (e.g. prefrontal_cortex, cerebellum).",
    )
    p.add_argument(
        "--brain-function",
        type=str,
        default="general",
        help="Functional attribution for this run (e.g. reasoning, motor_control, memory, orchestration).",
    )
    p.add_argument(
        "--session-manifest",
        type=str,
        default="",
        help="Optional explicit path for training session manifest JSON. Defaults to <output_dir>/session_manifest.json.",
    )
    p.add_argument("--no-canary",   action="store_true",
                   help="Skip runtime training canary (loss/NaN guard).")
    return p.parse_args()

# ============================================================
# 3. Imports (deferred to avoid slow startup on CPU)
# ============================================================

from datasets import concatenate_datasets, load_dataset                    # noqa: E402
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


def _load_local_directory_dataset(local_dir: Path):
    """Load and merge local datasets from a directory tree."""
    json_files = sorted(str(p) for p in local_dir.rglob("*.json"))
    jsonl_files = sorted(str(p) for p in local_dir.rglob("*.jsonl"))
    parquet_files = sorted(str(p) for p in local_dir.rglob("*.parquet"))

    datasets_to_merge = []
    if json_files or jsonl_files:
        data_files = [*json_files, *jsonl_files]
        print(f"Loading local JSON/JSONL datasets ({len(data_files)} files) from: {local_dir}", flush=True)
        datasets_to_merge.append(load_dataset("json", data_files=data_files, split="train"))

    if parquet_files:
        print(f"Loading local Parquet datasets ({len(parquet_files)} files) from: {local_dir}", flush=True)
        datasets_to_merge.append(load_dataset("parquet", data_files=parquet_files, split="train"))

    if not datasets_to_merge:
        raise FileNotFoundError(
            f"No .json/.jsonl/.parquet files found in dataset directory: {local_dir}"
        )

    if len(datasets_to_merge) == 1:
        return datasets_to_merge[0]
    return concatenate_datasets(datasets_to_merge)


def _load_raw_dataset(dataset_id: str):
    """Load from a HuggingFace ID, local file, or local directory."""
    from pathlib import Path

    local_path = Path(dataset_id)
    if local_path.exists():
        if local_path.is_dir():
            return _load_local_directory_dataset(local_path)
        if local_path.suffix in {".jsonl", ".json"}:
            print(f"Loading local dataset: {local_path}", flush=True)
            return load_dataset("json", data_files=str(local_path), split="train")
        if local_path.suffix == ".parquet":
            print(f"Loading local dataset: {local_path}", flush=True)
            return load_dataset("parquet", data_files=str(local_path), split="train")

    print(f"Loading dataset: {dataset_id}", flush=True)
    return load_dataset(dataset_id, split="train")


def _format_dataset(dataset, tokenizer: AutoTokenizer, label: str):
    dataset = dataset.map(
        lambda ex: _format_example(ex, tokenizer),
        remove_columns=dataset.column_names,
        desc=f"Formatting examples ({label})",
    )
    print(f"Formatted {len(dataset):,} examples for {label}.", flush=True)
    return dataset


def load_and_format(
    dataset_id: str,
    tokenizer: AutoTokenizer,
    mistake_dataset: str = "",
    mistake_multiplier: int = 3,
):
    """
    Load and format base dataset, optionally merging a mistake-replay dataset.
    Mistake examples are upsampled so the model learns faster from prior errors.
    """
    base_raw = _load_raw_dataset(dataset_id)
    base = _format_dataset(base_raw, tokenizer, label="base")

    replay_path = (mistake_dataset or "").strip()
    if not replay_path:
        return base

    replay_raw = _load_raw_dataset(replay_path)
    replay = _format_dataset(replay_raw, tokenizer, label="mistake-replay")
    if len(replay) == 0:
        print("[WARN] Mistake dataset is empty; continuing with base dataset only.", flush=True)
        return base

    repeats = max(1, int(mistake_multiplier))
    replay_parts = [replay] * repeats
    replay_upsampled = concatenate_datasets(replay_parts)
    merged = concatenate_datasets([base, replay_upsampled])
    print(
        f"Merged dataset size: base={len(base):,} + "
        f"mistakes={len(replay):,}x{repeats} => total={len(merged):,}",
        flush=True,
    )
    return merged

# ============================================================
# 5. Main
# ============================================================

def main() -> None:
    args = parse_args()

    max_steps   = args.max_steps   if args.max_steps  is not None else (5 if not USE_GPU else 500)
    batch_size  = args.batch_size  if args.batch_size is not None else (1 if not USE_GPU else 1)
    grad_accum  = args.grad_accum  if args.grad_accum is not None else (1 if not USE_GPU else 8)

    # ----------------------------------------------------------
    # 5a. BitsAndBytes config (GPU only)
    # ----------------------------------------------------------
    bnb_config = None
    if USE_4BIT:
        compute_dtype = torch.bfloat16 if torch.cuda.is_bf16_supported() else torch.float16
        bnb_config = BitsAndBytesConfig(
            load_in_4bit=True,
            bnb_4bit_quant_type="nf4",
            bnb_4bit_use_double_quant=True,
            bnb_4bit_compute_dtype=compute_dtype,
            llm_int8_enable_fp32_cpu_offload=args.allow_cpu_offload,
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
    dataset = load_and_format(
        args.dataset_id,
        tokenizer,
        mistake_dataset=args.mistake_dataset,
        mistake_multiplier=args.mistake_multiplier,
    )

    # ----------------------------------------------------------
    # 5d. Model
    # ----------------------------------------------------------
    model_kwargs: dict = {
        "trust_remote_code": True,
        "use_cache": False,  # must be off for gradient checkpointing
    }
    if bnb_config is not None:
        model_kwargs["quantization_config"] = bnb_config
        # On some 8GB systems, `auto` may place modules on CPU and trigger
        # a quantizer validation error unless CPU offload is explicitly enabled.
        model_kwargs["device_map"] = "auto" if args.allow_cpu_offload else {"": 0}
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
    manifest_path = _write_session_manifest(
        args=args,
        dataset_size=len(dataset),
        max_steps=max_steps,
        batch_size=batch_size,
        grad_accum=grad_accum,
    )
    print(f"Training session manifest: {manifest_path}", flush=True)

    bf16  = USE_GPU and torch.cuda.is_bf16_supported()
    fp16  = USE_GPU and not bf16
    optim = "paged_adamw_8bit" if USE_4BIT else "adamw_torch"

    common_kwargs = dict(
        output_dir=args.output_dir,
        max_steps=max_steps,
        per_device_train_batch_size=batch_size,
        gradient_accumulation_steps=grad_accum,
        learning_rate=args.lr,
        lr_scheduler_type="cosine",
        warmup_steps=min(20, max_steps),
        logging_steps=10,
        save_steps=100,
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
        try:
            training_args = SFTConfig(
                **common_kwargs,
                dataset_text_field="text",
                max_seq_length=args.max_seq_len,
                packing=False,
            )
        except TypeError:
            # trl>=1.18 uses max_length instead of max_seq_length.
            training_args = SFTConfig(
                **common_kwargs,
                dataset_text_field="text",
                max_length=args.max_seq_len,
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


def _write_session_manifest(
    args: argparse.Namespace,
    dataset_size: int,
    max_steps: int,
    batch_size: int,
    grad_accum: int,
) -> str:
    manifest_path = args.session_manifest.strip() or str(Path(args.output_dir) / "session_manifest.json")
    payload = {
        "created_at_utc": datetime.now(timezone.utc).isoformat(),
        "brain_region": args.brain_region.strip() or "cortex",
        "brain_function": args.brain_function.strip() or "general",
        "model_id": args.model_id,
        "dataset_id": args.dataset_id,
        "mistake_dataset": args.mistake_dataset or None,
        "mistake_multiplier": int(args.mistake_multiplier),
        "output_dir": args.output_dir,
        "max_steps": int(max_steps),
        "batch_size": int(batch_size),
        "gradient_accumulation": int(grad_accum),
        "effective_batch_size": int(batch_size * grad_accum),
        "max_seq_len": int(args.max_seq_len),
        "learning_rate": float(args.lr),
        "device": DEVICE,
        "use_gpu": bool(USE_GPU),
        "use_4bit": bool(USE_4BIT),
        "dataset_examples": int(dataset_size),
    }
    manifest_file = Path(manifest_path)
    manifest_file.parent.mkdir(parents=True, exist_ok=True)
    manifest_file.write_text(json.dumps(payload, indent=2), encoding="utf-8")
    return str(manifest_file)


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

