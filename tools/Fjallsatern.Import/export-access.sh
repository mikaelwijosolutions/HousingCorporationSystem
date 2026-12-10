#!/usr/bin/env bash
# Exports the Access tables to CSV with mdbtools (Linux/macOS).
# Usage: ./export-access.sh Fjdb2001b.accdb out-folder
set -euo pipefail
export LANG=C.UTF-8 LC_ALL=C.UTF-8
db="$1"; out="$2"; mkdir -p "$out"
for t in Medlem FD_medlem Ägare Andel Veckolista Vecka Paras Övriga; do
  mdb-export "$db" "$t" > "$out/$t.csv"
  echo "$t: $(($(wc -l < "$out/$t.csv") - 1)) rows"
done
