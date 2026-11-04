"""
Tokenize the raw corpus to a flat binary uint16 file.

Usage:
    python prepare_tokens.py

Reads:  data/raw/fineweb_sample.txt  (double-newline-delimited documents)
Writes: data/processed/tokens.bin    (flat uint16 token IDs)
"""
import os
import argparse
import numpy as np
from transformers import AutoTokenizer

TOKENIZER_DIR = "data/tokenizer"
TEXT_PATH = "data/raw/fineweb_sample.txt"
OUTPUT_PATH = "data/processed/tokens.bin"
LOG_EVERY = 5_000  # print progress every N documents


def prepare_tokens(
    text_path: str = TEXT_PATH,
    tokenizer_dir: str = TOKENIZER_DIR,
    output_path: str = OUTPUT_PATH,
    eos_token_id: int | None = None,
) -> str:
    """Tokenize a text file into a flat uint16 binary stream."""
    tokenizer = AutoTokenizer.from_pretrained(tokenizer_dir)
    vocab_size = len(tokenizer)

    if eos_token_id is None:
        eos_token_id = tokenizer.eos_token_id
    if eos_token_id is None:
        raise ValueError("Tokenizer has no eos_token_id; pass one explicitly.")

    print(f"Tokenizer: {tokenizer_dir}  vocab={vocab_size:,}  eos={eos_token_id}")

    # Decide storage dtype up front
    if vocab_size <= 65_535:
        dtype = np.uint16
    else:
        dtype = np.uint32
        print(f"Warning: vocab {vocab_size} > 65535; using uint32 (4 bytes/token)")

    with open(text_path, "r", encoding="utf-8") as f:
        text = f.read()

    documents = text.split("\n\n")
    print(f"Corpus: {len(documents):,} documents")

    # Accumulate into a plain Python list first; one np.array() call at the end
    # is vastly faster than repeated np.append().
    all_ids: list[int] = []
    skipped = 0

    for i, doc in enumerate(documents):
        doc = doc.strip()
        if not doc:
            skipped += 1
            continue

        ids = tokenizer.encode(doc, add_special_tokens=False)
        if not ids:
            skipped += 1
            continue

        all_ids.extend(ids)
        all_ids.append(eos_token_id)  # document separator

        if (i + 1) % LOG_EVERY == 0:
            print(f"  [{i + 1:>7,}] docs tokenized | {len(all_ids):>12,} tokens so far")

    print(f"\nDone. {len(documents) - skipped:,} docs kept, {skipped:,} empty/blank skipped.")
    print(f"Total tokens: {len(all_ids):,}")

    token_array = np.array(all_ids, dtype=dtype)

    os.makedirs(os.path.dirname(output_path), exist_ok=True)
    token_array.tofile(output_path)

    file_mb = os.path.getsize(output_path) / (1024 ** 2)
    bytes_per_token = token_array.itemsize
    print(f"\nSaved {len(token_array):,} tokens -> {output_path}")
    print(f"File size  : {file_mb:.1f} MB  ({bytes_per_token} bytes/token, dtype={dtype.__name__})")
    return output_path


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description="Tokenize corpus into flat binary token file.")
    parser.add_argument("--text-path", default=TEXT_PATH, help="Input corpus text path.")
    parser.add_argument("--tokenizer-dir", default=TOKENIZER_DIR, help="Tokenizer directory path.")
    parser.add_argument("--output-path", default=OUTPUT_PATH, help="Output .bin file path.")
    parser.add_argument(
        "--eos-token-id",
        type=int,
        default=None,
        help="Optional EOS token id override. Defaults to tokenizer.eos_token_id.",
    )
    args = parser.parse_args()

    prepare_tokens(
        text_path=args.text_path,
        tokenizer_dir=args.tokenizer_dir,
        output_path=args.output_path,
        eos_token_id=args.eos_token_id,
    )
