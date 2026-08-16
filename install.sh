#!/usr/bin/env bash
# Installs the standard into ~/.claude so Claude Code loads it in every project.
set -euo pipefail

TARGET="${1:-$HOME/.claude}"
SOURCE="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"

mkdir -p "$TARGET/skills"

if [ -f "$TARGET/CLAUDE.md" ] && ! cmp -s "$SOURCE/CLAUDE.md" "$TARGET/CLAUDE.md"; then
  cp "$TARGET/CLAUDE.md" "$TARGET/CLAUDE.md.bak"
  echo "Existing CLAUDE.md backed up to $TARGET/CLAUDE.md.bak"
fi

cp "$SOURCE/CLAUDE.md" "$TARGET/CLAUDE.md"
cp -R "$SOURCE/skills/." "$TARGET/skills/"

echo "Installed to $TARGET"
echo "  CLAUDE.md"
find "$SOURCE/skills" -maxdepth 1 -mindepth 1 -type d -exec basename {} \; | sort | sed 's/^/  skills\//'
