from __future__ import annotations

import bnb_compat  # noqa: F401

import argparse
import json
import math
import os
from dataclasses import dataclass
from pathlib import Path
from typing import Any

import torch
import torch.nn.functional as F
from datasets import Dataset
from peft import LoraConfig, get_peft_model, prepare_model_for_kbit_training
from transformers import (
    AutoModelForCausalLM,
    AutoTokenizer,
    Trainer,
    TrainingArguments,
)


def parse_args() -> argparse.Namespace:
    parser = argparse.ArgumentParser(description="RLHF / PPO preference alignment training.")
    parser.add_argument("--model-id", default="Qwen/Qwen2.5-0.5B-Instruct")
    parser.add_argument("--reward-model-id", default=None, help="Separate reward model (defaults to base model with regression head)")
    parser.add_argument("--preference-dataset", required=True, help="JSONL with prompt/chosen/rejected")
    parser.add_argument("--output-dir", required=True)
    parser.add_argument("--max-steps", type=int, default=600)
    parser.add_argument("--max-seq-len", type=int, default=512)
    parser.add_argument("--batch-size", type=int, default=1)
    parser.add_argument("--grad-accum", type=int, default=8)
    parser.add_argument("--learning-rate", type=float, default=1e-5)
    parser.add_argument("--beta", type=float, default=0.1, help="KL penalty coefficient")
    parser.add_argument("--gamma", type=float, default=0.99, help="Reward discount factor")
    parser.add_argument("--clip-range", type=float, default=0.2, help="PPO clip range")
    parser.add_argument("--ppo-epochs", type=int, default=4, help="PPO epochs per rollout batch")
    parser.add_argument("--seed", type=int, default=42)
    parser.add_argument("--no-4bit", action="store_true")
    return parser.parse_args()


def _read_jsonl(path: Path) -> list[dict[str, Any]]:
    rows: list[dict[str, Any]] = []
    with path.open("r", encoding="utf-8") as f:
        for line in f:
            line = line.strip()
            if not line:
                continue
            rows.append(json.loads(line))
    if not rows:
        raise RuntimeError(f"Dataset is empty: {path}")
    return rows


def _build_text(tokenizer: Any, prompt: str, answer: str, system: str) -> tuple[str, str]:
    prompt_messages = [
        {"role": "system", "content": system},
        {"role": "user", "content": prompt},
    ]
    full_messages = [*prompt_messages, {"role": "assistant", "content": answer}]
    prompt_text = tokenizer.apply_chat_template(prompt_messages, tokenize=False, add_generation_prompt=True)
    full_text = tokenizer.apply_chat_template(full_messages, tokenize=False, add_generation_prompt=False)
    return prompt_text, full_text


def _tokenize_prompt(
    tokenizer: Any, prompt: str, system: str, max_seq_len: int
) -> dict[str, list[int]]:
    _, prompt_text = _build_text(tokenizer, prompt, "", system)
    prompt_ids = tokenizer(prompt_text, add_special_tokens=False, truncation=True, max_length=max_seq_len)[
        "input_ids"
    ]
    return {"input_ids": prompt_ids, "prompt_text": prompt_text}


@dataclass
class PPODataCollator:
    pad_token_id: int

    def _pad(self, sequences: list[list[int]], value: int) -> torch.Tensor:
        max_len = max(len(x) for x in sequences)
        padded = [x + [value] * (max_len - len(x)) for x in sequences]
        return torch.tensor(padded, dtype=torch.long)

    def __call__(self, features: list[dict[str, Any]]) -> dict[str, torch.Tensor]:
        input_ids = [f["input_ids"] for f in features]
        return {
            "input_ids": self._pad(input_ids, self.pad_token_id),
            "attention_mask": self._pad([[1] * len(x) for x in input_ids], 0),
            "prompt_text": [f["prompt_text"] for f in features],
        }


class ValueHead(torch.nn.Module):
    """Scalar value head for PPO critic."""

    def __init__(self, hidden_size: int) -> None:
        super().__init__()
        self.v_head = torch.nn.Linear(hidden_size, 1)

    def forward(self, hidden_states: torch.Tensor) -> torch.Tensor:
        last_hidden = hidden_states[:, -1, :]
        return self.v_head(last_hidden).squeeze(-1)


class PolicyWithValue(torch.nn.Module):
    """Wraps a causal LM with a value head for PPO."""

    def __init__(self, model: Any, value_head: ValueHead) -> None:
        super().__init__()
        self.model = model
        self.value_head = value_head

    def forward(
        self,
        input_ids: torch.Tensor,
        attention_mask: torch.Tensor,
        use_cache: bool = False,
    ) -> dict[str, torch.Tensor]:
        outputs = self.model(
            input_ids=input_ids,
            attention_mask=attention_mask,
            use_cache=use_cache,
            output_hidden_states=True,
        )
        logits = outputs.logits
        hidden = outputs.hidden_states[-1]
        values = self.value_head(hidden)
        return {"logits": logits, "values": values, "hidden_states": hidden}


def _sequence_logprob_from_logits(logits: torch.Tensor, labels: torch.Tensor) -> torch.Tensor:
    shift_logits = logits[:, :-1, :]
    shift_labels = labels[:, 1:]
    valid = shift_labels.ne(-100)
    gather_labels = shift_labels.masked_fill(~valid, 0).unsqueeze(-1)
    token_logps = F.log_softmax(shift_logits, dim=-1).gather(-1, gather_labels).squeeze(-1)
    token_logps = token_logps * valid
    lengths = valid.sum(dim=-1).clamp(min=1)
    return token_logps.sum(dim=-1) / lengths


def _build_labels_from_input(input_ids: torch.Tensor, pad_token_id: int) -> torch.Tensor:
    labels = input_ids.clone()
    labels[labels == pad_token_id] = -100
    return labels


def main() -> None:
    args = parse_args()
    torch.manual_seed(args.seed)

    tokenizer = AutoTokenizer.from_pretrained(args.model_id, use_fast=True, trust_remote_code=True)
    if tokenizer.pad_token is None:
        tokenizer.pad_token = tokenizer.eos_token
    tokenizer.padding_side = "left"

    bnb_config = None
    BitsAndBytesConfig = None
    if not args.no_4bit and torch.cuda.is_available():
        try:
            from transformers import BitsAndBytesConfig as _BNB
            BitsAndBytesConfig = _BNB
        except Exception:
            print("Warning: bitsandbytes not available, falling back to full precision.")

    if BitsAndBytesConfig is not None:
        try:
            bnb_config = BitsAndBytesConfig(
                load_in_4bit=True,
                bnb_4bit_quant_type="nf4",
                bnb_4bit_use_double_quant=True,
                bnb_4bit_compute_dtype=torch.bfloat16 if torch.cuda.is_bf16_supported() else torch.float16,
            )
        except Exception:
            bnb_config = None
            print("Warning: bitsandbytes config failed, falling back to full precision.")

    dtype = torch.bfloat16 if torch.cuda.is_available() and torch.cuda.is_bf16_supported() else torch.float16
    model = AutoModelForCausalLM.from_pretrained(
        args.model_id,
        quantization_config=bnb_config,
        torch_dtype=dtype if bnb_config is None else None,
        device_map="auto" if torch.cuda.is_available() else None,
        trust_remote_code=True,
    )
    model.config.use_cache = False

    ref_model = AutoModelForCausalLM.from_pretrained(
        args.model_id,
        quantization_config=bnb_config,
        torch_dtype=dtype if bnb_config is None else None,
        device_map="auto" if torch.cuda.is_available() else None,
        trust_remote_code=True,
    )
    ref_model.config.use_cache = False
    ref_model.eval()
    for param in ref_model.parameters():
        param.requires_grad = False

    if args.reward_model_id:
        reward_model = AutoModelForCausalLM.from_pretrained(
            args.reward_model_id,
            quantization_config=bnb_config,
            torch_dtype=dtype if bnb_config is None else None,
            device_map="auto" if torch.cuda.is_available() else None,
            trust_remote_code=True,
        )
    else:
        reward_model = model
    reward_model.config.use_cache = False
    reward_model.eval()
    for param in reward_model.parameters():
        param.requires_grad = False

    hidden_size = model.config.hidden_size
    value_head = ValueHead(hidden_size)
    if torch.cuda.is_available():
        value_head = value_head.to("cuda")

    if bnb_config is not None:
        model = prepare_model_for_kbit_training(model)

    lora_cfg = LoraConfig(
        r=16,
        lora_alpha=32,
        lora_dropout=0.05,
        bias="none",
        task_type="CAUSAL_LM",
        target_modules=["q_proj", "k_proj", "v_proj", "o_proj", "gate_proj", "up_proj", "down_proj"],
    )
    model = get_peft_model(model, lora_cfg)
    model.print_trainable_parameters()

    rows = _read_jsonl(Path(args.preference_dataset))
    prompt_rows = []
    seen_prompts = set()
    for row in rows:
        prompt = str(row.get("prompt") or "").strip()
        system = str(row.get("system") or "You are a helpful assistant.")
        if not prompt or prompt in seen_prompts:
            continue
        seen_prompts.add(prompt)
        prompt_rows.append({"prompt": prompt, "system": system})

    if len(prompt_rows) < 10:
        raise RuntimeError("Not enough usable prompts after preprocessing; need at least 10.")
    encoded_prompts = []
    for row in prompt_rows:
        enc = _tokenize_prompt(tokenizer, row["prompt"], row["system"], args.max_seq_len)
        encoded_prompts.append(enc)

    train_ds = Dataset.from_list(encoded_prompts)
    output_dir = Path(args.output_dir)
    output_dir.mkdir(parents=True, exist_ok=True)

    trainable_params = [p for p in model.parameters() if p.requires_grad] + list(value_head.parameters())
    optimizer = torch.optim.AdamW(trainable_params, lr=args.learning_rate)

    from torch.utils.data import DataLoader

    collator = PPODataCollator(tokenizer.pad_token_id)
    dataloader = DataLoader(
        train_ds,
        batch_size=args.batch_size,
        shuffle=True,
        collate_fn=collator,
        drop_last=False,
    )

    device = torch.device("cuda" if torch.cuda.is_available() else "cpu")
    model = model.to(device)
    ref_model = ref_model.to(device)
    reward_model = reward_model.to(device)

    generation_kwargs = {
        "max_new_tokens": min(128, args.max_seq_len // 2),
        "do_sample": True,
        "temperature": 0.7,
        "top_p": 0.9,
        "pad_token_id": tokenizer.pad_token_id,
        "eos_token_id": tokenizer.eos_token_id,
    }

    global_step = 0
    model.train()

    for epoch in range(args.max_steps // len(dataloader) + 1):
        for batch in dataloader:
            if global_step >= args.max_steps:
                break

            input_ids = batch["input_ids"].to(device)
            attention_mask = batch["attention_mask"].to(device)

            with torch.no_grad():
                generated = model.model.generate(
                    input_ids=input_ids,
                    attention_mask=attention_mask,
                    **generation_kwargs,
                )

            full_input_ids = generated
            full_attention_mask = torch.ones_like(full_input_ids)
            prompt_len = input_ids.shape[1]
            full_labels = _build_labels_from_input(full_input_ids, tokenizer.pad_token_id)
            full_labels[:, :prompt_len] = -100

            policy_out = model(
                input_ids=full_input_ids,
                attention_mask=full_attention_mask,
                use_cache=False,
            )
            policy_logits = policy_out["logits"]
            policy_values = policy_out["values"]
            policy_logps = _sequence_logprob_from_logits(policy_logits, full_labels)

            with torch.no_grad():
                ref_out = ref_model(
                    input_ids=full_input_ids,
                    attention_mask=full_attention_mask,
                    use_cache=False,
                )
                ref_logits = ref_out.logits
                ref_logps = _sequence_logprob_from_logits(ref_logits, full_labels)

                reward_out = reward_model(
                    input_ids=full_input_ids,
                    attention_mask=full_attention_mask,
                    use_cache=False,
                )
                last_logits = reward_out.logits[:, -1, :]
                rewards = last_logits.mean(dim=-1)

            kl = policy_logps - ref_logps
            kl_penalty = args.beta * kl
            advantages = rewards - kl_penalty

            ratio = torch.exp(policy_logps - policy_logps.detach())
            ppo_loss = -torch.min(
                ratio * advantages,
                torch.clamp(ratio, 1 - args.clip_range, 1 + args.clip_range) * advantages,
            ).mean()

            value_targets = rewards.detach()
            value_loss = F.mse_loss(policy_values, value_targets)
            loss = ppo_loss + 0.5 * value_loss

            optimizer.zero_grad()
            loss.backward()
            torch.nn.utils.clip_grad_norm_(trainable_params, max_norm=1.0)
            optimizer.step()

            global_step += 1
            if global_step % 10 == 0:
                print(
                    f"step={global_step} ppo_loss={ppo_loss.item():.4f} "
                    f"value_loss={value_loss.item():.4f} reward={rewards.mean().item():.4f} "
                    f"kl={kl.mean().item():.4f}"
                )

        if global_step >= args.max_steps:
            break

    model.save_pretrained(str(output_dir))
    tokenizer.save_pretrained(str(output_dir))
    torch.save(value_head.state_dict(), str(output_dir / "value_head.pt"))
    print(f"Saved RLHF/PPO adapter to {output_dir}")


if __name__ == "__main__":
    main()