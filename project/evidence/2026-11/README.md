# November 2026 evidence

First-half-November repeated/concurrent runs of the pinned twelve-case dataset (Planner v2, hardened `container-v1`, .NET 11).
`repeat-c1-report.json` (serial) and `repeat-c4-report.json` (concurrency 4) each cover 5 iterations x 12 cases = 60 runs:
per-case outcome-signature stability, stage failures, latency split into planner overhead / tool duration / sandbox overhead,
and CUSUM drift series. The 120 run artifact sets were replayed during the runs (120/120 PASS) but are not retained;
the report is the evidence.

```bash
dotnet run --project source/Aos.ReplayCli -c Release --no-build -- repeat-diagnostics \
  --snapshot-dir source/Aos.RepositoryFixture/Repository --snapshot-dir-v2 source/Aos.RepositoryFixture/RepositoryV2 \
  --cases-root source/Aos.WebApi.Tests/DiagnosticsCases --output-dir /tmp/aos-november-repeat \
  --hmac-key golden-hmac-key --executor container-v1 --runs 5 --concurrency 4
```

Latency is host-dependent (macOS ARM64 / OrbStack) and is not gated.

## Second half of November (25 November 2026)

- `evaluation/`: fifteen-case container gate (fixtures v1, v2 and the frozen AosRepo snapshot `aosrepo-a4bf841`) against the
  October baseline report and stored calibration. `report.json`, `calibration.json` and all 30 signed run artifact sets
  (`planner-v1/`, `planner-v2/`) are retained; v1 13/15, v2 15/15, replay 30/30, no baseline regressions. This report seeds
  the weekly drift job baseline.
- `load/`: `load-report.json`/`load-report.md` and per-level `repeat-c{1,2,4,8}-report.json` from `load-diagnostics`
  (15 cases x 3 iterations per level, 180 runs, all stable/succeeded/replayed). Per-run artifacts were replayed during the run
  and are not retained.

```bash
dotnet run --project source/Aos.ReplayCli -c Release --no-build -- evaluate-diagnostics \
  --snapshot-dir source/Aos.RepositoryFixture/Repository --snapshot-dir-v2 source/Aos.RepositoryFixture/RepositoryV2 \
  --snapshot-dir-aos source/Aos.RepositoryFixture/RepositoryAos --cases-root source/Aos.WebApi.Tests/DiagnosticsCases \
  --output-dir /tmp/aos-november-evaluation --hmac-key golden-hmac-key --executor container-v1 \
  --baseline project/evidence/2026-10/container/report.json --calibration project/evidence/2026-10/container/calibration.json
dotnet run --project source/Aos.ReplayCli -c Release --no-build -- --workflow diagnostics \
  --artifact-dir project/evidence/2026-11/evaluation/planner-v2/RDI-15 --hmac-key golden-hmac-key
```
