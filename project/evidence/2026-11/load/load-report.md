# Diagnostics load report (container-v1)

15 cases x 3 iteration(s) per level. Gate: **PASS**. Latency and throughput are host-dependent and not gated.

| Concurrency | Runs | Wall s | Runs/s | Stable | Succeeded | Replayed | Planner p50/p95 ms | Tool p50/p95 ms | Sandbox p50/p95 ms | Stage drift |
|---|---|---|---|---|---|---|---|---|---|---|
| 1 | 45 | 36.84 | 1.22 | 15/15 | 45/45 | 45/45 | 0.27 / 0.73 | 87.75 / 754.45 | 812.37 / 1652.43 | none |
| 2 | 45 | 20 | 2.25 | 15/15 | 45/45 | 45/45 | 0.26 / 0.4 | 104.24 / 780.2 | 854.18 / 1714.01 | none |
| 4 | 45 | 13.01 | 3.46 | 15/15 | 45/45 | 45/45 | 0.25 / 0.4 | 123.24 / 760.39 | 1035.83 / 2121.56 | none |
| 8 | 45 | 11.69 | 3.85 | 15/15 | 45/45 | 45/45 | 0.28 / 0.45 | 134.78 / 742.41 | 1527.26 / 2936.63 | none |

Scaling from c1 to c8: tool p95 x0.98, planner p95 x0.61, sandbox p50 x1.88, throughput x3.15.

- PASS level-gates: repeat gate passed at concurrency 1/2/4/8
- PASS cross-level-stability: 15 cases produced one outcome signature across all levels
