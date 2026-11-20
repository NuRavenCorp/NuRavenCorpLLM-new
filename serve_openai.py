"""
serve_openai.py — OpenAI-compatible HTTP server for NuRavenCorpLLM.

Exposes the same REST surface that OpenAiClient (the .NET ILlmGateway) calls:
  POST /v1/chat/completions  — streaming + non-streaming chat
  POST /v1/embeddings        — text embeddings
  GET  /v1/models            — model list

Configure the .NET server to point here via appsettings:
  "OpenAI": {
    "BaseUrl": "http://localhost:8080/v1/",
    "ApiKey":  "local",
    "ChatModel": "qwen2.5-coder-7b-instruct"
  }

Usage:
    # CPU (default, slow but functional):
    python serve_openai.py

    # GPU with QLoRA adapter:
    python serve_openai.py --adapter-dir ./qwen-coder-qlora

    # Different port or base model:
    python serve_openai.py --port 8080 --model-id Qwen/Qwen2.5-Coder-7B-Instruct

    # Lightweight CPU-only model for dev/testing (much faster):
    python serve_openai.py --model-id Qwen/Qwen2.5-0.5B-Instruct
"""

from __future__ import annotations

import argparse
import json
import os
import time
import uuid
from typing import AsyncIterator

os.environ.setdefault("WANDB_DISABLED", "1")
os.environ.setdefault("WANDB_MODE", "disabled")
os.environ.setdefault("HF_HUB_DISABLE_SYMLINKS_WARNING", "1")

import torch
import uvicorn
from fastapi import FastAPI, HTTPException, Request
from fastapi.middleware.cors import CORSMiddleware
from fastapi.responses import JSONResponse, StreamingResponse
from pydantic import BaseModel
from transformers import AutoModelForCausalLM, AutoTokenizer, TextIteratorStreamer
from threading import Thread

# ============================================================
# 1. Argument parsing
# ============================================================

def parse_args() -> argparse.Namespace:
    p = argparse.ArgumentParser(description="OpenAI-compatible LLM server.")
    p.add_argument("--model-id",    default="Qwen/Qwen2.5-Coder-7B-Instruct",
                   help="HuggingFace model ID or local path.")
    p.add_argument("--adapter-dir", default=None,
                   help="Path to a saved PEFT/QLoRA adapter directory.")
    p.add_argument("--port",        type=int, default=8080)
    p.add_argument("--host",        default="0.0.0.0")
    p.add_argument("--max-new-tokens", type=int, default=1024)
    p.add_argument("--no-4bit",     action="store_true",
                   help="Force fp32 CPU loading even when CUDA is available.")
    return p.parse_args()


# ============================================================
# 2. Hardware detection
# ============================================================

def _cuda_is_usable() -> bool:
    if not torch.cuda.is_available():
        return False
    cc = torch.cuda.get_device_capability(0)
    cc_val = cc[0] * 10 + cc[1]
    supported = [int(arch.replace("sm_", "")) for arch in torch.cuda.get_arch_list()
                 if arch.startswith("sm_")]
    return any(s <= cc_val for s in supported)


# ============================================================
# 3. Model loader (deferred until startup)
# ============================================================

class ModelState:
    model: AutoModelForCausalLM | None = None
    tokenizer: AutoTokenizer | None = None
    model_id: str = ""
    device: str = "cpu"


_state = ModelState()


def load_model(model_id: str, adapter_dir: str | None, use_gpu: bool) -> None:
    print(f"Loading tokenizer: {model_id}", flush=True)

    # Determine the tokenizer source: adapter dir may contain one, otherwise base model
    tokenizer_source = adapter_dir if adapter_dir and os.path.isdir(adapter_dir) else model_id
    tokenizer = AutoTokenizer.from_pretrained(tokenizer_source, trust_remote_code=True)
    if tokenizer.pad_token is None:
        tokenizer.pad_token = tokenizer.eos_token
    tokenizer.padding_side = "left"  # better for generation

    model_kwargs: dict = {"trust_remote_code": True, "use_cache": True}

    if use_gpu:
        from transformers import BitsAndBytesConfig  # noqa: PLC0415
        try:
            bnb_config = BitsAndBytesConfig(
                load_in_4bit=True,
                bnb_4bit_quant_type="nf4",
                bnb_4bit_use_double_quant=True,
                bnb_4bit_compute_dtype=torch.bfloat16,
            )
            model_kwargs["quantization_config"] = bnb_config
            model_kwargs["device_map"] = "auto"
        except Exception as e:
            print(f"[WARN] 4-bit quantization unavailable ({e}), falling back to fp16 GPU.", flush=True)
            model_kwargs["torch_dtype"] = torch.float16
            model_kwargs["device_map"] = "auto"
    else:
        model_kwargs["torch_dtype"] = torch.float32
        model_kwargs["low_cpu_mem_usage"] = True

    # If adapter_dir is a PEFT/LoRA adapter, load the base model then apply the adapter.
    # If adapter_dir IS the base model (a merged full model), load it directly.
    is_peft_adapter = adapter_dir and os.path.isfile(os.path.join(adapter_dir, "adapter_config.json"))

    if is_peft_adapter:
        print(f"Loading base model: {model_id}", flush=True)
        model = AutoModelForCausalLM.from_pretrained(model_id, **model_kwargs)
        print(f"Applying PEFT adapter: {adapter_dir}", flush=True)
        from peft import PeftModel  # noqa: PLC0415
        model = PeftModel.from_pretrained(model, adapter_dir)
        model = model.merge_and_unload()
        print("Adapter merged.", flush=True)
    else:
        load_path = adapter_dir if adapter_dir else model_id
        print(f"Loading model: {load_path}", flush=True)
        model = AutoModelForCausalLM.from_pretrained(load_path, **model_kwargs)

    if not use_gpu:
        model = model.to("cpu")

    model.eval()
    _state.model = model
    _state.tokenizer = tokenizer
    _state.model_id = model_id
    _state.device = "cuda" if use_gpu else "cpu"
    print(f"Model ready on {_state.device}.", flush=True)


# ============================================================
# 4. Chat helpers
# ============================================================

def _build_prompt(messages: list[dict]) -> str:
    """Apply the model's chat template to a list of {role, content} messages."""
    tok = _state.tokenizer
    try:
        return tok.apply_chat_template(
            messages,
            tokenize=False,
            add_generation_prompt=True,
        )
    except Exception:
        # Fallback: simple concatenation for models without a chat template
        parts = []
        for m in messages:
            role = m.get("role", "user")
            content = m.get("content", "")
            parts.append(f"<|{role}|>\n{content}")
        parts.append("<|assistant|>\n")
        return "\n".join(parts)


def _simple_embed(text: str) -> list[float]:
    """
    Lightweight embedding: mean-pool the last hidden state of the model.
    For production, swap this with a dedicated embedding model.
    """
    tok = _state.tokenizer
    model = _state.model
    inputs = tok(text, return_tensors="pt", truncation=True, max_length=512).to(_state.device)
    with torch.no_grad():
        out = model(**inputs, output_hidden_states=True)
    last_hidden = out.hidden_states[-1]  # (1, seq, d)
    embedding = last_hidden[0].mean(dim=0).float().cpu().tolist()
    return embedding


# ============================================================
# 5. Request / response models
# ============================================================

class ChatMessage(BaseModel):
    role: str
    content: str


class ChatCompletionRequest(BaseModel):
    model: str = "qwen2.5-coder-7b-instruct"
    messages: list[ChatMessage]
    temperature: float = 0.7
    max_tokens: int = 1024
    stream: bool = False


class EmbeddingRequest(BaseModel):
    model: str = "qwen2.5-coder-7b-instruct"
    input: str | list[str]


# ============================================================
# 6. FastAPI app
# ============================================================

app = FastAPI(title="NuRavenCorpLLM OpenAI-compatible server")

app.add_middleware(
    CORSMiddleware,
    allow_origins=["*"],
    allow_methods=["*"],
    allow_headers=["*"],
)


@app.get("/health")
async def health():
    return {"status": "ok", "model": _state.model_id, "device": _state.device}


@app.get("/v1/models")
async def list_models():
    return {
        "object": "list",
        "data": [
            {
                "id": _state.model_id,
                "object": "model",
                "created": int(time.time()),
                "owned_by": "nuravencorp",
            }
        ],
    }


@app.post("/v1/chat/completions")
async def chat_completions(req: ChatCompletionRequest):
    if _state.model is None or _state.tokenizer is None:
        raise HTTPException(status_code=503, detail="Model not loaded yet.")

    messages = [{"role": m.role, "content": m.content} for m in req.messages]
    prompt = _build_prompt(messages)

    tok = _state.tokenizer
    model = _state.model
    max_new = min(req.max_tokens, args_global.max_new_tokens)
    do_sample = req.temperature > 0.01
    gen_kwargs = dict(
        max_new_tokens=max_new,
        do_sample=do_sample,
        temperature=req.temperature if do_sample else 1.0,
        pad_token_id=tok.eos_token_id,
        eos_token_id=tok.eos_token_id,
    )

    if req.stream:
        return StreamingResponse(
            _stream_response(prompt, gen_kwargs, req.model),
            media_type="text/event-stream",
            headers={"Cache-Control": "no-cache", "X-Accel-Buffering": "no"},
        )

    # Non-streaming
    inputs = tok(prompt, return_tensors="pt").to(_state.device)
    with torch.no_grad():
        output_ids = model.generate(**inputs, **gen_kwargs)
    completion = tok.decode(
        output_ids[0][inputs["input_ids"].shape[1]:],
        skip_special_tokens=True,
    )
    prompt_tokens = int(inputs["input_ids"].shape[1])
    completion_tokens = int(output_ids.shape[1] - prompt_tokens)

    return {
        "id": f"chatcmpl-{uuid.uuid4().hex[:12]}",
        "object": "chat.completion",
        "created": int(time.time()),
        "model": req.model,
        "choices": [
            {
                "index": 0,
                "message": {"role": "assistant", "content": completion},
                "finish_reason": "stop",
            }
        ],
        "usage": {
            "prompt_tokens": prompt_tokens,
            "completion_tokens": completion_tokens,
            "total_tokens": prompt_tokens + completion_tokens,
        },
    }


async def _stream_response(
    prompt: str,
    gen_kwargs: dict,
    model_name: str,
) -> AsyncIterator[str]:
    """Yield SSE lines in the OpenAI streaming format."""
    tok = _state.tokenizer
    model = _state.model
    chunk_id = f"chatcmpl-{uuid.uuid4().hex[:12]}"
    created = int(time.time())

    streamer = TextIteratorStreamer(
        tok, skip_prompt=True, skip_special_tokens=True
    )
    inputs = tok(prompt, return_tensors="pt").to(_state.device)
    thread = Thread(
        target=model.generate,
        kwargs={**inputs, **gen_kwargs, "streamer": streamer},
        daemon=True,
    )
    thread.start()

    for token_text in streamer:
        chunk = {
            "id": chunk_id,
            "object": "chat.completion.chunk",
            "created": created,
            "model": model_name,
            "choices": [
                {
                    "index": 0,
                    "delta": {"role": "assistant", "content": token_text},
                    "finish_reason": None,
                }
            ],
        }
        yield f"data: {json.dumps(chunk)}\n\n"

    # Final chunk
    final = {
        "id": chunk_id,
        "object": "chat.completion.chunk",
        "created": created,
        "model": model_name,
        "choices": [{"index": 0, "delta": {}, "finish_reason": "stop"}],
        "usage": None,
    }
    yield f"data: {json.dumps(final)}\n\n"
    yield "data: [DONE]\n\n"


@app.post("/v1/embeddings")
async def embeddings(req: EmbeddingRequest):
    if _state.model is None or _state.tokenizer is None:
        raise HTTPException(status_code=503, detail="Model not loaded yet.")

    inputs_list = [req.input] if isinstance(req.input, str) else req.input
    data = []
    for i, text in enumerate(inputs_list):
        vec = _simple_embed(text)
        data.append({"object": "embedding", "index": i, "embedding": vec})

    return {"object": "list", "data": data, "model": req.model}


# ============================================================
# 7. Entry point
# ============================================================

args_global: argparse.Namespace


def main() -> None:
    global args_global
    args_global = parse_args()
    use_gpu = _cuda_is_usable() and not args_global.no_4bit
    print(f"Device: {'cuda' if use_gpu else 'cpu'} | 4-bit: {use_gpu}", flush=True)

    load_model(args_global.model_id, args_global.adapter_dir, use_gpu)

    print(f"Starting server on http://{args_global.host}:{args_global.port}", flush=True)
    uvicorn.run(app, host=args_global.host, port=args_global.port, log_level="info")


if __name__ == "__main__":
    main()
