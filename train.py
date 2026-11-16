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


def _checkpoint_config_matches(ckpt_dir: str, model_config: GPT2Config) -> bool:
    cfg_path = os.path.join(ckpt_dir, "config.json")
    if not os.path.isfile(cfg_path):
        return False
    try:
        with open(cfg_path, "r", encoding="utf-8") as f:
            ckpt_cfg = json.load(f)
    except (OSError, json.JSONDecodeError):
        return False

    expected = {
        "vocab_size": int(model_config.vocab_size),
        "n_positions": int(model_config.n_positions),
        "n_embd": int(model_config.n_embd),
        "n_layer": int(model_config.n_layer),
        "n_head": int(model_config.n_head),
    }
    for key, value in expected.items():
        if int(ckpt_cfg.get(key, -1)) != value:
            return False
    return True


def main():
    # ============================================================
    # 1. Hardware detection
    # ============================================================
    if torch.cuda.is_available():
        gpu_name = torch.cuda.get_device_name(0)
        vram_gb = torch.cuda.get_device_properties(0).total_memory / (1024 ** 3)
        cc_major = torch.cuda.get_device_capability()[0]
        # This PyTorch build requires CC >= 7.5; fall back to CPU for older GPUs.
        if cc_major < 7:
            print(f"GPU: {gpu_name}  CC: {cc_major}.x — below minimum CC 7.5, falling back to CPU.")
            vram_gb = 0.0
            device = "cpu"
            use_bf16 = False
            use_fp16 = False
            pin_memory = False
            num_workers = 0
            grad_ckpt = False
        else:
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
        max_steps = 10000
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
    # 4. Dataset  (prefer train/val split; fall back to full tokens.bin)
    # ============================================================
    processed_dir = "./data/processed"
    train_bin = os.path.join(processed_dir, "train.bin")
    val_bin = os.path.join(processed_dir, "val.bin")
    full_bin = os.path.join(processed_dir, "tokens.bin")

    block_size = config.n_positions

    if os.path.isfile(train_bin):
        train_ds = _TrainerDataset(TokenWindowDataset(train_bin, block_size=block_size))
        val_ds = _TrainerDataset(TokenWindowDataset(val_bin, block_size=block_size)) \
            if os.path.isfile(val_bin) else None
        print(f"Train windows : {len(train_ds):,}  (from train.bin)")
        if val_ds:
            print(f"Val windows   : {len(val_ds):,}  (from val.bin)")
    else:
        train_ds = _TrainerDataset(TokenWindowDataset(full_bin, block_size=block_size))
        val_ds = None
        print(f"Training windows: {len(train_ds):,}  (from tokens.bin — no split found)")
        print("  Tip: run prepare_tokens.py to generate train.bin / val.bin splits.")

    # ============================================================
    # 5. Training arguments
    # ============================================================
    # Expected untrained baseline loss: ln(vocab_size).
    # vocab=16384 → ln(16384) ≈ 9.70  |  vocab=8192 → ln(8192) ≈ 9.01
    # If the first logged loss is well below this, check for label leakage.
    import math
    baseline = math.log(len(tokenizer))
    print(f"Expected untrained loss baseline: {baseline:.2f}  (ln({len(tokenizer):,}))")

    eval_steps = max(50, max_steps // 20)  # ~20 evals across the run
    # save_steps must be a round multiple of eval_steps (HF Trainer requirement)
    save_steps = max(eval_steps, (500 // eval_steps) * eval_steps) or eval_steps
    if val_ds:
        max_eval_windows = 8_192
        if len(val_ds) > max_eval_windows:
            val_ds = torch.utils.data.Subset(val_ds, range(max_eval_windows))
            print(f"Eval windows  : {len(val_ds):,}  (capped subset for faster eval)")

    training_args = TrainingArguments(
        output_dir="./checkpoints",
        max_steps=max_steps,
        per_device_train_batch_size=per_device_batch,
        gradient_accumulation_steps=grad_accum,
        learning_rate=6e-4,
        weight_decay=0.01,
        adam_beta1=0.9,
        adam_beta2=0.95,
        max_grad_norm=1.0,
        lr_scheduler_type="cosine",
        warmup_steps=400,
        logging_steps=25,
        save_steps=save_steps,
        save_total_limit=3,
        eval_strategy="steps" if val_ds else "no",
        eval_steps=eval_steps if val_ds else None,
        load_best_model_at_end=bool(val_ds),
        metric_for_best_model="eval_loss" if val_ds else None,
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
        eval_dataset=val_ds,
        callbacks=[AtomicSaveCallback()],
    )

    # ============================================================
    # 7. Resume from latest valid checkpoint
    # ============================================================
    resume_from = _latest_valid_checkpoint(training_args.output_dir)
    if resume_from and _checkpoint_config_matches(resume_from, config):
        print(f"Resuming from {resume_from}")
        trainer.train(resume_from_checkpoint=resume_from)
    elif resume_from:
        print(f"Skipping incompatible checkpoint {resume_from}; starting fresh run with current model config.")
        trainer.train()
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
