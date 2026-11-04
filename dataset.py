"""
Memory-mapped sliding-window dataset for causal LM pretraining.

Usage:
    from dataset import TokenWindowDataset
    ds = TokenWindowDataset("data/processed/tokens.bin", block_size=256)
"""
import numpy as np
import torch
from torch.utils.data import Dataset


class TokenWindowDataset(Dataset):
    """
    Memory-maps a flat uint16 binary token file and returns fixed-length
    (input_ids, labels) windows for next-token prediction.

    Each item:
      input_ids : LongTensor [block_size]  — tokens[start : start+block_size]
      labels    : LongTensor [block_size]  — tokens[start+1 : start+block_size+1]

    stride = block_size (default) → non-overlapping windows, no repeated data
    within an epoch. Use stride < block_size only when corpus is small enough
    that overlap is worth the extra compute.
    """

    def __init__(self, token_file: str, block_size: int, stride: int | None = None):
        self.tokens = np.memmap(token_file, dtype=np.uint16, mode="r")
        self.block_size = block_size
        self.stride = stride if stride is not None else block_size

        # Number of valid windows: need block_size+1 tokens starting at each start
        n_tokens = len(self.tokens)
        if n_tokens < block_size + 1:
            raise ValueError(
                f"Token file has only {n_tokens} tokens; "
                f"need at least {block_size + 1} for block_size={block_size}."
            )
        self.n_windows = (n_tokens - block_size - 1) // self.stride + 1

    def __len__(self) -> int:
        return self.n_windows

    def __getitem__(self, idx: int):
        start = idx * self.stride
        end = start + self.block_size + 1  # +1 so we can slice target = chunk[1:]

        # .astype(np.int64) promotes uint16 → int64 (required by nn.Embedding)
        # .copy() makes the array contiguous — required before torch.from_numpy
        # on a memmap slice, which may not be contiguous.
        chunk = self.tokens[start:end].astype(np.int64).copy()

        input_ids = torch.from_numpy(chunk[:-1])
        labels = torch.from_numpy(chunk[1:])
        return input_ids, labels
