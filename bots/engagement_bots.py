"""
WiseRavenShare Engagement Bot Engine
=====================================
Runs 12 citizen-journalist bots that autonomously create accounts, publish stories,
and respond to each other and to real user posts.

Schedule per bot
----------------
  Active window : 28 hours  (10 posts, one every ~3 hours)
  Rest window   : 6 hours
  Stagger       : each bot starts 30 minutes after the previous one to avoid
                  synchronized bursts.

Posting cadence
---------------
  Posts     : one every 3 hours → 10 posts per 28-hour active window (exceeds ≥6)
  Comments  : one batch between each post pair → ≥4 comment interactions/cycle
  Upvotes   : scattered alongside comments (60 % chance per visited article)

Auth
----
  Bots obtain a JWT via POST /api/auth/cross-app-token using the configured
  CROSS_APP_KEY.  Each bot has a unique handle → deterministic stable user-id.

Configuration (env vars or .env file)
--------------------------------------
  NURAVEN_API_BASE   – default http://127.0.0.1:15000
  OLLAMA_BASE        – default http://127.0.0.1:11434/v1
  OLLAMA_MODEL       – default llama3.2
  CROSS_APP_KEY      – required (matches CrossApp:ApiKey in backend config)
  BOT_LOG_LEVEL      – DEBUG | INFO | WARNING  (default INFO)
  BOT_DRY_RUN        – 1 to log actions without calling the API
"""

from __future__ import annotations

import asyncio
import json
import logging
import os
import random
import sys
import time
from dataclasses import dataclass, field
from pathlib import Path
from typing import Any, Optional

import httpx

# Allow running from any working directory
sys.path.insert(0, str(Path(__file__).parent))
from personalities import BOT_PERSONALITIES, Personality  # noqa: E402

# ─────────────────────────────────────────────────────────────────────────────
# Configuration
# ─────────────────────────────────────────────────────────────────────────────

def _env(key: str, default: str = "") -> str:
    return os.getenv(key, default).strip()


API_BASE        = _env("NURAVEN_API_BASE", "http://127.0.0.1:15000")
OLLAMA_BASE     = _env("OLLAMA_BASE",      "http://127.0.0.1:11434/v1")
OLLAMA_MODEL    = _env("OLLAMA_MODEL",     "llama3.2")
CROSS_APP_KEY   = _env("CROSS_APP_KEY",    "E4NKEO9IzU9E3L2X")
SOURCE_APP      = "wiseravenshare-bot"
DRY_RUN         = _env("BOT_DRY_RUN", "0") == "1"

CYCLE_ACTIVE_H  = 28          # hours in active window
CYCLE_REST_H    = 6           # hours resting after active window
POST_INTERVAL_H = 3           # hours between posts
MIN_COMMENTS    = 4           # minimum comment interactions per cycle
STAGGER_MINS    = 30          # minutes between each bot's start

POSTS_PER_CYCLE = CYCLE_ACTIVE_H // POST_INTERVAL_H  # = 9  (posts at h0–h27)

logging.basicConfig(
    level=getattr(logging, _env("BOT_LOG_LEVEL", "INFO"), logging.INFO),
    format="%(asctime)s [%(name)-20s] %(levelname)-7s %(message)s",
    datefmt="%H:%M:%S",
)
log = logging.getLogger("bot.main")


# ────────────────────────────────────���────────────────────────────────────────
# Exceptions
# ─────────────────────────────────────────────────────────────────────────────

class ApiError(Exception):
    def __init__(self, status: int, body: str, url: str = ""):
        super().__init__(f"HTTP {status} @ {url}: {body[:200]}")
        self.status = status


# ─────────────────────────────────────────────────────────────────────────────
# Content Generation  (Ollama / OpenAI-compatible)
# ─────────────────────────────────────────────────────────────────────────────

ARTICLE_SCHEMA_HINT = (
    'Return ONLY a JSON object with exactly two string fields: '
    '"headline" and "body_text". No markdown fence, no extra keys.'
)

COMMENT_HINT = (
    "Return ONLY the comment text (2–5 sentences). "
    "No quotes, no preamble, no markdown."
)


async def _ollama_chat(
    system: str,
    user: str,
    temperature: float = 0.85,
    max_tokens: int = 500,
    timeout: float = 120.0,
) -> str:
    if DRY_RUN:
        return f'[DRY-RUN] system="{system[:40]}" user="{user[:40]}"'
    payload = {
        "model": OLLAMA_MODEL,
        "messages": [
            {"role": "system",  "content": system},
            {"role": "user",    "content": user},
        ],
        "temperature": temperature,
        "max_tokens":  max_tokens,
    }
    async with httpx.AsyncClient(timeout=timeout) as client:
        resp = await client.post(f"{OLLAMA_BASE}/chat/completions", json=payload)
        resp.raise_for_status()
        return resp.json()["choices"][0]["message"]["content"].strip()


async def generate_article(bot: BotAgent) -> dict[str, str]:
    """Ask the LLM to write an original article as this bot's persona."""
    p = bot.personality
    topic = random.choice(p.topics)
    city_hint = f" in {p.city}, {p.state}" if p.city else ""
    user_msg = (
        f"Write a short citizen journalism article{city_hint} about: {topic}.\n"
        f"Keep the body under 180 words.\n{ARTICLE_SCHEMA_HINT}"
    )
    raw = await _ollama_chat(p.system_prompt, user_msg, temperature=0.9, max_tokens=400)
    # Strip any stray fences
    raw = raw.strip().lstrip("```json").lstrip("```").rstrip("```").strip()
    try:
        data = json.loads(raw)
        return {
            "headline":  str(data["headline"]).strip(),
            "body_text": str(data["body_text"]).strip(),
        }
    except Exception:
        # Graceful fallback: use raw text as body
        return {
            "headline":  f"{p.name} reports: {topic[:60]}",
            "body_text": raw[:500],
        }


async def generate_comment(bot: BotAgent, article_headline: str, article_body: str) -> str:
    """Ask the LLM to write a comment on another article as this bot's persona."""
    p = bot.personality
    user_msg = (
        f"A citizen journalist posted this article:\n"
        f"Headline: {article_headline}\n"
        f"Body (excerpt): {article_body[:300]}\n\n"
        f"Write an in-character comment reacting to this article.\n{COMMENT_HINT}"
    )
    return await _ollama_chat(p.system_prompt, user_msg, temperature=0.8, max_tokens=200, timeout=90.0)


# ─────────────────────────────────────────────────────────────────────────────
# API helpers
# ─────────────────────────────────────────────────────────────────────────────

async def _post(http: httpx.AsyncClient, url: str, **kwargs) -> dict:
    resp = await http.post(url, **kwargs)
    if not resp.is_success:
        raise ApiError(resp.status_code, resp.text, url)
    return resp.json()


async def _get(http: httpx.AsyncClient, url: str, **kwargs) -> dict:
    resp = await http.get(url, **kwargs)
    if not resp.is_success:
        raise ApiError(resp.status_code, resp.text, url)
    return resp.json()


async def acquire_token(bot_id: str, http: httpx.AsyncClient, display_name: str = "") -> str:
    """Obtain a JWT via cross-app-token (simulates account creation + login)."""
    if DRY_RUN:
        return "DRY-RUN-TOKEN"
    data = await _post(
        http,
        f"{API_BASE}/api/auth/cross-app-token",
        headers={
            "X-NR-App-Key":          CROSS_APP_KEY,
            "X-Source-App":          SOURCE_APP,
            "X-Source-User-Id":      bot_id,
            "X-Source-Display-Name": display_name or "",
        },
    )
    return data["token"]


async def publish_article(
    token: str,
    article: dict[str, str],
    zip_code: str,
    http: httpx.AsyncClient,
) -> str:
    """Publish a story; returns the new articleId."""
    if DRY_RUN:
        log.info("[DRY-RUN] Would publish: %s", article["headline"][:60])
        return "00000000-0000-0000-0000-000000000000"
    payload = {
        "mediaSubmissionId":    None,
        "zipCode":              zip_code,
        "rawHeadline":          article["headline"],
        "rawDraftText":         article["body_text"],
        "publishedHeadline":    article["headline"],
        "publishedBodyText":    article["body_text"],
        "acceptedEditsCount":   0,
        "headlineMatchScore":   None,
        "aiSuggestionsSnapshot": None,
    }
    data = await _post(
        http,
        f"{API_BASE}/api/journalism/publish",
        json=payload,
        headers={"Authorization": f"Bearer {token}"},
    )
    return data["articleId"]


async def fetch_feed(http: httpx.AsyncClient, page: int = 1, page_size: int = 20) -> list[dict]:
    """Fetch national feed articles."""
    try:
        data = await _get(
            http,
            f"{API_BASE}/api/journalism/feed",
            params={"scope": "national", "page": page, "pageSize": page_size},
        )
        return data.get("articles") or []
    except ApiError:
        return []


async def add_comment(
    token: str,
    article_id: str,
    body: str,
    display_name: str,
    http: httpx.AsyncClient,
) -> None:
    if DRY_RUN:
        log.info("[DRY-RUN] Would comment on %s: %s", article_id[:8], body[:60])
        return
    await _post(
        http,
        f"{API_BASE}/api/journalism/feed/{article_id}/comment",
        json={"body": body, "displayName": display_name, "isBot": True},
        headers={"Authorization": f"Bearer {token}"},
    )


async def toggle_upvote(token: str, article_id: str, http: httpx.AsyncClient) -> None:
    if DRY_RUN:
        return
    try:
        await _post(
            http,
            f"{API_BASE}/api/journalism/feed/{article_id}/upvote",
            headers={"Authorization": f"Bearer {token}"},
        )
    except ApiError:
        pass  # upvote failures are non-critical


# ─────────────────────────────────────────────────────────────────────────────
# Bot Agent
# ─────────────────────────────────────────────────────────────────────────────

@dataclass
class BotAgent:
    personality: Personality
    start_offset_seconds: float = 0.0
    _token: Optional[str] = field(default=None, init=False, repr=False)
    _token_expiry: float   = field(default=0.0, init=False, repr=False)

    @property
    def bot_id(self) -> str:
        return f"bot-{self.personality.handle}"

    @property
    def log(self) -> logging.Logger:
        return logging.getLogger(f"bot.{self.personality.handle}")

    # ── Token management ──────────────────────────────────────────────────

    async def _ensure_token(self, http: httpx.AsyncClient) -> str:
        now = time.monotonic()
        if self._token and now < self._token_expiry:
            return self._token
        self.log.info("Acquiring token for %s (%s)", self.personality.name, self.bot_id)
        self._token = await acquire_token(self.bot_id, http, self.personality.name)
        self._token_expiry = now + 20 * 3600  # re-auth before 24-hour expiry
        return self._token

    # ── Single post ───────────────────────────────────────────────────────

    async def _do_post(self, http: httpx.AsyncClient) -> None:
        token = await self._ensure_token(http)
        self.log.info("Generating article…")
        article    = await generate_article(self)
        article_id = await publish_article(token, article, self.personality.zip_code, http)
        self.log.info("✓ Published [%s]: %s", article_id[:8], article["headline"][:70])

    # ── Comment batch ─────────────────────────────────────────────────────

    async def _do_comment_batch(self, http: httpx.AsyncClient, n: int = 2) -> int:
        """
        Read the feed, comment on up to `n` articles by other authors.
        Returns the number of comments actually posted.
        """
        token = await self._ensure_token(http)
        feed  = await fetch_feed(http)
        if not feed:
            self.log.debug("Feed is empty; skipping comment batch.")
            return 0

        # Prefer articles not authored by this bot
        others = [a for a in feed if a.get("authorUserId") != self.bot_id]
        pool   = others if others else feed
        targets = random.sample(pool, min(n, len(pool)))

        count = 0
        for article in targets:
            article_id = str(article["id"])
            headline   = article.get("headline", "")
            body       = article.get("bodyText", "")
            try:
                comment_text = await generate_comment(self, headline, body)
                await add_comment(
                    token, article_id, comment_text,
                    self.personality.name, http,
                )
                self.log.info(
                    "✓ Commented on [%s]: '%s…'",
                    article_id[:8], headline[:50],
                )
                count += 1
                # Sometimes upvote too
                if random.random() < 0.60:
                    await toggle_upvote(token, article_id, http)
                # Polite pause between actions
                await asyncio.sleep(random.uniform(5, 20))
            except Exception as exc:
                self.log.warning("Comment failed on article %s: %s", article_id[:8], exc)

        return count

    # ── Active cycle ──────────────────────────────────────────────────────

    async def run_active_cycle(self, http: httpx.AsyncClient) -> None:
        """
        Execute one full 28-hour active window.

        Timeline (approximate)
        ----------------------
        h00  post  h01.5 comment  h03  post  h04.5 comment … h27 post
        """
        cycle_start = asyncio.get_event_loop().time()
        interval_s  = POST_INTERVAL_H * 3600

        # Build a sorted schedule of (action, seconds_from_start)
        events: list[tuple[str, float]] = []
        for i in range(POSTS_PER_CYCLE):
            post_t    = i * interval_s
            comment_t = post_t + interval_s * 0.5
            events.append(("post",    post_t))
            events.append(("comment", comment_t))

        events.sort(key=lambda x: x[1])

        comments_made = 0

        for action, target_offset in events:
            # Only act within the active window
            if target_offset >= CYCLE_ACTIVE_H * 3600:
                break

            # Sleep until the next scheduled slot (with ±2-min jitter)
            elapsed = asyncio.get_event_loop().time() - cycle_start
            wait    = target_offset - elapsed + random.uniform(-120, 120)
            if wait > 0:
                self.log.debug(
                    "Sleeping %.1f min until next %s…", wait / 60, action
                )
                await asyncio.sleep(wait)

            try:
                if action == "post":
                    await self._do_post(http)
                elif action == "comment":
                    n = await self._do_comment_batch(http, n=2)
                    comments_made += n
            except asyncio.CancelledError:
                raise
            except Exception as exc:
                self.log.warning("Error during %s: %s", action, exc)

        # Top-up comments if we fell short of the minimum
        safety = 0
        while comments_made < MIN_COMMENTS and safety < 4:
            safety += 1
            try:
                n = await self._do_comment_batch(http, n=2)
                comments_made += n
                if n == 0:
                    break
                await asyncio.sleep(60)
            except Exception as exc:
                self.log.warning("Top-up comment failed: %s", exc)
                break

        self.log.info(
            "Active cycle complete — posts: %d, comments: %d. Resting %dh.",
            POSTS_PER_CYCLE, comments_made, CYCLE_REST_H,
        )

    # ── Main bot loop ─────────────────────────────────────────────────────

    async def run(self) -> None:
        """Stagger start, then repeat active → rest → active → …"""
        if self.start_offset_seconds > 0:
            self.log.info(
                "'%s' waiting %.1f min before first cycle…",
                self.personality.name, self.start_offset_seconds / 60,
            )
            await asyncio.sleep(self.start_offset_seconds)

        self.log.info(
            "Bot '%s' (%s) is live!  API=%s  Model=%s",
            self.personality.name, self.personality.handle, API_BASE, OLLAMA_MODEL,
        )

        async with httpx.AsyncClient(timeout=180.0) as http:
            while True:
                try:
                    await self.run_active_cycle(http)
                except asyncio.CancelledError:
                    self.log.info("Bot '%s' cancelled.", self.personality.name)
                    return
                except Exception as exc:
                    self.log.exception("Cycle crashed: %s — will retry after rest.", exc)
                finally:
                    rest_s = CYCLE_REST_H * 3600
                    self.log.info(
                        "'%s' resting for %d hours.", self.personality.name, CYCLE_REST_H
                    )
                    await asyncio.sleep(rest_s)


# ─────────────────────────────────────────────────────────────────────────────
# Entry point
# ─────────────────────────────────────────────────────────────────────────────

async def main() -> None:
    bots = [
        BotAgent(
            personality=p,
            start_offset_seconds=i * STAGGER_MINS * 60,
        )
        for i, p in enumerate(BOT_PERSONALITIES)
    ]

    mode = "DRY-RUN" if DRY_RUN else "LIVE"
    log.info(
        "Starting %d WiseRavenShare engagement bots [%s]  API=%s",
        len(bots), mode, API_BASE,
    )
    log.info("Cycle:  %dh active / %dh rest  |  Posts every %dh  |  Min %d comments/cycle",
             CYCLE_ACTIVE_H, CYCLE_REST_H, POST_INTERVAL_H, MIN_COMMENTS)

    await asyncio.gather(*(bot.run() for bot in bots))


if __name__ == "__main__":
    try:
        asyncio.run(main())
    except KeyboardInterrupt:
        log.info("Bots stopped by user.")
