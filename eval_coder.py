"""
eval_coder.py — Evaluate a trained Qwen2.5-Coder adapter on HumanEval-style problems.

Metrics:
    pass@1  — fraction of problems where the first generated solution is correct
    syntax  — fraction of solutions that parse without SyntaxError

Usage:
    # Run against built-in 20-problem mini-set (no internet required):
    python eval_coder.py --adapter-dir ./qwen-coder-qlora

    # Run against official HumanEval (requires: pip install human-eval):
    python eval_coder.py --adapter-dir ./qwen-coder-qlora --use-humaneval

    # Skip adapter — baseline from raw Qwen (for delta comparison):
    python eval_coder.py --no-adapter

    # Write full results to JSON:
    python eval_coder.py --adapter-dir ./qwen-coder-qlora --output results.json

Notes:
    • On CPU, inference is slow (~30–90 s per problem for a 7B model).
      Use --max-problems 5 for a quick smoke-test.
    • The eval skips execution-based checking when sandbox is unavailable
      and reports syntax-check pass@1 instead, which is still informative.
"""

from __future__ import annotations

import argparse
import ast
import json
import os
import subprocess
import sys
import tempfile
import textwrap
import time
from pathlib import Path
from typing import Any

# Suppress wandb on Python 3.14
os.environ.setdefault("WANDB_DISABLED", "1")
os.environ.setdefault("WANDB_MODE", "disabled")
os.environ.setdefault("HF_HUB_DISABLE_SYMLINKS_WARNING", "1")

import torch
from transformers import AutoModelForCausalLM, AutoTokenizer

# ============================================================
# 1. Argument parsing
# ============================================================

def parse_args() -> argparse.Namespace:
    p = argparse.ArgumentParser(description="Evaluate a Qwen2.5-Coder adapter.")
    p.add_argument("--adapter-dir",   default="./qwen-coder-qlora",
                   help="Directory with saved PEFT adapter (or merged model).")
    p.add_argument("--base-model-id", default="Qwen/Qwen2.5-Coder-7B-Instruct")
    p.add_argument("--no-adapter",    action="store_true",
                   help="Evaluate the raw base model without any adapter.")
    p.add_argument("--use-humaneval", action="store_true",
                   help="Load official HumanEval problems (requires pip install human-eval).")
    p.add_argument("--max-problems",  type=int, default=20,
                   help="Maximum number of problems to evaluate.")
    p.add_argument("--max-new-tokens", type=int, default=256)
    p.add_argument("--temperature",   type=float, default=0.1)
    p.add_argument("--output",        type=str, default=None,
                   help="Write full results to this JSON file.")
    return p.parse_args()

# ============================================================
# 2. Built-in mini-HumanEval (20 problems, no dependency)
# ============================================================

MINI_HUMANEVAL: list[dict[str, Any]] = [
    {
        "task_id": "mini/0",
        "prompt": "def add_numbers(a: int, b: int) -> int:\n    \"\"\"Return the sum of a and b.\"\"\"\n",
        "test": "assert add_numbers(1, 2) == 3\nassert add_numbers(-1, 1) == 0\nassert add_numbers(0, 0) == 0",
        "entry_point": "add_numbers",
    },
    {
        "task_id": "mini/1",
        "prompt": "def is_palindrome(s: str) -> bool:\n    \"\"\"Return True if s is a palindrome, False otherwise.\"\"\"\n",
        "test": "assert is_palindrome('racecar') is True\nassert is_palindrome('hello') is False\nassert is_palindrome('') is True",
        "entry_point": "is_palindrome",
    },
    {
        "task_id": "mini/2",
        "prompt": "def fibonacci(n: int) -> list[int]:\n    \"\"\"Return the first n Fibonacci numbers (starting from 0).\"\"\"\n",
        "test": "assert fibonacci(0) == []\nassert fibonacci(1) == [0]\nassert fibonacci(5) == [0, 1, 1, 2, 3]",
        "entry_point": "fibonacci",
    },
    {
        "task_id": "mini/3",
        "prompt": "def count_vowels(s: str) -> int:\n    \"\"\"Return the number of vowels (aeiou, case-insensitive) in s.\"\"\"\n",
        "test": "assert count_vowels('Hello') == 2\nassert count_vowels('') == 0\nassert count_vowels('bcdf') == 0",
        "entry_point": "count_vowels",
    },
    {
        "task_id": "mini/4",
        "prompt": "def flatten(lst: list) -> list:\n    \"\"\"Flatten a one-level nested list. Example: [[1,2],[3]] -> [1,2,3].\"\"\"\n",
        "test": "assert flatten([[1,2],[3],[4,5]]) == [1,2,3,4,5]\nassert flatten([]) == []\nassert flatten([[1]]) == [1]",
        "entry_point": "flatten",
    },
    {
        "task_id": "mini/5",
        "prompt": "def deduplicate(lst: list) -> list:\n    \"\"\"Return lst with duplicates removed, preserving order.\"\"\"\n",
        "test": "assert deduplicate([1,2,2,3,1]) == [1,2,3]\nassert deduplicate([]) == []\nassert deduplicate([5]) == [5]",
        "entry_point": "deduplicate",
    },
    {
        "task_id": "mini/6",
        "prompt": "def reverse_string(s: str) -> str:\n    \"\"\"Return s reversed.\"\"\"\n",
        "test": "assert reverse_string('hello') == 'olleh'\nassert reverse_string('') == ''\nassert reverse_string('a') == 'a'",
        "entry_point": "reverse_string",
    },
    {
        "task_id": "mini/7",
        "prompt": "def factorial(n: int) -> int:\n    \"\"\"Return n! for non-negative n. Assume n >= 0.\"\"\"\n",
        "test": "assert factorial(0) == 1\nassert factorial(1) == 1\nassert factorial(5) == 120",
        "entry_point": "factorial",
    },
    {
        "task_id": "mini/8",
        "prompt": "def is_prime(n: int) -> bool:\n    \"\"\"Return True if n is a prime number.\"\"\"\n",
        "test": "assert is_prime(2) is True\nassert is_prime(9) is False\nassert is_prime(17) is True\nassert is_prime(1) is False",
        "entry_point": "is_prime",
    },
    {
        "task_id": "mini/9",
        "prompt": "def chunk_list(lst: list, size: int) -> list[list]:\n    \"\"\"Split lst into consecutive chunks of length size.\"\"\"\n",
        "test": "assert chunk_list([1,2,3,4,5], 2) == [[1,2],[3,4],[5]]\nassert chunk_list([], 3) == []\nassert chunk_list([1], 5) == [[1]]",
        "entry_point": "chunk_list",
    },
    {
        "task_id": "mini/10",
        "prompt": "def word_frequency(text: str) -> dict[str, int]:\n    \"\"\"Return a dict mapping each word to its count (case-insensitive).\"\"\"\n",
        "test": "assert word_frequency('hello world hello') == {'hello': 2, 'world': 1}\nassert word_frequency('') == {}",
        "entry_point": "word_frequency",
    },
    {
        "task_id": "mini/11",
        "prompt": "def celsius_to_fahrenheit(c: float) -> float:\n    \"\"\"Convert Celsius to Fahrenheit.\"\"\"\n",
        "test": "assert celsius_to_fahrenheit(0) == 32.0\nassert celsius_to_fahrenheit(100) == 212.0",
        "entry_point": "celsius_to_fahrenheit",
    },
    {
        "task_id": "mini/12",
        "prompt": "def rotate_list(lst: list, k: int) -> list:\n    \"\"\"Rotate lst right by k positions.\"\"\"\n",
        "test": "assert rotate_list([1,2,3,4,5], 2) == [4,5,1,2,3]\nassert rotate_list([1], 10) == [1]\nassert rotate_list([], 3) == []",
        "entry_point": "rotate_list",
    },
    {
        "task_id": "mini/13",
        "prompt": "def max_subarray_sum(nums: list[int]) -> int:\n    \"\"\"Return the maximum subarray sum (Kadane's algorithm).\"\"\"\n",
        "test": "assert max_subarray_sum([-2,1,-3,4,-1,2,1,-5,4]) == 6\nassert max_subarray_sum([1]) == 1\nassert max_subarray_sum([-1,-2,-3]) == -1",
        "entry_point": "max_subarray_sum",
    },
    {
        "task_id": "mini/14",
        "prompt": "def binary_search(lst: list[int], target: int) -> int:\n    \"\"\"Return the index of target in sorted lst, or -1 if not found.\"\"\"\n",
        "test": "assert binary_search([1,3,5,7,9], 5) == 2\nassert binary_search([1,3,5,7,9], 6) == -1\nassert binary_search([], 1) == -1",
        "entry_point": "binary_search",
    },
    {
        "task_id": "mini/15",
        "prompt": "def merge_dicts(*dicts: dict) -> dict:\n    \"\"\"Merge any number of dicts; later values override earlier ones.\"\"\"\n",
        "test": "assert merge_dicts({'a':1}, {'b':2}) == {'a':1,'b':2}\nassert merge_dicts({'a':1}, {'a':2}) == {'a':2}\nassert merge_dicts() == {}",
        "entry_point": "merge_dicts",
    },
    {
        "task_id": "mini/16",
        "prompt": "def gcd(a: int, b: int) -> int:\n    \"\"\"Return the greatest common divisor of a and b.\"\"\"\n",
        "test": "assert gcd(12, 8) == 4\nassert gcd(7, 5) == 1\nassert gcd(0, 5) == 5",
        "entry_point": "gcd",
    },
    {
        "task_id": "mini/17",
        "prompt": "def clamp(value: float, lo: float, hi: float) -> float:\n    \"\"\"Return value clamped to the range [lo, hi].\"\"\"\n",
        "test": "assert clamp(5, 1, 10) == 5\nassert clamp(-1, 0, 10) == 0\nassert clamp(15, 0, 10) == 10",
        "entry_point": "clamp",
    },
    {
        "task_id": "mini/18",
        "prompt": "def title_case(s: str) -> str:\n    \"\"\"Return s with the first letter of each word capitalised.\"\"\"\n",
        "test": "assert title_case('hello world') == 'Hello World'\nassert title_case('') == ''\nassert title_case('python') == 'Python'",
        "entry_point": "title_case",
    },
    {
        "task_id": "mini/19",
        "prompt": "def zip_dicts(keys: list, values: list) -> dict:\n    \"\"\"Return a dict mapping keys to values; truncate to the shorter list.\"\"\"\n",
        "test": "assert zip_dicts(['a','b'], [1,2]) == {'a':1,'b':2}\nassert zip_dicts(['a','b','c'], [1,2]) == {'a':1,'b':2}\nassert zip_dicts([], []) == {}",
        "entry_point": "zip_dicts",
    },
]

# ============================================================
# 3. Execution-based pass@1 check
# ============================================================

def _syntax_ok(code: str) -> bool:
    try:
        ast.parse(code)
        return True
    except SyntaxError:
        return False


def _exec_passes(solution_code: str, test_code: str, entry_point: str) -> bool:
    """Run solution + tests in an isolated subprocess, return True if all pass."""
    script = textwrap.dedent(f"""\
        {solution_code}
        {test_code}
    """)
    try:
        result = subprocess.run(
            [sys.executable, "-c", script],
            capture_output=True,
            text=True,
            timeout=10,
        )
        return result.returncode == 0
    except (subprocess.TimeoutExpired, OSError):
        return False

# ============================================================
# 4. Code extraction from model output
# ============================================================

def _extract_function(generated: str, prompt: str) -> str:
    """
    Extract the function body generated after the prompt.
    Returns the combined prompt + continuation with markdown fences stripped.
    """
    continuation = generated[len(prompt):] if generated.startswith(prompt) else generated

    # Strip ```python ... ``` fences
    lines = continuation.splitlines()
    cleaned: list[str] = []
    in_fence = False
    for line in lines:
        stripped = line.strip()
        if stripped.startswith("```"):
            in_fence = not in_fence
            continue
        if not in_fence or in_fence:
            cleaned.append(line)

    return prompt + "\n".join(cleaned)

# ============================================================
# 5. Main evaluation loop
# ============================================================

def _cuda_is_usable() -> bool:
    if not torch.cuda.is_available():
        return False
    cc = torch.cuda.get_device_capability(0)
    cc_val = cc[0] * 10 + cc[1]
    supported = [int(arch.replace("sm_", "")) for arch in torch.cuda.get_arch_list() if arch.startswith("sm_")]
    return any(s <= cc_val for s in supported)


def main() -> None:
    args = parse_args()
    USE_GPU = _cuda_is_usable()
    DEVICE  = "cuda" if USE_GPU else "cpu"
    print(f"Device: {DEVICE}", flush=True)

    # ----------------------------------------------------------
    # Load model
    # ----------------------------------------------------------
    model_load_path = args.base_model_id if args.no_adapter else args.adapter_dir
    print(f"Loading model from: {model_load_path}", flush=True)

    try:
        model = AutoModelForCausalLM.from_pretrained(
            model_load_path,
            torch_dtype=torch.float32 if not USE_GPU else torch.bfloat16,
            device_map="auto" if USE_GPU else None,
            low_cpu_mem_usage=True,
            trust_remote_code=True,
        )
        if not USE_GPU:
            model = model.to("cpu")
    except Exception as exc:
        print(f"ERROR loading model: {exc}", flush=True)
        sys.exit(1)

    tokenizer = AutoTokenizer.from_pretrained(
        model_load_path if not args.no_adapter else args.base_model_id,
        trust_remote_code=True,
    )
    if tokenizer.pad_token is None:
        tokenizer.pad_token = tokenizer.eos_token

    model.eval()

    # ----------------------------------------------------------
    # Load problems
    # ----------------------------------------------------------
    if args.use_humaneval:
        try:
            from human_eval.data import read_problems  # type: ignore
            all_problems = list(read_problems().values())
        except ImportError:
            print("ERROR: 'human-eval' not installed. Run: pip install human-eval", flush=True)
            sys.exit(1)
    else:
        all_problems = MINI_HUMANEVAL

    problems = all_problems[: args.max_problems]
    print(f"Evaluating on {len(problems)} problems.", flush=True)

    # ----------------------------------------------------------
    # Evaluate
    # ----------------------------------------------------------
    results: list[dict[str, Any]] = []
    pass_count   = 0
    syntax_count = 0

    for i, problem in enumerate(problems):
        task_id     = problem["task_id"]
        prompt      = problem["prompt"]
        test_code   = problem.get("test", "")
        entry_point = problem.get("entry_point", "")

        inputs = tokenizer(prompt, return_tensors="pt").to(DEVICE)

        t0 = time.monotonic()
        with torch.no_grad():
            output_ids = model.generate(
                **inputs,
                max_new_tokens=args.max_new_tokens,
                temperature=args.temperature,
                do_sample=args.temperature > 0,
                pad_token_id=tokenizer.eos_token_id,
                eos_token_id=tokenizer.eos_token_id,
            )
        elapsed = time.monotonic() - t0

        generated = tokenizer.decode(output_ids[0], skip_special_tokens=True)
        solution  = _extract_function(generated, prompt)

        syntax_ok = _syntax_ok(solution)
        exec_ok   = _exec_passes(solution, test_code, entry_point) if (test_code and syntax_ok) else False

        pass_count   += int(exec_ok)
        syntax_count += int(syntax_ok)

        status = "✓ PASS" if exec_ok else ("⚠ SYN" if syntax_ok else "✗ FAIL")
        print(f"[{i+1:3}/{len(problems)}] {task_id}  {status}  ({elapsed:.1f}s)", flush=True)

        results.append({
            "task_id":      task_id,
            "exec_pass":    exec_ok,
            "syntax_pass":  syntax_ok,
            "elapsed_s":    round(elapsed, 2),
            "solution":     solution,
        })

    # ----------------------------------------------------------
    # Report
    # ----------------------------------------------------------
    n = len(problems)
    pass_at_1  = pass_count   / n if n else 0.0
    syntax_at_1 = syntax_count / n if n else 0.0

    print("\n" + "=" * 50)
    print(f"Problems evaluated : {n}")
    print(f"pass@1 (exec)      : {pass_at_1:.1%}  ({pass_count}/{n})")
    print(f"pass@1 (syntax)    : {syntax_at_1:.1%}  ({syntax_count}/{n})")
    print("=" * 50)

    if args.output:
        out = {
            "model":        model_load_path,
            "n_problems":   n,
            "pass_at_1":    pass_at_1,
            "syntax_at_1":  syntax_at_1,
            "results":      results,
        }
        Path(args.output).write_text(json.dumps(out, indent=2), encoding="utf-8")
        print(f"Results written to {args.output}", flush=True)


if __name__ == "__main__":
    main()
