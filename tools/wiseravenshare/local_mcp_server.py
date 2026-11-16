from __future__ import annotations

import json
import os
import sys
import traceback
import urllib.error
import urllib.request
from dataclasses import dataclass
from typing import Any
from uuid import uuid4


@dataclass(frozen=True)
class ToolSpec:
    name: str
    description: str
    route: str
    input_schema: dict[str, Any]


def _object_schema(properties: dict[str, Any], required: list[str] | None = None) -> dict[str, Any]:
    return {
        "type": "object",
        "properties": properties,
        "required": required or [],
        "additionalProperties": False,
    }


TOOL_SPECS: dict[str, ToolSpec] = {
    "karaoke.adjust_tempo": ToolSpec(
        name="karaoke.adjust_tempo",
        description="Adjust backing-track tempo by BPM delta.",
        route="karaoke/tempo",
        input_schema=_object_schema(
            {
                "bpm_delta": {"type": "number", "description": "BPM change, e.g. +2 or -3."},
                "session": {"type": "string", "description": "Optional external session id."},
            },
            required=["bpm_delta"],
        ),
    ),
    "karaoke.adjust_key": ToolSpec(
        name="karaoke.adjust_key",
        description="Adjust vocal key by semitone offset.",
        route="karaoke/vocal-key",
        input_schema=_object_schema(
            {
                "semitones": {"type": "integer", "description": "Semitone shift between -6 and +6."},
                "session": {"type": "string", "description": "Optional external session id."},
            },
            required=["semitones"],
        ),
    ),
    "karaoke.adjust_lyric_scroll": ToolSpec(
        name="karaoke.adjust_lyric_scroll",
        description="Adjust lyric scroll speed multiplier.",
        route="karaoke/lyric-speed",
        input_schema=_object_schema(
            {
                "speed_factor": {"type": "number", "description": "Scroll speed factor."},
                "session": {"type": "string", "description": "Optional external session id."},
            },
            required=["speed_factor"],
        ),
    ),
    "karaoke.set_audio_effects": ToolSpec(
        name="karaoke.set_audio_effects",
        description="Set karaoke vocal effect and intensity.",
        route="karaoke/audio-effect",
        input_schema=_object_schema(
            {
                "effect": {"type": "string"},
                "intensity": {"type": "number"},
                "session": {"type": "string", "description": "Optional external session id."},
            },
            required=["effect", "intensity"],
        ),
    ),
    "karaoke.queue_song": ToolSpec(
        name="karaoke.queue_song",
        description="Queue next karaoke song by title/artist/singer.",
        route="karaoke/queue",
        input_schema=_object_schema(
            {
                "title": {"type": "string"},
                "artist": {"type": "string"},
                "singer": {"type": "string"},
                "session": {"type": "string", "description": "Optional external session id."},
            },
            required=["title"],
        ),
    ),
    "karaoke.live_scoring": ToolSpec(
        name="karaoke.live_scoring",
        description="Post live score/commentary for current singer.",
        route="karaoke/score",
        input_schema=_object_schema(
            {
                "singer_name": {"type": "string"},
                "score": {"type": "number"},
                "message": {"type": "string"},
                "session": {"type": "string", "description": "Optional external session id."},
            },
            required=["singer_name", "score"],
        ),
    ),
    "podcast.add_chapter_marker": ToolSpec(
        name="podcast.add_chapter_marker",
        description="Add a chapter marker to current podcast stream.",
        route="podcasts/chapter-marker",
        input_schema=_object_schema(
            {
                "title": {"type": "string"},
                "summary": {"type": "string"},
                "session": {"type": "string", "description": "Optional external session id."},
            },
            required=["title"],
        ),
    ),
    "golive.trigger_overlay": ToolSpec(
        name="golive.trigger_overlay",
        description="Trigger an overlay/poll/banner on Go Live.",
        route="golive/overlay",
        input_schema=_object_schema(
            {
                "overlay_type": {"type": "string"},
                "content": {"type": "string"},
                "duration_ms": {"type": "integer"},
                "session": {"type": "string", "description": "Optional external session id."},
            },
            required=["overlay_type", "content"],
        ),
    ),
}


def _config() -> tuple[str, str, str | None]:
    base = os.getenv(
        "WISERAVENSHARE_BASE_URL",
        os.getenv("WISERAVENSHARE_ROUTER_BASE_URL", "http://127.0.0.1:5099"),
    ).rstrip("/")
    router = os.getenv("WISERAVENSHARE_ROUTER_PATH", "/agent/router/execute")
    key = os.getenv("WISERAVENSHARE_APP_KEY") or os.getenv("NuRavenCorpLlm__CrossAppKey")
    return base, router, key


def _read_message() -> dict[str, Any] | None:
    headers: dict[str, str] = {}
    while True:
        line = sys.stdin.buffer.readline()
        if not line:
            return None
        if line in (b"\r\n", b"\n"):
            break
        decoded = line.decode("utf-8", errors="replace").strip()
        if ":" in decoded:
            k, v = decoded.split(":", 1)
            headers[k.strip().lower()] = v.strip()

    length = int(headers.get("content-length", "0"))
    if length <= 0:
        return None
    payload = sys.stdin.buffer.read(length)
    return json.loads(payload.decode("utf-8"))


def _write_message(msg: dict[str, Any]) -> None:
    data = json.dumps(msg, ensure_ascii=False).encode("utf-8")
    sys.stdout.buffer.write(f"Content-Length: {len(data)}\r\n\r\n".encode("ascii"))
    sys.stdout.buffer.write(data)
    sys.stdout.buffer.flush()


def _success(id_value: Any, result: Any) -> None:
    _write_message({"jsonrpc": "2.0", "id": id_value, "result": result})


def _error(id_value: Any, code: int, message: str) -> None:
    _write_message({"jsonrpc": "2.0", "id": id_value, "error": {"code": code, "message": message}})


def _post_tool(route: str, arguments: dict[str, Any]) -> dict[str, Any]:
    base, router_path, app_key = _config()
    session = arguments.get("session")
    if not isinstance(session, str) or not session.strip():
        session = f"mcp-{uuid4().hex}"
    args = {k: v for k, v in arguments.items() if k != "session"}

    payload = {"tool": route, "session": session, "args": args}
    body = json.dumps(payload, ensure_ascii=False).encode("utf-8")
    req = urllib.request.Request(
        url=f"{base}{router_path}",
        data=body,
        headers={"Content-Type": "application/json", "X-Agent-Session": session},
        method="POST",
    )
    if app_key:
        req.add_header("X-NR-App-Key", app_key)

    try:
        with urllib.request.urlopen(req, timeout=12) as resp:
            text = resp.read().decode("utf-8", errors="replace")
            return {"ok": True, "status": resp.status, "body": text}
    except urllib.error.HTTPError as ex:
        text = ex.read().decode("utf-8", errors="replace")
        return {"ok": False, "status": ex.code, "body": text}
    except urllib.error.URLError as ex:
        return {"ok": False, "status": 0, "body": str(ex)}


def _handle_request(msg: dict[str, Any]) -> None:
    method = msg.get("method")
    id_value = msg.get("id")
    params = msg.get("params") or {}

    if method == "initialize":
        _success(
            id_value,
            {
                "protocolVersion": "2024-11-05",
                "serverInfo": {"name": "wiseravenshare-local-mcp", "version": "1.0.0"},
                "capabilities": {"tools": {}},
            },
        )
        return

    if method == "notifications/initialized":
        return

    if method == "tools/list":
        _success(
            id_value,
            {
                "tools": [
                    {
                        "name": spec.name,
                        "description": spec.description,
                        "inputSchema": spec.input_schema,
                    }
                    for spec in TOOL_SPECS.values()
                ]
            },
        )
        return

    if method == "tools/call":
        tool_name = params.get("name")
        arguments = params.get("arguments") or {}
        if not isinstance(tool_name, str) or tool_name not in TOOL_SPECS:
            _error(id_value, -32602, "Unknown tool name.")
            return
        if not isinstance(arguments, dict):
            _error(id_value, -32602, "Tool arguments must be an object.")
            return

        spec = TOOL_SPECS[tool_name]
        result = _post_tool(spec.route, arguments)
        _success(
            id_value,
            {
                "content": [
                    {
                        "type": "text",
                        "text": json.dumps(
                            {
                                "tool": tool_name,
                                "route": spec.route,
                                "status": result["status"],
                                "ok": result["ok"],
                                "response": result["body"],
                            },
                            ensure_ascii=False,
                        ),
                    }
                ],
                "isError": not bool(result["ok"]),
            },
        )
        return

    _error(id_value, -32601, f"Method not found: {method}")


def main() -> int:
    while True:
        message = _read_message()
        if message is None:
            return 0
        try:
            _handle_request(message)
        except Exception as ex:  # noqa: BLE001
            _error(message.get("id"), -32603, f"Internal error: {ex}")
            traceback.print_exc(file=sys.stderr)


if __name__ == "__main__":
    raise SystemExit(main())
