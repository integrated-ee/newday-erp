#!/usr/bin/env bash
# Points this clone (and every worktree of it) at the repository's git hooks in .githooks/ (#446).
# Run once per clone: bash tools/install-hooks.sh   (Windows: from Git Bash)
set -euo pipefail
cd "$(git rev-parse --show-toplevel)"
git config core.hooksPath .githooks
echo "git hooks: core.hooksPath=.githooks (pre-push checks the system documentation, tools/system-docs.py)"
