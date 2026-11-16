from __future__ import annotations

import argparse
import json
import os
import sys
import urllib.error
import urllib.request
from uuid import uuid4


def _config() -> tuple[str, str, str]:
    base_url = os.getenv(
        "WISERAVENSHARE_BASE_URL",
        os.getenv("WISERAVENSHARE_ROUTER_BASE_URL", "http://127.0.0.1:5099"),
    ).rstrip("/")
    schema_path = os.getenv("WISERAVENSHARE_SCHEMA_PATH", "/agent/tools/schema")
    return base_url, schema_path, os.getenv("WISERAVENSHARE_ROUTER_PATH", "/agent/router/execute")


def _request_json(method: str, url: str, payload: dict | None, app_key: str | None) -> tuple[int, str]:
    body = None if payload is None else json.dumps(payload, ensure_ascii=False).encode("utf-8")
    headers = {"Accept": "application/json"}
    if payload is not None:
        headers["Content-Type"] = "application/json"
    if app_key:
        headers["X-NR-App-Key"] = app_key
    req = urllib.request.Request(url=url, data=body, method=method, headers=headers)
    try:
        with urllib.request.urlopen(req, timeout=15) as resp:
            return resp.status, resp.read().decode("utf-8", errors="replace")
    except urllib.error.HTTPError as ex:
        return ex.code, ex.read().decode("utf-8", errors="replace")
    except urllib.error.URLError as ex:
        return 0, str(ex)


def cmd_schemas(app_key: str | None) -> int:
    base, schema_path, _ = _config()
    status, body = _request_json("GET", f"{base}{schema_path}", None, app_key)
    print(f"status={status}")
    print(body)
    return 0 if status == 200 else 1


def cmd_call(tool: str, args_json: str, session: str | None, app_key: str | None) -> int:
    base, _, execute_path = _config()
    try:
        parsed_args = json.loads(args_json)
    except json.JSONDecodeError as ex:
        print(f"Invalid --args-json: {ex}", file=sys.stderr)
        return 2

    if not isinstance(parsed_args, dict):
        print("--args-json must decode to a JSON object.", file=sys.stderr)
        return 2

    payload = {
        "tool": tool,
        "session": session or f"direct-{uuid4().hex}",
        "args": parsed_args,
    }
    status, body = _request_json("POST", f"{base}{execute_path}", payload, app_key)
    print(f"status={status}")
    print(body)
    return 0 if 200 <= status < 300 else 1


def parse_args() -> argparse.Namespace:
    p = argparse.ArgumentParser(
        description="Direct tool-calling bridge for Wiseravenshare router execution."
    )
    p.add_argument(
        "--app-key",
        default=os.getenv("WISERAVENSHARE_APP_KEY"),
        help="Cross-app key for X-NR-App-Key header (or use WISERAVENSHARE_APP_KEY env var).",
    )

    sub = p.add_subparsers(dest="command", required=True)
    sub.add_parser("schemas", help="Fetch tool schemas from /agent/tools/schema.")

    call = sub.add_parser("call", help="Execute a tool call through /agent/router/execute.")
    call.add_argument("--tool", required=True, help="Tool route, e.g. karaoke/tempo.")
    call.add_argument(
        "--args-json",
        required=True,
        help='JSON object string, e.g. "{\"bpm_delta\":2}".',
    )
    call.add_argument("--session", help="Optional session id.")

    return p.parse_args()


def main() -> int:
    args = parse_args()
    if args.command == "schemas":
        return cmd_schemas(args.app_key)
    if args.command == "call":
        return cmd_call(args.tool, args.args_json, args.session, args.app_key)
    return 2


if __name__ == "__main__":
    raise SystemExit(main())
