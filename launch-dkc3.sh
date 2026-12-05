#!/usr/bin/env bash
set -eu
cd -- "$(dirname -- "${BASH_SOURCE[0]}")"
exec python3 headless-cli/bizhawk/launch_dkc3.py "$@"
