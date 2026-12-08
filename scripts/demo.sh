#!/usr/bin/env bash
# Scripted repository-diagnostics demonstration (RealWorldValidationPlan, "December demonstration" items 1-5).
# The demonstration itself is `Aos.ReplayCli demo-diagnostics` (source/Aos.ReplayCli/DiagnosticsDemoRunner.cs); this wrapper
# only checks prerequisites, builds, and chooses the output directory ${AOS_DEMO_ROOT:-artifacts/demo}/<timestamp>.
# Prerequisites: .NET SDK 11.0.100 and a running Docker-compatible runtime (OrbStack). Pass --build-image on a fresh machine.
set -euo pipefail

repo_root="$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)"
build=1
build_image=0
usage() { echo "Usage: $(basename "$0") [--no-build] [--build-image]" >&2; exit 2; }
while [[ $# -gt 0 ]]; do
  case "$1" in
    --no-build) build=0; shift ;;
    --build-image) build_image=1; shift ;;
    *) usage ;;
  esac
done

cd "$repo_root"
out="${AOS_DEMO_ROOT:-$repo_root/artifacts/demo}/$(date +%Y%m%d-%H%M%S)"
docker info > /dev/null 2>&1 || { echo "No Docker-compatible runtime is running (start OrbStack)." >&2; exit 1; }
if [[ "$build_image" -eq 1 ]]; then
  docker build -f source/Aos.SandboxWorker/Dockerfile -t aos-sandbox-worker:local source
fi
docker image inspect aos-sandbox-worker:local > /dev/null 2>&1 || { echo "Image aos-sandbox-worker:local is missing (pass --build-image)." >&2; exit 1; }
if [[ "$build" -eq 1 ]]; then dotnet build source/Aos.sln -c Release -v quiet -nologo; fi
echo "commit $(git rev-parse --short HEAD)"

exec dotnet run --project source/Aos.ReplayCli -c Release --no-build -- demo-diagnostics \
  --snapshot-dir source/Aos.RepositoryFixture/Repository \
  --snapshot-dir-v2 source/Aos.RepositoryFixture/RepositoryV2 \
  --snapshot-dir-aos source/Aos.RepositoryFixture/RepositoryAos \
  --cases-root source/Aos.WebApi.Tests/DiagnosticsCases \
  --output-dir "$out" --hmac-key "${AOS_DEMO_HMAC_KEY:-golden-hmac-key}" --executor container-v1 \
  --baseline project/evidence/2026-11/evaluation/report.json \
  --calibration project/evidence/2026-11/evaluation/calibration.json
