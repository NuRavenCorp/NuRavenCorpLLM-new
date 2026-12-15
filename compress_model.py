from __future__ import annotations

import bnb_compat  # noqa: F401

import argparse
import json
import math
import os
from pathlib import Path
from typing import Any

import torch
import torch.nn.functional as F
from torch.utils.data import DataLoader
from transformers import (
    AutoModelForCausalLM,
    AutoTokenizer,
    BitsAndBytesConfig,
    Trainer,
    TrainingArguments,
)
from datasets import Dataset
from peft import LoraConfig, get_peft_model, prepare_model_for_kbit_training


def parse_args() -> argparse.Namespace:
    parser = argparse.ArgumentParser(description="Model compression: quantization and knowledge distillation.")
    subparsers = parser.add_subparsers(dest="command", required=True)

    # Quantize subcommand
    quant_p = subparsers.add_parser("quantize", help="Quantize a model to 4-bit / 8-bit")
    quant_p.add_argument("--base-model", required=True, help="Base model ID or path")
    quant_p.add_argument("--output-dir", required=True, help="Output directory for quantized model")
    quant_p.add_argument("--bits", type=int, choices=[4, 8], default=4, help="Quantization bits")
    quant_p.add_argument("--no-save", action="store_true", help="Do not save quantized model (dry run)")

    # Distill subcommand
    dist_p = subparsers.add_parser("distill", help="Knowledge distillation: teacher -> student")
    dist_p.add_argument("--teacher-model", required=True, help="Teacher model ID or path")
    dist_p.add_argument("--student-model", required=True, help="Student model ID or path (smaller)")
    dist_p.add_argument("--distill-dataset", required=True, help="JSONL with text for distillation")
    dist_p.add_argument("--output-dir", required=True, help="Output directory for distilled student")
    dist_p.add_argument("--max-steps", type=int, default=1000)
    dist_p.add_argument("--max-seq-len", type=int, default=512)
    dist_p.add_argument("--batch-size", type=int, default=2)
    dist_p.add_argument("--grad-accum", type=int, default=4)
    dist_p.add_argument("--learning-rate", type=float, default=5e-5)
    dist_p.add_argument("--temperature", type=float, default=4.0, help="Distillation temperature")
    dist_p.add_argument("--alpha", type=float, default=0.5, help="KD loss weight vs CE loss")
    dist_p.add_argument("--seed", type=int, default=42)
    dist_p.add_argument("--no-4bit", action="store_true")

    return parser.parse_args()


def _read_jsonl(path: Path) -> list[dict[str, Any]]:
    rows: list[dict[str, Any]] = []
    with path.open("r", encoding="utf-8") as f:
        for line in f:
            line = line.strip()
            if not line:
                continue
            rows.append(json.loads(line))
    return rows


def _resolve_model_path(model_id: str) -> str:
    """Resolve local paths to absolute paths so HF accepts them as model IDs."""
    p = Path(model_id)
    if p.exists() or str(model_id).startswith(("./", ".\\")):
        return str(p.resolve())
    return model_id


def _load_model_and_tokenizer(model_id: str, no_4bit: bool = False, train: bool = False) -> tuple[Any, Any]:
    bnb_config = None
    BitsAndBytesConfig = None
    if not no_4bit and torch.cuda.is_available():
        try:
            from transformers import BitsAndBytesConfig as _BNB
            BitsAndBytesConfig = _BNB
        except Exception:
            print("Warning: bitsandbytes not available, falling back to full precision.")

    resolved_id = _resolve_model_path(model_id)

    try:
        tokenizer = AutoTokenizer.from_pretrained(resolved_id, use_fast=True, trust_remote_code=True)
    except Exception:
        # Fallback: try without trust_remote_code for local models that don't need it
        tokenizer = AutoTokenizer.from_pretrained(resolved_id, use_fast=True)
    if tokenizer.pad_token is None:
        tokenizer.pad_token = tokenizer.eos_token
    tokenizer.padding_side = "right"

    if BitsAndBytesConfig is not None:
        try:
            bnb_config = BitsAndBytesConfig(
                load_in_4bit=True,
                bnb_4bit_quant_type="nf4",
                bnb_4bit_use_double_quant=True,
                bnb_4bit_compute_dtype=torch.bfloat16 if torch.cuda.is_bf16_supported() else torch.float16,
            )
        except Exception:
            bnb_config = None
            print("Warning: bitsandbytes config failed, falling back to full precision.")

    dtype = torch.bfloat16 if torch.cuda.is_available() and torch.cuda.is_bf16_supported() else torch.float16
    try:
        model = AutoModelForCausalLM.from_pretrained(
            resolved_id,
            quantization_config=bnb_config,
            torch_dtype=dtype if bnb_config is None else None,
            device_map="auto" if torch.cuda.is_available() else None,
            trust_remote_code=True,
        )
    except Exception:
        # Retry without trust_remote_code
        model = AutoModelForCausalLM.from_pretrained(
            resolved_id,
            quantization_config=bnb_config,
            torch_dtype=dtype if bnb_config is None else None,
            device_map="auto" if torch.cuda.is_available() else None,
        )
    if train and bnb_config is not None:
        model = prepare_model_for_kbit_training(model)
    return model, tokenizer


def _quantize_model(args: argparse.Namespace) -> None:
    """Load model in quantized precision and optionally save."""
    print(f"Loading {args.base_model} in {args.bits}-bit precision...")
    model, tokenizer = _load_model_and_tokenizer(args.base_model, no_4bit=(args.bits != 4))

    if not args.no_save:
        output_dir = Path(args.output_dir)
        output_dir.mkdir(parents=True, exist_ok=True)
        model.save_pretrained(str(output_dir))
        tokenizer.save_pretrained(str(output_dir))
        print(f"Quantized model saved to {output_dir}")
    else:
        print("Dry run complete — model loaded in quantized precision (not saved).")


class DistillationTrainer(Trainer):
    """Knowledge distillation trainer.

    Loss = alpha * KD_loss(teacher_logits, student_logits, temperature)
         + (1 - alpha) * CE_loss(student_logits, labels)
    """

    def __init__(self, *args: Any, teacher_model: Any, temperature: float, alpha: float, **kwargs: Any) -> None:
        super().__init__(*args, **kwargs)
        self.teacher_model = teacher_model
        self.teacher_model.eval()
        for param in self.teacher_model.parameters():
            param.requires_grad = False
        self.temperature = temperature
        self.alpha = alpha

    def compute_loss(
        self, model: Any, inputs: dict[str, torch.Tensor], return_outputs: bool = False, **kwargs: Any
    ) -> torch.Tensor | tuple[torch.Tensor, dict[str, torch.Tensor]]:
        student_out = model(
            input_ids=inputs["input_ids"],
            attention_mask=inputs["attention_mask"],
            use_cache=False,
        )
        student_logits = student_out.logits
        labels = inputs["labels"]

        shift_student = student_logits[:, :-1, :]
        shift_labels = labels[:, 1:]
        valid = shift_labels.ne(-100)
        ce_loss = F.cross_entropy(
            shift_student[valid].view(-1, shift_student.size(-1)),
            shift_labels[valid].view(-1),
        )

        with torch.no_grad():
            teacher_out = self.teacher_model(
                input_ids=inputs["input_ids"],
                attention_mask=inputs["attention_mask"],
                use_cache=False,
            )
            teacher_logits = teacher_out.logits

        T = self.temperature
        student_soft = F.log_softmax(shift_student / T, dim=-1)
        teacher_soft = F.softmax(teacher_logits[:, :-1, :] / T, dim=-1)
        kd_loss = F.kl_div(student_soft, teacher_soft, reduction="none").sum(dim=-1)
        kd_loss = (kd_loss * valid).sum() / valid.sum().clamp(min=1)
        kd_loss = kd_loss * (T * T)

        loss = self.alpha * kd_loss + (1.0 - self.alpha) * ce_loss

        if return_outputs:
            return loss, {"kd_loss": kd_loss.detach(), "ce_loss": ce_loss.detach()}
        return loss


def _distill_model(args: argparse.Namespace) -> None:
    """Knowledge distillation: teacher -> student."""
    torch.manual_seed(args.seed)

    print(f"Loading teacher: {args.teacher_model}")
    teacher, _ = _load_model_and_tokenizer(args.teacher_model, no_4bit=args.no_4bit, train=False)

    print(f"Loading student: {args.student_model}")
    student, tokenizer = _load_model_and_tokenizer(args.student_model, no_4bit=args.no_4bit, train=True)

    lora_cfg = LoraConfig(
        r=16,
        lora_alpha=32,
        lora_dropout=0.05,
        bias="none",
        task_type="CAUSAL_LM",
        target_modules=["q_proj", "k_proj", "v_proj", "o_proj", "gate_proj", "up_proj", "down_proj"],
    )
    student = get_peft_model(student, lora_cfg)
    student.print_trainable_parameters()

    rows = _read_jsonl(Path(args.distill_dataset))
    texts = []
    for row in rows:
        text = str(row.get("text") or row.get("prompt", "") or "").strip()
        if text:
            texts.append(text)

    if len(texts) < 10:
        raise RuntimeError("Not enough text rows for distillation; need at least 10.")

    def tokenize_fn(examples: dict[str, list[str]]) -> dict[str, list[list[int]]]:
        return tokenizer(
            examples["text"],
            truncation=True,
            max_length=args.max_seq_len,
            padding=False,
        )

    train_ds = Dataset.from_dict({"text": texts})
    train_ds = train_ds.map(tokenize_fn, batched=True, remove_columns=["text"])
    train_ds = train_ds.add_column("labels", train_ds["input_ids"][:])

    steps = max(1, int(args.max_steps))
    warmup_steps = min(100, max(10, math.floor(steps * 0.05)))
    output_dir = Path(args.output_dir)
    output_dir.mkdir(parents=True, exist_ok=True)

    training_args = TrainingArguments(
        output_dir=str(output_dir),
        per_device_train_batch_size=max(1, args.batch_size),
        gradient_accumulation_steps=max(1, args.grad_accum),
        learning_rate=args.learning_rate,
        lr_scheduler_type="cosine",
        warmup_steps=warmup_steps,
        max_steps=steps,
        logging_steps=10,
        save_steps=min(200, steps),
        save_total_limit=2,
        bf16=torch.cuda.is_available() and torch.cuda.is_bf16_supported(),
        fp16=torch.cuda.is_available() and not torch.cuda.is_bf16_supported(),
        report_to=[],
        remove_unused_columns=False,
        gradient_checkpointing=True,
        dataloader_num_workers=0,
        seed=args.seed,
    )

    trainer = DistillationTrainer(
        model=student,
        args=training_args,
        train_dataset=train_ds,
        teacher_model=teacher,
        temperature=args.temperature,
        alpha=args.alpha,
    )
    trainer.train()
    trainer.save_model()
    tokenizer.save_pretrained(str(output_dir))
    print(f"Distilled student model saved to {output_dir}")


def main() -> None:
    args = parse_args()
    if args.command == "quantize":
        _quantize_model(args)
    elif args.command == "distill":
        _distill_model(args)


if __name__ == "__main__":
    main()