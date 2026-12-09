#!/bin/bash
# Compatibility entry point for existing scripts.
exec bash "$(dirname "$0")/../tests/Integration/run.sh" "$@"
