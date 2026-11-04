"""
Smoke-test the token binary file and TokenWindowDataset before launching training.

Run:
    python test_pipeline.py
"""
import torch
from torch.utils.data import DataLoader
from dataset import TokenWindowDataset

TOKEN_FILE = "data/processed/tokens.bin"
BLOCK_SIZE = 256


def main():
    print(f"Loading dataset from {TOKEN_FILE} with block_size={BLOCK_SIZE} ...")
    ds = TokenWindowDataset(TOKEN_FILE, block_size=BLOCK_SIZE)
    print(f"Total windows : {len(ds):,}")
    print(f"Stride        : {ds.stride}")
    print(f"Token file    : {len(ds.tokens):,} tokens")

    loader = DataLoader(ds, batch_size=4, shuffle=True, num_workers=0)
    x, y = next(iter(loader))

    print(f"\ninput shape   : {x.shape}  dtype={x.dtype}")
    print(f"target shape  : {y.shape}  dtype={y.dtype}")
    print(f"input  [0,:10]: {x[0, :10].tolist()}")
    print(f"target [0,:10]: {y[0, :10].tolist()}")

    # Core invariant: target must equal input shifted right by 1
    assert (x[0, 1:] == y[0, :-1]).all(), (
        "Shift check FAILED — target is not input shifted by 1 position."
    )
    print("\nShift check   : OK  (target == input[1:])")

    # Sanity: all token IDs should be non-negative integers
    assert x.min() >= 0, f"Negative input token id: {x.min()}"
    assert y.min() >= 0, f"Negative target token id: {y.min()}"
    print("Range check   : OK  (all ids >= 0)")

    print("\nPipeline ready. You can now run training.")


if __name__ == "__main__":
    main()
