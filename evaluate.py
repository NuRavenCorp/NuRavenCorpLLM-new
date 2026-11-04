"""
evaluate.py — Compute perplexity of a saved checkpoint on a held-out token slice.

Usage:
    python evaluate.py                                  # defaults
    python evaluate.py --checkpoint ./checkpoints/final
    python evaluate.py --checkpoint ./checkpoints_cpu/final --token-file ./data/processed/tokens.bin
    python evaluate.py --checkpoint ./checkpoints/final --eval-fraction 0.1

The script uses the last N% of tokens.bin as the eval split (never seen during
training, which uses the file from the start).  Perplexity = exp(mean cross-entropy).

On CPU with a tiny model expect perplexity ~100-300 (model learned very little).
On a real GPU-trained model expect perplexity <50 after enough steps.
"""

import argparse
import math
import os

import torch
from torch.utils.data import DataLoader
from transformers import AutoTokenizer, GPT2LMHeadModel

from dataset import TokenWindowDataset


def parse_args():
    p = argparse.ArgumentParser()
    p.add_argument("--checkpoint", default="./checkpoints_cpu/final",
                   help="Path to saved model directory")
    p.add_argument("--token-file", default="./data/processed/tokens.bin",
                   help="Flat uint16 token binary produced by prepare_tokens.py")
    p.add_argument("--eval-fraction", type=float, default=0.05,
                   help="Fraction of token file to use as eval split (from the end)")
    p.add_argument("--batch-size", type=int, default=8)
    p.add_argument("--block-size", type=int, default=None,
                   help="Sequence length; defaults to model's n_positions")
    return p.parse_args()


class _TailDataset(torch.utils.data.Dataset):
    """Wraps TokenWindowDataset but only exposes the last `n_windows` windows."""

    def __init__(self, full_ds, n_windows: int):
        self._ds = full_ds
        self._offset = len(full_ds) - n_windows
        self._n = n_windows

    def __len__(self):
        return self._n

    def __getitem__(self, idx):
        input_ids, labels = self._ds[self._offset + idx]
        return {"input_ids": input_ids, "labels": labels}


def main():
    args = parse_args()

    # ------------------------------------------------------------------ device
    # Guard against GPUs whose compute capability is unsupported by this PyTorch build.
    # (e.g. Quadro M4000 = sm_52 is not in PyTorch's current CUDA build list)
    _use_cuda = False
    if torch.cuda.is_available():
        cc = torch.cuda.get_device_capability(0)
        cc_val = cc[0] * 10 + cc[1]
        # PyTorch CUDA builds typically support sm_75+; reject anything below.
        if cc_val >= 75:
            _use_cuda = True
    device = torch.device("cuda" if _use_cuda else "cpu")
    print(f"Device: {device}")

    # ------------------------------------------------------------------ model
    if not os.path.isdir(args.checkpoint):
        raise FileNotFoundError(f"Checkpoint not found: {args.checkpoint}")

    print(f"Loading model from: {args.checkpoint}")
    model = GPT2LMHeadModel.from_pretrained(args.checkpoint)
    model.eval()
    model.to(device)

    block_size = args.block_size or model.config.n_positions
    print(f"Block size: {block_size}  |  Params: {model.num_parameters():,}")

    # ------------------------------------------------------------------ tokenizer (optional, for display)
    tokenizer = None
    tok_dir = os.path.join(args.checkpoint)
    if os.path.isfile(os.path.join(tok_dir, "tokenizer.json")):
        tokenizer = AutoTokenizer.from_pretrained(tok_dir)
        print(f"Tokenizer vocab: {len(tokenizer):,}")

    # ------------------------------------------------------------------ dataset
    if not os.path.isfile(args.token_file):
        raise FileNotFoundError(f"Token file not found: {args.token_file}")

    full_ds = TokenWindowDataset(args.token_file, block_size=block_size)
    n_eval = max(1, int(len(full_ds) * args.eval_fraction))
    eval_ds = _TailDataset(full_ds, n_eval)
    print(f"Total windows: {len(full_ds):,}  |  Eval windows: {len(eval_ds):,}  ({args.eval_fraction*100:.0f}%)")

    loader = DataLoader(eval_ds, batch_size=args.batch_size, shuffle=False, num_workers=0)

    # ------------------------------------------------------------------ eval loop
    total_loss = 0.0
    total_tokens = 0

    with torch.no_grad():
        for batch in loader:
            input_ids = batch["input_ids"].to(device)
            labels = batch["labels"].to(device)

            outputs = model(input_ids=input_ids, labels=labels)
            # outputs.loss is mean CE over non-masked tokens in the batch
            batch_tokens = input_ids.numel()
            total_loss += outputs.loss.item() * batch_tokens
            total_tokens += batch_tokens

    mean_loss = total_loss / total_tokens
    perplexity = math.exp(mean_loss)

    print(f"\n{'='*40}")
    print(f"Mean cross-entropy loss : {mean_loss:.4f}")
    print(f"Perplexity              : {perplexity:.2f}")
    print(f"{'='*40}")


if __name__ == "__main__":
    main()
