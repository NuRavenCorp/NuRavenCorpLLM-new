"""
Build a tool-calling SFT dataset for the Wiseravenshare control plane.

Output:
  data/finetune_wiseravenshare_agent/combined_train.jsonl
  data/finetune_wiseravenshare_agent/combined_val.jsonl
  data/finetune_wiseravenshare_agent/stats.json
"""

from __future__ import annotations

import argparse
import json
import random
from pathlib import Path
from typing import Any

SYSTEM_PROMPT = (
    "You are the Wiseravenshare AI control plane. "
    "When the user requests an action, return only strict JSON with keys "
    "'name' and 'arguments' matching one available tool."
)
BRAIN_REGION = "prefrontal_cortex"
BRAIN_FUNCTION = "agent_orchestration"

TOOLS = [
    "create_social_post",
    "post_comment",
    "create_repost",
    "send_direct_message",
    "fetch_unread_notifications",
    "get_post_partials",
    "get_recent_chat",
    "queue_karaoke_job",
    "approve_action",
    "reject_action",
]

POST_MESSAGES = [
    "New karaoke track dropped tonight. Join the room and sing live.",
    "Podcast episode is now published with full timestamps.",
    "Live Q&A starts in 10 minutes. Bring your questions.",
    "We shipped new lyric sync improvements today.",
]

HASHTAGS = ["karaoke", "music", "podcast", "live", "wiseravenshare", "ai", "creator"]

DM_MESSAGES = [
    "Thanks for the support on the new track.",
    "Can you review the latest mix and share feedback?",
    "Your collaboration request was approved.",
]

COMMENTS = [
    "Great performance. Keep it up.",
    "Thanks for joining the live room.",
    "Nice mix quality on this upload.",
]

TRACK_FILES = [
    "E:/uploads/karaoke/midnight_vibes.wav",
    "E:/uploads/karaoke/riverlight_session.mp3",
    "E:/uploads/karaoke/city_echo_take1.wav",
]


def _assistant_json(name: str, arguments: dict[str, Any]) -> str:
    return json.dumps({"name": name, "arguments": arguments}, ensure_ascii=False)


def _mk_entry(user_prompt: str, tool_name: str, arguments: dict[str, Any]) -> dict[str, Any]:
    return {
        "brain_region": BRAIN_REGION,
        "brain_function": BRAIN_FUNCTION,
        "messages": [
            {"role": "system", "content": SYSTEM_PROMPT},
            {"role": "user", "content": user_prompt},
            {"role": "assistant", "content": _assistant_json(tool_name, arguments)},
        ]
    }


def _build_examples(target_count: int, seed: int) -> list[dict[str, Any]]:
    rng = random.Random(seed)
    rows: list[dict[str, Any]] = []
    action_ids = [f"act_{i:04d}" for i in range(1, max(target_count // 6, 20))]

    while len(rows) < target_count:
        template_id = rng.randint(0, 9)
        post_id = str(rng.randint(10, 9999))
        user_id = str(rng.randint(2, 3000))
        sender_id = str(rng.randint(1, 50))
        conversation_id = f"conv_{rng.randint(100, 9999)}"
        song_id = f"song_{rng.randint(1000, 9999)}"
        action_id = rng.choice(action_ids)

        if template_id == 0:
            content = rng.choice(POST_MESSAGES)
            tags = rng.sample(HASHTAGS, k=2)
            rows.append(
                _mk_entry(
                    f"Publish this update: '{content}' with tags {tags[0]} and {tags[1]}.",
                    "create_social_post",
                    {
                        "content": content,
                        "hashtags": tags,
                        "user_id": "agent",
                        "require_approval": True,
                    },
                )
            )
        elif template_id == 1:
            comment = rng.choice(COMMENTS)
            rows.append(
                _mk_entry(
                    f"Reply to post {post_id} with: {comment}",
                    "post_comment",
                    {"post_id": post_id, "content": comment, "user_id": "agent", "require_approval": True},
                )
            )
        elif template_id == 2:
            rows.append(
                _mk_entry(
                    f"Repost post {post_id} with a quote: this is fire.",
                    "create_repost",
                    {
                        "post_id": post_id,
                        "quote_text": "This is fire.",
                        "user_id": "agent",
                        "require_approval": True,
                    },
                )
            )
        elif template_id == 3:
            message = rng.choice(DM_MESSAGES)
            rows.append(
                _mk_entry(
                    f"Send a DM to user {user_id} saying '{message}'.",
                    "send_direct_message",
                    {
                        "recipient_id": user_id,
                        "message_text": message,
                        "sender_id": sender_id,
                        "require_approval": True,
                    },
                )
            )
        elif template_id == 4:
            rows.append(
                _mk_entry(
                    f"Get unread notifications for user {user_id}.",
                    "fetch_unread_notifications",
                    {"user_id": user_id, "limit": 15},
                )
            )
        elif template_id == 5:
            rows.append(
                _mk_entry(
                    f"What are the interaction partials for post {post_id} with 1200 views?",
                    "get_post_partials",
                    {"post_id": post_id, "views": 1200},
                )
            )
        elif template_id == 6:
            rows.append(
                _mk_entry(
                    f"Read the latest 20 messages in conversation {conversation_id} for user {user_id}.",
                    "get_recent_chat",
                    {"conversation_id": conversation_id, "user_id": user_id, "limit": 20},
                )
            )
        elif template_id == 7:
            track = rng.choice(TRACK_FILES)
            rows.append(
                _mk_entry(
                    f"Queue karaoke generation for {track} using song id {song_id}.",
                    "queue_karaoke_job",
                    {
                        "song_id": song_id,
                        "audio_path": track,
                        "audio_url": f"https://cdn.wiseravenshare.com/karaoke/{song_id}/input.wav",
                        "channel": "default",
                        "announce_on_social": True,
                    },
                )
            )
        elif template_id == 8:
            rows.append(
                _mk_entry(
                    f"Approve pending action {action_id} with note 'looks good'.",
                    "approve_action",
                    {"action_id": action_id, "reviewer_id": "admin", "note": "looks good"},
                )
            )
        else:
            rows.append(
                _mk_entry(
                    f"Reject pending action {action_id} with note 'needs revision'.",
                    "reject_action",
                    {"action_id": action_id, "reviewer_id": "admin", "note": "needs revision"},
                )
            )
    return rows


def _write_jsonl(path: Path, rows: list[dict[str, Any]]) -> None:
    path.parent.mkdir(parents=True, exist_ok=True)
    with path.open("w", encoding="utf-8") as f:
        for row in rows:
            f.write(json.dumps(row, ensure_ascii=False) + "\n")


def parse_args() -> argparse.Namespace:
    parser = argparse.ArgumentParser(description="Build Wiseravenshare tool-calling dataset.")
    parser.add_argument("--out-dir", default="./data/finetune_wiseravenshare_agent")
    parser.add_argument("--total", type=int, default=6000)
    parser.add_argument("--val-split", type=float, default=0.05)
    parser.add_argument("--seed", type=int, default=42)
    return parser.parse_args()


def main() -> None:
    args = parse_args()
    rng = random.Random(args.seed)

    rows = _build_examples(args.total, args.seed)
    rng.shuffle(rows)

    val_count = max(1, int(len(rows) * args.val_split))
    val_rows = rows[:val_count]
    train_rows = rows[val_count:]

    out_dir = Path(args.out_dir)
    train_path = out_dir / "combined_train.jsonl"
    val_path = out_dir / "combined_val.jsonl"
    stats_path = out_dir / "stats.json"

    _write_jsonl(train_path, train_rows)
    _write_jsonl(val_path, val_rows)

    stats = {
        "total": len(rows),
        "train_count": len(train_rows),
        "val_count": len(val_rows),
        "val_split": args.val_split,
        "tools": TOOLS,
        "brain_region": BRAIN_REGION,
        "brain_function": BRAIN_FUNCTION,
    }
    stats_path.write_text(json.dumps(stats, indent=2), encoding="utf-8")

    print(f"Wrote train: {train_path}", flush=True)
    print(f"Wrote val:   {val_path}", flush=True)
    print(f"Wrote stats: {stats_path}", flush=True)


if __name__ == "__main__":
    main()
