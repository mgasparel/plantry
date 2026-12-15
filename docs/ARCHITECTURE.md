# Plantry — Architecture

> Describes the system as it is built. Decision rationale lives in [ADRs/](ADRs/index.md).
> See VISION.md (why) and SPEC.md (what).

---

## Guiding principle

**Pragmatic domain-centered monolith ([ADR-026](ADRs/ADR-026.md)).** Rich domain behavior and invariants live in C# (encapsulated entities, `ProductStock.Consume`, AI staging/ACL, household RLS) as the single source of truth, without strict bounded-context isolation or "splittable later" microservice ceremony. Cross-domain SQL/EF Core joins and single-transaction ACID writes are first-class tools for performance and simplicity.

---

## Technology stack

| Layer | Choice |
|---|---|
| Backend / domain | .NET (C#) |
| Persistence | PostgreSQL |
| UI rendering | React + TypeScript SPA ([ADR-025](ADRs/ADR-025.md)) |
| UI interactivity | React Router and TanStack Query |
| Frontend build toolchain | Node + Vite |
| AI orchestration | Server-side .NET (`ChatClient`, OpenAI-compatible) |
| Container / deployment | Docker + .NET Aspire app model |

---

## Overall structure

Plantry is a **pragmatic single-database monolith** ([ADR-026](ADRs/ADR-026.md)): one .NET process, one PostgreSQL database, organized into domain feature modules (`Identity`, `Pantry`, `Intake`, `Market`, `Recipes`, `Planning`). There is no second backend tier, no JavaScript server, and no message broker.

```
Browser (React)
  │  JSON over HTTPS
  ▼
.NET web app  (API endpoints)
  │  C# calls — no serialization boundary
  ▼
Application & query services  (Plantry.Core / Plantry.Infrastructure)
  │
  ├── Domain model  (rich entities, value objects, pure math services)
  │
  └── Unified persistence  (PlantryDbContext → PostgreSQL, cross-schema joins)
```

`Plantry.Core` holds the six features, shared primitives and the Housekeeping dismissal aggregate. Feature namespaces remain stable across the project move. Core has no EF Core, ASP.NET Core or PostgreSQL dependency. `Plantry.Infrastructure` owns the unified EF model, RLS interceptor, repositories, database projections and external adapters. The Web host combines scoped application services (`AddCoreServices`) with Infrastructure and host-specific integrations.

Recipes and Planning share price, unit conversion and household member services. Shopping reads recipe names directly from the recipe repository. Keep unit codes, display currency and expiry defaults scoped to a single request. The project move requires no new migration or history reconciliation on a database already using the unified baseline.

The [SPA decision](ADRs/ADR-025.md) governs UI migration. Domain invariants stay on the server.

---

## Domain modules

Six feature modules in one process and one PostgreSQL database, sharing a unified `PlantryDbContext` (per [ADR-026](ADRs/ADR-026.md)). Existing PostgreSQL schemas (`identity`, `catalog`, `inventory`, `intake`, `pricing`, `deals`, `recipes`, `meal_planning`, `shopping`, `housekeeping`) remain in place without moving application data; cross-schema joins and cross-module ACID transactions are permitted.

| Context | Type | Phase | Owns |
|---|---|---|---|
| Identity & Access | generic | 1 | Household (tenant), User, membership, auth/session |
| Pantry | supporting/core | 1 | Product (+SKUs, +conversions), Unit, Location, Category, expiry defaults; stock lots, stock journal, FEFO consume, transfer, freeze/thaw, open. Catalog + Inventory merged per ADR-024 (2026-08-04) — two schemas retained (`catalog`, `inventory`), one bounded context. |
| Intake | core | 1 | Receipt image, AI parse/match, import proposal, review-then-commit |
| Market | supporting/core | 1→2, 5 | Price observations (purchase + deal), price read models; store subscription, flyer ingestion (ACL), deal, match queue + memory. Pricing + Deals merged per ADR-024 (2026-08-03) — two schemas retained (`pricing`, `deals`), one bounded context. |
| Recipes | core | 2 | Recipe (+ingredients, +directions), cook flow; fulfillment & cost as read models |
| Planning | core/supporting | 1, 3 | Meal plan, slots, AI plan proposal; shopping list, items, check-off. Meal Planning + Shopping merged per ADR-024 (2026-08-03) — two schemas retained (`meal_planning`, `shopping`), one bounded context. |

### Context map

```mermaid
graph TD
    IA["Identity &amp; Access<br/><i>generic</i>"]
    PAN["Pantry<br/><i>supporting/core</i>"]
    INT["Intake<br/><i>core</i>"]
    MKT["Market<br/><i>supporting/core</i>"]
    REC["Recipes<br/><i>core</i>"]
    PLAN["Planning<br/><i>core/supporting</i>"]

    IA -. "HouseholdId (shared kernel)" .-> PAN

    PAN --> INT & REC & PLAN & MKT
    INT -- "record purchase" --> PAN
    INT -- "purchase price" --> MKT
    MKT --> REC & PLAN
    REC -- "cook: consume" --> PAN
    REC --> PLAN
```

*Arrow = "supplies / is upstream of".*

**Key relationships:**

- **Pantry** (Catalog + Inventory merged per ADR-024, 2026-08-04 — two schemas retained) is the universal upstream supplier and the ground truth for stock. All other contexts reference its catalog entities by ID only (`ProductId`, `UnitId`, `LocationId`); nothing downstream mutates the catalog half. It receives stock commands (purchase, consume, transfer) from Intake and from Recipes' cook flow, and supplies fulfillment data to Recipes and Planning. The former Inventory→Catalog take-stock ACL (`ITakeStockCatalogWriter`/`ITakeStockReader`) is now an intra-context call — both halves live in `Plantry.Core/Pantry`.
- **Market** (Pricing + Deals merged per ADR-024, 2026-08-03 — two schemas retained) is fed by two writers (Intake for purchase prices, its own flyer ingestion ACL for deal prices) and read by Recipes and Planning for cost-per-serving/deal data. Its Deals half wraps an untrusted external source (flyer data) behind an Anticorruption Layer — raw input lands in a proposal/staging aggregate and only crosses into the confirmed `Deal`/price_observation after user confirmation, exactly like Intake's AI parse.
- **Planning** (Meal Planning + Shopping merged per ADR-024, 2026-08-03 — two schemas retained) is fed by Pantry, Market, and Recipes, and is Recipes' only downstream (the meal plan's "shop for the week" flow writes to the shopping list — an intra-context call now that both halves live in `Plantry.Core/Planning`). Meal Planning's AI plan-generation half follows the same untrusted-input staging pattern as Intake and Market's Deals half.
- **Intake** wraps an untrusted external source (AI model) behind an Anticorruption Layer — raw input lands in a proposal/staging aggregate and only crosses into core contexts after user confirmation.

### Integration & transactions

Modules communicate via **direct in-process C# calls** and **native cross-schema EF Core/SQL queries** ([ADR-026](ADRs/ADR-026.md)).

Each cook and each confirmed Intake commit runs in a single PostgreSQL transaction on the scoped `PlantryDbContext`. A command failure or cancellation rolls back all its writes, including intermediate saves. Cooking records shortfalls and missing conversions as domain outcomes. New cooks leave no pending recovery work. The protected `/api/v1/recipes/reconcile-pending` endpoint remains available for interrupted legacy cooks. Intake locks the session before reviewing its current state and skips previously committed legacy lines. A failed purchase leaves the original Ready session in history.

Staging aggregates protect external or untrusted boundaries (AI receipt parsing, AI meal-plan generation, Flipp flyer ingestion).

---

## Aggregates

| Context | Aggregate roots |
|---|---|
| Identity & Access | `User`, `Household` |
| Pantry | `Product` (with SKU + conversion children, schema `catalog`), `Location`, `Unit`, `Category` — within-dimension conversion is a `Unit.factor_to_base` column, not an aggregate (ADR-010 amended; DATA-MODEL DM-8). `Product` carries an optional `parent_product_id` (self-referencing FK) — see Product Groups below. `ProductStock` (keyed by `household_id + product_id`, schema `inventory`, holds `StockEntry` lots + emits immutable `StockJournalEntry`) — Catalog and Inventory merged into one bounded context per ADR-024 (2026-08-04). `Product` and `ProductStock` (and their child aggregates) remain separate aggregate roots. |
| Intake | `ImportSession` (1:1 `import_receipt` source binary; `ImportLine` children carry the AI proposal in `raw_parse` jsonb + typed resolved fields; per-row match + confidence, status lifecycle) — DATA-MODEL DM-15 |
| Market | `PriceObservation` (append-only, schema `pricing`); `StoreSubscription`, `FlyerImport` (ACL provenance, `raw_flyer` jsonb quarantine), `Deal` (its own long-lived root), `DealMatchMemory` (schema `deals`) — the merchant *identity* `Store` is **Catalog-owned** (DM-16), referenced by ID (ADR-010 amended; DATA-MODEL DM-22). Pricing and Deals merged into one bounded context per ADR-024 (2026-08-03). |
| Recipes | `Recipe` (with `Ingredient` children); fulfillment and cost are read models, not aggregates |
| Planning | `MealPlan` (with `Slot` children), `MealSlotConfig`, `MealPlanProposal` (AI staging, schema `meal_planning`); `ShoppingList` (with `Item` children, schema `shopping`) — Meal Planning and Shopping merged into one bounded context per ADR-024 (2026-08-03). `MealPlan` and `ShoppingList` remain separate aggregate roots. |

Entities encapsulate their own invariants via guarded mutation methods. Cross-module reads use flat EF Core projections / cross-schema joins; cross-module writes may share a single database transaction ([ADR-026](ADRs/ADR-026.md)).

### Product Groups

`Product` supports a single level of parent/variant hierarchy via a nullable `parent_product_id` self-referencing FK.

| Concept | Rules |
|---|---|
| Parent product | Abstract — `parent_product_id IS NULL` and no `StockEntry` rows may reference it. Exists for grouping and recipe authoring. |
| Variant (child product) | `parent_product_id` is set; carries its own `default_unit_id` (independent of the parent). Max depth = 1 (a variant cannot itself be a parent). |

**Fulfillment rollup.** When a `Recipe.Ingredient` references a parent `ProductId`, the fulfillment read model sums `StockEntry.quantity` across all variant children of that parent (still FEFO-ordered within that set) to compute stock-on-hand for the ingredient.

**Disambiguation at cook time.** When the cook flow resolves a parent-typed ingredient, it does not auto-select a variant. Instead it produces a disambiguation set — all children of the parent whose `default_unit_id` (or any of their unit conversions) is compatible with the ingredient's unit. The user selects which variant(s) to consume and may split the quantity across multiple. Each confirmed selection issues an independent `ProductStock.Consume` call on the chosen child `ProductId`. If the disambiguation set is empty (no child shares the ingredient's unit), the ingredient is treated identically to a stockout.

**Rollup surfaces (plantry-oh27).** A parent never owns a `ProductStock` row — every "how much/what does it cost/is it low" question about a parent is answered by folding its live (non-archived) variants at query time, never by a stored parent-level total:

| Surface | Rollup |
|---|---|
| On-hand | `IOnHandRollupQuery` (Inventory/Application) — Σ each live variant's own on-hand, converted into the parent's default unit; a variant whose unit fails to convert is excluded from the sum but still listed (never silently dropped). Backs the pantry list, the parent product detail page's aggregate/variant-breakdown, and the shopping/staple low-stock reads. |
| Price history | `PriceHistoryRollup` (Market/Application) — the union of every live variant's price observations, each converted into the parent's default unit; mirrors `EffectivePriceRollup`'s selection policy so a parent's displayed price and its price-history sparkline/median can never disagree. |
| Low-stock threshold | `LowStockRule` (Inventory/Domain, repository port `ILowStockRuleRepository`) — a threshold record keyed by `(household_id, product_id)` where `product_id` may be a parent OR a leaf; superseded the old `ProductStock.LowStockThreshold` column (which could never target a parent, since a parent never owns that row). A parent's rule is evaluated against the on-hand rollup's total, not any single variant. |
| Suggestions / staple detector | Pantry suggestions and the staple no-low-stock-alert detector roll a variant's shortfall up to its parent before surfacing it, so a household sees one actionable item per product group rather than one per variant. |
| Shopping list | A shopping-list item may target a parent directly; its basket price and subline read the same rollups above. |
| Deals | The deal matcher's candidate pool includes parents; confirming a parent-matched deal fans the observation out to every live variant (a deal is a per-unit fact, and only variants carry stock to apply it to). |
| Parent product detail page | `/Pantry/Products/Detail/{id}` for a parent: aggregate on-hand + per-variant breakdown (via the on-hand rollup), the threshold sheet (targeting the parent's `LowStockRule`), and the price-history sparkline/median (via the price rollup). Stock actions (add/consume/move/amend) and "Set price" stay disabled on the parent — those are leaf facts; the page offers a one-click picker through to a live variant's own detail page instead. |

---

## Multi-tenancy

The **household is the tenant**. Every aggregate root carries `household_id` as part of its identity. Tenancy is enforced at two layers:

1. **Repository layer** — every query includes `WHERE household_id = @id`; the value comes from the authenticated request context.
2. **PostgreSQL Row-Level Security** — a per-session variable (`SET app.household_id`) backs up the repository filter as defense-in-depth. A query that omits the `WHERE` clause physically cannot read another household's rows.

Single-user households are just a household of one. Inviting additional members is additive. Physical tenant isolation (for a future enterprise scenario) is achieved by a separate deployment, not a separate database.

---

## Consumption

All stock removal flows through a single primitive:

```
ProductStock.Consume(quantity, unit, reason, sourceRef?)
```

It converts units (via Catalog), orders lots FEFO, deducts across them, writes immutable `StockJournalEntry` rows, and reports shortfall. The `reason` field is a typed taxonomy — **Consumed**, **Discarded (wasted)**, **Correction** — so waste analysis reads the same journal as consumption history.

Cook is a Recipes-context orchestration that resolves swap/skip choices and issues one `Consume` per ingredient. Inventory never knows about recipes or substitutions.

---

## AI integration

AI is treated as an **untrusted external function**. The pattern is consistent across Intake (receipt parsing) and Meal Planning (plan proposal):

1. AI call runs server-side in .NET (OpenAI-compatible `ChatClient`).
2. Structured output lands in a **staging aggregate** (`ImportSession`, `MealPlanProposal`) as jsonb.
3. The user reviews and confirms.
4. **Only confirmation triggers writes** to Inventory / Catalog / Market / MealPlan.

The AI key is held server-side. The client never calls a model directly.

---

## Persistence

PostgreSQL is the single system of record. Notable choices:

- **jsonb** for semi-structured AI output (proposal rows, parsed receipt data).
- **`bytea` / large objects** for binary content (receipt images, recipe photos) — stored in the database alongside relational data for a single backup stream.
- **No complex domain logic in the database** — triggers, stored procedures, and computed columns that duplicate business rules (FEFO, unit conversion, fulfillment math) are out of scope. SQL is encouraged for cross-schema joins, filtering, sorting, pagination, and simple set-based aggregations ([ADR-026](ADRs/ADR-026.md)).
- **Persistence ([ADR-026](ADRs/ADR-026.md))** uses one model and one migration owner in `Plantry.Infrastructure`. See the [deployment procedure](Operations/deployment.md#one-time-migration-reconciliation-for-adr-026) before upgrading an existing database.

---

## Deployment

Plantry runs as a **self-contained Docker stack**: the .NET web app + PostgreSQL + a one-shot migrator (+ any background workers, e.g. the async email-intake processor) behind a reverse proxy. **.NET Aspire** is the app model for **local development** — its `AppHost` describes all services and their wiring and drives `dotnet run`.

**Production** is a single Linux host (a VPS — a remote homelab) running `docker compose` from a **hand-maintained `docker-compose.prod.yml`** (not the Aspire-generated composition; the AppHost is not the production runtime). Images build in CI and push to GHCR; deploy is `pull → run migrator → up`. Migrations are applied by the explicit migrator with owner credentials, never on app startup — the web app connects as the least-privilege `app_user` role. See [ADR-016](ADRs/ADR-016.md) (deployment topology + pipeline; supersedes [ADR-012](ADRs/ADR-012.md)), [ADR-017](ADRs/ADR-017.md) (migrations), and the [Operations runbooks](Operations/deployment.md).

---

## Open / deferred

- ~~**Import review form vs. Alpine**~~ — *resolved:* the form stays in htmx + Alpine using targeted OOB swaps over full-region repaint; web component escape hatch untriggered (ADR-013, accepted and validated by spike 2026-06-12).
- **AI image → text step** — Claude vision vs. dedicated OCR (see ADR-007).
- **AI model / provider selection** — per-task model (parse, match, plan) undecided.
- ~~**Auth mechanism specifics**~~ — *resolved:* delegated to ASP.NET Core Identity (auth, sessions, password hashing, lockout); we own only `household`/`household_settings`/`household_invite` (ADR-008 amended; DATA-MODEL DM-6).
- **Per-member roles / permissions** — deferred; v1 is flat.
- ~~**Physical module layout**~~ — *resolved ([ADR-026](ADRs/ADR-026.md)):* `Plantry.Core` and `Plantry.Infrastructure` share feature-oriented folders, with `Plantry.Web` and `Plantry.Migrator` above them.
- ~~**Domain-event dispatcher**~~ — *resolved (plantry-g3da.4, ADR-024):* deleted. The EF Core interceptor/buffer/dispatcher machinery and every concrete `IDomainEvent` implementation had zero real subscribers (the sole registered handler was a no-op logger) — carrying it unused was pure agent-misuse surface (ADR-018). `AggregateRoot`'s generic raise/buffer mechanism stays, ready for a concrete event + dispatcher to be reintroduced once a genuine cross-context subscriber is needed.
- **Deals ACL specifics** — tied to Flipp access question.
- ~~**Concrete PostgreSQL schema**~~ — *resolved:* all Phase-1 contexts decided — Pricing and Shopping schemas finalized in `DomainDesign/DataModels/pricing.md` and `DomainDesign/DataModels/shopping.md`. ADR-010 gives table groupings and FK discipline.
- ~~**Cloud deployment target**~~ — *resolved for single-tenant:* production is a single host running Docker Compose, deployed from CI via GHCR (ADR-016); migrations run via an explicit migrator (ADR-017). A **hosted, multi-household** offering remains deferred until it is on the roadmap.
- **Third-party self-hosting / OSS** — built for and pipeline-supported (ADR-016, [self-hosting.md](Operations/self-hosting.md)); the project proceeds as if OSS-bound, with the actual publish flip deferred (non-blocking).
- **CI-gating open items** — local-preflight scope (full vs. pre-filter) and whether E2E runs in CI; see [cicd-rollout-plan.md](Operations/cicd-rollout-plan.md).
