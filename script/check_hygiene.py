#!/usr/bin/env python3
"""Enforce repository hygiene rules (tracked file sizes and disallowed binary extensions)."""

import subprocess
import sys
from pathlib import Path

MAX_BYTES = 500 * 1024  # 500 KB
DISALLOWED_EXTENSIONS = {".exe", ".zip", ".dll", ".docx"}
ALLOWLIST_PATH = Path(".github/hygiene-allowlist.txt")


def main() -> int:
    allowlist: set[str] = set()
    if ALLOWLIST_PATH.exists():
        for line in ALLOWLIST_PATH.read_text(encoding="utf-8").splitlines():
            stripped = line.strip()
            if stripped and not stripped.startswith("#"):
                allowlist.add(stripped)

    tracked = subprocess.check_output(["git", "ls-files", "-z"]).decode("utf-8").split("\0")
    tracked = [p for p in tracked if p]

    oversized: list[tuple[str, int]] = []
    disallowed: list[str] = []

    for rel_path in tracked:
        path = Path(rel_path)
        if not path.is_file():
            continue
        suffix = path.suffix.lower()
        if suffix in DISALLOWED_EXTENSIONS:
            disallowed.append(rel_path)
        size = path.stat().st_size
        if size > MAX_BYTES and rel_path not in allowlist:
            oversized.append((rel_path, size))

    failed = False
    if disallowed:
        failed = True
        print("ERROR: Disallowed tracked binary/archive files found:")
        for p in sorted(disallowed):
            print(f"  - {p}")
        print("Attach release archives and executables to GitHub Releases instead of committing them.")

    if oversized:
        failed = True
        print(f"ERROR: Tracked files exceeding {MAX_BYTES} bytes (500 KB) without allowlist entry:")
        for p, size in sorted(oversized, key=lambda item: -item[1]):
            print(f"  - {p} ({size:,} bytes)")
        print(f"Reduce file size, publish as a GitHub Release asset, or add an explicit entry to {ALLOWLIST_PATH}.")

    if failed:
        return 1

    print(f"Repository hygiene OK ({len(tracked)} tracked files checked, {len(allowlist)} allowlisted).")
    return 0


if __name__ == "__main__":
    sys.exit(main())
