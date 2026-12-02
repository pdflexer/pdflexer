#!/usr/bin/env bash
set -euo pipefail

SCRIPT_DIR="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
TYPE="${1:-all}"
WORKERS="${WORKERS:-4}"
PPP="${PPP:-2}"
OUTPUT="${OUTPUT:-$SCRIPT_DIR/../../test/results/release-run}"
PDFS="${PDFS:-$SCRIPT_DIR/../../test/pdfs/pdfjs}"

dotnet build "$SCRIPT_DIR/pdflexer.PdfiumRegressionTester.csproj" -c Release -f net10.0 -m:1 -nr:false

exec dotnet run --project "$SCRIPT_DIR/pdflexer.PdfiumRegressionTester.csproj" -c Release -f net10.0 --no-build -- \
  --type "$TYPE" \
  --data "$SCRIPT_DIR" \
  --pdfs "$PDFS" \
  --include-need-repair \
  --output "$OUTPUT" \
  --workers "$WORKERS" \
  --ppp "$PPP" \
  --strict
