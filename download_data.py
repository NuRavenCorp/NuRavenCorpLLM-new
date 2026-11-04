"""
download_data.py - Download a sizable raw text dataset for LLM training.

Uses FineWeb-Edu (sample-10BT), a high-quality educational web corpus.
Saves 500MB of raw text to ./data/raw/fineweb_sample.txt
"""

import os
from datasets import load_dataset
from tqdm import tqdm


def download_fineweb_sample(max_mb: int = 500):
    """Stream FineWeb-Edu and save raw text until max_mb is reached."""
    output_dir = os.path.join("data", "raw")
    os.makedirs(output_dir, exist_ok=True)
    output_path = os.path.join(output_dir, "fineweb_sample.txt")

    max_bytes = max_mb * 1024 * 1024
    current_bytes = 0

    print(f"Streaming FineWeb-Edu (sample-10BT), saving up to {max_mb}MB...")
    print(f"Output: {output_path}")

    # streaming=True means we do not download the full 10B tokens
    dataset = load_dataset(
        "HuggingFaceFW/fineweb-edu",
        name="sample-10BT",
        split="train",
        streaming=True,
    )

    with open(output_path, "w", encoding="utf-8") as f:
        pbar = tqdm(total=max_bytes, unit="B", unit_scale=True, desc="Downloading")

        for row in dataset:
            text = row.get("text", "")
            if not text.strip():
                continue

            # Write document with paragraph break
            f.write(text + "\n\n")

            added = len(text.encode("utf-8"))
            current_bytes += added
            pbar.update(added)

            if current_bytes >= max_bytes:
                break

        pbar.close()

    actual_mb = current_bytes / (1024 * 1024)
    print(f"Saved {actual_mb:.1f}MB of raw text to {output_path}")

    # Quick sanity check
    with open(output_path, "r", encoding="utf-8") as f:
        sample = f.read(500)
    print(f"\nFirst 500 chars:\n{sample[:500]}...")


if __name__ == "__main__":
    download_fineweb_sample(max_mb=500)
