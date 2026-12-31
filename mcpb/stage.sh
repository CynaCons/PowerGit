#!/usr/bin/env bash
# Copies the MCP server into $1, the folder bundle.mjs packs. Run from the repository root.
set -euo pipefail
cp mcpb/bridge.mjs LICENSE.md "$1/"
