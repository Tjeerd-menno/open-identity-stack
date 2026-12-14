# Code coverage guide

Use the report from the commit under review to find untested paths. For a change to an authorization rule, check that the tests cover both the permitted and denied outcomes. A line hit tells you the code ran. Read the assertions to see what the test actually verified.

## Collect one module locally

Run from the repository root after the [restore and build steps](TESTING-STRATEGY.md#run-a-focused-check). This example uses the same module selection and Cobertura settings as CI.

```sh
dotnet test --test-modules "tests/**/bin/Debug/net11.0/*Application.Tests.dll" --root-directory . --no-build --no-restore -- --coverage --coverage-output-format cobertura --coverage-output coverage.application.cobertura.xml --coverage-settings coverage.settings.xml
```

Look for `TestResults/coverage.application.cobertura.xml`. For another module, change both the DLL pattern and the report name. Keep one report per module from the same commit when comparing with CI.

If you have ReportGenerator on your path, create a browsable report.

```sh
reportgenerator "-reports:TestResults/coverage.application.cobertura.xml" "-targetdir:coverage-report" "-reporttypes:Html"
```

Open `coverage-report/index.html`, select an assembly and then a class. Inspect missed lines around early returns, failed saves and exception handlers. Choose a test that would fail if the expected behavior changed.

## How CI evaluates coverage

The CI workflows pass two line coverage thresholds to `scripts/ci/verify-coverage.ps1` or `scripts/ci/verify-coverage.sh`.

| Check | Requirement |
| --- | --- |
| Reports | At least one Cobertura file, with measured lines in every report |
| Per report | At least 10% line coverage |
| Overall | At least 80% of unique measured lines covered |

The overall calculation groups lines by source file and line number. A line is covered if **any** report records a hit. For example, if two suites each cover the same 60 of 100 lines, the combined result remains 60%. If the second suite covers 20 additional lines, it rises to 80%.

CI collects reports for domain, application, infrastructure, API unit, API integration and Management Web end-to-end tests. Architecture and contract tests run separately without coverage. Static contract checks can pass without executing a production line.

To check the combined result locally, point one of these commands at a directory containing only the current run's complete set of reports. A single module can fall below the overall threshold even when the combined run passes.

```powershell
pwsh scripts/ci/verify-coverage.ps1 -ResultsDir TestResults
```

```sh
bash scripts/ci/verify-coverage.sh --results-dir TestResults
```

## Troubleshooting

- **No report.** Check that the selected DLL exists, the test runner discovered tests and the coverage options follow the `--` separator.
- **A report claims 100% but fails the gate.** Inspect the XML for measured line elements. A report with zero measured lines fails even when its declared line rate is 1.
- **A file is missing.** Review `coverage.settings.xml`. It excludes migrations, designer files and generated sources, among other patterns.
- **Local and CI totals differ.** Check for stale reports, missing modules, differing source paths or filtered test runs. Compare the same commit, build configuration and coverage settings.
