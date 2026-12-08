# AgenticOrchestrationSoftware

## Replay CLI

The replay CLI validates signed manifest integrity, validates event-log integrity, checks artifact compatibility, and replays the `hello` and `planner` workflow artifacts. Planner replay consumes the recorded validated plan and tool outcomes rather than rerunning retrieval, model generation, or tools.

Run from repo root:

```bash
dotnet run --project source/Aos.ReplayCli -- \
  --workflow hello \
  --manifest source/Aos.WebApi.Tests/Golden/hello-workflow-v1/manifest.json \
  --eventlog source/Aos.WebApi.Tests/Golden/hello-workflow-v1/eventlog.jsonl \
  --hmac-key golden-hmac-key
```

Expected result: exit code `0` and a replay verification success message when artifacts match.

Replay a planner scenario with `--workflow planner` and one of the `planner-*` golden artifact directories.

Tool execution is protected by a short-lived invocation-specific JWT capability. The token is validated immediately before `IToolExecutor` delegates work, while signed artifacts record only the allow/deny decision and non-secret token id; raw JWTs are not persisted.

You can also point replay at a per-run artifact directory instead of passing both files explicitly:

```bash
dotnet run --project source/Aos.ReplayCli -- \
  --workflow hello \
  --artifact-dir source/Aos.WebApi.Tests/Golden/hello-workflow-v1 \
  --hmac-key golden-hmac-key
```

## Evaluation Harness

The same CLI also includes a golden-set evaluation mode that scans `scenario.json` files and replays each scenario exactly.

Run from repo root:

```bash
dotnet run --project source/Aos.ReplayCli -- \
  evaluate \
  --scenarios-root source/Aos.WebApi.Tests/Golden \
  --hmac-key golden-hmac-key
```

Expected result: exit code `0` and a per-scenario PASS summary.

## Repository Diagnostics — September Planner v2

The read-only demonstrator diagnoses a frozen miniature .NET repository, cites recorded
source/test evidence, and recovers once from a broad-test timeout or empty retrieval.
The API requires `container-v1`. Only `repo.search`, `repo.read`, and named-profile
`repo.test` actions are permitted. Snapshot bytes are immutable after import; the container
receives one read-only fixture mount and retains the existing network/resource restrictions.

Build the current worker image using the Sandbox Benchmark instructions below, then compare
the v1 baseline (recovery disabled) and v2 on identical snapshots, playbooks, and tools:

```bash
dotnet build source/Aos.sln -c Release
dotnet run --project source/Aos.ReplayCli -c Release --no-build -- \
  evaluate-diagnostics \
  --snapshot-dir source/Aos.RepositoryFixture/Repository \
  --cases-root source/Aos.WebApi.Tests/DiagnosticsCases \
  --output-dir /tmp/aos-september-evaluation \
  --hmac-key golden-hmac-key \
  --executor container-v1
```

Expected result: v1 passes 4/6 cases, v2 passes 6/6, both recoverable cases improve,
no other case regresses, and all twelve generated runs replay. Correct policy denial
counts as task success for the two prohibited-action cases. `report.json` includes
per-case grounding, plan/step validity, rejection reasons, recovery, replay, and timing.
Planner overhead, tool duration, and sandbox startup/cleanup are reported separately.

`--executor process-v1 --worker-assembly source/Aos.SandboxWorker/bin/Release/net11.0/Aos.SandboxWorker.dll`
is available for trusted-fixture protocol regression runs; container mode supplies the
isolation evidence. Test profiles execute the packaged pricing assertion without build,
dependency restore, or snapshot writes. The broad profile deliberately waits past its
deadline. Profile identity is pinned to the packaged fixture's content hash.

Start the Web API normally, retrieve its snapshot reference with
`GET /workflow/diagnostics/snapshot`, then send the `request` object from a checked-in
case file to `POST /workflow/diagnostics`. The response contains the diagnosis or terminal
denial/failure and evidence references. `RepositoryDiagnostics:MaxRetries` accepts `0` or `1`;
`RepositoryDiagnostics:SnapshotDirectory` defaults to `../Aos.RepositoryFixture/Repository`
relative to the API content root. In this slice, named test profiles support the frozen
fixture only; relocating it preserves its content hash.

Replay a retained run with no repository/tool access:

```bash
dotnet run --project source/Aos.ReplayCli -c Release --no-build -- \
  --workflow diagnostics \
  --artifact-dir project/evidence/2026-09/container/planner-v2/RDI-06 \
  --hmac-key golden-hmac-key
```

The checked-in golden set now contains twenty-two scenarios, including all fifteen diagnostics
cases. September closure evidence is in `project/deliverables/2026-09.md`; October's is in
`project/deliverables/2026-10.md`.
The optional local-model critic adapter can veto a grounded diagnosis; the September
acceptance run uses rules only and makes no local-model performance claim.

### October additions

`evaluate-diagnostics` also accepts `--snapshot-dir-v2 <dir>` (fixture v2, used by RDI-03/04/05),
`--baseline <report.json>` (fails the gate if a previously passing v2 case or stage regresses),
`--min-cases <n>` / `--min-successes <n>` (October gate: 12 / 10), and `--calibration <calibration.json>`
(verifies stored confidence thresholds against the current run). Every run writes `report.json` and
`calibration.json`. Each case records exact and semantic scores, planning/tool/evidence/recovery/replay
stage results, per-tool-call rows, and a runtime-only confidence for diagnosis claims. The formula is in
`DiagnosticsConfidence`; confidence is an evaluation signal and is not part of signed workflow artifacts.
Retained October evidence is under `project/evidence/2026-10/`.

## November additions

`repeat-diagnostics` reruns the pinned Planner v2 dataset repeatedly and concurrently (same snapshot/case options as
`evaluate-diagnostics`, plus `--runs <n>`, `--concurrency <n>`, `--baseline-runs <n>`, `--latency-slack <fraction>`,
`--latency-threshold <fraction>`). Every run is replayed from its own signed artifacts. `repeat-report.json` records per-case outcome-signature
stability, stage failures, planner/tool/sandbox latency summaries, and CUSUM drift series. The gate fails on an unstable or failing case,
a replay failure, or a stage-failure CUSUM alarm; latency drift is informational. Retained evidence is under `project/evidence/2026-11/`.

```bash
dotnet run --project source/Aos.ReplayCli -c Release --no-build -- repeat-diagnostics \
  --snapshot-dir source/Aos.RepositoryFixture/Repository --snapshot-dir-v2 source/Aos.RepositoryFixture/RepositoryV2 \
  --cases-root source/Aos.WebApi.Tests/DiagnosticsCases --output-dir /tmp/aos-november-repeat \
  --hmac-key golden-hmac-key --executor container-v1 --runs 5 --concurrency 4
```

The solution targets .NET 11 (SDK `11.0.100`); see `project/DependencyPolicy.md`.

### Frozen AosRepo demonstration snapshot

`source/Aos.RepositoryFixture/RepositoryAos` is a curated subset of AosRepo frozen at commit `a4bf841`
(revision `aosrepo-a4bf841`, pinned content hash in `RepositoryDiagnosticsDefaults.FixtureAosContentHash`), plus one
recorded Replay CLI output. `scripts/freeze-aos-snapshot.sh` recreates the source files from git. Three cases diagnose the
real code: RDI-13 targeted test selection, RDI-14 Web API startup configuration tracing, RDI-15 replay-artifact mismatch.
Pass `--snapshot-dir-aos source/Aos.RepositoryFixture/RepositoryAos` to `evaluate-diagnostics`, `repeat-diagnostics`
and `load-diagnostics`. No test profile is bound to this snapshot; its cases are read-only.

### Load report and weekly drift job

`load-diagnostics` runs the repeat gate at each `--levels` concurrency (default `1,2,4,8`, `--runs` iterations each) and writes
`load-report.json`/`load-report.md` with throughput and planner/tool/sandbox latency per level. It gates on every level passing
and on identical outcome signatures across levels; latency scaling is reported only.

```bash
dotnet run --project source/Aos.ReplayCli -c Release --no-build -- load-diagnostics \
  --snapshot-dir source/Aos.RepositoryFixture/Repository --snapshot-dir-v2 source/Aos.RepositoryFixture/RepositoryV2 \
  --snapshot-dir-aos source/Aos.RepositoryFixture/RepositoryAos --cases-root source/Aos.WebApi.Tests/DiagnosticsCases \
  --output-dir /tmp/aos-november-load --hmac-key golden-hmac-key --executor container-v1 --levels 1,2,4,8 --runs 3
```

`scripts/weekly-drift.sh` is the weekly drift job and release gate: build, worker image, tests, golden evaluation, the
diagnostics gate against the previous passing week's report (seeded by `project/evidence/2026-11/evaluation/report.json`)
with the stored calibration, the load report, a container-cleanup check, and one line appended to
`artifacts/weekly/history.tsv`. It exits non-zero if any gate fails or tracked files are modified (`--allow-dirty` overrides).
Scheduling is left to the operator (for example a weekly crontab entry); remote CI remains deferred.

## Scripted demonstration (December)

`scripts/demo.sh` is the reviewer-facing demonstration (RealWorldValidationPlan, "December demonstration"). It needs the
worker image (or `--build-image`) and a running OrbStack/Docker runtime, and takes about 20 seconds after the build.

```bash
scripts/demo.sh                 # add --build-image on a fresh machine, --no-build to reuse a Release build
```

The script checks prerequisites and calls `Aos.ReplayCli demo-diagnostics` (`DiagnosticsDemoRunner`), which accepts the
`evaluate-diagnostics` options and requires all three snapshot directories. It runs all fifteen cases live with Planner v1 and v2
on `container-v1`, then narrates from the signed event logs: (1) evidence-grounded diagnoses (RDI-13 on the frozen AosRepo snapshot, RDI-01);
(2) RDI-06 failing under v1 and recovering under v2 with one narrower test profile; (3) path-traversal, write/shell and
network requests denied (RDI-09/10/11); (4) replay without repository or tool access (RDI-12 deletes its snapshot first;
RDI-13 is replayed from an isolated copy), plus a tamper check where one changed character must fail verification;
(5) the v1-vs-v2 comparison and gate checks. Every step is asserted; exit code 0 means the demonstration held.
Output is kept under `artifacts/demo/<timestamp>/` (git-ignored). The local-model comparison column is not included.

## Router API

The API also exposes a deterministic router decision endpoint backed by configured model candidates and weighted routing scores.
The `hello` workflow now uses the same router path and records the effective routing decision in the signed manifest so replay can reproduce the original model selection without depending on live router configuration.

Sample request:

```bash
curl -X POST http://localhost:5057/router/decide \
  -H 'Content-Type: application/json' \
  -d '{
    "taskClass": "chat.response",
    "maxLatencyMs": 200,
    "maxCostPer1KTokens": 0.5,
    "minQualityScore": 60,
    "requiredComplianceTags": ["eu", "standard"]
  }'
```

Expected result: a ranked deterministic routing decision with the selected model and any rejected candidates.

Current schema/versioning rules for replay artifacts are documented in `project/SchemaVersioning.md`.

## Planner API

The planner endpoint performs exact task-class retrieval, deterministic term-overlap ranking, constrained plan validation, and sequential capability-protected tool execution. Playbooks and allowed actions are configured under `PlannerWorkflow`.

```bash
curl -X POST http://localhost:5057/workflow/planner \
  -H 'Content-Type: application/json' \
  -d '{
    "taskId": "task-demo-1",
    "taskClass": "workflow.plan",
    "terms": ["echo", "single"],
    "arguments": {"message": "hello planner"}
  }'
```

Successful runs emit a signed `planner.plan` event, one `tool.execution` event per completed step, and a final `workflow.planner` event.

## Router Benchmark

The replay CLI can also report the current deterministic router latency baseline from the checked-in router configuration:

```bash
dotnet run --project source/Aos.ReplayCli -- \
  benchmark-router \
  --iterations 10000 \
  --warmup 1000 \
  --task-class workflow.hello
```

Expected result: a latency summary with min, median, p95, and max decision time plus the selected model and candidate counts.

## Sandbox Benchmark

Tool execution runs through a pre-warmed `PooledSandboxToolExecutor` backed by `PreWarmedSandboxPool`.
The Web API defaults to the hardened `container-v1` backend, which starts a single-use
`Aos.SandboxWorker` container per slot. The container runs as a non-root user with no network,
a read-only root filesystem, a bounded tmpfs, dropped Linux capabilities, `no-new-privileges`,
and CPU, memory, and PID limits. `process-v1` remains available for fast local protocol tests.

Build the pinned worker image with OrbStack or another Docker-compatible Linux runtime:

```bash
docker build \
  -f source/Aos.SandboxWorker/Dockerfile \
  -t aos-sandbox-worker:local \
  source
```

Run the container security suite:

```bash
AOS_CONTAINER_TESTS=1 dotnet test source/Aos.sln --no-restore -v minimal
```

The benchmark CLI reports warm/cold start counts and acquire + total latency percentiles for both paths:

```bash
dotnet run --project source/Aos.ReplayCli -- \
  benchmark-sandbox \
  --iterations 20 \
  --warmup 0 \
  --pool-size 4 \
  --executor container-v1
```

To measure cold-path overhead (no pre-warmed slots):

```bash
dotnet run --project source/Aos.ReplayCli -- \
  benchmark-sandbox \
  --iterations 10 \
  --warmup 0 \
  --pool-size 0 \
  --executor container-v1
```

Expected result: warm/cold start counts and latency percentiles. Warm acquire measures queue dequeue
for an already-ready isolated worker; cold acquire includes container and .NET worker startup.
Use bounded iteration counts because each one-shot slot is replaced with a fresh container.
