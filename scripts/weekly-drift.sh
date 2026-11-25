#!/usr/bin/env bash
# Weekly drift job and release gate for the repository-diagnostics demonstrator.
#
# Each run writes a dated directory under the weekly root, compares the Planner v2 result with the previous week's
# report (case and stage regressions gate), verifies the stored confidence thresholds, runs the load report at
# concurrency 1/2/4/8, and appends one line to history.tsv. Exit code 0 means every gate passed and the run is
# attributable to a clean commit; any failure exits non-zero, so the script can be used as the release gate.
# Latency and throughput are recorded for trend reading only; they never gate.
#
# Scheduling is left to the operator (remote CI is deferred), e.g. a weekly crontab entry:
#   0 6 * * 1  /path/to/AosRepo/scripts/weekly-drift.sh >> /path/to/AosRepo/artifacts/weekly/cron.log 2>&1
set -euo pipefail

repo_root="$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)"
weekly_root="${AOS_WEEKLY_ROOT:-$repo_root/artifacts/weekly}"
runs=3
levels="1,2,4,8"
build_image=1
run_tests=1
allow_dirty=0
stamp="$(date +%Y-%m-%d)"
hmac_key="${AOS_WEEKLY_HMAC_KEY:-golden-hmac-key}"
retained_baseline="$repo_root/project/evidence/2026-11/evaluation/report.json"
calibration="$repo_root/project/evidence/2026-11/evaluation/calibration.json"

usage() {
  echo "Usage: $(basename "$0") [--runs <n>] [--levels <list>] [--skip-image] [--skip-tests] [--allow-dirty] [--stamp <YYYY-MM-DD>]" >&2
  exit 2
}
while [[ $# -gt 0 ]]; do
  case "$1" in
    --runs) runs="${2:?}"; shift 2 ;;
    --levels) levels="${2:?}"; shift 2 ;;
    --skip-image) build_image=0; shift ;;
    --skip-tests) run_tests=0; shift ;;
    --allow-dirty) allow_dirty=1; shift ;;
    --stamp) stamp="${2:?}"; shift 2 ;;
    *) usage ;;
  esac
done
[[ "$stamp" =~ ^[0-9]{4}-[0-9]{2}-[0-9]{2}$ ]] || usage

cd "$repo_root"
out="$weekly_root/$stamp"
if [[ -e "$out" ]]; then echo "Output already exists: $out" >&2; exit 2; fi
mkdir -p "$out"
summary="$out/summary.txt"
status=0
log() { echo "[$(date +"%H:%M:%S")] $*" | tee -a "$summary"; }
step() {
  local name="$1"; shift
  if "$@" > "$out/$name.log" 2>&1; then log "PASS $name"; else log "FAIL $name (see $name.log)"; status=1; fi
}

commit="$(git rev-parse --short HEAD)"
dirty="clean"
if [[ -n "$(git status --porcelain --untracked-files=no)" ]]; then dirty="dirty"; fi
log "Weekly drift $stamp at $commit ($dirty working tree); runs=$runs levels=$levels"
if [[ "$dirty" == "dirty" && "$allow_dirty" -eq 0 ]]; then
  log "FAIL source-identity: tracked files are modified; commit first or pass --allow-dirty"
  status=1
fi

# The latest earlier passing Planner v2 report is the regression baseline; the retained November report seeds the first run.
baseline="$retained_baseline"
while IFS= read -r candidate; do
  if grep -q '^  "passed": true' "$candidate"; then baseline="$candidate"; break; fi
done < <(find "$weekly_root" -mindepth 3 -maxdepth 3 -path "*/evaluation/report.json" ! -path "$out/*" 2>/dev/null | sort -r)
log "Baseline: ${baseline#"$repo_root"/}"

cli=(dotnet run --project source/Aos.ReplayCli -c Release --no-build --)
snapshots=(--snapshot-dir source/Aos.RepositoryFixture/Repository --snapshot-dir-v2 source/Aos.RepositoryFixture/RepositoryV2
  --snapshot-dir-aos source/Aos.RepositoryFixture/RepositoryAos --cases-root source/Aos.WebApi.Tests/DiagnosticsCases)

step build dotnet build source/Aos.sln -c Release
if [[ "$build_image" -eq 1 ]]; then
  step worker-image docker build -f source/Aos.SandboxWorker/Dockerfile -t aos-sandbox-worker:local source
fi
if [[ "$run_tests" -eq 1 ]]; then
  step tests dotnet test source/Aos.sln -c Release --no-build
fi
step golden "${cli[@]}" evaluate --scenarios-root source/Aos.WebApi.Tests/Golden --hmac-key "$hmac_key"
step evaluation "${cli[@]}" evaluate-diagnostics "${snapshots[@]}" --output-dir "$out/evaluation" --hmac-key "$hmac_key" \
  --executor container-v1 --baseline "$baseline" --calibration "$calibration"
step load "${cli[@]}" load-diagnostics "${snapshots[@]}" --output-dir "$out/load" --hmac-key "$hmac_key" \
  --executor container-v1 --levels "$levels" --runs "$runs"

# Reports are the retained evidence; per-run artifact sets were replayed during the run and are pruned.
rm -rf "$out/evaluation/.staged-snapshots" "$out/load"/c*/iteration-* "$out/load"/c*/.staged-snapshots
leftover="$(docker ps -aq --filter name=aos-sandbox 2>/dev/null | wc -l | tr -d ' ')"
if [[ "$leftover" != "0" ]]; then log "FAIL container-cleanup: $leftover aos-sandbox containers remain"; status=1; else log "PASS container-cleanup"; fi

python3 - "$out" "$stamp" "$commit" "$dirty" "$status" "$weekly_root/history.tsv" <<'PY'
import json, sys
from pathlib import Path
out, stamp, commit, dirty, status, history = sys.argv[1:]
def load(path):
    try: return json.loads(Path(path).read_text())
    except (OSError, ValueError): return None
evaluation = load(f"{out}/evaluation/report.json") or {}
report = load(f"{out}/load/load-report.json") or {}
levels = report.get("levels", [])
def p95(level, key): return f"{level[key]['p95']:.1f}" if level else ""
first, last = (levels[0], levels[-1]) if levels else (None, None)
row = [stamp, commit, dirty, "PASS" if status == "0" else "FAIL",
       f"{evaluation.get('v2Successes', '')}/{len(evaluation.get('plannerV2', []))}",
       "PASS" if evaluation.get("passed") else "FAIL", "PASS" if report.get("passed") else "FAIL",
       p95(first, "tool"), p95(last, "tool"), str(report.get("scaling", {}).get("throughputRatio", ""))]
path = Path(history)
if not path.exists():
    path.write_text("date\tcommit\ttree\trelease_gate\tv2_successes\tevaluation_gate\tload_gate\ttool_p95_ms_first\ttool_p95_ms_last\tthroughput_ratio\n")
with path.open("a") as handle: handle.write("\t".join(row) + "\n")
PY

if [[ "$status" -eq 0 ]]; then log "Release gate: PASS ($out)"; else log "Release gate: FAIL ($out)"; fi
exit "$status"
