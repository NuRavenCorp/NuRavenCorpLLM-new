"""
train.py -- Pretrain a small GPT-2 on tokenized FineWeb-Edu.

Fixes applied:
  - CPU fallback when CUDA is not available
  - model.config.use_cache = False (required for grad checkpointing)
  - No flash_attention_2 on GPT-2 (crashes)
  - bf16 on Ampere+, fp16 on older
  - save_total_limit + atomic checkpoint marker
  - LR schedule with warmup
  - Resume from latest valid checkpoint
"""

import json
import os

import torch
from transformers import (
    AutoTokenizer,
    GPT2Config,
    GPT2LMHeadModel,
    Trainer,
    TrainerCallback,
    TrainingArguments,
)

from dataset import TokenWindowDataset


class AtomicSaveCallback(TrainerCallback):
    def on_save(self, args, state, control, **kwargs):
        ckpt_dir = os.path.join(args.output_dir, f"checkpoint-{state.global_step}")
        marker = os.path.join(ckpt_dir, "_COMPLETE")
        with open(marker, "w", encoding="utf-8") as f:
            json.dump({"step": state.global_step}, f)


class _TrainerDataset(torch.utils.data.Dataset):
    def __init__(self, inner):
        self._inner = inner

    def __len__(self):
        return len(self._inner)

    def __getitem__(self, idx):
        input_ids, labels = self._inner[idx]
        return {"input_ids": input_ids, "labels": labels}


def _latest_valid_checkpoint(output_dir: str) -> str | None:
    if not os.path.isdir(output_dir):
        return None
    ckpts = sorted(
        [
            d for d in os.listdir(output_dir)
            if d.startswith("checkpoint-")
            and os.path.isfile(os.path.join(output_dir, d, "_COMPLETE"))
        ],
        key=lambda s: int(s.split("-")[1]),
    )
    if not ckpts:
        return None
    return os.path.join(output_dir, ckpts[-1])


def main():
    # ============================================================
    # 1. Hardware detection
    # ============================================================
    if torch.cuda.is_available():
        gpu_name = torch.cuda.get_device_name(0)
        vram_gb = torch.cuda.get_device_properties(0).total_memory / (1024 ** 3)
        cc_major = torch.cuda.get_device_capability()[0]
        device = "cuda"
        use_bf16 = cc_major >= 8
        use_fp16 = not use_bf16
        pin_memory = True
        num_workers = 2
        grad_ckpt = True
        print(f"GPU: {gpu_name}  |  VRAM: {vram_gb:.1f} GB  |  CC: {cc_major}.x")
        print(f"Precision: {'bf16' if use_bf16 else 'fp16'}")
    else:
        vram_gb = 0.0
        device = "cpu"
        use_bf16 = False
        use_fp16 = False
        pin_memory = False
        num_workers = 0
        grad_ckpt = False
        print("Device: CPU (no GPU detected)")

    # ============================================================
    # 2. Tokenizer
    # ============================================================
    tokenizer_dir = "./data/tokenizer"
    tokenizer = AutoTokenizer.from_pretrained(tokenizer_dir)
    print(f"Tokenizer vocab: {len(tokenizer):,}")

    # ============================================================
    # 3. Model config (scaled to VRAM)
    # ============================================================
    if device == "cpu":
        config = GPT2Config(
            vocab_size=len(tokenizer),
            n_positions=256,
            n_embd=288,
            n_layer=4,
            n_head=6,
            attn_pdrop=0.0,
            resid_pdrop=0.0,
            embd_pdrop=0.0,
        )
        per_device_batch = 1
        grad_accum = 32
        max_steps = 3000
    elif vram_gb < 13:
        config = GPT2Config(
            vocab_size=len(tokenizer),
            n_positions=512,
            n_embd=384,
            n_layer=6,
            n_head=6,
            attn_pdrop=0.0,
            resid_pdrop=0.0,
            embd_pdrop=0.0,
        )
        per_device_batch = 2
        grad_accum = 16
        max_steps = 3000
    else:
        config = GPT2Config(
            vocab_size=len(tokenizer),
            n_positions=1024,
            n_embd=768,
            n_layer=12,
            n_head=12,
            attn_pdrop=0.1,
            resid_pdrop=0.1,
            embd_pdrop=0.1,
        )
        per_device_batch = 4
        grad_accum = 8
        max_steps = 10000

    model = GPT2LMHeadModel(config)
    model.config.attn_implementation = "eager"
    model.config.use_cache = False
    print(f"Model params: {model.num_parameters():,}")

    # ============================================================
    # 4. Dataset
    # ============================================================
    token_file = "./data/processed/tokens.bin"
    block_size = config.n_positions
    train_ds = _TrainerDataset(TokenWindowDataset(token_file, block_size=block_size))
    print(f"Training windows: {len(train_ds):,}")

    # ============================================================
    # 5. Training arguments
    # ============================================================
    training_args = TrainingArguments(
        output_dir="./checkpoints",
        max_steps=max_steps,
        per_device_train_batch_size=per_device_batch,
        gradient_accumulation_steps=grad_accum,
        learning_rate=6e-4,
        weight_decay=0.01,
        adam_beta1=0.9,
        adam_beta2=0.95,
        lr_scheduler_type="cosine",
        warmup_steps=200,
        logging_steps=25,
        save_steps=500,
        save_total_limit=3,
        bf16=use_bf16,
        fp16=use_fp16,
        gradient_checkpointing=grad_ckpt,
        optim="adamw_torch",
        dataloader_pin_memory=pin_memory,
        dataloader_num_workers=num_workers,
        use_cpu=(device == "cpu"),
        report_to="none",
        remove_unused_columns=False,
    )

    # ============================================================
    # 6. Trainer
    # ============================================================
    trainer = Trainer(
        model=model,
        args=training_args,
        train_dataset=train_ds,
        callbacks=[AtomicSaveCallback()],
    )

    # ============================================================
    # 7. Resume from latest valid checkpoint
    # ============================================================
    resume_from = _latest_valid_checkpoint(training_args.output_dir)
    if resume_from:
        print(f"Resuming from {resume_from}")
        trainer.train(resume_from_checkpoint=resume_from)
    else:
        trainer.train()

    # ============================================================
    # 8. Save final model + tokenizer as a matched pair
    # ============================================================
    final_dir = os.path.join(training_args.output_dir, "final")
    os.makedirs(final_dir, exist_ok=True)
    trainer.save_model(final_dir)
    tokenizer.save_pretrained(final_dir)
    print(f"\nTraining complete. Model + tokenizer saved to {final_dir}")


if __name__ == "__main__":
    main()
