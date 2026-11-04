"""
train_cpu.py -- CPU smoke-test training.

Trains a tiny GPT-2 on a small slice of FineWeb-Edu.
Verifies the full pipeline end-to-end on CPU, no GPU required.

When your GPU arrives, use train.py with the same data files.
"""

import os
import torch
from transformers import (
    GPT2Config,
    GPT2LMHeadModel,
    AutoTokenizer,
    Trainer,
    TrainingArguments,
)

from dataset import TokenWindowDataset


class _TrainerDataset(torch.utils.data.Dataset):
    def __init__(self, inner):
        self._inner = inner

    def __len__(self):
        return len(self._inner)

    def __getitem__(self, idx):
        input_ids, labels = self._inner[idx]
        return {"input_ids": input_ids, "labels": labels}


def main():
    # ============================================================
    # 1. Device -- force CPU
    # ============================================================
    torch.set_num_threads(os.cpu_count() or 1)
    device = torch.device("cpu")
    print(f"Device: {device}")
    print(f"Torch threads: {torch.get_num_threads()}")

    # ============================================================
    # 2. Tokenizer
    # ============================================================
    tokenizer = AutoTokenizer.from_pretrained("./data/tokenizer")
    print(f"Tokenizer vocab: {len(tokenizer):,}")

    # ============================================================
    # 3. Tiny model -- CPU-sized
    # ============================================================
    config = GPT2Config(
        vocab_size=len(tokenizer),
        n_positions=128,
        n_embd=128,
        n_layer=4,
        n_head=4,
        attn_pdrop=0.0,
        resid_pdrop=0.0,
        embd_pdrop=0.0,
    )
    model = GPT2LMHeadModel(config)
    model.config.use_cache = False
    print(f"Model params: {model.num_parameters():,}")

    # ============================================================
    # 4. Dataset
    # ============================================================
    train_ds = _TrainerDataset(
        TokenWindowDataset("./data/processed/tokens.bin", block_size=config.n_positions)
    )
    print(f"Training windows: {len(train_ds):,}")

    # ============================================================
    # 5. Training arguments -- CPU-safe
    # ============================================================
    training_args = TrainingArguments(
        output_dir="./checkpoints_cpu",
        max_steps=300,
        per_device_train_batch_size=4,
        gradient_accumulation_steps=1,
        learning_rate=5e-4,
        weight_decay=0.01,
        lr_scheduler_type="cosine",
        warmup_steps=20,
        logging_steps=10,
        save_steps=100,
        save_total_limit=2,
        bf16=False,
        fp16=False,
        gradient_checkpointing=False,
        optim="adamw_torch",
        dataloader_num_workers=0,
        report_to="none",
        remove_unused_columns=False,
        use_cpu=True,
    )

    # ============================================================
    # 6. Trainer
    # ============================================================
    trainer = Trainer(
        model=model,
        args=training_args,
        train_dataset=train_ds,
    )

    # ============================================================
    # 7. Train
    # ============================================================
    print("Starting CPU smoke run (300 steps)...")
    trainer.train()

    # ============================================================
    # 8. Save
    # ============================================================
    final_dir = os.path.join(training_args.output_dir, "final")
    trainer.save_model(final_dir)
    tokenizer.save_pretrained(final_dir)
    print(f"\nSaved to {final_dir}")


if __name__ == "__main__":
    main()
