#!/usr/bin/env bash
set -euo pipefail

BASE_REF="main"
PROFILE="ci"
FILTER="*"
CATEGORIES="Internal"
FRAMEWORK="net10.0"
IN_PROCESS=0
OVERLAY_BENCHMARKS=0
OUT_MARKDOWN=""
ALPHA="0.05"
MIN_EFFECT_PCT="3.0"
ALLOC_THRESHOLD_PCT="2.0"
FAIL_ON_REGRESSION=0

while [[ $# -gt 0 ]]; do
  case "$1" in
    --base-ref) BASE_REF="$2"; shift 2 ;;
    --profile) PROFILE="$2"; shift 2 ;;
    --filter) FILTER="$2"; shift 2 ;;
    --categories) CATEGORIES="$2"; shift 2 ;;
    --framework) FRAMEWORK="$2"; shift 2 ;;
    --in-process) IN_PROCESS=1; shift ;;
    --overlay-benchmarks) OVERLAY_BENCHMARKS=1; shift ;;
    --out-markdown) OUT_MARKDOWN="$2"; shift 2 ;;
    --alpha) ALPHA="$2"; shift 2 ;;
    --min-effect-pct) MIN_EFFECT_PCT="$2"; shift 2 ;;
    --alloc-threshold-pct) ALLOC_THRESHOLD_PCT="$2"; shift 2 ;;
    --fail-on-regression) FAIL_ON_REGRESSION=1; shift ;;
    *) echo "Unknown argument: $1" >&2; exit 2 ;;
  esac
done

REPO_ROOT="$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)"
BASE_SHA="$(git -C "$REPO_ROOT" rev-parse --verify "$BASE_REF")"
RUN_ID="$(date +%Y%m%d%H%M%S)-$$"
WORKTREE_ROOT="$REPO_ROOT/.bench-worktrees"
BASE_WORKTREE="$WORKTREE_ROOT/base-$RUN_ID"
ARTIFACTS_ROOT="$WORKTREE_ROOT/artifacts-$RUN_ID"
BASE_ARTIFACTS="$ARTIFACTS_ROOT/base"
HEAD_ARTIFACTS="$ARTIFACTS_ROOT/head"

cleanup() {
  echo "Cleaning up temporary worktree and artifacts..."
  if [[ -d "$BASE_WORKTREE" ]]; then
    git -C "$REPO_ROOT" worktree remove --force "$BASE_WORKTREE" >/dev/null 2>&1 || true
  fi
  git -C "$REPO_ROOT" worktree prune >/dev/null 2>&1 || true
  rm -rf "$BASE_WORKTREE" "$ARTIFACTS_ROOT"
  rmdir "$WORKTREE_ROOT" >/dev/null 2>&1 || true
}
trap cleanup EXIT

mkdir -p "$BASE_ARTIFACTS" "$HEAD_ARTIFACTS"
echo "Creating temporary worktree for $BASE_REF ($BASE_SHA) at $BASE_WORKTREE..."
git -C "$REPO_ROOT" worktree add --detach "$BASE_WORKTREE" "$BASE_SHA"

HEAD_BENCH_DIR="$REPO_ROOT/util/PdfLexer.Benchmarks"
BASE_BENCH_DIR="$BASE_WORKTREE/util/PdfLexer.Benchmarks"

if [[ "$OVERLAY_BENCHMARKS" -eq 1 ]] || [[ ! -f "$BASE_BENCH_DIR/Program.cs" ]] || ! grep -q -- "--profile" "$BASE_BENCH_DIR/Program.cs"; then
  echo "Overlaying current benchmark harness sources onto base worktree..."
  mkdir -p "$BASE_BENCH_DIR"
  find "$BASE_BENCH_DIR" -mindepth 1 -maxdepth 1 ! -name bin ! -name obj ! -name BenchmarkDotNet.Artifacts -exec rm -rf {} +
  (cd "$HEAD_BENCH_DIR" && tar --exclude=bin --exclude=obj --exclude=BenchmarkDotNet.Artifacts -cf - .) | (cd "$BASE_BENCH_DIR" && tar -xf -)
fi

BASE_PROJ="$BASE_BENCH_DIR/PdfLexer.Benchmarks.csproj"
HEAD_PROJ="$HEAD_BENCH_DIR/PdfLexer.Benchmarks.csproj"

dotnet restore "$BASE_PROJ" -p:Configuration=Release
dotnet build "$BASE_PROJ" -c Release -f "$FRAMEWORK" --no-restore

dotnet restore "$HEAD_PROJ" -p:Configuration=Release
dotnet build "$HEAD_PROJ" -c Release -f "$FRAMEWORK" --no-restore

COMMON_ARGS=(--profile "$PROFILE" --filter "$FILTER")
if [[ "$IN_PROCESS" -eq 1 ]]; then
  COMMON_ARGS+=(--in-process)
fi
if [[ -n "$CATEGORIES" ]]; then
  IFS=',' read -r -a CAT_ARR <<< "$CATEGORIES"
  COMMON_ARGS+=(--anyCategories "${CAT_ARR[@]}")
fi

echo "Running BASE benchmarks ($BASE_REF @ ${BASE_SHA:0:7})..."
(cd "$BASE_WORKTREE" && dotnet run --project "$BASE_PROJ" -c Release -f "$FRAMEWORK" --no-build -- "${COMMON_ARGS[@]}" --artifacts "$BASE_ARTIFACTS")

echo "Running HEAD benchmarks (working tree)..."
(cd "$REPO_ROOT" && dotnet run --project "$HEAD_PROJ" -c Release -f "$FRAMEWORK" --no-build -- "${COMMON_ARGS[@]}" --artifacts "$HEAD_ARTIFACTS")

DIFF_ARGS=(
  "$REPO_ROOT/benchmarks/compare_bdn.py"
  --base "$BASE_ARTIFACTS/results"
  --head "$HEAD_ARTIFACTS/results"
  --alpha "$ALPHA"
  --min-effect-pct "$MIN_EFFECT_PCT"
  --alloc-threshold-pct "$ALLOC_THRESHOLD_PCT"
)
if [[ -n "$OUT_MARKDOWN" ]]; then
  DIFF_ARGS+=(--out "$OUT_MARKDOWN")
fi
if [[ "$FAIL_ON_REGRESSION" -eq 1 ]]; then
  DIFF_ARGS+=(--fail-on-regression)
fi

python3 "${DIFF_ARGS[@]}"
