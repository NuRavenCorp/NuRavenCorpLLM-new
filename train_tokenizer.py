"""
train_tokenizer.py - Train a Byte-Level BPE tokenizer on raw text.

Input:  ./data/raw/fineweb_sample.txt
Output: ./data/tokenizer/ (tokenizer.json + tokenizer_config.json)
"""

import os
import sys
import argparse
from tokenizers import Tokenizer, models, trainers, pre_tokenizers, decoders
from transformers import PreTrainedTokenizerFast

if hasattr(sys.stdout, "reconfigure"):
    sys.stdout.reconfigure(encoding="utf-8", errors="replace")


def safe_repr(value):
    return str(value).encode("ascii", "backslashreplace").decode("ascii")


def train_bpe_tokenizer(
    text_path: str,
    output_dir: str,
    vocab_size: int = 8192,
):
    """
    Train a Byte-Level BPE tokenizer.

    Byte-Level BPE is standard for causal language models and avoids unknown
    token issues because every byte is representable.
    """
    if not os.path.exists(text_path):
        raise FileNotFoundError(
            f"Text file not found: {text_path}\n"
            "Run download_data.py first to create it."
        )

    print(f"Training Byte-Level BPE tokenizer on {text_path}")
    print(f"Target vocab size: {vocab_size}")

    tokenizer = Tokenizer(models.BPE(byte_fallback=True))
    tokenizer.pre_tokenizer = pre_tokenizers.ByteLevel(
        add_prefix_space=False,
        use_regex=True,
    )
    tokenizer.decoder = decoders.ByteLevel()

    special_tokens = ["<|pad|>", "<|bos|>", "<|eos|>", "<|unk|>"]

    trainer = trainers.BpeTrainer(
        vocab_size=vocab_size,
        special_tokens=special_tokens,
        min_frequency=2,
        show_progress=True,
        initial_alphabet=pre_tokenizers.ByteLevel.alphabet(),
    )

    tokenizer.train(files=[text_path], trainer=trainer)

    print("\nSpecial token IDs:")
    for tok in special_tokens:
        print(f"  {tok}: {tokenizer.token_to_id(tok)}")

    os.makedirs(output_dir, exist_ok=True)
    raw_path = os.path.join(output_dir, "tokenizer.json")
    tokenizer.save(raw_path)
    print(f"\nRaw tokenizer saved to {raw_path}")

    fast_tokenizer = PreTrainedTokenizerFast(
        tokenizer_object=tokenizer,
        pad_token="<|pad|>",
        bos_token="<|bos|>",
        eos_token="<|eos|>",
        unk_token="<|unk|>",
    )
    fast_tokenizer.save_pretrained(output_dir)
    print(f"Fast tokenizer saved to {output_dir}/")

    test_text = "The quick brown fox jumps over the lazy dog."
    encoded = tokenizer.encode(test_text)
    decoded = tokenizer.decode(encoded.ids)
    print("\nRound-trip test:")
    print(f"  Original: {test_text}")
    print(f"  Tokens:   {safe_repr(encoded.tokens[:20])}")
    print(f"  IDs:      {encoded.ids[:20]}")
    print(f"  Decoded:  {safe_repr(decoded)}")
    assert decoded == test_text, "Round-trip failed!"
    print("  Round-trip: OK")

    return fast_tokenizer


def load_and_test(tokenizer_dir: str):
    """Load the saved tokenizer and verify it works."""
    from transformers import AutoTokenizer

    tok = AutoTokenizer.from_pretrained(tokenizer_dir)
    print(f"\nLoaded tokenizer from {tokenizer_dir}")
    print(f"  Vocab size: {len(tok)}")

    test = "Hello, world! This is a test."
    ids = tok(test)["input_ids"]
    print(f"  '{test}' -> {ids}")
    print(f"  Decoded: {safe_repr(tok.decode(ids))}")
    return tok


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description="Train Byte-Level BPE tokenizer.")
    parser.add_argument(
        "--text-path",
        default=os.path.join("data", "raw", "fineweb_sample.txt"),
        help="Input corpus file path.",
    )
    parser.add_argument(
        "--output-dir",
        default=os.path.join("data", "tokenizer"),
        help="Output tokenizer directory.",
    )
    parser.add_argument(
        "--vocab-size",
        type=int,
        default=8192,
        help="Target vocabulary size.",
    )
    args = parser.parse_args()

    train_bpe_tokenizer(
        text_path=args.text_path,
        output_dir=args.output_dir,
        vocab_size=args.vocab_size,
    )
    load_and_test(args.output_dir)
