#!/usr/bin/env python3
"""Check that an openlcr-p1 checkout still offers what OpenLCR Studio relies on.

Usage: python check_compat.py PATH_TO_OPENLCR_P1
This runs the checkout's own tools/openlcr.py with --help; nothing is flashed.
"""
from pathlib import Path
import subprocess
import sys

HELP = {"build": ["--build-date"],
        "ports": [],
        "flash": ["--port", "--confirm-test-device", "--dry-run"]}
# Output text the app parses.
TEXT = ["Sending firmware: {i:3}/{n} blocks", "[CH341 candidate", "transfer interrupted"]


def main() -> int:
    if len(sys.argv) != 2:
        print(__doc__)
        return 2
    cli = Path(sys.argv[1]).resolve() / "tools" / "openlcr.py"
    if not cli.is_file():
        print(f"Not an openlcr-p1 checkout: {cli} is missing")
        return 2
    problems = []
    for command, options in HELP.items():
        run = subprocess.run([sys.executable, "-B", str(cli), command, "--help"],
                             capture_output=True, text=True)
        if run.returncode != 0:
            problems.append(f"command '{command}' is not available")
            continue
        problems += [f"'{command}' has no {o} option" for o in options if o not in run.stdout]
    source = cli.read_text(encoding="utf-8")
    problems += [f"output text changed: {t!r}" for t in TEXT if t not in source]
    print("\n".join(problems) if problems else "Compatible.")
    return 1 if problems else 0


if __name__ == "__main__":
    raise SystemExit(main())
