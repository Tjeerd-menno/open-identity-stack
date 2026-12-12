# Administrative GET latency

This opt-in benchmark uses `AppHostFixture` (TestServer, in-memory SQLite, a service account with an administrative grant). It times buffered HTTP responses, including bearer validation and authorization, not fixture setup or token issuance. It makes one request at a time, rotates the starting route each round, warms each route 20 times and measures 100 HTTP 200 responses per route. Percentiles use nearest rank.

Run from the root in PowerShell, with a different output path for each run:

```powershell
$env:OIS_BENCHMARK_CSV = Join-Path $env:TEMP 'admin-reads.csv'
$env:DOTNET_TieredCompilation = '0'
dotnet test --project tests/OpenIdentityStack.Api.Tests -c Release --filter-class '*AdministrativeReadBenchmarks'
```

For PostgreSQL, set `OIS_BENCHMARK_POSTGRES` to a connection string for a disposable local server before running the same command. Use a test account allowed to create databases. Each run replaces the database name with a new `ois_benchmark_<guid>` name, applies migrations and seed data before timing, then drops only its own database. Leave the variable unset for SQLite. Do not use production credentials.

## PostgreSQL 18.6 comparison, December 12, 2026

Seven of the ten slowest baseline routes reduced median latency by at least 25%. The final version checks the authority revision and the enabled administrative resource together in one live database read. It does not cache database results across requests beyond the pre-existing revision-keyed permission cache.

PostgreSQL ran in a local Podman container. The API ran in TestServer. The baseline was commit `0620267` with the same benchmark and fixture. Three pairs of fresh processes ran sequentially, reversing order in the middle pair. Each column reports the median of three per-run percentiles in milliseconds. Reductions compare p50 values. These are small seeded databases, not production load.

| GET under `/api/admin/` | Before p50 | After p50 | Reduction | Before p95 | After p95 |
| --- | ---: | ---: | ---: | ---: | ---: |
| users | 3.1361 | 2.2646 | 27.8% | 3.6597 | 2.9098 |
| application-permissions/applications | 3.0084 | 2.1510 | 28.5% | 3.8060 | 2.8197 |
| sessions | 2.9610 | 2.0651 | 30.3% | 3.5316 | 2.8196 |
| applications | 2.9256 | 2.0161 | 31.1% | 3.4530 | 2.5387 |
| roles | 2.9212 | 2.0331 | 30.4% | 3.3759 | 2.5797 |
| groups | 2.8978 | 2.0777 | 28.3% | 3.4774 | 2.6574 |
| audit-entries | 2.8899 | 2.0581 | 28.8% | 3.4980 | 2.6854 |
| application-permissions/catalog | 2.6451 | 2.1480 | 18.8% | 3.2337 | 2.7163 |
| providers | 2.5848 | 2.0999 | 18.8% | 3.1153 | 2.8537 |
| applications/resources | 2.5608 | 2.0383 | 20.4% | 3.1799 | 2.7588 |

The original SQLite top ten had `authentication-settings/providers` instead of `applications/resources`. Its PostgreSQL p50 went from 2.5550 to 2.0872 ms (18.3%), so the seven qualifying routes are the same in both rankings.

## Earlier SQLite comparison, December 12, 2026

These SQLite measurements predate the combined authority and resource read.

The original baseline ranks 14 authorized reads by p50. The table keeps the slowest ten fixed. Each subsequent run starts a new test process. Compare the median of three final p50 values against the original p50, and likewise for p95. Times are milliseconds. The local runs used `-p:WarningsNotAsErrors=NU1903` because of a dependency advisory. No repository audit settings changed.

The optimized API compiles authority, scope and common list queries without caching their results. It avoids counts for short first pages and resolves the redirect middleware's application manager only for authorization requests. The comparison also includes a default logging change: `Microsoft.EntityFrameworkCore.Database.Command` now emits warnings and errors instead of formatting every successful SQL command. Set this category to `Information` for SQL diagnostics. The security audit trail is separate.

| GET under `/api/admin/` | Before p50 | Final p50 runs | Median p50 | Reduction | Before p95 | Median p95 |
| --- | ---: | ---: | ---: | ---: | ---: | ---: |
| users | 1.8471 | 1.2865 / 1.2894 / 1.3054 | 1.2894 | 30.2% | 3.3078 | 1.5800 |
| application-permissions/applications | 1.7409 | 1.1642 / 1.1761 / 1.1854 | 1.1761 | 32.4% | 3.2507 | 1.6801 |
| applications | 1.7277 | 1.1276 / 1.1413 / 1.1459 | 1.1413 | 33.9% | 3.0448 | 1.4389 |
| sessions | 1.7075 | 1.1310 / 1.1394 / 1.1644 | 1.1394 | 33.3% | 2.9297 | 1.5735 |
| roles | 1.6870 | 1.0833 / 1.1045 / 1.0942 | 1.0942 | 35.1% | 3.0966 | 1.4997 |
| audit-entries | 1.6661 | 1.1722 / 1.1737 / 1.1886 | 1.1737 | 29.6% | 3.2953 | 1.5450 |
| groups | 1.6617 | 1.1118 / 1.1233 / 1.1284 | 1.1233 | 32.4% | 2.9350 | 1.5463 |
| application-permissions/catalog | 1.6113 | 1.1610 / 1.1778 / 1.1912 | 1.1778 | 26.9% | 2.8968 | 1.7126 |
| providers | 1.5291 | 1.0975 / 1.1198 / 1.1228 | 1.1198 | 26.8% | 2.7739 | 1.5146 |
| authentication-settings/providers | 1.5042 | 1.1028 / 1.0978 / 1.1145 | 1.1028 | 26.7% | 2.6266 | 1.5683 |

All ten routes cleared the 25% reduction target in each of the three runs against the original baseline. The baseline was measured once, so machine load may explain some of the difference. The fixture has little data, so short first pages are common. Full pages and later pages still require counts. This does not rank writes, interactive authentication, token issuance, or production PostgreSQL traffic. Repeat on representative data and concurrency before drawing production conclusions.
