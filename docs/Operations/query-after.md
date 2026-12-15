# Query counts after batching

[ADR-026](../ADRs/ADR-026.md) phase 5 · measured revision `eaeea94fac0d839b2472ef830c003bf76ab890f2` · [original phase 2 baseline](query-baseline.md)

**Recipes dropped from 263 to 24 data calls and from 837 to 96 ms at the median.** Recipe expansion, fulfillment and costing now share batches of recipe and product facts. Today evaluates its planned meals together. Meal Plan reuses its week data. The original unit-list and product-with-SKUs-and-conversions query patterns together fell from 176 to two calls on Recipes and from 52 to three on Today.

## Full navigations

Each cell shows baseline → after. Counts held across five warm navigations per route. Times show medians with the new minimum and maximum in parentheses. Total SQL sums data and control execution time. Page time includes browser, network, application and database work. See [before](query-baseline.csv) and [after](query-after.csv) for individual trials.

| View | Data calls | Control calls | Total SQL ms | Page ms |
|---|---:|---:|---:|---:|
| Today | 110 → 48 | 220 → 92 | 5.54 → 4.04 (3.18–4.33) | 301.7 → 211.6 (207.9–226.8) |
| Pantry, in stock | 22 → 22 | 44 → 44 | 1.28 → 1.33 (1.15–1.52) | 98.9 → 98.1 (96.6–105.3) |
| Pantry, Beef mince | 25 → 25 | 50 → 50 | 0.80 → 0.81 (0.77–1.05) | 95.0 → 96.4 (88.7–112.3) |
| Recipes | 263 → 24 | 526 → 42 | 9.67 → 1.25 (1.14–1.50) | 837.0 → 96.4 (93.0–98.3) |
| Recipe detail | 54 → 31 | 108 → 58 | 2.10 → 1.20 (1.17–1.34) | 216.2 → 98.9 (91.3–209.7) |
| Recipe cook | 21 → 14 | 42 → 24 | 0.91 → 0.63 (0.57–0.72) | 90.3 → 100.9 (87.1–106.8) |
| Meal Plan, current week | 73 → 25 | 130 → 34 | 2.48 → 0.78 (0.74–1.19) | 209.6 → 97.9 (97.1–102.1) |
| Shopping | 42 → 39 | 84 → 78 | 2.29 → 1.94 (1.87–2.03) | 104.6 → 103.6 (102.6–106.9) |
| Deals review | 14 → 14 | 28 → 28 | 2.51 → 2.37 (1.83–2.67) | 101.8 → 99.7 (95.7–114.0) |
| Intake review | 10 → 10 | 20 → 20 | 0.89 → 0.92 (0.87–1.15) | 99.2 → 99.8 (90.9–102.9) |

Pantry still loads the same reference data. Detail still issues five product lookups for one product. Deals and Intake already read most data in batches and this seed does not exercise every conversion or variant branch. Their page counts held steady. Shopping still resolves categories and products for multiple purposes, limiting savings on four items. Recipe cook's median went up despite less SQL work. Its observed times overlap the baseline range, as do the small increases in Pantry detail and Intake page time and the Pantry and Intake SQL medians. Five trials cannot distinguish client or host variation from a small regression.

## Separate API checks

The CSV contains 50 page trials and 48 independent authenticated GET replays. Each page included session, nav status and the view API. Session and nav status used two and zero data calls respectively when replayed. Never add replay counts to page counts. The Recipes API used 22 data calls for seven, two (Beef) and one (Meatballs) result. These filters change the displayed subset only.

After those trials, we enlarged the underlying data in two steps in the disposable database and replayed each view API once per step. The following counts are data calls only, in table order.

| Fixture | Today | Pantry | Product | Recipes | Detail | Cook | Plan | Shopping | Deals | Intake |
|---|---:|---:|---:|---:|---:|---:|---:|---:|---:|---:|
| Seed | 46 | 20 | 23 | 22 | 29 | 12 | 23 | 37 | 12 | 8 |
| First expansion | 46 | 20 | 23 | 22 | 29 | 12 | 23 | 38 | 12 | 8 |
| Second expansion | 46 | 20 | 23 | 22 | 29 | 12 | 23 | 38 | 12 | 8 |

The additional Shopping call was a household-filtered product batch (ID array). The [catalog projection](../../src/Plantry.Core/Pantry/Application/Inventory/CatalogReadFacade.cs) conditionally fetches parents in this form when variants are present. Adding ten more items left the count at 38. The checks address statement growth on these shapes. Rows transferred, in-memory work and execution time can still increase.

## Repeating the comparison

Follow the [phase 2 protocol](query-baseline.md#repeating-the-run) with this revision, the same host and browser setup, seed, route order, markers and SQL snapshot. The temporary fixture pinned the web IClock to Monday 14 December 2026 at 22:57 UTC to match the seeded weekday after UTC midnight. The production clock is unchanged. The idle check returned zero calls. Controls were DISCARD ALL and SELECT set_config. Recursive queries count as data. The initial demo household had 141 products, 21 in the in-stock response, seven recipes, six planned dishes, four shopping items, 451 current pending deals and two staged receipt lines. The database consolidation between phases is also part of this comparison.

For the additional scaling check, use only the ephemeral fixture owner to copy demo rows with fresh keys. Double all pending deals (including expired ones, giving 902 current), multiply receipt lines and stock entries by nine, and triple ingredient rows and recipe dishes using fresh ordinals and different servings. Then take two successive batches of ten tracked, unstocked leaf products without shopping items, ordered by name. Add one recipe with a single ingredient, one stock entry, one shopping item with a manual contribution and one Monday dish per product using its default unit. Across the three samples recipes grew 7 → 17 → 27, ingredients 51 → 163 → 173, stock entries 20 → 190 → 200, shopping items 4 → 14 → 24, planned dishes 6 → 28 → 38 and receipt lines 2 → 18 → 18. Keep the same authenticated application session for the reads. Discard the database and temporary instrumentation after the run.
