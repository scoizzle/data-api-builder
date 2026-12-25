# Agent notes

Read `.github/copilot-instructions.md` for project layout and conventions. This
file only covers how to run tests cheaply on a dev machine.

## Inner-loop tests

Most of `src/Service.Tests` needs a live database. Tests tagged with a database
category (`MsSql`, `PostgreSql`, `MySql`, `DwSql`, `CosmosDb_NoSql`) take about
30 s each to fail when that database isn't running, and they fail for reasons
unrelated to your change. Unless you have started that database and set its
connection string, exclude those categories:

```bash
# Build once after editing.
dotnet build src/Service.Tests/Azure.DataApiBuilder.Service.Tests.csproj -v q --nologo

# Then run only the classes you touched, without rebuilding.
NO_DB='TestCategory!=MsSql&TestCategory!=PostgreSql&TestCategory!=MySql&TestCategory!=DwSql&TestCategory!=CosmosDb_NoSql'
dotnet test src/Service.Tests/Azure.DataApiBuilder.Service.Tests.csproj --no-build --nologo \
  --filter "(FullyQualifiedName~SqlMetadataProviderUnitTests)&$NO_DB"
```

On this example class pair (`SqlMetadataProviderUnitTests|SqlQueryExecutorUnitTests`)
with no database running, adding `$NO_DB` takes the run from 148 s with
15 false failures to 2.6 s with 13 of 13 passing.

- To test a database path, start that engine, set its connection string, and
  filter with `TestCategory=<engine>` (see `.pipelines/*-pipelines.yml`).
- Run one `dotnet build` or `dotnet test` at a time per machine. Parallel runs
  in different worktrees compete for CPU and make each other slower.
