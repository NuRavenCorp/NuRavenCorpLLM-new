import argparse
import json
import math
import shutil
import site
import subprocess
import sys
from pathlib import Path
from typing import Any

import torch
from tokenizers import Tokenizer

if __package__ is None or __package__ == "":
    sys.path.append(str(Path(__file__).resolve().parents[1]))

from scratch_llm.data import PreferencePairDataset
from scratch_llm.model import ScratchGPT


def _extract_pair(record: dict[str, Any]) -> tuple[str, str]:
    if "messages" in record and isinstance(record["messages"], list):
        user = []
        assistant = []
        for msg in record["messages"]:
            role = str(msg.get("role", "")).lower()
            content = str(msg.get("content", "")).strip()
            if not content:
                continue
            if role == "assistant":
                assistant.append(content)
            else:
                user.append(content)
        return "\n".join(user).strip(), "\n".join(assistant).strip()

    prompt = (
        record.get("instruction")
        or record.get("prompt")
        or record.get("user")
        or record.get("input")
        or ""
    )
    response = (
        record.get("output")
        or record.get("response")
        or record.get("assistant")
        or ""
    )
    return str(prompt).strip(), str(response).strip()


class TrainingCanary:
    def __init__(
        self,
        model: torch.nn.Module,
        patience_windows: int = 3,
        loss_window: int = 100,
        grad_spike_threshold: float = 10.0,
    ):
        self.model = model
        self.patience_windows = max(1, int(patience_windows))
        self.loss_window = max(10, int(loss_window))
        self.grad_spike_threshold = float(grad_spike_threshold)
        self.loss_history: list[float] = []

    @staticmethod
    def _extract_ids_labels(batch: Any) -> tuple[torch.Tensor | None, torch.Tensor | None]:
        if isinstance(batch, dict):
            ids = batch.get("input_ids")
            labels = batch.get("labels")
            return ids, labels
        if isinstance(batch, (tuple, list)) and len(batch) >= 2:
            return batch[0], batch[1]
        return None, None

    def check_batch(self, batch: Any, loss: torch.Tensor, step: int) -> None:
        if not torch.isfinite(loss.detach()):
            raise RuntimeError(f"Non-finite loss at step {step}: {float(loss.detach().item()):.6f}")

        input_ids, labels = self._extract_ids_labels(batch)
        if input_ids is not None and labels is not None:
            if input_ids.shape != labels.shape:
                raise RuntimeError(
                    f"Shape drift at step {step}: input_ids {tuple(input_ids.shape)} vs labels {tuple(labels.shape)}"
                )
            if int((labels != -100).sum().item()) == 0:
                raise RuntimeError(f"All labels masked at step {step}")

        self.loss_history.append(float(loss.detach().item()))
        self._check_loss_regression(step)

    def _check_loss_regression(self, step: int) -> None:
        needed = self.loss_window * (self.patience_windows + 1)
        if len(self.loss_history) < needed:
            return
        recent = sum(self.loss_history[-self.loss_window:]) / self.loss_window
        older_start = -self.loss_window * (self.patience_windows + 1)
        older_end = -self.loss_window * self.patience_windows
        older_slice = self.loss_history[older_start:older_end]
        older = sum(older_slice) / max(1, len(older_slice))
        if older > 0 and recent > older * 1.5:
            print(f"[CANARY] Loss regression at step {step}: recent={recent:.4f}, older={older:.4f}", flush=True)

    def check_gradients(self, step: int) -> float:
        total_sq = 0.0
        for param in self.model.parameters():
            if param.grad is None:
                continue
            grad = param.grad.detach()
            if not torch.isfinite(grad).all():
                raise RuntimeError(f"Non-finite gradient detected at step {step}")
            total_sq += float(torch.sum(grad.float() * grad.float()).item())
        grad_norm = math.sqrt(total_sq)
        if grad_norm > self.grad_spike_threshold:
            print(f"[CANARY] grad_norm spike at step {step}: {grad_norm:.4f}", flush=True)
        return grad_norm


def audit_sft_dataset(
    dataset_path: Path,
    tokenizer_file: Path,
    max_seq_len: int,
    allow_missing_eos: bool = False,
    allow_truncated_missing_eos: bool = False,
) -> None:
    tokenizer = Tokenizer.from_file(str(tokenizer_file))
    pad_id = tokenizer.token_to_id("[PAD]")
    eos_id = tokenizer.token_to_id("[EOS]")
    if pad_id is None:
        pad_id = 0
    if eos_id is None:
        eos_id = pad_id

    seen_pairs: set[tuple[str, str]] = set()
    errors: list[str] = []
    total = 0
    truncated = 0

    with dataset_path.open("r", encoding="utf-8") as f:
        for line_no, line in enumerate(f, start=1):
            raw = line.strip()
            if not raw:
                continue
            total += 1
            record = json.loads(raw)
            prompt, answer = _extract_pair(record)
            if not prompt or not answer:
                errors.append(f"line {line_no}: empty prompt/answer pair")
                continue

            dedup_key = (prompt, answer)
            if dedup_key in seen_pairs:
                errors.append(f"line {line_no}: duplicate prompt/response pair")
                continue
            seen_pairs.add(dedup_key)

            prompt_ids = tokenizer.encode(f"User: {prompt}\nAssistant:").ids
            answer_ids = tokenizer.encode(f" {answer}").ids + [eos_id]
            raw_input = prompt_ids + answer_ids
            was_truncated = len(raw_input) > max_seq_len
            if was_truncated:
                truncated += 1

            input_ids = raw_input[:max_seq_len]
            labels = ([-100] * len(prompt_ids) + answer_ids)[:max_seq_len]

            if len(input_ids) != len(labels):
                errors.append(f"line {line_no}: input_ids/labels length mismatch")
                continue

            valid_labels = [v for v in labels if v != -100]
            if not valid_labels:
                errors.append(f"line {line_no}: all labels are masked")
                continue

            if not allow_missing_eos:
                has_terminal_eos = valid_labels[-1] == eos_id
                if not has_terminal_eos:
                    if not (allow_truncated_missing_eos and was_truncated):
                        errors.append(f"line {line_no}: response does not terminate with EOS")

    if total == 0:
        raise RuntimeError(f"No non-empty rows found in dataset: {dataset_path}")
    if errors:
        preview = "\n".join(errors[:20])
        extra = "" if len(errors) <= 20 else f"\n... and {len(errors) - 20} more."
        raise RuntimeError(f"SFT dataset audit failed with {len(errors)} issue(s):\n{preview}{extra}")
    print(
        f"[DATASET AUDIT] SFT OK: rows={total}, unique_pairs={len(seen_pairs)}, truncated={truncated}",
        flush=True,
    )


def audit_preference_dataset(dataset_path: Path, block_size: int) -> None:
    ds = PreferencePairDataset(dataset_path, block_size=block_size)
    seen_pairs: set[tuple[tuple[int, ...], tuple[int, ...]]] = set()
    errors: list[str] = []

    for idx, row in enumerate(ds.rows):
        chosen_ids = row["chosen_ids"]
        chosen_labels = row["chosen_labels"]
        chosen_mask = row["chosen_response_mask"]
        rejected_ids = row["rejected_ids"]
        rejected_labels = row["rejected_labels"]
        rejected_mask = row["rejected_response_mask"]

        if chosen_ids.shape != chosen_labels.shape:
            errors.append(f"row {idx}: chosen ids/labels shape mismatch")
        if rejected_ids.shape != rejected_labels.shape:
            errors.append(f"row {idx}: rejected ids/labels shape mismatch")

        if int((chosen_labels != -100).sum().item()) == 0:
            errors.append(f"row {idx}: chosen labels all masked")
        if int((rejected_labels != -100).sum().item()) == 0:
            errors.append(f"row {idx}: rejected labels all masked")

        if int(chosen_mask.sum().item()) == 0:
            errors.append(f"row {idx}: chosen response mask empty")
        if int(rejected_mask.sum().item()) == 0:
            errors.append(f"row {idx}: rejected response mask empty")

        dedup_key = (
            tuple(chosen_ids.tolist()),
            tuple(rejected_ids.tolist()),
        )
        if dedup_key in seen_pairs:
            errors.append(f"row {idx}: duplicate chosen/rejected pair")
        seen_pairs.add(dedup_key)

    if errors:
        preview = "\n".join(errors[:20])
        extra = "" if len(errors) <= 20 else f"\n... and {len(errors) - 20} more."
        raise RuntimeError(f"Preference dataset audit failed with {len(errors)} issue(s):\n{preview}{extra}")
    print(
        f"[DATASET AUDIT] Preference OK: rows={len(ds.rows)}, unique_pairs={len(seen_pairs)}",
        flush=True,
    )


def run_semgrep_static_scan(repo_root: Path, rules_file: Path) -> None:
    semgrep_exe = _resolve_semgrep_executable()
    cmd = [
        semgrep_exe,
        "scan",
        "--quiet",
        "--config",
        str(rules_file),
        "--json",
        str(repo_root),
    ]
    proc = subprocess.run(cmd, capture_output=True, text=True, check=False)

    if proc.returncode not in (0, 1):
        stderr = proc.stderr.strip() or proc.stdout.strip()
        raise RuntimeError(f"Semgrep scan failed with exit code {proc.returncode}: {stderr}")

    payload = json.loads(proc.stdout or "{}")
    findings = payload.get("results", [])
    if findings:
        top = []
        for finding in findings[:20]:
            path = finding.get("path", "<unknown>")
            start = finding.get("start", {}).get("line", "?")
            message = finding.get("extra", {}).get("message", "Semgrep finding")
            top.append(f"{path}:{start}: {message}")
        lines = "\n".join(top)
        extra = "" if len(findings) <= 20 else f"\n... and {len(findings) - 20} more finding(s)."
        raise RuntimeError(f"Static scan found {len(findings)} issue(s):\n{lines}{extra}")

    print("[STATIC SCAN] Semgrep passed with no findings.", flush=True)


def _to_int(cfg: dict[str, Any], key: str) -> int:
    if key not in cfg:
        raise RuntimeError(f"Checkpoint config missing required key '{key}'")
    return int(cfg[key])


def verify_checkpoint_file(checkpoint_path: Path) -> None:
    payload = torch.load(checkpoint_path, map_location="cpu")
    if not isinstance(payload, dict):
        raise RuntimeError(f"Checkpoint payload is not a dict: {checkpoint_path}")
    if "model" not in payload:
        raise RuntimeError(f"Checkpoint is missing 'model' state dict: {checkpoint_path}")

    state = payload["model"]
    if not isinstance(state, dict):
        raise RuntimeError("Checkpoint 'model' entry is not a state dict")

    bad_keys = [k for k in state.keys() if "_orig_mod." in k]
    if bad_keys:
        raise RuntimeError(
            f"Checkpoint contains torch.compile-prefixed keys (_orig_mod.): first key={bad_keys[0]}"
        )

    cfg_raw = payload.get("config") or payload.get("train_args") or {}
    cfg = {k: str(v) if isinstance(v, Path) else v for k, v in dict(cfg_raw).items()}
    vocab_size = _to_int(cfg, "vocab_size")
    d_model = _to_int(cfg, "d_model")
    n_layers = _to_int(cfg, "n_layers")
    n_heads = _to_int(cfg, "n_heads")
    max_seq_len = _to_int(cfg, "block_size")
    mlp_mult = _to_int(cfg, "mlp_mult")
    dropout = float(cfg["dropout"]) if "dropout" in cfg else 0.0

    model = ScratchGPT(
        vocab_size=vocab_size,
        d_model=d_model,
        n_layers=n_layers,
        n_heads=n_heads,
        max_seq_len=max_seq_len,
        mlp_mult=mlp_mult,
        dropout=dropout,
    )

    model.load_state_dict(state, strict=True)
    expected_count = sum(param.numel() for _, param in model.named_parameters())
    checkpoint_count = 0
    for name, param in model.named_parameters():
        if name not in state:
            raise RuntimeError(f"State dict missing parameter '{name}'")
        checkpoint_count += int(state[name].numel())
    if checkpoint_count != expected_count:
        raise RuntimeError(
            f"Parameter count mismatch: checkpoint={checkpoint_count}, model={expected_count}"
        )

    model.eval()
    toy_len = min(8, max_seq_len)
    toy = torch.randint(0, vocab_size, (1, toy_len), dtype=torch.long)
    logits, _ = model(toy)
    if tuple(logits.shape) != (1, toy_len, vocab_size):
        raise RuntimeError(f"Unexpected forward shape: got {tuple(logits.shape)}")
    if not torch.isfinite(logits).all():
        raise RuntimeError("Non-finite logits during checkpoint verification forward pass")

    print(f"[CHECKPOINT AUDIT] OK: {checkpoint_path}", flush=True)


def _resolve_default_rules_file() -> Path:
    return Path(__file__).resolve().with_name("semgrep_ml_rules.yml")


def _resolve_semgrep_executable() -> str:
    candidates: list[Path] = []
    on_path = shutil.which("semgrep")
    if on_path:
        return on_path

    py_dir = Path(sys.executable).resolve().parent
    candidates.extend(
        [
            py_dir / "semgrep.exe",
            py_dir / "Scripts" / "semgrep.exe",
            py_dir / "semgrep",
        ]
    )

    user_base = Path(site.getuserbase())
    py_tag = f"Python{sys.version_info.major}{sys.version_info.minor}"
    candidates.extend(
        [
            user_base / "Scripts" / "semgrep.exe",
            user_base / py_tag / "Scripts" / "semgrep.exe",
            user_base / py_tag / "Scripts" / "semgrep",
        ]
    )

    for candidate in candidates:
        if candidate.is_file():
            return str(candidate)
    raise RuntimeError(
        "semgrep is not installed or not discoverable on PATH. Install it with: pip install semgrep"
    )


def _require_path(value: Path | None, flag: str) -> Path:
    if value is None:
        raise RuntimeError(f"{flag} is required for this phase")
    return value


def main() -> None:
    parser = argparse.ArgumentParser(description="Training pipeline crawler (static + runtime auditors).")
    parser.add_argument("--phase", choices=["all", "static", "dataset", "checkpoint"], default="all")
    parser.add_argument("--repo-root", type=Path, default=Path.cwd())
    parser.add_argument("--rules-file", type=Path, default=_resolve_default_rules_file())
    parser.add_argument("--dataset-kind", choices=["sft", "preference"], default=None)
    parser.add_argument("--dataset-path", type=Path, default=None)
    parser.add_argument("--tokenizer-file", type=Path, default=None)
    parser.add_argument("--max-seq-len", type=int, default=1024)
    parser.add_argument("--block-size", type=int, default=1024)
    parser.add_argument("--allow-missing-eos", action="store_true")
    parser.add_argument("--allow-truncated-missing-eos", action="store_true")
    parser.add_argument("--checkpoint-path", type=Path, default=None)
    args = parser.parse_args()

    if args.phase in {"all", "static"}:
        run_semgrep_static_scan(args.repo_root, args.rules_file)

    if args.phase in {"all", "dataset"}:
        dataset_path = _require_path(args.dataset_path, "--dataset-path")
        if args.dataset_kind == "sft":
            tokenizer_file = _require_path(args.tokenizer_file, "--tokenizer-file")
            audit_sft_dataset(
                dataset_path=dataset_path,
                tokenizer_file=tokenizer_file,
                max_seq_len=args.max_seq_len,
                allow_missing_eos=args.allow_missing_eos,
                allow_truncated_missing_eos=args.allow_truncated_missing_eos,
            )
        elif args.dataset_kind == "preference":
            audit_preference_dataset(dataset_path=dataset_path, block_size=args.block_size)
        else:
            raise RuntimeError("--dataset-kind is required for dataset phase")

    if args.phase in {"all", "checkpoint"}:
        checkpoint_path = _require_path(args.checkpoint_path, "--checkpoint-path")
        verify_checkpoint_file(checkpoint_path)

    print("[CRAWL] Completed requested phase(s).", flush=True)


if __name__ == "__main__":
    main()
