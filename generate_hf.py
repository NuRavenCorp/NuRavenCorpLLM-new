"""
generate_hf.py — Sample text from a saved HuggingFace GPT-2 checkpoint.

Usage:
    python generate_hf.py                                           # defaults
    python generate_hf.py --checkpoint ./checkpoints/final
    python generate_hf.py --prompt "The meaning of intelligence is" --max-new-tokens 200
    python generate_hf.py --checkpoint ./checkpoints_cpu/final --temperature 0.8 --top-k 40

On CPU with a tiny model the output will be incoherent — that is expected.
The goal is to verify the decode path end-to-end before the GPU arrives.
"""

import argparse
import os

import torch
from transformers import AutoTokenizer, GPT2LMHeadModel


def parse_args():
    p = argparse.ArgumentParser()
    p.add_argument("--checkpoint", default="./checkpoints_cpu/final",
                   help="Path to saved model directory")
    p.add_argument("--prompt", default="The",
                   help="Text prompt to condition generation on")
    p.add_argument("--max-new-tokens", type=int, default=100,
                   help="Number of new tokens to generate")
    p.add_argument("--temperature", type=float, default=1.0,
                   help="Sampling temperature (1.0 = no scaling)")
    p.add_argument("--top-k", type=int, default=50,
                   help="Top-k sampling (0 = disabled)")
    p.add_argument("--top-p", type=float, default=0.95,
                   help="Nucleus sampling threshold (1.0 = disabled)")
    p.add_argument("--num-return-sequences", type=int, default=1,
                   help="How many independent samples to generate")
    p.add_argument("--seed", type=int, default=42)
    return p.parse_args()


def main():
    args = parse_args()
    torch.manual_seed(args.seed)

    # ------------------------------------------------------------------ device
    # Guard against GPUs whose compute capability is unsupported by this PyTorch build.
    _use_cuda = False
    if torch.cuda.is_available():
        cc = torch.cuda.get_device_capability(0)
        cc_val = cc[0] * 10 + cc[1]
        if cc_val >= 75:
            _use_cuda = True
    device = torch.device("cuda" if _use_cuda else "cpu")
    print(f"Device: {device}")

    # ------------------------------------------------------------------ model + tokenizer
    if not os.path.isdir(args.checkpoint):
        raise FileNotFoundError(f"Checkpoint not found: {args.checkpoint}")

    print(f"Loading from: {args.checkpoint}")

    tokenizer_dir = args.checkpoint
    if not os.path.isfile(os.path.join(tokenizer_dir, "tokenizer.json")):
        tokenizer_dir = "./data/tokenizer"
    tokenizer = AutoTokenizer.from_pretrained(tokenizer_dir)

    model = GPT2LMHeadModel.from_pretrained(args.checkpoint)
    model.eval()
    model.to(device)
    print(f"Params: {model.num_parameters():,}  |  Vocab: {len(tokenizer):,}")

    # ------------------------------------------------------------------ encode prompt
    inputs = tokenizer(args.prompt, return_tensors="pt").to(device)
    prompt_len = inputs["input_ids"].shape[1]
    print(f"\nPrompt ({prompt_len} tokens): {args.prompt!r}\n")

    # ------------------------------------------------------------------ generate
    with torch.no_grad():
        output_ids = model.generate(
            **inputs,
            max_new_tokens=args.max_new_tokens,
            do_sample=args.temperature > 0,
            temperature=args.temperature if args.temperature > 0 else 1.0,
            top_k=args.top_k if args.top_k > 0 else None,
            top_p=args.top_p,
            num_return_sequences=args.num_return_sequences,
            pad_token_id=tokenizer.eos_token_id,
        )

    # ------------------------------------------------------------------ decode + print
    for i, seq in enumerate(output_ids):
        new_tokens = seq[prompt_len:]
        text = tokenizer.decode(new_tokens, skip_special_tokens=True)
        if args.num_return_sequences > 1:
            print(f"--- Sample {i + 1} ---")
        print(text)
        print()


if __name__ == "__main__":
    main()
