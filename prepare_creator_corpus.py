"""
prepare_creator_corpus.py

Build a structured creator corpus for songwriting + journaling pretraining.

Output format examples:
  [SONG]
  title: Untitled
  key: unknown
  tempo: unknown
  mood: reflective
  structure: verse, chorus, verse, chorus
  [verse]
  ...
  [chorus]
  ...
  [theory]
  ...

  [JOURNAL]
  date: unknown
  mood: reflective
  prompt: ...
  entry:
  ...

  [THEORY]
  topic: chord progression
  explanation:
  ...
"""

import argparse
import os
import re
from typing import Iterable


def _read_docs(path: str) -> list[str]:
    with open(path, "r", encoding="utf-8", errors="ignore") as f:
        raw = f.read()
    return [d.strip() for d in raw.split("\n\n") if d.strip()]


def _iter_lines(path: str) -> Iterable[str]:
    with open(path, "r", encoding="utf-8", errors="ignore") as f:
        for line in f:
            line = line.strip()
            if line:
                yield line


def _first_sentence(text: str, max_chars: int = 120) -> str:
    parts = re.split(r"(?<=[.!?])\s+", text.strip())
    sentence = parts[0] if parts else text.strip()
    return sentence[:max_chars].strip()


def _guess_mood(text: str) -> str:
    t = text.lower()
    if any(k in t for k in ("grief", "loss", "alone", "sad", "melanch")):
        return "melancholic"
    if any(k in t for k in ("hope", "dream", "light", "rise", "joy")):
        return "hopeful"
    if any(k in t for k in ("anger", "rage", "fire", "fight")):
        return "intense"
    return "reflective"


def _is_theory_doc(text: str) -> bool:
    t = text.lower()
    theory_terms = (
        "chord",
        "progression",
        "cadence",
        "scale",
        "mode",
        "tonic",
        "dominant",
        "subdominant",
        "modulation",
        "harmony",
        "counterpoint",
        "voice leading",
        "key signature",
        "tempo",
        "meter",
        "time signature",
    )
    return sum(1 for k in theory_terms if k in t) >= 2


def _is_journal_doc(text: str) -> bool:
    t = text.lower()
    first_person = (" i ", " my ", " me ", " myself ")
    reflective = ("felt", "feeling", "today", "yesterday", "learned", "realized", "grateful")
    return any(k in f" {t} " for k in first_person) and any(k in t for k in reflective)


def _is_song_doc(text: str) -> bool:
    t = text.lower()
    markers = ("[verse]", "[chorus]", "verse", "chorus", "bridge", "lyrics")
    return any(k in t for k in markers)


def _as_song(text: str) -> str:
    cleaned = text.strip()
    if "[verse]" not in cleaned.lower():
        cleaned = f"[verse]\n{cleaned}\n\n[chorus]\n{_first_sentence(cleaned)}"
    mood = _guess_mood(cleaned)
    theory = (
        "Use stable tonic-centered harmony in the verse and add lift by increasing "
        "harmonic rhythm or introducing brighter scale degrees in the chorus."
    )
    return (
        "[SONG]\n"
        "title: Untitled\n"
        "key: unknown\n"
        "tempo: unknown\n"
        f"mood: {mood}\n"
        "structure: verse, chorus, verse, chorus\n\n"
        f"{cleaned}\n\n"
        "[theory]\n"
        f"{theory}\n"
    )


def _as_theory(text: str) -> str:
    topic = "music theory note"
    t = text.lower()
    if "cadence" in t:
        topic = "cadence"
    elif "modulation" in t:
        topic = "modulation"
    elif "chord" in t or "progression" in t:
        topic = "chord progression"
    elif "scale" in t or "mode" in t:
        topic = "scale and mode"
    return (
        "[THEORY]\n"
        f"topic: {topic}\n"
        "explanation:\n"
        f"{text.strip()}\n"
    )


def _as_journal(text: str) -> str:
    mood = _guess_mood(text)
    prompt = _first_sentence(text)
    return (
        "[JOURNAL]\n"
        "date: unknown\n"
        f"mood: {mood}\n"
        f"prompt: {prompt}\n"
        "entry:\n"
        f"{text.strip()}\n"
    )


def build_creator_corpus(
    fineweb_input: str,
    output_path: str,
    lyrics_input: str | None = None,
    theory_input: str | None = None,
    journal_input: str | None = None,
    max_song: int = 20000,
    max_theory: int = 20000,
    max_journal: int = 20000,
) -> dict:
    docs = _read_docs(fineweb_input)

    songs: list[str] = []
    theories: list[str] = []
    journals: list[str] = []

    for doc in docs:
        if len(doc) < 80:
            continue
        if len(theories) < max_theory and _is_theory_doc(doc):
            theories.append(_as_theory(doc))
        if len(journals) < max_journal and _is_journal_doc(doc):
            journals.append(_as_journal(doc))
        if len(songs) < max_song and _is_song_doc(doc):
            songs.append(_as_song(doc))
        if len(songs) >= max_song and len(theories) >= max_theory and len(journals) >= max_journal:
            break

    # Optional licensed/curated side corpora (one sample per line).
    if lyrics_input and os.path.exists(lyrics_input):
        for line in _iter_lines(lyrics_input):
            if len(songs) >= max_song:
                break
            songs.append(_as_song(line))

    if theory_input and os.path.exists(theory_input):
        for line in _iter_lines(theory_input):
            if len(theories) >= max_theory:
                break
            theories.append(_as_theory(line))

    if journal_input and os.path.exists(journal_input):
        for line in _iter_lines(journal_input):
            if len(journals) >= max_journal:
                break
            journals.append(_as_journal(line))

    merged = songs + theories + journals
    os.makedirs(os.path.dirname(output_path), exist_ok=True)
    with open(output_path, "w", encoding="utf-8") as f:
        f.write("\n\n".join(merged))
        f.write("\n")

    return {
        "total_docs_in": len(docs),
        "song_samples": len(songs),
        "theory_samples": len(theories),
        "journal_samples": len(journals),
        "total_out": len(merged),
        "output_path": output_path,
    }


def main() -> None:
    parser = argparse.ArgumentParser(description="Build structured creator corpus.")
    parser.add_argument("--fineweb-input", default="data/raw/fineweb_sample.txt")
    parser.add_argument("--lyrics-input", default=None, help="Optional licensed lyrics file, one sample per line.")
    parser.add_argument("--theory-input", default=None, help="Optional curated theory file, one sample per line.")
    parser.add_argument("--journal-input", default=None, help="Optional curated journal file, one sample per line.")
    parser.add_argument("--output-path", default="data/processed/creator_corpus.txt")
    parser.add_argument("--max-song", type=int, default=20000)
    parser.add_argument("--max-theory", type=int, default=20000)
    parser.add_argument("--max-journal", type=int, default=20000)
    args = parser.parse_args()

    stats = build_creator_corpus(
        fineweb_input=args.fineweb_input,
        output_path=args.output_path,
        lyrics_input=args.lyrics_input,
        theory_input=args.theory_input,
        journal_input=args.journal_input,
        max_song=args.max_song,
        max_theory=args.max_theory,
        max_journal=args.max_journal,
    )

    print("Creator corpus built:")
    for k, v in stats.items():
        print(f"  {k}: {v}")


if __name__ == "__main__":
    main()

