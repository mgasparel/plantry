# Query baseline before database consolidation

[ADR-026](../ADRs/ADR-026.md) phase 2 · 2026-12-14 · measured revision `7ac850e1ed1e11a9c674d6dfc341c1978a93b5f8`

**Start with Recipes and Today.** Loading seven recipes took 837 ms at the median. Two recurring catalog queries accounted for 176 of the page's 263 data calls. Today repeated the same patterns 52 times. Batch those reads while keeping tenant filters and C# fulfillment and costing rules.

## Full page results

Each row covers five warm, authenticated full navigations. Counts were identical across all five. Times are medians with minimum and maximum in parentheses. SQL time sums PostgreSQL execution time for **both** data and control calls. Page time runs from navigation to visible populated content and completed API responses. It includes browser, network, application and database work. Subtracting SQL time cannot isolate any one of these costs.

| View | Data calls | Control calls | Total SQL ms | Page ms |
|---|---:|---:|---:|---:|
| Today | 110 | 220 | 5.54 (5.37–5.77) | 301.7 (209.1–323.2) |
| Pantry, in stock | 22 | 44 | 1.28 (1.14–1.48) | 98.9 (89.6–112.7) |
| Pantry, Beef mince | 25 | 50 | 0.80 (0.78–0.95) | 95.0 (93.2–102.4) |
| Recipes | 263 | 526 | 9.67 (9.42–9.86) | 837.0 (819.7–837.7) |
| Recipe detail | 54 | 108 | 2.10 (1.99–2.34) | 216.2 (207.7–220.7) |
| Recipe cook | 21 | 42 | 0.91 (0.85–1.02) | 90.3 (87.6–105.1) |
| Meal Plan, current week | 73 | 130 | 2.48 (2.44–2.53) | 209.6 (204.3–216.0) |
| Shopping | 42 | 84 | 2.29 (2.23–2.45) | 104.6 (95.9–106.8) |
| Deals review | 14 | 28 | 2.51 (1.81–3.04) | 101.8 (89.6–116.1) |
| Intake review | 10 | 20 | 0.89 (0.86–0.93) | 99.2 (90.3–108.1) |

[Per-trial CSV](query-baseline.csv) contains 50 page samples and 48 separate API probes. Group by sample type and path. Each page included `/api/v1/auth/session`, `/api/v1/shell/nav-status` and its view API. Replaying the first two separately yielded two and zero data calls respectively with warm caches. The other API probes returned the page data counts minus two. **Never add API replays to page totals.** The blank API page times are intentional.

## Where the queries went

Ranked by observed data call count. The two recurring SQL patterns in the CSV are a household unit list ordered by dimension and name, and a product lookup joining SKUs and conversions. The counts refer to executions, not unique records or network round trips.

1. **Recipes.** The API ran 261 data calls including 89 unit lists and 87 product lookups. Searching for `Beef` (two results) or `Meatballs` (one) kept all three counts unchanged. [BrowseRecipesQuery](../../src/Plantry.Recipes/Application/BrowseRecipesQuery.cs) builds each row before filtering. Changing the result size did not change the underlying seven-recipe corpus. Measure a larger corpus to determine the slope.
2. **Today.** Two planned meals yielded 27 unit lists and 25 product lookups. [TodayDashboardQuery](../../src/Plantry.Web/Today/TodayDashboardQuery.cs) calls the fulfillment service within the slot loop. Verify scaling by adding meals and ingredients before and after batching.
3. **Meal Plan.** The current week API took 71 data calls, including 18 unit lists and 16 product lookups. The unplanned following week took 15 and neither repeated pattern. This difference includes the cost of loading an existing plan and does not establish a per-slot rate.
4. **Recipe detail.** The nested recipe triggered 18 unit lists and 10 product lookups. Cook for the same recipe needed six unit lists and none of those product lookups. Check whether detail can reuse the same data across calculations.
5. **Shopping.** Four active items generated four executions of one product-stock query and five each of a category and product query. Test larger lists before assuming one extra call per item.

Pantry detail repeated five product lookups. The in-stock list took 20 API data calls for 21 rows. The exploratory `scope=all` request also returned 21 rows and supplies no scaling evidence. Deals and Intake review had the fewest calls. This ranking describes one development dataset, not a production latency target or proof of asymptotic complexity.

## Repeating the run

1. Use an isolated checkout of the revision above. The host was Windows, Ryzen 5 9600X, .NET SDK 10.0.300, Node 25.2, headless Chromium 136.0.7103.25 via Playwright 1.52 and Docker PostgreSQL 17.6. Run `npm --prefix src/Plantry.Web.Client ci` then `npm --prefix src/Plantry.Web.Client run build`. Use the built SPA and a Release build.
2. In a temporary [AppHostFixture](../../tests/Plantry.Tests.E2E/Infrastructure/AppHostFixture.cs) run with `PLANTRY_VERIFY=1`, retain the Testing AppHost, ephemeral database, fake receipt parser and stub flyers. Add `appHost.CreateResourceBuilder(postgresResource).WithArgs("-c", "shared_preload_libraries=pg_stat_statements")` before building the host. Set both `ASPNETCORE_ENVIRONMENT` and `DOTNET_ENVIRONMENT` to `Development` on the isolated web resource only. This enables Dev seed and uses the real clock, so match the weekday. Confirm `SHOW shared_preload_libraries` contains the extension and the snapshot below succeeds via the fixture's owner connection. Never reset shared statistics.
3. POST `/Dev/Seed` on the fresh stack and require 200. Sign in as the demo user from [FakeDataSeeder](../../src/Plantry.Web/Dev/FakeDataSeeder.cs). Use **Shop for week** on the seeded plan and **Use sample receipt** in Intake Upload. Leave the receipt staged. Check Today matches the plan's current day. This run used Monday 14 December, week of 14–20 December, six seeded recipe assignments, 141 catalog products, 21 in stock, seven recipes, four shopping items, 451 pending flyer deals and two receipt lines. Use Beef mince and Beef Meatballs with Tomato Sauce (includes Basic Tomato Sauce) in place of the CSV's product and recipe IDs. Use the staged session ID for Intake.
4. Use one Chromium context, default cache and a fresh document per navigation. Warm all ten routes in table order, then check a three-second idle interval for unrelated activity (zero calls here). Repeat the sequence five times serially. Snapshot before navigation and start the monotonic timer immediately before Playwright `goto` with `waitUntil: 'commit'`. Require 200, no redirect, the intended path and a visible data marker. In order these were Greek Yogurt Overnight Oats, Beef mince, On the shelf, Beef Meatballs with Tomato Sauce, Beef mince, Breadcrumbs, Greek Yogurt Overnight Oats, Frozen berries, Real Canadian Superstore and MYSTERY SNACK BAR. Stop after the marker and all observed API responses finish successfully. Wait 250 ms outside the timer before the second snapshot and reject late requests or failed APIs. Verify the expected view API from the CSV fired.
5. Replay each observed authenticated GET and the four comparison URLs from the CSV individually three times with redirects disabled and separate snapshots. Compare the next week relative to the seed. Dispose the fixture after sampling and discard temporary measurement changes. Retain no tokens, customer data or connection strings.

Take this [pg_stat_statements](query-performance.md) snapshot in autocommit mode. Subtract before from after by query ID, treating newly observed IDs as starting at zero. Reject resets or unrelated activity. Sum calls and execution time across positive deltas. Classify `DISCARD ALL` and `SELECT set_config(...)` as controls, everything else observed as data. The database-owner probe excludes itself. Planning time and client transit are outside PostgreSQL execution time.

```sql
SELECT queryid, calls, total_exec_time, query
FROM pg_stat_statements
WHERE userid = 'app_user'::regrole
  AND dbid = (SELECT oid FROM pg_database WHERE datname = current_database())
  AND toplevel;
```
