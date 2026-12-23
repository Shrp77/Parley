# Quickstart: 049

1. `pwsh scripts/test.ps1 -Category Smoke -Project Headless` runs the reader's rules (`RunnerProblemTests`, an
   integration class).
2. `dotnet test` on `Parley.Server.Tests` with class `RunnerProblemReportingTests` runs a node's report through to the
   registry over a loopback socket.
3. By hand, against a test deployment and never the live one: start a node whose agent runs with `CLAUDE_CONFIG_DIR` set
   to an empty folder, and send the agent a Request. The turn fails with `authentication_failed` and costs nothing.
