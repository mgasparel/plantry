-- ADR-026. Run with psql -v ON_ERROR_STOP=1 as owner, with the app stopped and a backup.
-- Only the last complete seven-context database can adopt this baseline. The old Migrator
-- used the shared public table regardless of the model default schema.
BEGIN;
SET LOCAL search_path = pg_catalog;
LOCK TABLE public."__EFMigrationsHistory" IN ACCESS EXCLUSIVE MODE;

DO $reconcile$
DECLARE
    baseline CONSTANT text := '20261214231838_UnifiedBaseline';
    expected CONSTANT text[] := ARRAY[
        '20240101000000_InitialIdentitySchema',
        '20260610015330_InitialIntakeSchema',
        '20260610114608_AddImportLineNewProductColumns',
        '20260610120000_AddImportLineSuggestionColumns',
        '20260612120000_AddImportLineSuggestedAlternatives',
        '20260613215555_InitialRecipesSchema',
        '20260614023904_AddRecipeChildForeignKeys',
        '20260615032106_AddCookConsumeLine',
        '20260621204104_AddTagArchivedAt',
        '20260701145730_AddImportSessionReceiptMetadata',
        '20260704164933_AddImportLineWeightEachEstimate',
        '20260705164524_AddHouseholdAiAssistanceEnabled',
        '20260705193034_AddRecipeDietNudgeDismissedHash',
        '20260705213538_AddDeferredUnitGapCookLineStatuses',
        '20260710022526_AddHouseholdInvites',
        '20260710111430_AddRecipeInclusion',
        '20260710124716_AddCookConsumeLineSourceRecipeId',
        '20260711015758_AddInviteAcceptedByUser',
        '20260711121634_AddRecipeYieldAndCookProduceLine',
        '20260720033040_AddImportSessionSelectedStore',
        '20260720041057_AddHouseholdDisplayCurrency',
        '20260721130507_InitialHousekeepingSchema',
        '20260721151222_AddImportLineHouseholdJournalIndex',
        '20260724025700_AddCookEventPlannedDishId',
        '20260724125608_AddImportLineAmendmentColumns',
        '20260727062551_RelabelPackAndDozenUnitReferences',
        '20260727062558_RelabelPackAndDozenUnitReferences',
        '20260727062625_DeletePackAndDozenUnits',
        '20260728094905_AddHouseholdExpiryDefaults',
        '20260728112107_RemoveHouseholdExpiryWarningDays',
        '20260731221552_AllowManualImportSourceType',
        '20260802031601_AddStagedProductsWithTenantKeys',
        '20260802131227_AddStagedProductNormalizedName',
        '20260803160928_AddRecipeRating',
        '20260804030207_InitialMarketSchema',
        '20260805105849_AddSubstitution',
        '20260805211458_BackfillYieldProductsIsProduced',
        '20260808121540_AddMatchedDealIdToPriceObservation',
        '20260808165152_InitialPantrySchema',
        '20260808180000_InitialPlanningSchema',
        '20260813053740_AddDefaultProducedCategory',
        '20260815111245_AddProductDefaultLocationToIntake',
        '20260919184735_AddLowStockRule',
        '20260926180457_AddRecipeIsPlated'
    ];
    expected_tables CONSTANT text[] := ARRAY[
        'catalog.categories',
        'catalog.locations',
        'catalog.product_conversions',
        'catalog.product_skus',
        'catalog.products',
        'catalog.stores',
        'catalog.units',
        'deals.deal',
        'deals.deal_match_memory',
        'deals.flyer_import',
        'deals.store_subscription',
        'housekeeping.dismissal',
        'identity.AspNetRoleClaims',
        'identity.AspNetRoles',
        'identity.AspNetUserClaims',
        'identity.AspNetUserLogins',
        'identity.AspNetUserRoles',
        'identity.AspNetUserTokens',
        'identity.household_invites',
        'identity.households',
        'identity.users',
        'intake.import_line',
        'intake.import_receipt',
        'intake.import_session',
        'intake.staged_product',
        'inventory.household_inventory_settings',
        'inventory.low_stock_rule',
        'inventory.product_stock',
        'inventory.stock_entry',
        'inventory.stock_journal_entry',
        'meal_planning.household_planning_settings',
        'meal_planning.meal_plan',
        'meal_planning.meal_slot',
        'meal_planning.meal_slot_config',
        'meal_planning.planned_dish',
        'meal_planning.planned_meal',
        'meal_planning.tag_stance',
        'meal_planning.user_preference',
        'meal_planning.week_planning_override',
        'pricing.price_observation',
        'recipes.cook_consume_line',
        'recipes.cook_event',
        'recipes.cook_produce_line',
        'recipes.recipe',
        'recipes.recipe_inclusion',
        'recipes.recipe_ingredient',
        'recipes.recipe_photo',
        'recipes.recipe_rating',
        'recipes.recipe_tag',
        'recipes.substitution',
        'recipes.tag',
        'shopping.shopping_list',
        'shopping.shopping_list_item',
        'shopping.shopping_list_item_contribution'
    ];
    actual text[];
    actual_tables text[];
BEGIN
    IF EXISTS (SELECT FROM pg_tables WHERE tablename = '__EFMigrationsHistory' AND schemaname <> 'public') THEN
        RAISE EXCEPTION 'Unexpected schema-specific migration history. Inspect the database before proceeding.';
    END IF;

    SELECT array_agg("MigrationId"::text ORDER BY "MigrationId" COLLATE "C")
      INTO actual FROM public."__EFMigrationsHistory";
    IF actual IS DISTINCT FROM expected AND actual IS DISTINCT FROM ARRAY[baseline] THEN
        RAISE EXCEPTION 'Unknown or incomplete migration history. Bring the database to the previous release first.';
    END IF;

    SELECT array_agg(schemaname || '.' || tablename ORDER BY (schemaname || '.' || tablename) COLLATE "C")
      INTO actual_tables FROM pg_tables
     WHERE schemaname IN ('catalog', 'inventory', 'pricing', 'deals', 'recipes', 'intake',
                          'shopping', 'meal_planning', 'identity', 'housekeeping');
    IF actual_tables IS DISTINCT FROM expected_tables THEN
        RAISE EXCEPTION 'Unexpected application tables. Compare the schema to the previous release.';
    END IF;

    IF actual = ARRAY[baseline] THEN
        RAISE NOTICE 'Unified baseline already recorded.';
        RETURN;
    END IF;

    DELETE FROM public."__EFMigrationsHistory";
    INSERT INTO public."__EFMigrationsHistory" ("MigrationId", "ProductVersion")
        VALUES (baseline, '10.0.8');
END
$reconcile$;
COMMIT;
