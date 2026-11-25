# Frozen AosRepo demonstration snapshot

This snapshot is a curated subset of the AosRepo repository frozen at commit `a4bf841`
(13 November 2026). Each file under `source/` keeps its repository-relative path and the exact
committed bytes of that revision; `scripts/freeze-aos-snapshot.sh` recreates them with `git show`.
The working tree is never a regression-test input.

`recorded/` holds captured tool output, not repository source: one Replay CLI run against an edited copy
of a golden artifact, recorded on 25 November 2026 with the Release CLI built from the same commit.

The files are static diagnostic evidence and are not compiled. No test profile is bound to this snapshot,
so the demonstration cases (RDI-13 to RDI-15) are answered by read-only search and file inspection.
