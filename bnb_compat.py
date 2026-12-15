from __future__ import annotations

import os
import re
import site
from pathlib import Path


def ensure_bnb_cuda_override() -> str | None:
    override = os.environ.get("BNB_CUDA_VERSION", "").strip()
    if not override:
        return None

    roots = [Path(p) / "bitsandbytes" for p in site.getsitepackages()]
    roots.append(Path(site.getusersitepackages()) / "bitsandbytes")
    libraries = [
        path
        for root in roots
        if root.exists()
        for path in root.glob("libbitsandbytes_cuda*.*")
    ]
    versions = sorted(
        {
            match.group(1)
            for path in libraries
            if (match := re.search(r"libbitsandbytes_cuda(\d+)", path.name))
        },
        key=int,
    )
    if override in versions or not versions:
        return override

    requested = int(override) if override.isdigit() else 10**9
    compatible = [version for version in versions if int(version) <= requested]
    replacement = "121" if "121" in versions else (compatible[-1] if compatible else versions[-1])
    os.environ["BNB_CUDA_VERSION"] = replacement
    print(
        f"Warning: BNB_CUDA_VERSION={override} is unavailable; "
        f"using installed bitsandbytes CUDA binary version {replacement}."
    )
    return replacement


ensure_bnb_cuda_override()
