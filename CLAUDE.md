# ai-dotnet

Elastic integrations for the .NET AI ecosystem. Solution: `Elastic.AI.slnx`.

## Layout

- `src/Elastic.Clients.AgentBuilder` - Kibana Agent Builder client (on `Elastic.Transport`).
- `src/Elastic.Extensions.AI` - Microsoft.Extensions.AI embedding generator and Agent Builder chat client.
- `src/Elastic.SemanticKernel.Connectors.Elasticsearch` - Vector store connector (Microsoft.Extensions.VectorData). Copied from Semantic Kernel; keep diffs to upstream small.
- `src/Elastic.SemanticKernel.Playground` - manual sample, not packed.
- `test/*.Tests` are unit tests, `test/*.IntegrationTests` and `test/*ConformanceTests` need Docker or a Kibana.

## Build and test

```bash
dotnet build Elastic.AI.slnx
dotnet test Elastic.AI.slnx --filter "FullyQualifiedName!~IntegrationTests&FullyQualifiedName!~ConformanceTests"
```

- Package versions live in `Directory.Packages.props` (central package management); never put `Version` on a `PackageReference`.
- Every project has a `packages.lock.json`; CI restores in locked mode, so commit lock file changes after changing a dependency.
- Release builds and CI treat warnings as errors.
- Versions come from MinVer and git tags.
- `Elastic.Clients.Elasticsearch` and `Elastic.Transport` move together: the client's major line decides the Transport version it needs.

## Conventions

- Commits, PRs and issues: use the skills in `.claude/skills` (`commit`, `pr`, `issue`).
- Keep unrelated changes (dependency bumps, layout or tooling, behaviour) in separate PRs.
