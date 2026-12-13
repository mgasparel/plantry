# Plantry SPA JSON API Contract Map (`/api/v1/*`)

Governed by [ADR-025](ADRs/ADR-025.md) and grounded in the verified journey baseline [current-ui-journey-inventory.md](current-ui-journey-inventory.md).

## Cross-cutting contract rules

- **Auth & RLS:** Every endpoint below except `/api/v1/auth/{session,login,register,join}` and `/api/v1/meta/privacy` requires ASP.NET Core Identity cookie auth and runs under `RlsMiddleware` (`TenantContext` + all 7 DbContext query filters). Unauthenticated `/api/*` requests return `401 Unauthorized` (never `302 /Account/Login`); unauthorized requests return `403 Forbidden`.
- **CSRF:** All `POST`, `PUT`, `PATCH`, and `DELETE` endpoints under `/api/v1/*` validate `X-CSRF-TOKEN` via `IAntiforgery` endpoint filter (seeded by `GET /api/v1/auth/session`).
- **Errors:** Standard HTTP status codes (`400`, `401`, `403`, `404`, `409`, `422`, `429`) returning RFC 9457 `ProblemDetails` / `HttpValidationProblemDetails` with machine-readable `extensions.errorCode` (e.g., `needs_conversion`, `archive_blocked`, `invite_unavailable`, `amendment_closed`, `parent_has_no_variants`, `unit_incompatible`). Legacy HTTP 200 `{ error }` responses are prohibited.
- **No duplicated domain orchestration:** Where logic currently lives inside a Razor `PageModel`, the slice **first** lifts it into a shared application/web-host facade called by both the legacy Razor page and the Minimal API endpoint.

---

## Domain-by-domain endpoint map

### 1. Auth, Session & Shell (`/api/v1/auth`, `/api/v1/shell`)

| Endpoint | Method | Backing service / command | PageModel extraction | Notes & defect fixes |
| --- | --- | --- | --- | --- |
| `/api/v1/auth/session` | `GET` | `SignInManager`, `UserManager`, `IHouseholdRepository`, `IAntiforgery` | New (replaces cookie/layout checks) | Anonymous-allowed. Returns `{ authenticated, user, household, csrfToken, isDevelopment }` and refreshes `XSRF-TOKEN` cookie. |
| `/api/v1/auth/login` | `POST` | `SignInManager.PasswordSignInAsync` | Lift from `Account/Login.cshtml.cs` | Lockout enabled; `401` on bad credentials, `423` on lockout. |
| `/api/v1/auth/register` | `POST` | `RegisterHouseholdCommand`, `UserManager`, `SignInManager` | Lift from `Account/Register.cshtml.cs` | Creates household + seeds reference data + signs in. |
| `/api/v1/auth/logout` | `POST` | `SignInManager.SignOutAsync` | Lift from `Account/Logout.cshtml.cs` | Returns `204 No Content`. |
| `/api/v1/auth/invites/{token}` | `GET` | `HouseholdInviteService.ValidateTokenAsync` | Lift from `Account/Join.cshtml.cs` | Anonymous-allowed; returns invite metadata or `404`/`410` (`invite_unavailable`). |
| `/api/v1/auth/join` | `POST` | `JoinHouseholdCommand`, `SignInManager` | Lift from `Account/Join.cshtml.cs` | New users only (`409` on existing email or race); atomic claim + accept. |
| `/api/v1/shell/nav-status` | `GET` | `ITidyUpBadgeCache`, `TidyUpBadgeRefresher` | Lift from `Shared/_Layout.cshtml` | Returns `{ tidyUpCount }` without running detectors inline (SWR background refresh). Fixes mobile Quick-Add `"Count stock"` target to `/app/pantry/take-stock` and adds SPA `/access-denied` route. |

### 2. Today (`/api/v1/today`)

| Endpoint | Method | Backing service / command | PageModel extraction | Notes & defect fixes |
| --- | --- | --- | --- | --- |
| `/api/v1/today` | `GET` | `TodayStatsService`, `InventoryQueryService`, `PendingReviewQuery`, `BrowseDeals`, `IMealPlanRepository`, `IMealPlanWeekReadModel`, `WeekBagEnricher`, `IMealPlanCookStatusReader` | Lift `Pages/Today/Index.cshtml.cs` (574 lines) into `TodayDashboardQuery` | Returns cold-start flags, `showTakeStockCta`, planned meals band (with cooked/eaten state & "Use soon"), expiring-soon list (with product IDs so rows can deep-link), pending intake/deal review banners (removing stale `"Forwarded by email"` copy), and Stats ("Did you know?") widget. |

### 3. Pantry & Product Detail (`/api/v1/pantry`)

| Endpoint | Method | Backing service / command | PageModel extraction | Notes & defect fixes |
| --- | --- | --- | --- | --- |
| `/api/v1/pantry/products` | `GET` | `InventoryQueryService.ListPantryAsync`, `ProductQueryService.ListEverythingAsync` | Lift `MergeEverythingScope`, filtering & sorting from `Pages/Pantry/Index.cshtml.cs` | Query params: `scope` (`inStock`/`everything`), `q`, `expiry`, `categoryId`, `locationId`, `hideVariants`, `produced`, `sort`, `desc`. |
| `/api/v1/pantry/products/{id}` | `GET` | `InventoryQueryService.FindDetailAsync`, `PricingQueries`, `RecipesUsingProductQuery`, `IStockProvenanceReader`, `InventoryQueryService.GetConsumptionStatsAsync` | Lift `BuildStatsAsync`, `BuildPriceDisplayAsync` from `Pages/Pantry/Products/Detail.cshtml.cs` (1,359 lines) | Returns vitals, sparkline/stats, parent variant breakdown or leaf lots, recipes using product, and history with provenance links & amendability flags. |
| `/api/v1/pantry/products/{id}/stock` | `POST` | `AddStockCommand`, `ProductQueryService.DefaultExpiryDateAsync` | Thin over command | Adds stock lot; returns `201`. |
| `/api/v1/pantry/products/{id}/consume` | `POST` | `ConsumeStockCommand`, `IProductConversionProvider` | Lift shortfall/auto-open notice formatting from `Detail.cshtml.cs` | Supports FEFO or single-lot `targetEntryId` + reason (`Consumed`/`Discarded`/`Correction`). |
| `/api/v1/pantry/products/{id}/lots/{entryId}/move-preview` | `GET` | `IHouseholdExpiryDefaults`, `ProductQueryService` | Lift `BuildMoveSheetAsync` / `BuildExpiryPreview` from `Detail.cshtml.cs` | Returns destination options with precomputed freeze/thaw expiry previews and refreeze warning. |
| `/api/v1/pantry/products/{id}/lots/{entryId}/move` | `POST` | `TransferStockCommand` | Thin over command | Supports partial-quantity lot split. |
| `/api/v1/pantry/products/{id}/lots/{entryId}/open` | `POST` / `DELETE` | `MarkStockOpenedCommand` / `UnmarkStockOpenedCommand` | Thin over commands | `POST` marks open (applies after-opening expiry); `DELETE` unmarks. |
| `/api/v1/pantry/products/{id}/lots/{entryId}/discard` | `POST` | `ConsumeStockCommand` (`StockReason.Discarded`) | Thin over command | Discards full lot. |
| `/api/v1/pantry/products/{id}/threshold` | `PUT` | `SetLowStockThresholdCommand` | Thin over command | Works on leaf and parent products; null clears threshold. |
| `/api/v1/pantry/products/{id}/price` | `POST` | `RecordObservationCommand` (`PriceSource.Manual`) | Thin over command | Blocked (`422`) on parent products. |
| `/api/v1/pantry/products/{id}/purchases/{journalId}/amend` | `GET` / `POST` | `GetCommittedLineByJournalIdQuery`, `InventoryQueryService.GetAmendEligibilityAsync`, `AmendCommittedLineCommand` | Lift `BuildAmendSheetAsync` / `OnPostAmendAsync` from `Detail.cshtml.cs` | `GET` returns eligibility/block reason + prior amendments; `POST` amends lot + supersedes `PriceObservation`. |

### 4. Take Stock (`/api/v1/take-stock`)

| Endpoint | Method | Backing service / command | PageModel extraction | Notes & defect fixes |
| --- | --- | --- | --- | --- |
| `/api/v1/take-stock/locations` | `GET` | `ITakeStockReader.ListLocationsAsync` | Thin over reader | Returns locations with `lastCountedAt` freshness + `noLocationCount`. |
| `/api/v1/take-stock/locations/{locationId}` | `GET` | `ITakeStockReader.ListLocationRowsAsync`, `UnitConverter.ReachableUnits` | Lift `TakeStockHydration` from `Walk.cshtml.cs` (1,073 lines) | Category-grouped walk rows + reachable units. |
| `/api/v1/take-stock/locations/{locationId}/products/{productId}/lots` | `GET` / `PUT` | `ITakeStockReader.ListLotsAsync`, `SaveLotAdjustmentsCommand`, `VoidDeferredUnitGapLines`, `ITakeStockCatalogWriter.MarkLocationCountedAsync` | Lift `OnPostSaveLotsAsync` from `Walk.cshtml.cs` | **Defect fix:** `PUT` also runs best-effort `VoidDeferredUnitGapLines` and `MarkLocationCountedAsync` when any lot adjustment succeeds. |
| `/api/v1/take-stock/locations/{locationId}/counts` | `POST` | `SaveCountsCommand`, `VoidDeferredUnitGapLines`, `ITakeStockCatalogWriter.MarkLocationCountedAsync` | Lift two-stage `NeedsConversion` pre-check + `DescribeFailure` from `Walk.cshtml.cs` | Returns per-row results + structured `needs_conversion` payloads. |
| `/api/v1/take-stock/locations/{locationId}/complete` | `POST` | `ITakeStockCatalogWriter.MarkLocationCountedAsync` | Thin over writer | For zero-change walks. |
| `/api/v1/take-stock/locations/{locationId}/items` | `POST` | `ITakeStockCatalogWriter.CreateTracked*Async`, `RecordCountCommand` | Lift `CreateAndCountAsync` from `Walk.cshtml.cs` | **Defect fix:** SPA sends `defaultLocationId` explicitly; pre-create `needs_conversion` returns `422` with conversion prompt payload. |
| `/api/v1/take-stock/locations/{locationId}/conversions` | `POST` | `ITakeStockCatalogWriter.AddConversionAsync` | Thin over writer | Inline conversion resolution during a walk. |
| `/api/v1/take-stock/no-location` | `GET` / `POST` | `ITakeStockReader.ListNoLocationRowsAsync`, `ITakeStockCatalogWriter.SetDefaultLocationAsync`, `RecordCountCommand`, `VoidDeferredUnitGapLines` | Lift from `NoLocation.cshtml.cs` | Files default location + optional opening balance. |

### 5. Intake (`/api/v1/intake`)

| Endpoint | Method | Backing service / command | PageModel extraction | Notes & defect fixes |
| --- | --- | --- | --- | --- |
| `/api/v1/intake/overview` | `GET` | `GetRecentSessionsQuery`, `GetMonthlyIntakeStatsQuery`, `IReceiptParser` availability | Lift from `Upload.cshtml.cs` | Returns AI availability (not gated on household assistive-AI switch), recent intakes, monthly stats. Drops stale email/PDF copy. |
| `/api/v1/intake/receipts` | `POST` | `ReceiptUploadRateLimiter`, `ReceiptImageSignature`, `IReceiptImagePreprocessor`, `ParseSessionCommand` | Lift upload pipeline from `Upload.cshtml.cs` | `multipart/form-data` image-only (10 MB cap); `429` with `Retry-After` on rate limit; returns `{ sessionId, status }`. |
| `/api/v1/intake/receipts/sample` | `POST` | `SampleReceiptParser`, `ParseSessionCommand` | Lift `OnPostSampleAsync` from `Upload.cshtml.cs` | Available when AI is configured. |
| `/api/v1/intake/manual` | `POST` | `LogManualPurchaseCommand` | Lift from `Manual.cshtml.cs` | Returns `201` `{ sessionId }`. |
| `/api/v1/intake/sessions/{id}/review` | `GET` | `GetSessionForReviewQuery`, `IReviewReferenceDataProvider`, `IntakeReviewHydrationBuilder`, `GetTrailingAverageBasketQuery` | Lift `ComputePriceStatsAsync` & `ComputeDealHitsAsync` from `Review.cshtml.cs` (609 lines) | Full review hydration (reference data, SKUs, server prefills, price deltas, deal hits, trailing basket avg). |
| `/api/v1/intake/sessions/{id}/header` | `PATCH` | `CorrectSessionHeaderCommand` + price/deal recompute | Lift from `Review.cshtml.cs` | Standard HTTP errors (retiring HTTP 200 `{ error }`). |
| `/api/v1/intake/sessions/{id}/lines/{lineId}` | `PUT` | `ResolveLineCommand` / `ConfirmLineAsNewCommand` | Lift from `Review.cshtml.cs` | Supports SKU selection and shared `stagedProductId`. |
| `/api/v1/intake/sessions/{id}/lines/confirm-bulk` | `POST` | `ConfirmLinesCommand` | Lift from `Review.cshtml.cs` | Atomic bulk-confirm of `Pending` High-confidence lines. |
| `/api/v1/intake/sessions/{id}/lines/{lineId}/{dismiss,restore,reopen}` | `POST` | `DismissLineCommand`, `RestoreLineCommand`, `ReopenLineCommand` | Thin over commands | Returns updated line + summary deltas. |
| `/api/v1/intake/sessions/{id}/commit` | `POST` | `CommitSessionCommand` | Lift from `Review.cshtml.cs` | Returns `422` `ProblemDetails` if any line is Pending or staged names collide; `200` with summary on commit. |
| `/api/v1/intake/sessions/{id}/discard` | `POST` | `DiscardSessionCommand` | Thin over command | Discards session (`204`). |
| `/api/v1/intake/sessions/{id}` | `GET` | `GetCommittedSessionDetailQuery`, `GetCommittedSessionSummaryQuery` | Lift from `Session.cshtml.cs` & `Done.cshtml.cs` | **Defect fix:** Include `amendedQuantity` per line so committed session view reflects post-commit amendments. |
| `/api/v1/intake/history` | `GET` | `GetIntakeHistoryQuery` | Thin over query | Cursor-paginated (`before` Unix-ms) across Receipt + Manual sessions. |

### 6. Recipes (`/api/v1/recipes`)

| Endpoint | Method | Backing service / command | PageModel extraction | Notes & defect fixes |
| --- | --- | --- | --- | --- |
| `/api/v1/recipes` | `GET` | `BrowseRecipesQuery` | Thin over query | Params: `q`, `tagId` (single active tag), `soon`, `scope` (`plated`/`all`), `sort`, `desc`. |
| `/api/v1/recipes/{id}` | `GET` | `IRecipeRepository`, `FulfillmentService`, `CostingService`, `RecipeExpansionService`, `GetRecipeRatingBreakdownQuery`, `ShoppingListQueryService.GetRecipeContributionStateAsync` | Lift `LoadDetailAsync`, `BuildIngredientGroupsAsync`, `BuildCardModelAsync`, `ParseDirections` from `Details.cshtml.cs` (1,131 lines) | Accepts `?servings=N` for scaled fulfilment/cost/shopping-button states. |
| `/api/v1/recipes/{id}/photo` | `GET` | `IRecipeRepository` binary blob read | Lift from `Details.cshtml.cs::OnGetPhotoAsync` | Streams cached image bytes. |
| `/api/v1/recipes` / `/api/v1/recipes/{id}` | `POST` / `PUT` | `AuthorRecipe`, `ManageTagsService` (mint accepted AI tags), `RecipeConversionSeedTrigger` | Lift `Edit.cshtml.cs` (1,267 lines: 4-field conversion math, dangling-unit guard, pre-save expanded product capture, async AI conversion seed) | Returns `422` (`needs_conversion`) when manual prompt needed; returns `{ id, dietNudgeEligible, rippleParentIds }`. |
| `/api/v1/recipes/check-conversion` | `GET` | `ConversionGapPlanner`, `IProductConversionProvider` | Lift from `Edit.cshtml.cs::OnGetCheckConversion*` | Live unit convertibility check during authoring. |
| `/api/v1/recipes/suggest-tags` | `POST` | `SuggestRecipeTags` | Lift from `Edit.cshtml.cs::OnGetSuggestTagsAsync` | Respects household `IAiAssistanceGate`. |
| `/api/v1/recipes/{id}/diet-nudge` | `GET` / `POST` | `DietTagNudgeService` | Lift from `DietNudge.cshtml.cs` | Edit-moment contradiction & reverse-ripple check; `POST` dismiss or remove contradicted recipe tag. |
| `/api/v1/recipes/{id}/rating` | `PUT` / `DELETE` | `RateRecipe` / `ClearRecipeRating`, `GetRecipeRatingBreakdownQuery` | Thin over commands | Returns updated household average + breakdown. |
| `/api/v1/recipes/{id}/archive` | `POST` | `ArchiveRecipe` | Thin over command | Returns `409` (`archive_blocked`) with includer names on N5 guard. |
| `/api/v1/recipes/{id}/shop` | `POST` | `AddMissingToShoppingList` (`mode=missing`) / `AddIngredientsToShoppingList` (`mode=all`) | Thin over services | Idempotent `SyncSourceContributionAsync`; returns reconciliation counts + updated button states. |
| `/api/v1/recipes/{id}/cook` | `GET` / `POST` | `CookRecipe`, `RecipeExpansionService`, `ISubstitutionReader`, `IInventoryStockReader` | Lift `Cook.cshtml.cs` (1,387 lines) into `CookSessionService` | `GET` hydrates expanded inclusion groups, variants, verified 1-hop substitutes, sliver clamps, leftover prefill (`plannedDishId`, `eatingTonight`); `POST` re-verifies substitutes server-side and commits deductions + optional yield/leftovers. |
| `/api/v1/recipes/reconcile-pending` | `POST` | `ReconcilePendingCooks` | Keep parity with `POST /Recipes/ReconcilePending` | Operational JSON hook. |

### 7. Meal Planning (`/api/v1/meal-plan`)

| Endpoint | Method | Backing service / command | PageModel extraction | Notes & defect fixes |
| --- | --- | --- | --- | --- |
| `/api/v1/meal-plan/weeks/{weekStart}` | `GET` | `IMealPlanWeekReadModel`, `WeekBagEnricher`, `PlanInsightsService`, `IPendingProposalStore`, `IMealPlanCookStatusReader`, `SetPlanningSettingsService` | Lift `LoadWeekAsync`, `BuildInsightsAsync`, `EnsureSessionStartedAsync` from `MealPlan/Index.cshtml.cs` (2,488 lines) | Returns week grid, slots, stacked meals, ghost proposals ("Why this?"), confirmed/projected costs, week Tune overrides, and insights (suppressed on historical weeks). |
| `/api/v1/meal-plan/weeks/{weekStart}/rollup-preview` | `POST` | `PlanFulfillmentService`, `PlanCostingService`, `MealConstraintResolver` | Lift `OnPostRollupJsonAsync` / `MakeSingleDishMeal` from `MealPlan/Index.cshtml.cs` | Live editor preview without HTML rendering. |
| `/api/v1/meal-plan/weeks/{weekStart}/meals` | `POST` | `AssignMealService` (`AssignDishesAsync` / `AssignNoteAsync`) | Lift from `OnPostAssignJsonAsync` | **Defect fixes:** Clears any pending ghost proposal for that cell in `IPendingProposalStore`, and SPA invalidates week + shop-button state cleanly. |
| `/api/v1/meal-plan/weeks/{weekStart}/meals/{mealId}` | `PUT` / `DELETE` | `AssignMealService` / `ClearMealAsync` | Lift from `MealPlan/Index.cshtml.cs` | Replaces `{ cellHtml, railHtml, barNavHtml }` JSON-HTML hybrid with structured data. |
| `/api/v1/meal-plan/weeks/{weekStart}/meals/{mealId}/move` | `POST` | `MoveMealService` | Thin over service | Appends to destination day/slot stack. |
| `/api/v1/meal-plan/weeks/{weekStart}/meals/{mealId}/dishes/{dishId}/eat` | `GET` / `POST` / `DELETE` | `IMealPlanEatWriter`, `IInventoryStockReader` | Lift eat-sliver check & today-only undo guards from `MealPlan/Index.cshtml.cs` | `GET` returns sliver confirm sheet state when needed; `POST` consumes product dish; `DELETE` undoes (today-only). |
| `/api/v1/meal-plan/weeks/{weekStart}/proposals/generate` | `POST` | `GeneratePlanService`, `IPendingProposalStore`, `IProposalRejectionMemory` | Lift session facade from `MealPlan/Index.cshtml.cs` | Supports `scope=week`, `scope=today`, or single cell (`date` + `slotId`). |
| `/api/v1/meal-plan/weeks/{weekStart}/proposals/{accept,reject,accept-all,discard}` | `POST` | `AcceptProposalService` | Thin over service | Returns updated week state + any `acceptanceRejections`. |
| `/api/v1/meal-plan/weeks/{weekStart}/settings` | `PUT` / `DELETE` | `SetPlanningSettingsService` | Thin over service | Sets/resets per-week Tune budget & Waste/Cost/Variety weights. |
| `/api/v1/meal-plan/weeks/{weekStart}/shop` | `POST` | `ShopForWeekService` | Thin over service | Returns `{ itemsAdded }` or `422` (`unit_incompatible`) if `ToCanonicalAsync` fails. |

### 8. Shopping (`/api/v1/shopping`)

| Endpoint | Method | Backing service / command | PageModel extraction | Notes & defect fixes |
| --- | --- | --- | --- | --- |
| `/api/v1/shopping` | `GET` | `ShoppingListQueryService`, `PantrySuggestionService`, `ShoppingBasketCostingService` | Lift `ExpandFamilyAsync` (parent/variant dedup) from `Shopping/Index.cshtml.cs` | Returns grouped unchecked items, checked items, basket estimate (active-deal & unpriced chips), per-row stock & deal badges, attribution lines, and deduplicated Pantry suggestions. |
| `/api/v1/shopping/items` | `POST` | `AddItemCommand` | Thin over command | Catalog or custom ad hoc item. |
| `/api/v1/shopping/items/{itemId}` | `PATCH` / `DELETE` | `EditQuantityCommand`, `SetNoteCommand`, `SetCategoryCommand`, `DeleteItemCommand` | Thin over commands | Recategorize allowed on uncategorized unchecked items. |
| `/api/v1/shopping/items/{itemId}/check` | `POST` / `DELETE` | `CheckOffCommand` / `UncheckItemCommand` | Thin over commands | Updates basket estimate without un-suppressing Pantry suggestions until cleared. |
| `/api/v1/shopping/checked` | `DELETE` | `ClearCheckedCommand` | Thin over command | Hard-deletes checked items. |

### 9. Deals (`/api/v1/deals`)

| Endpoint | Method | Backing service / command | PageModel extraction | Notes & defect fixes |
| --- | --- | --- | --- | --- |
| `/api/v1/deals` | `GET` | `BrowseDeals.BrowseAsync`, `StockUpAlerts.ComputeAsync` | Thin over services | Returns active deals, pending count banner, and stock-up alerts. **Defect fix:** SPA renders active view only (no duplicated `id="deal-..."` DOM nodes). |
| `/api/v1/deals/{dealId}/add-to-shopping` | `POST` | `IDealShoppingListWriter` | Lift from `Deals/Index.cshtml.cs` | Adds stock-up alert product linked to deal. |
| `/api/v1/deals/review` | `GET` | `DealReviewQueueBuilder`, `DealsReviewFlowSession`, `ReviewDeals` | Lift `HydrateUnitDisplays` & `HydratePurchaseContext` from `Deals/Review.cshtml.cs` (799 lines) | Supports `?flyer=`, `?step=`, and `?dealId=` single-deal correction. |
| `/api/v1/deals/review/step1-check` | `PUT` | `DealsReviewFlowSession` | Thin over session service | Persists Step 1 checkbox state (`204`). |
| `/api/v1/deals/review/{dealId}/{confirm,correct,reject}` | `POST` | `ConfirmDeal`, `RejectDeal`, `CreateProductCommand` | Lift `RejectDuplicateSiblingsAsync` & `ResolveCorrectionProductAsync` from `Deals/Review.cshtml.cs` | Supports inline Catalog product creation on `correct`. |
| `/api/v1/deals/review/{confirm-all,dismiss-all}` | `POST` | `ConfirmDeal`, `RejectDeal`, `DealsReviewFlowSession` | Lift `EligibleActiveFlyerDealsAsync` & `ScopeToRequestedIds` from `Deals/Review.cshtml.cs` | Step 1 checklist commit demotes unchecked Highs to Step 2. |

### 10. Catalog, Settings, Tidy Up & Grocy Import (`/api/v1/catalog`, `/api/v1/settings`, `/api/v1/tidy-up`, `/api/v1/import`)

| Group | Endpoints | Backing services / commands | PageModel extraction & notes |
| --- | --- | --- | --- |
| **Catalog** (`/api/v1/catalog`) | `GET /search` (products/recipes/stores fuzzy typeahead); `GET/POST/DELETE /categories` + `PUT /categories/order`; `GET/POST/DELETE /locations`; `GET/POST /units` + `PATCH /units/{id}` (`displayStyle`, `unitSystem`); `GET/POST/PUT /products/{id}` + `/archive`, `/unarchive`, `/variants`, `/make-variant`, `/detach`, `/skus`, `/conversions` (+ `/promote`), `/substitutions` | `ProductQueryService`, `ProductCommands`, `CategoryCommands`, `LocationCommands`, `UnitCommands`, `CreateSubstitution`, `DeleteSubstitution`, `ApplyDeferredUnitGaps` | Lift `ApplyDeferredUnitGaps` post-conversion hook and `ProductExpiryMode` tri-state mapping from `Catalog/Products/Detail.cshtml.cs` (857 lines). |
| **Settings** (`/api/v1/settings`) | `GET/POST/DELETE /members/invites` + `GET /members`; `GET/PUT /currency`; `GET/POST/PATCH /tags` (+ diversity metadata gaps); `GET/POST/PATCH/DELETE /meal-slots` (+ `/order`, `/attendees`, `/auto-plan`); `GET/PUT/DELETE /preferences`; `GET/PUT /meal-planning`; `GET/PUT /pantry`; `GET/PUT /expiry`; `GET/PUT /ai`; `GET /stores/search` + `GET/POST/PATCH/DELETE /stores/subscriptions` | `HouseholdInviteService`, `IHouseholdDirectory`, `DisplayCurrencyService`, `ManageTagsService`, `RecipeDiversityMetadataQuery`, `ManageSlotsService`, `SetPreferences`, `SetPlanningSettingsService`, `ExpiringSoonSettingsService`, `HouseholdDefaultLocationService`, `HouseholdDefaultProducedCategoryService`, `HouseholdExpiryDefaultsService`, `AiAssistanceSettingsService`, `ManageSubscriptions` | Already thin over application services; minimal extraction needed. |
| **Tidy Up** (`/api/v1/tidy-up`) | `GET /` (grouped open findings + dismissed); `POST /dismiss`; `POST /restore` | `GetTidyUpPageQuery`, `DismissFindingCommand`, `RestoreFindingCommand`, `ITidyUpBadgeCache` | Already cleanly separated (`Pages/TidyUp/Index.cshtml.cs` is 65 lines). |
| **Grocy Import** (`/api/v1/import`) | `GET /status`; `POST /extract`; `GET /summary`; `GET/POST /stages/{units,categories,locations,products,recipes}`; `POST /stages/recipes/deflatten` | `ExtractCommand`, `ImportSummaryService`, `{Unit,Category,Location,Product,Recipe}{Stager,CommitService}`, `RecipeNestingDeflattenService` | Lift manifest/crosswalk coordination from `Pages/Import/*`; **fix gating decision** explicitly (gate consistently or keep `[Authorize]` intentionally). |
| **Dev tooling** (`/Dev/*`) | Existing 5 `MapDevPost` endpoints in `Program.cs` | `FakeDataSeeder`, `IBackgroundTaskQueue` | **Defect fix:** Fix `FakeDataSeeder.DeleteAllAsync` delete order for `recipe_inclusion` FK (`fk_recipe_inclusion_sub_recipe`). |

---

## Recommended vertical-slice delivery sequence

Each slice lands as its own `issue/<id>` ticket & PR under epic `plantry-z35c` (one slice at a time, strangler-fig under `/app/*`):

1. **Foundation & Shell (`SPA scaffold + Auth + Hearth tokens + OpenAPI + CI`)**: Create `src/Plantry.Web.Client`, wire Aspire Vite dev server + `Dockerfile` build stage + `/app/*` fallback, `/api/v1/auth/*` + `/api/v1/shell/nav-status` + CSRF filter + `401`/`403` cookie events, `hearth` tokens, Login/Register/Join/AccessDenied/Privacy, and desktop/mobile nav shell.
2. **Tidy Up & Settings/Catalog**: Low-risk CRUD/read-only domains with the cleanest existing backend services; proves the full OpenAPI → TypeScript → React → Playwright E2E vertical loop and establishes reusable form/table/search-sheet primitives.
3. **Today & Pantry (+ Purchase-Entry Amendment)**: Lifts `TodayDashboardQuery` and `Pantry/Products/Detail` orchestration; unlocks Pantry vitals, lots, Move freeze/thaw preview, and Amend.
4. **Shopping & Deals (+ 3-Step Guided Review)**: Replaces the imperative `deal-deck.js` island cleanly in React, fixes duplicated `id="deal-..."` DOM nodes, and validates cross-domain Shopping ↔ Deals cache invalidation.
5. **Take Stock**: Lifts `Walk.cshtml.cs` orchestration, replaces `take-stock.js` island, and fixes both confirmed Take Stock bugs (lot-only save freshness/voiding + `defaultLocationId`).
6. **Intake (Upload, Manual, Review, History, Session)**: Replaces Preact `Review` island with strict RFC 9457 error handling (retiring HTTP 200 `{ error }`), fixes stale email/PDF copy, and adds `amendedQuantity` to Session detail.
7. **Recipes (Browse, Details, Edit, Cook + Leftovers, DietNudge)**: Lifts `CookSessionService` and `Edit`/`Details` orchestration; fixes `/Dev/Reset` FK order if not already landed.
8. **Meal Planning**: Lifts `MealPlan/Index.cshtml.cs` (largest PageModel) + session facade; replaces `meal-editor.js` island and JSON-HTML hybrids; fixes stale Shop button, ghost-cell Edit state sync, and `/Recipes/New` Unfulfillable CTA.
9. **Grocy Import & Final Cutover / Razor Retirement**: Migrate `/Import/*` (if retained in SPA), promote SPA from `/app/*` to `/`, and retire legacy Razor `Pages/`, `wwwroot/js/islands/`, `plenish.css`, htmx, and Alpine.
