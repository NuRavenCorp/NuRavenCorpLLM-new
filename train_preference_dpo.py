from __future__ import annotations

import bnb_compat  # noqa: F401

import argparse
import json
import math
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
    parser = argparse.ArgumentParser(description="Preference alignment training with DPO loss.")
    parser.add_argument("--model-id", default="Qwen/Qwen2.5-0.5B-Instruct")
    parser.add_argument("--preference-dataset", required=True, help="JSONL with prompt/chosen/rejected")
    parser.add_argument("--output-dir", required=True)
    parser.add_argument("--max-steps", type=int, default=600)
    parser.add_argument("--max-seq-len", type=int, default=1024)
    parser.add_argument("--batch-size", type=int, default=1)
    parser.add_argument("--grad-accum", type=int, default=8)
    parser.add_argument("--learning-rate", type=float, default=1e-5)
    parser.add_argument("--beta", type=float, default=0.1)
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


def _tokenize_pair(
    tokenizer: Any, prompt: str, chosen: str, rejected: str, system: str, max_seq_len: int
) -> dict[str, list[int]]:
    chosen_prompt_text, chosen_full_text = _build_text(tokenizer, prompt, chosen, system)
    rejected_prompt_text, rejected_full_text = _build_text(tokenizer, prompt, rejected, system)

    chosen_prompt_ids = tokenizer(chosen_prompt_text, add_special_tokens=False)["input_ids"]
    rejected_prompt_ids = tokenizer(rejected_prompt_text, add_special_tokens=False)["input_ids"]
    chosen_ids = tokenizer(chosen_full_text, add_special_tokens=False, truncation=True, max_length=max_seq_len)[
        "input_ids"
    ]
    rejected_ids = tokenizer(
        rejected_full_text, add_special_tokens=False, truncation=True, max_length=max_seq_len
    )["input_ids"]

    chosen_prompt_len = min(len(chosen_prompt_ids), len(chosen_ids) - 1)
    rejected_prompt_len = min(len(rejected_prompt_ids), len(rejected_ids) - 1)

    chosen_labels = chosen_ids[:]
    rejected_labels = rejected_ids[:]
    for i in range(chosen_prompt_len):
        chosen_labels[i] = -100
    for i in range(rejected_prompt_len):
        rejected_labels[i] = -100

    return {
        "chosen_input_ids": chosen_ids,
        "chosen_labels": chosen_labels,
        "rejected_input_ids": rejected_ids,
        "rejected_labels": rejected_labels,
    }


@dataclass
class PreferenceCollator:
    pad_token_id: int

    def _pad(self, sequences: list[list[int]], value: int) -> torch.Tensor:
        max_len = max(len(x) for x in sequences)
        padded = [x + [value] * (max_len - len(x)) for x in sequences]
        return torch.tensor(padded, dtype=torch.long)

    def __call__(self, features: list[dict[str, list[int]]]) -> dict[str, torch.Tensor]:
        chosen_ids = [f["chosen_input_ids"] for f in features]
        chosen_labels = [f["chosen_labels"] for f in features]
        rejected_ids = [f["rejected_input_ids"] for f in features]
        rejected_labels = [f["rejected_labels"] for f in features]
        return {
            "chosen_input_ids": self._pad(chosen_ids, self.pad_token_id),
            "chosen_attention_mask": self._pad([[1] * len(x) for x in chosen_ids], 0),
            "chosen_labels": self._pad(chosen_labels, -100),
            "rejected_input_ids": self._pad(rejected_ids, self.pad_token_id),
            "rejected_attention_mask": self._pad([[1] * len(x) for x in rejected_ids], 0),
            "rejected_labels": self._pad(rejected_labels, -100),
        }


class DPOTrainer(Trainer):
    """Direct Preference Optimization trainer.

    Implements the DPO loss from "Direct Preference Optimization: Your Language
    Model is Secretly a Reward Model" (Rafailov et al., 2024).

    Loss:
        L_DPO = -E[ log sigmoid( beta * ( log pi_theta(y_w|x) - log pi_ref(y_w|x)
                                        - log pi_theta(y_l|x) + log pi_ref(y_l|x) ) ) ]

    Requires a frozen reference model (pi_ref) to compute the log-ratio against
    the policy model (pi_theta).
    """

    def __init__(self, *args: Any, beta: float, ref_model: Any, **kwargs: Any) -> None:
        super().__init__(*args, **kwargs)
        self.beta = beta
        self.ref_model = ref_model
        self.ref_model.eval()
        for param in self.ref_model.parameters():
            param.requires_grad = False

    @staticmethod
    def _sequence_logprob(logits: torch.Tensor, labels: torch.Tensor) -> torch.Tensor:
        shift_logits = logits[:, :-1, :]
        shift_labels = labels[:, 1:]
        valid = shift_labels.ne(-100)
        gather_labels = shift_labels.masked_fill(~valid, 0).unsqueeze(-1)
        token_logps = F.log_softmax(shift_logits, dim=-1).gather(-1, gather_labels).squeeze(-1)
        token_logps = token_logps * valid
        lengths = valid.sum(dim=-1).clamp(min=1)
        return token_logps.sum(dim=-1) / lengths

    def compute_loss(
        self, model: Any, inputs: dict[str, torch.Tensor], return_outputs: bool = False, **kwargs: Any
    ) -> torch.Tensor | tuple[torch.Tensor, dict[str, torch.Tensor]]:
        # Policy model forward passes
        chosen_out = model(
            input_ids=inputs["chosen_input_ids"],
            attention_mask=inputs["chosen_attention_mask"],
            use_cache=False,
        )
        rejected_out = model(
            input_ids=inputs["rejected_input_ids"],
            attention_mask=inputs["rejected_attention_mask"],
            use_cache=False,
        )

        chosen_logp = self._sequence_logprob(chosen_out.logits, inputs["chosen_labels"])
        rejected_logp = self._sequence_logprob(rejected_out.logits, inputs["rejected_labels"])

        # Reference model forward passes (no gradients)
        with torch.no_grad():
            ref_chosen_out = self.ref_model(
                input_ids=inputs["chosen_input_ids"],
                attention_mask=inputs["chosen_attention_mask"],
                use_cache=False,
            )
            ref_rejected_out = self.ref_model(
                input_ids=inputs["rejected_input_ids"],
                attention_mask=inputs["rejected_attention_mask"],
                use_cache=False,
            )

            ref_chosen_logp = self._sequence_logprob(ref_chosen_out.logits, inputs["chosen_labels"])
            ref_rejected_logp = self._sequence_logprob(ref_rejected_out.logits, inputs["rejected_labels"])

        # DPO loss: log-ratio of policy vs reference, for chosen vs rejected
        pi_logratios = chosen_logp - rejected_logp
        ref_logratios = ref_chosen_logp - ref_rejected_logp
        loss = -F.logsigmoid(self.beta * (pi_logratios - ref_logratios)).mean()

        if return_outputs:
            return loss, {
                "chosen_logp": chosen_logp.detach(),
                "rejected_logp": rejected_logp.detach(),
                "ref_chosen_logp": ref_chosen_logp.detach(),
                "ref_rejected_logp": ref_rejected_logp.detach(),
            }
        return loss


def main() -> None:
    args = parse_args()
    torch.manual_seed(args.seed)

    tokenizer = AutoTokenizer.from_pretrained(args.model_id, use_fast=True, trust_remote_code=True)
    if tokenizer.pad_token is None:
        tokenizer.pad_token = tokenizer.eos_token
    tokenizer.padding_side = "right"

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

    def _load_model(model_id: str, quant_cfg, fp_dtype) -> Any:
        """Load model with 4-bit quant; fall back to full precision on any error."""
        for use_quant in ([True, False] if quant_cfg is not None else [False]):
            try:
                m = AutoModelForCausalLM.from_pretrained(
                    model_id,
                    quantization_config=quant_cfg if use_quant else None,
                    dtype=fp_dtype if not use_quant else None,
                    device_map="auto" if torch.cuda.is_available() else None,
                    trust_remote_code=True,
                )
                return m, (quant_cfg if use_quant else None)
            except Exception as exc:
                print(f"Warning: model load {'with' if use_quant else 'without'} 4-bit failed: {exc}")
                if not use_quant:
                    raise
        raise RuntimeError("Model load failed after all retries.")

    model, bnb_config = _load_model(args.model_id, bnb_config, dtype)
    model.config.use_cache = False

    # Reference model: frozen copy of the base model (same weights, no LoRA)
    ref_model, _ = _load_model(args.model_id, bnb_config, dtype)
    ref_model.config.use_cache = False
    ref_model.eval()
    for param in ref_model.parameters():
        param.requires_grad = False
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
    encoded_rows = []
    for row in rows:
        prompt = str(row.get("prompt") or "").strip()
        chosen = str(row.get("chosen") or "").strip()
        rejected = str(row.get("rejected") or "").strip()
        if not prompt or not chosen or not rejected:
            continue
        system = str(row.get("system") or "You are a helpful assistant.")
        encoded_rows.append(_tokenize_pair(tokenizer, prompt, chosen, rejected, system, args.max_seq_len))

    if len(encoded_rows) < 10:
        raise RuntimeError("Not enough usable rows after preprocessing; need at least 10.")

    train_ds = Dataset.from_list(encoded_rows)
    steps = max(1, int(args.max_steps))
    warmup_steps = min(100, max(10, math.floor(steps * 0.05)))
    output_dir = Path(args.output_dir)
    output_dir.mkdir(parents=True, exist_ok=True)

    training_args = TrainingArguments(
        output_dir=str(output_dir),
        per_device_train_batch_size=max(1, args.batch_size),
        gradient_accumulation_steps=max(1, args.grad_accum),
        learning_rate=args.learning_rate,
        lr_scheduler_type="cosine",
        warmup_steps=warmup_steps,
        max_steps=steps,
        logging_steps=10,
        save_steps=min(200, steps),
        save_total_limit=2,
        bf16=torch.cuda.is_available() and torch.cuda.is_bf16_supported(),
        fp16=torch.cuda.is_available() and not torch.cuda.is_bf16_supported(),
        report_to=[],
        remove_unused_columns=False,
        gradient_checkpointing=True,
        dataloader_num_workers=0,
        seed=args.seed,
    )

    trainer = DPOTrainer(
        model=model,
        args=training_args,
        train_dataset=train_ds,
        data_collator=PreferenceCollator(tokenizer.pad_token_id),
        beta=args.beta,
        ref_model=ref_model,
    )
    trainer.train()
    trainer.save_model()
    tokenizer.save_pretrained(str(output_dir))
    print(f"Saved DPO preference adapter to {output_dir}")


if __name__ == "__main__":
    main()