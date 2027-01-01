# Building and testing

Read this before changing any C# file or test, a build file or a package, or when a test run behaves oddly.

## Test projects

- `Parley.Server.Tests`: whole exchanges over a loopback socket; may not open a
  `SqliteConnection` or touch a `Broker`.
- `Parley.Terminal.Tests`: `TerminalProcess` must run the tool out of its own build
  directory. A copy beside the tests dies with a TypeInitializationException because the
  project also references Parley.Cli. `Loopback`, `LoopbackOperator`, `ToolProcess` and
  `TestMachine` are linked from Parley.Cli.Tests, not copied.
- `Parley.WebUi.Tests` exists because Razor Pages are found by walking the entry assembly, so
  the failure only shows when the entry assembly is not Parley.Web.
- Tests that start a tool as a child clear every `PARLEY_` variable and run from a directory
  in no repository. Paths such as the catalogue are passed in as seams, never read from the
  environment at the bottom of a call stack; a test that inherits the developer's
  `PARLEY_NODE_CONFIG` writes into the live catalogue.

- **A test never makes Windows ask the person anything.** Listening on any address but loopback raises a Windows Security
  prompt, once for every copy of the test program, so each worktree asks again. Listen on `IPAddress.Loopback`, also in a
  tool, a script, a probe or a program a test starts. `NoTestRaisesAFirewallPromptTests` reads `tests`, `tools` and
  `scripts` for it; it cannot see an address given to a program at run time, so check that yourself.

## Running the tests

Every test class is `[Unit]` or `[Integration]` (`tests/TestCategories.cs`), and `[Slow]` leaves an integration test out of the
smoke run. Pushes run the unit tests; a pull request must pass the `smoke` workflow; the `nightly` workflow runs everything against `main`. Every run is
recorded in the git-ignored `.test-metrics/`.

Tests run on Microsoft.Testing.Platform, selected in `global.json` under `"test"` beside
`"sdk"`. A green build is the whole lint gate: warnings are errors, documentation is
enforced, and NuGetAudit fails on high or critical advisories. CI runs Windows, Linux and
macOS.

## Versions

**Bump `VersionPrefix` in `Directory.Build.props` in the same change that alters shipped
behaviour** — in the commit, not at release. Semantic versioning; while the major is zero the
minor moves on a breaking change and the patch on everything else. It applies to a change in
`src`; documentation, tests, CI and the plugin's prose do not move it.

`dotnet tool update` compares versions, so a rebuild at an installed version is silently not
installed. Nothing enforces this convention.

## Conventions the build enforces

| Rule | Mechanism |
|---|---|
| Every public member documented | `GenerateDocumentationFile` + `TreatWarningsAsErrors` (CS1591) |
| No culture-sensitive string comparison | CA1305/CA1307/CA1310 as error in `.editorconfig` |
| `ConfigureAwait(false)` in library code | CA2007 as error |
| Parameterised SQL | CA2100 as error. Two suppressions, in `SchemaMigrator.Migrate` and `SchemaMigrator.Apply` (a migration that rebuilds a referenced table), each with a written justification; do not add another without one |
| Package versions centralised | CPM; a `Version=` in a csproj is a restore error |
| High/critical advisories fatal | `NuGetAudit`, NU1903/NU1904 as errors; NU1901/NU1902/NU1905 stay warnings |

Low and moderate advisories are non-fatal on purpose: if every severity blocked, someone
would switch auditing off.

**Documentation style:** `<remarks>` carries *why*, never a restatement of the signature.

**Transitive pins:** every entry in the `Transitive pins` group of `Directory.Packages.props`
records why it exists and when it can be removed, in the format documented there. Remove a pin
once the parent's own floor catches up (`dotnet nuget why`).

## Environment gotchas

- A double hyphen cannot appear inside an XML comment. A CLI flag in a `.props`/`.csproj`
  comment makes MSBuild reject the file without saying why.
- Test runner selection lives in `global.json`. MTP is all-or-nothing: every test project
  must be MTP-based.
- xUnit v3 test projects need `<OutputType>Exe</OutputType>`, or they build and discover zero
  tests.
- `Microsoft.NET.Test.Sdk` and `xunit.runner.visualstudio` must stay absent; the .NET 10 SDK
  refuses to run MTP tests through VSTest.
- IDE0005 only runs when `GenerateDocumentationFile` is true, so test projects generate docs
  and suppress CS1591.
- xUnit1051: pass `TestContext.Current.CancellationToken` to every awaited call that accepts one.
- `.slnx` solution folders need a real name, not `/`.
- Package deprecation produces no build warning; the CI `dependency health` job exists for it.
- **`dotnet test` can report `Zero tests ran` on a machine where the tests are fine** (exit
  code 5, `total: 0`). Seen on one Windows machine; cause unknown. Run
  `tests/Parley.*.Tests/bin/*/net10.0/Parley.*.Tests.exe` directly before concluding anything.
  A count is evidence only about the binary that produced it, so check the run included the
  new files.
- Never `git checkout` over uncommitted work. Copy first, restore from the copy.
- A mutation that does not compile proves nothing, because the tests run the previous binary.
  Mutate with something the compiler accepts, and watch each new guard fail first.
- SPEC.md is CRLF on Windows and LF on Linux. A raw ` ` in a C# literal breaks the
  build; use `(char)0x2028`.
- Windows and Linux differ on sockets, keep-alives and shutdown. When CI is unavailable,
  verify Linux in a container and loop a flaky host many times under load.
