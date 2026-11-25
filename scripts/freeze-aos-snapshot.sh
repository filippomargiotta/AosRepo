#!/usr/bin/env bash
# Recreates the frozen AosRepo demonstration snapshot from a pinned commit using `git show`, so the
# snapshot bytes are the committed bytes of that revision and never the moving working tree.
# The recorded replay output under recorded/ is captured evidence, not repository source; it is kept as checked in.
set -euo pipefail

repo_root="$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)"
revision="${1:-a4bf841}"
target="$repo_root/source/Aos.RepositoryFixture/RepositoryAos"
paths=(
  source/Aos.Core/Models/DiagnosticsDrift.cs
  source/Aos.Core/Options/SandboxPoolOptions.cs
  source/Aos.ReplayCli/DiagnosticsRepeatRunner.cs
  source/Aos.ReplayCli/ReplayCliRunner.cs
  source/Aos.WebApi/Program.cs
  source/Aos.WebApi/Services/DiagnosticsRuntime.cs
  source/Aos.WebApi/appsettings.Development.json
  source/Aos.WebApi/appsettings.json
  source/Aos.WebApi.Tests/DiagnosticsDriftTests.cs
)

cd "$repo_root"
git rev-parse --verify --quiet "$revision^{commit}" >/dev/null || { echo "Unknown revision: $revision" >&2; exit 2; }
for path in "${paths[@]}"; do
  rm -f "$target/$path"
  mkdir -p "$(dirname "$target/$path")"
  git show "$revision:$path" > "$target/$path"
done
echo "Froze ${#paths[@]} files from $(git rev-parse --short "$revision") into $target"
