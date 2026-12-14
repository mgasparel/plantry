-- Frozen PostgreSQL DDL from the last seven-context Migrator (ADR-026).
-- Includes hand-written constraints, grants, policies and expression indexes outside the EF model.
DO $role$
BEGIN
    IF NOT EXISTS (SELECT FROM pg_catalog.pg_roles WHERE rolname = 'app_user') THEN
        CREATE ROLE app_user LOGIN PASSWORD 'app_user_password' NOSUPERUSER NOBYPASSRLS;
    END IF;
END
$role$;

CREATE SCHEMA catalog;

CREATE SCHEMA deals;

CREATE SCHEMA housekeeping;

CREATE SCHEMA identity;

CREATE SCHEMA intake;

CREATE SCHEMA inventory;

CREATE SCHEMA meal_planning;

CREATE SCHEMA pricing;

CREATE SCHEMA recipes;

CREATE SCHEMA shopping;

SET default_tablespace = '';

SET default_table_access_method = heap;

CREATE TABLE catalog.categories (
    id uuid NOT NULL,
    household_id uuid NOT NULL,
    name character varying(100) NOT NULL,
    default_due_days integer,
    sort_order integer NOT NULL,
    hue integer,
    archived_at timestamp with time zone
);

ALTER TABLE ONLY catalog.categories FORCE ROW LEVEL SECURITY;

CREATE TABLE catalog.locations (
    id uuid NOT NULL,
    household_id uuid NOT NULL,
    name character varying(100) NOT NULL,
    location_type character varying(20) NOT NULL,
    archived_at timestamp with time zone,
    last_counted_at timestamp with time zone,
    CONSTRAINT "CK_locations_type" CHECK ((location_type IN ('ambient', 'frozen')))
);

ALTER TABLE ONLY catalog.locations FORCE ROW LEVEL SECURITY;

CREATE TABLE catalog.product_conversions (
    id uuid NOT NULL,
    household_id uuid NOT NULL,
    product_id uuid NOT NULL,
    from_unit_id uuid NOT NULL,
    to_unit_id uuid NOT NULL,
    factor numeric(18,6) NOT NULL,
    source character varying(20) DEFAULT 'user_confirmed'::character varying NOT NULL,
    CONSTRAINT ck_product_conversions_source CHECK ((source IN ('user_confirmed', 'ai_suggested')))
);

ALTER TABLE ONLY catalog.product_conversions FORCE ROW LEVEL SECURITY;

CREATE TABLE catalog.product_skus (
    id uuid NOT NULL,
    household_id uuid NOT NULL,
    product_id uuid NOT NULL,
    label character varying(200) NOT NULL,
    size_quantity numeric(12,3),
    size_unit_id uuid
);

ALTER TABLE ONLY catalog.product_skus FORCE ROW LEVEL SECURITY;

CREATE TABLE catalog.products (
    id uuid NOT NULL,
    household_id uuid NOT NULL,
    name character varying(200) NOT NULL,
    parent_product_id uuid,
    category_id uuid,
    default_unit_id uuid NOT NULL,
    default_location_id uuid,
    track_stock boolean NOT NULL,
    is_produced boolean NOT NULL,
    default_due_days integer,
    default_due_days_after_opening integer,
    default_due_days_after_freezing integer,
    default_due_days_after_thawing integer,
    never_expires_after_freezing boolean,
    never_expires_after_thawing boolean,
    has_variants boolean NOT NULL,
    archived_at timestamp with time zone,
    created_at timestamp with time zone NOT NULL,
    updated_at timestamp with time zone NOT NULL,
    CONSTRAINT ck_products_no_self_parent CHECK (((parent_product_id IS NULL) OR (id <> parent_product_id)))
);

ALTER TABLE ONLY catalog.products FORCE ROW LEVEL SECURITY;

CREATE TABLE catalog.stores (
    id uuid NOT NULL,
    household_id uuid NOT NULL,
    name character varying(200) NOT NULL,
    external_ref character varying(200),
    archived_at timestamp with time zone,
    created_at timestamp with time zone NOT NULL,
    updated_at timestamp with time zone NOT NULL
);

ALTER TABLE ONLY catalog.stores FORCE ROW LEVEL SECURITY;

CREATE TABLE catalog.units (
    id uuid NOT NULL,
    household_id uuid NOT NULL,
    symbol character varying(20) NOT NULL,
    name character varying(100) NOT NULL,
    dimension character varying(30) NOT NULL,
    factor_to_base numeric NOT NULL,
    is_base boolean NOT NULL,
    display_style character varying(20) DEFAULT 'decimal'::character varying NOT NULL,
    unit_system character varying(20) DEFAULT 'unspecified'::character varying NOT NULL,
    CONSTRAINT ck_units_display_style CHECK ((display_style IN ('decimal', 'fraction'))),
    CONSTRAINT ck_units_unit_system CHECK ((unit_system IN ('unspecified', 'metric', 'us_customary')))
);

ALTER TABLE ONLY catalog.units FORCE ROW LEVEL SECURITY;

CREATE TABLE deals.deal (
    deal_id uuid NOT NULL,
    household_id uuid NOT NULL,
    flyer_import_id uuid,
    store_id uuid NOT NULL,
    source text NOT NULL,
    raw_name text NOT NULL,
    brand text,
    size text,
    price numeric(12,2) NOT NULL,
    quantity numeric(12,3),
    unit_id uuid,
    sale_story text,
    normalized_name text NOT NULL,
    suggested_product_id uuid,
    match_confidence text NOT NULL,
    match_reasoning text,
    product_id uuid,
    status text NOT NULL,
    committed_price_observation_id uuid,
    auto_matched boolean DEFAULT false NOT NULL,
    reviewed_by_user_id uuid,
    reviewed_at timestamp with time zone,
    created_at timestamp with time zone NOT NULL,
    updated_at timestamp with time zone NOT NULL,
    valid_from date NOT NULL,
    valid_to date NOT NULL,
    CONSTRAINT ck_deal_match_confidence CHECK ((match_confidence = ANY (ARRAY['high'::text, 'low'::text, 'none'::text]))),
    CONSTRAINT ck_deal_source CHECK ((source = ANY (ARRAY['flyer'::text, 'manual'::text]))),
    CONSTRAINT ck_deal_status CHECK ((status = ANY (ARRAY['pending'::text, 'confirmed'::text, 'rejected'::text]))),
    CONSTRAINT ck_deal_validity_window CHECK ((valid_from <= valid_to))
);

ALTER TABLE ONLY deals.deal FORCE ROW LEVEL SECURITY;

CREATE TABLE deals.deal_match_memory (
    deal_match_memory_id uuid NOT NULL,
    household_id uuid NOT NULL,
    store_id uuid NOT NULL,
    normalized_name text NOT NULL,
    raw_name text NOT NULL,
    normalizer_version integer NOT NULL,
    product_id uuid,
    last_confirmed_by_user_id uuid,
    created_at timestamp with time zone NOT NULL,
    updated_at timestamp with time zone NOT NULL
);

ALTER TABLE ONLY deals.deal_match_memory FORCE ROW LEVEL SECURITY;

CREATE TABLE deals.flyer_import (
    flyer_import_id uuid NOT NULL,
    household_id uuid NOT NULL,
    store_id uuid NOT NULL,
    flyer_external_id text NOT NULL,
    content_hash bytea,
    raw_flyer jsonb NOT NULL,
    status text NOT NULL,
    error_detail text,
    pulled_at timestamp with time zone NOT NULL,
    parsed_at timestamp with time zone,
    created_at timestamp with time zone NOT NULL,
    updated_at timestamp with time zone NOT NULL,
    valid_from date NOT NULL,
    valid_to date NOT NULL,
    CONSTRAINT ck_flyer_import_status CHECK ((status = ANY (ARRAY['pulling'::text, 'parsed'::text, 'failed'::text]))),
    CONSTRAINT ck_flyer_import_validity_window CHECK ((valid_from <= valid_to))
);

ALTER TABLE ONLY deals.flyer_import FORCE ROW LEVEL SECURITY;

CREATE TABLE deals.store_subscription (
    store_subscription_id uuid NOT NULL,
    household_id uuid NOT NULL,
    store_id uuid NOT NULL,
    postal_code text NOT NULL,
    is_active boolean DEFAULT true NOT NULL,
    last_pulled_at timestamp with time zone,
    last_new_content_at timestamp with time zone,
    last_flyer_external_id text,
    created_at timestamp with time zone NOT NULL,
    updated_at timestamp with time zone NOT NULL
);

ALTER TABLE ONLY deals.store_subscription FORCE ROW LEVEL SECURITY;

CREATE TABLE housekeeping.dismissal (
    dismissal_id uuid NOT NULL,
    household_id uuid NOT NULL,
    detector_id text NOT NULL,
    subject_id uuid NOT NULL,
    facts_fingerprint text NOT NULL,
    dismissed_at_utc timestamp with time zone NOT NULL
);

ALTER TABLE ONLY housekeeping.dismissal FORCE ROW LEVEL SECURITY;

CREATE TABLE identity."AspNetRoleClaims" (
    "Id" integer NOT NULL,
    "RoleId" text NOT NULL,
    "ClaimType" text,
    "ClaimValue" text
);

ALTER TABLE identity."AspNetRoleClaims" ALTER COLUMN "Id" ADD GENERATED BY DEFAULT AS IDENTITY (
    SEQUENCE NAME identity."AspNetRoleClaims_Id_seq"
    START WITH 1
    INCREMENT BY 1
    NO MINVALUE
    NO MAXVALUE
    CACHE 1
);

CREATE TABLE identity."AspNetRoles" (
    "Id" text NOT NULL,
    "Name" character varying(256),
    "NormalizedName" character varying(256),
    "ConcurrencyStamp" text
);

CREATE TABLE identity."AspNetUserClaims" (
    "Id" integer NOT NULL,
    "UserId" text NOT NULL,
    "ClaimType" text,
    "ClaimValue" text
);

ALTER TABLE identity."AspNetUserClaims" ALTER COLUMN "Id" ADD GENERATED BY DEFAULT AS IDENTITY (
    SEQUENCE NAME identity."AspNetUserClaims_Id_seq"
    START WITH 1
    INCREMENT BY 1
    NO MINVALUE
    NO MAXVALUE
    CACHE 1
);

CREATE TABLE identity."AspNetUserLogins" (
    "LoginProvider" text NOT NULL,
    "ProviderKey" text NOT NULL,
    "ProviderDisplayName" text,
    "UserId" text NOT NULL
);

CREATE TABLE identity."AspNetUserRoles" (
    "UserId" text NOT NULL,
    "RoleId" text NOT NULL
);

CREATE TABLE identity."AspNetUserTokens" (
    "UserId" text NOT NULL,
    "LoginProvider" text NOT NULL,
    "Name" text NOT NULL,
    "Value" text
);

CREATE TABLE identity.household_invites (
    id uuid NOT NULL,
    household_id uuid NOT NULL,
    email character varying(254) NOT NULL,
    token character varying(128) NOT NULL,
    status character varying(20) NOT NULL,
    invited_by_user_id uuid NOT NULL,
    created_at timestamp with time zone NOT NULL,
    expires_at timestamp with time zone NOT NULL,
    accepted_at timestamp with time zone,
    accepted_by_user_id uuid,
    CONSTRAINT ck_household_invites_status CHECK ((status IN ('pending', 'accepted', 'revoked', 'expired')))
);

ALTER TABLE ONLY identity.household_invites FORCE ROW LEVEL SECURITY;

CREATE TABLE identity.households (
    id uuid NOT NULL,
    name character varying(200) NOT NULL,
    email_intake_address character varying(254),
    theme character varying(20) DEFAULT 'hearth'::character varying NOT NULL,
    created_at timestamp with time zone NOT NULL,
    ai_assistance_enabled boolean DEFAULT true NOT NULL,
    display_currency character varying(3) DEFAULT 'USD'::character varying NOT NULL,
    default_due_days_after_freezing integer DEFAULT 90 NOT NULL,
    default_due_days_after_thawing integer DEFAULT 3 NOT NULL
);

ALTER TABLE ONLY identity.households FORCE ROW LEVEL SECURITY;

CREATE TABLE identity.users (
    "Id" text NOT NULL,
    household_id uuid NOT NULL,
    display_name character varying(100) DEFAULT ''::character varying NOT NULL,
    "UserName" character varying(256),
    "NormalizedUserName" character varying(256),
    "Email" character varying(256),
    "NormalizedEmail" character varying(256),
    "EmailConfirmed" boolean NOT NULL,
    "PasswordHash" text,
    "SecurityStamp" text,
    "ConcurrencyStamp" text,
    "PhoneNumber" text,
    "PhoneNumberConfirmed" boolean NOT NULL,
    "TwoFactorEnabled" boolean NOT NULL,
    "LockoutEnd" timestamp with time zone,
    "LockoutEnabled" boolean NOT NULL,
    "AccessFailedCount" integer NOT NULL
);

ALTER TABLE ONLY identity.users FORCE ROW LEVEL SECURITY;

CREATE TABLE intake.import_line (
    line_id uuid NOT NULL,
    session_id uuid NOT NULL,
    household_id uuid NOT NULL,
    line_no integer NOT NULL,
    receipt_text character varying(500) NOT NULL,
    suggested_confidence character varying(10) NOT NULL,
    raw_parse jsonb,
    product_id uuid,
    sku_id uuid,
    quantity numeric(12,3),
    unit_id uuid,
    location_id uuid,
    expiry_date date,
    price numeric(12,2),
    status character varying(20) NOT NULL,
    journal_id uuid,
    price_observation_id uuid,
    created_product_id uuid,
    new_product_category_id uuid,
    new_product_name character varying(200),
    suggested_price numeric(12,2),
    suggested_product_id uuid,
    suggested_product_name character varying(200),
    suggested_quantity numeric(12,3),
    suggested_unit_label character varying(20),
    suggested_alternatives jsonb,
    estimated_each_confidence character varying(10),
    estimated_each_count numeric(12,3),
    receipt_weight numeric(12,3),
    receipt_weight_unit_label character varying(20),
    amended_at timestamp with time zone,
    amended_quantity numeric(12,3),
    staged_product_id uuid,
    new_product_default_unit_id uuid,
    new_product_default_location_id uuid
);

ALTER TABLE ONLY intake.import_line FORCE ROW LEVEL SECURITY;

CREATE TABLE intake.import_receipt (
    session_id uuid NOT NULL,
    household_id uuid NOT NULL,
    content bytea NOT NULL,
    content_type character varying(100) NOT NULL,
    byte_size bigint NOT NULL,
    sha256 character varying(64) NOT NULL,
    raw_text text
);

ALTER TABLE ONLY intake.import_receipt FORCE ROW LEVEL SECURITY;

CREATE TABLE intake.import_session (
    session_id uuid NOT NULL,
    household_id uuid NOT NULL,
    source_type character varying(20) NOT NULL,
    user_id uuid NOT NULL,
    status character varying(20) NOT NULL,
    merchant_text character varying(200),
    parse_error character varying(2000),
    parsed_at timestamp with time zone,
    committed_at timestamp with time zone,
    created_at timestamp with time zone NOT NULL,
    updated_at timestamp with time zone NOT NULL,
    payment_descriptor character varying(100),
    purchase_date date,
    purchase_time time without time zone,
    receipt_number character varying(100),
    store_branch character varying(200),
    subtotal numeric(12,2),
    tax numeric(12,2),
    total numeric(12,2),
    selected_store_id uuid,
    CONSTRAINT ck_import_session_source_type CHECK ((source_type IN ('Receipt', 'Manual')))
);

ALTER TABLE ONLY intake.import_session FORCE ROW LEVEL SECURITY;

CREATE TABLE intake.staged_product (
    staged_product_id uuid NOT NULL,
    session_id uuid NOT NULL,
    household_id uuid NOT NULL,
    name character varying(200) NOT NULL,
    category_id uuid,
    default_unit_id uuid NOT NULL,
    created_product_id uuid,
    normalized_name character varying(200) NOT NULL,
    default_location_id uuid
);

ALTER TABLE ONLY intake.staged_product FORCE ROW LEVEL SECURITY;

CREATE TABLE inventory.household_inventory_settings (
    household_id uuid NOT NULL,
    expiring_soon_days integer NOT NULL,
    default_location_id uuid,
    default_produced_category_id uuid
);

ALTER TABLE ONLY inventory.household_inventory_settings FORCE ROW LEVEL SECURITY;

CREATE TABLE inventory.low_stock_rule (
    household_id uuid NOT NULL,
    product_id uuid NOT NULL,
    threshold numeric(12,3) NOT NULL,
    updated_at timestamp with time zone NOT NULL
);

ALTER TABLE ONLY inventory.low_stock_rule FORCE ROW LEVEL SECURITY;

CREATE TABLE inventory.product_stock (
    household_id uuid NOT NULL,
    product_id uuid NOT NULL,
    created_at timestamp with time zone NOT NULL,
    updated_at timestamp with time zone NOT NULL
);

ALTER TABLE ONLY inventory.product_stock FORCE ROW LEVEL SECURITY;

CREATE TABLE inventory.stock_entry (
    entry_id uuid NOT NULL,
    household_id uuid NOT NULL,
    product_id uuid NOT NULL,
    sku_id uuid,
    quantity numeric(12,3) NOT NULL,
    unit_id uuid NOT NULL,
    location_id uuid NOT NULL,
    expiry_date date,
    is_open boolean NOT NULL,
    frozen_at timestamp with time zone,
    thawed_at timestamp with time zone,
    purchased_at date,
    depleted_at timestamp with time zone,
    created_at timestamp with time zone NOT NULL,
    updated_at timestamp with time zone NOT NULL
);

ALTER TABLE ONLY inventory.stock_entry FORCE ROW LEVEL SECURITY;

CREATE TABLE inventory.stock_journal_entry (
    journal_id uuid NOT NULL,
    household_id uuid NOT NULL,
    product_id uuid NOT NULL,
    entry_id uuid NOT NULL,
    delta numeric(12,3) NOT NULL,
    unit_id uuid NOT NULL,
    reason character varying(20) NOT NULL,
    source_type character varying(20),
    source_ref uuid,
    source_line_ref uuid,
    occurred_at timestamp with time zone NOT NULL,
    user_id uuid NOT NULL,
    CONSTRAINT ck_stock_journal_entry_reason CHECK ((reason IN ('Purchase', 'Consumed', 'Discarded', 'Correction', 'Amendment', 'Cook'))),
    CONSTRAINT ck_stock_journal_entry_source_type CHECK (((source_type IS NULL) OR (source_type IN ('Manual', 'Intake', 'Cook', 'Eat'))))
);

ALTER TABLE ONLY inventory.stock_journal_entry FORCE ROW LEVEL SECURITY;

CREATE TABLE meal_planning.household_planning_settings (
    household_id uuid NOT NULL,
    budget_minor_units bigint,
    budget_currency character varying(3),
    weights_waste integer,
    weights_cost integer,
    weights_variety integer
);

ALTER TABLE ONLY meal_planning.household_planning_settings FORCE ROW LEVEL SECURITY;

CREATE TABLE meal_planning.meal_plan (
    meal_plan_id uuid NOT NULL,
    household_id uuid NOT NULL,
    week_start date NOT NULL,
    created_at timestamp with time zone NOT NULL,
    updated_at timestamp with time zone NOT NULL
);

ALTER TABLE ONLY meal_planning.meal_plan FORCE ROW LEVEL SECURITY;

CREATE TABLE meal_planning.meal_slot (
    meal_slot_id uuid NOT NULL,
    household_id uuid NOT NULL,
    meal_slot_config_id uuid NOT NULL,
    label text NOT NULL,
    ordinal integer NOT NULL,
    default_attendees uuid[] DEFAULT '{}'::uuid[] NOT NULL,
    include_in_auto_plan boolean DEFAULT true NOT NULL,
    archived_at timestamp with time zone
);

ALTER TABLE ONLY meal_planning.meal_slot FORCE ROW LEVEL SECURITY;

CREATE TABLE meal_planning.meal_slot_config (
    meal_slot_config_id uuid NOT NULL,
    household_id uuid NOT NULL,
    created_at timestamp with time zone NOT NULL,
    updated_at timestamp with time zone NOT NULL
);

ALTER TABLE ONLY meal_planning.meal_slot_config FORCE ROW LEVEL SECURITY;

CREATE TABLE meal_planning.planned_dish (
    planned_dish_id uuid NOT NULL,
    household_id uuid NOT NULL,
    planned_meal_id uuid NOT NULL,
    recipe_id uuid,
    product_id uuid,
    servings integer,
    quantity numeric(12,3),
    unit_id uuid,
    ordinal integer NOT NULL,
    CONSTRAINT ck_planned_dish_shape CHECK ((((recipe_id IS NOT NULL) AND (product_id IS NULL) AND (servings IS NOT NULL) AND (servings >= 1) AND (quantity IS NULL) AND (unit_id IS NULL)) OR ((recipe_id IS NULL) AND (product_id IS NOT NULL) AND (servings IS NULL) AND (quantity IS NOT NULL) AND (quantity > (0)::numeric) AND (unit_id IS NOT NULL) AND (unit_id <> '00000000-0000-0000-0000-000000000000'::uuid))))
);

ALTER TABLE ONLY meal_planning.planned_dish FORCE ROW LEVEL SECURITY;

CREATE TABLE meal_planning.planned_meal (
    planned_meal_id uuid NOT NULL,
    household_id uuid NOT NULL,
    meal_plan_id uuid NOT NULL,
    date date NOT NULL,
    meal_slot_id uuid NOT NULL,
    ordinal integer NOT NULL,
    attendees_override uuid[],
    reasoning text,
    note text,
    source text NOT NULL,
    created_by uuid NOT NULL,
    updated_by uuid NOT NULL,
    created_at timestamp with time zone NOT NULL,
    updated_at timestamp with time zone NOT NULL,
    CONSTRAINT ck_planned_meal_source CHECK ((source = ANY (ARRAY['manual'::text, 'ai'::text])))
);

ALTER TABLE ONLY meal_planning.planned_meal FORCE ROW LEVEL SECURITY;

CREATE TABLE meal_planning.tag_stance (
    tag_stance_id uuid NOT NULL,
    household_id uuid NOT NULL,
    user_preference_id uuid NOT NULL,
    tag_id uuid NOT NULL,
    stance text NOT NULL,
    CONSTRAINT ck_tag_stance_value CHECK ((stance = ANY (ARRAY['Required'::text, 'Preferred'::text, 'Disliked'::text, 'Restricted'::text])))
);

ALTER TABLE ONLY meal_planning.tag_stance FORCE ROW LEVEL SECURITY;

CREATE TABLE meal_planning.user_preference (
    user_preference_id uuid NOT NULL,
    household_id uuid NOT NULL,
    user_id uuid NOT NULL,
    created_at timestamp with time zone NOT NULL,
    updated_at timestamp with time zone NOT NULL
);

ALTER TABLE ONLY meal_planning.user_preference FORCE ROW LEVEL SECURITY;

CREATE TABLE meal_planning.week_planning_override (
    household_id uuid NOT NULL,
    week_start date NOT NULL,
    budget_minor_units bigint,
    budget_currency character varying(3),
    weights_waste integer,
    weights_cost integer,
    weights_variety integer
);

ALTER TABLE ONLY meal_planning.week_planning_override FORCE ROW LEVEL SECURITY;

CREATE TABLE pricing.price_observation (
    observation_id uuid NOT NULL,
    household_id uuid NOT NULL,
    product_id uuid NOT NULL,
    sku_id uuid,
    price numeric(12,2) NOT NULL,
    quantity numeric(12,3) NOT NULL,
    unit_id uuid NOT NULL,
    unit_price numeric(12,6),
    source character varying(20) NOT NULL,
    merchant_text character varying(200),
    store_id uuid,
    valid_from date,
    valid_to date,
    source_ref uuid,
    observed_at timestamp with time zone NOT NULL,
    user_id uuid NOT NULL,
    amends_id uuid,
    superseded_by_id uuid,
    matched_deal_id uuid,
    CONSTRAINT ck_price_observation_valid_window CHECK ((valid_from <= valid_to))
);

ALTER TABLE ONLY pricing.price_observation FORCE ROW LEVEL SECURITY;

CREATE TABLE recipes.cook_consume_line (
    cook_consume_line_id uuid NOT NULL,
    household_id uuid NOT NULL,
    cook_event_id uuid NOT NULL,
    ingredient_id uuid NOT NULL,
    product_id uuid NOT NULL,
    quantity numeric(12,3) NOT NULL,
    unit_id uuid NOT NULL,
    status text NOT NULL,
    shortfall numeric(12,3) NOT NULL,
    source_recipe_id uuid,
    CONSTRAINT ck_cook_consume_line_status CHECK ((status = ANY (ARRAY['Pending'::text, 'Applied'::text, 'Shorted'::text, 'DeferredUnitGap'::text, 'SupersededByCount'::text])))
);

ALTER TABLE ONLY recipes.cook_consume_line FORCE ROW LEVEL SECURITY;

CREATE TABLE recipes.cook_event (
    cook_event_id uuid NOT NULL,
    household_id uuid NOT NULL,
    recipe_id uuid NOT NULL,
    servings_cooked integer NOT NULL,
    cooked_by uuid NOT NULL,
    cooked_at timestamp with time zone NOT NULL,
    planned_dish_id uuid,
    CONSTRAINT ck_cook_event_servings_cooked CHECK ((servings_cooked >= 1))
);

ALTER TABLE ONLY recipes.cook_event FORCE ROW LEVEL SECURITY;

CREATE TABLE recipes.cook_produce_line (
    cook_produce_line_id uuid NOT NULL,
    household_id uuid NOT NULL,
    cook_event_id uuid NOT NULL,
    product_id uuid NOT NULL,
    quantity numeric(12,3) NOT NULL,
    unit_id uuid NOT NULL,
    expiry_date date,
    status text NOT NULL,
    CONSTRAINT ck_cook_produce_line_status CHECK ((status = ANY (ARRAY['Pending'::text, 'Applied'::text, 'Failed'::text])))
);

ALTER TABLE ONLY recipes.cook_produce_line FORCE ROW LEVEL SECURITY;

CREATE TABLE recipes.recipe (
    recipe_id uuid NOT NULL,
    household_id uuid NOT NULL,
    name text NOT NULL,
    source text,
    cook_time_minutes integer,
    default_servings integer NOT NULL,
    directions text,
    archived_at timestamp with time zone,
    created_at timestamp with time zone NOT NULL,
    updated_at timestamp with time zone NOT NULL,
    diet_nudge_dismissed_hash text,
    yield_product_id uuid,
    yield_quantity numeric(12,3),
    yield_unit_id uuid,
    is_plated boolean DEFAULT true NOT NULL,
    CONSTRAINT ck_recipe_default_servings CHECK ((default_servings >= 1))
);

ALTER TABLE ONLY recipes.recipe FORCE ROW LEVEL SECURITY;

CREATE TABLE recipes.recipe_inclusion (
    inclusion_id uuid NOT NULL,
    household_id uuid NOT NULL,
    recipe_id uuid NOT NULL,
    sub_recipe_id uuid NOT NULL,
    servings numeric(12,3) NOT NULL,
    group_heading text,
    ordinal integer NOT NULL,
    CONSTRAINT ck_recipe_inclusion_no_self CHECK ((sub_recipe_id <> recipe_id)),
    CONSTRAINT ck_recipe_inclusion_servings CHECK ((servings > (0)::numeric))
);

ALTER TABLE ONLY recipes.recipe_inclusion FORCE ROW LEVEL SECURITY;

CREATE TABLE recipes.recipe_ingredient (
    ingredient_id uuid NOT NULL,
    household_id uuid NOT NULL,
    recipe_id uuid NOT NULL,
    product_id uuid NOT NULL,
    quantity numeric(12,3),
    unit_id uuid,
    group_heading text,
    ordinal integer NOT NULL,
    CONSTRAINT ck_recipe_ingredient_quantity_unit CHECK (((quantity IS NULL) = (unit_id IS NULL)))
);

ALTER TABLE ONLY recipes.recipe_ingredient FORCE ROW LEVEL SECURITY;

CREATE TABLE recipes.recipe_photo (
    recipe_id uuid NOT NULL,
    household_id uuid NOT NULL,
    content bytea NOT NULL,
    content_type text NOT NULL,
    sha256 bytea,
    created_at timestamp with time zone NOT NULL,
    updated_at timestamp with time zone NOT NULL
);

ALTER TABLE ONLY recipes.recipe_photo FORCE ROW LEVEL SECURITY;

CREATE TABLE recipes.recipe_rating (
    recipe_rating_id uuid NOT NULL,
    household_id uuid NOT NULL,
    recipe_id uuid NOT NULL,
    user_id uuid NOT NULL,
    stars integer NOT NULL,
    created_at timestamp with time zone NOT NULL,
    updated_at timestamp with time zone NOT NULL,
    CONSTRAINT ck_recipe_rating_stars CHECK (((stars >= 1) AND (stars <= 5)))
);

ALTER TABLE ONLY recipes.recipe_rating FORCE ROW LEVEL SECURITY;

CREATE TABLE recipes.recipe_tag (
    recipe_id uuid NOT NULL,
    tag_id uuid NOT NULL,
    household_id uuid NOT NULL
);

ALTER TABLE ONLY recipes.recipe_tag FORCE ROW LEVEL SECURITY;

CREATE TABLE recipes.substitution (
    substitution_id uuid NOT NULL,
    household_id uuid NOT NULL,
    target_product_id uuid NOT NULL,
    target_quantity numeric(12,3) NOT NULL,
    target_unit_id uuid NOT NULL,
    substitute_product_id uuid NOT NULL,
    substitute_quantity numeric(12,3) NOT NULL,
    substitute_unit_id uuid NOT NULL,
    created_at timestamp with time zone NOT NULL,
    updated_at timestamp with time zone NOT NULL,
    CONSTRAINT ck_substitution_ids_not_empty CHECK (((target_product_id <> '00000000-0000-0000-0000-000000000000'::uuid) AND (target_unit_id <> '00000000-0000-0000-0000-000000000000'::uuid) AND (substitute_product_id <> '00000000-0000-0000-0000-000000000000'::uuid) AND (substitute_unit_id <> '00000000-0000-0000-0000-000000000000'::uuid))),
    CONSTRAINT ck_substitution_no_self CHECK ((substitute_product_id <> target_product_id)),
    CONSTRAINT ck_substitution_substitute_quantity_positive CHECK ((substitute_quantity > (0)::numeric)),
    CONSTRAINT ck_substitution_target_quantity_positive CHECK ((target_quantity > (0)::numeric))
);

ALTER TABLE ONLY recipes.substitution FORCE ROW LEVEL SECURITY;

CREATE TABLE recipes.tag (
    tag_id uuid NOT NULL,
    household_id uuid NOT NULL,
    name text NOT NULL,
    category text,
    created_at timestamp with time zone NOT NULL,
    updated_at timestamp with time zone NOT NULL,
    archived_at timestamp with time zone,
    CONSTRAINT ck_tag_category CHECK ((category = ANY (ARRAY['Diet'::text, 'Protein'::text, 'Flavor'::text, 'Cuisine'::text])))
);

ALTER TABLE ONLY recipes.tag FORCE ROW LEVEL SECURITY;

CREATE TABLE shopping.shopping_list (
    shopping_list_id uuid NOT NULL,
    household_id uuid NOT NULL,
    name text NOT NULL,
    created_at timestamp with time zone NOT NULL,
    updated_at timestamp with time zone NOT NULL
);

ALTER TABLE ONLY shopping.shopping_list FORCE ROW LEVEL SECURITY;

CREATE TABLE shopping.shopping_list_item (
    shopping_list_item_id uuid NOT NULL,
    household_id uuid NOT NULL,
    shopping_list_id uuid NOT NULL,
    product_id uuid,
    free_text text,
    unit_id uuid,
    category_id uuid,
    note text,
    checked_at timestamp with time zone,
    checked_by uuid,
    created_at timestamp with time zone NOT NULL,
    updated_at timestamp with time zone NOT NULL,
    CONSTRAINT ck_shopping_list_item_product_or_free_text CHECK ((num_nonnulls(product_id, free_text) = 1))
);

ALTER TABLE ONLY shopping.shopping_list_item FORCE ROW LEVEL SECURITY;

CREATE TABLE shopping.shopping_list_item_contribution (
    contribution_id uuid NOT NULL,
    shopping_list_item_id uuid NOT NULL,
    source character varying(20) DEFAULT 'manual'::character varying NOT NULL,
    source_ref uuid,
    quantity numeric(12,3),
    unit_id uuid,
    CONSTRAINT ck_contribution_source CHECK ((source IN ('manual', 'recipe', 'meal_plan', 'deal')))
);

ALTER TABLE ONLY shopping.shopping_list_item_contribution FORCE ROW LEVEL SECURITY;

ALTER TABLE ONLY catalog.products
    ADD CONSTRAINT "AK_products_household_id_id" UNIQUE (household_id, id);

ALTER TABLE ONLY catalog.categories
    ADD CONSTRAINT "PK_categories" PRIMARY KEY (id);

ALTER TABLE ONLY catalog.locations
    ADD CONSTRAINT "PK_locations" PRIMARY KEY (id);

ALTER TABLE ONLY catalog.product_conversions
    ADD CONSTRAINT "PK_product_conversions" PRIMARY KEY (id);

ALTER TABLE ONLY catalog.product_skus
    ADD CONSTRAINT "PK_product_skus" PRIMARY KEY (id);

ALTER TABLE ONLY catalog.products
    ADD CONSTRAINT "PK_products" PRIMARY KEY (id);

ALTER TABLE ONLY catalog.stores
    ADD CONSTRAINT "PK_stores" PRIMARY KEY (id);

ALTER TABLE ONLY catalog.units
    ADD CONSTRAINT "PK_units" PRIMARY KEY (id);

ALTER TABLE ONLY deals.deal
    ADD CONSTRAINT "PK_deal" PRIMARY KEY (deal_id);

ALTER TABLE ONLY deals.deal_match_memory
    ADD CONSTRAINT "PK_deal_match_memory" PRIMARY KEY (deal_match_memory_id);

ALTER TABLE ONLY deals.flyer_import
    ADD CONSTRAINT "PK_flyer_import" PRIMARY KEY (flyer_import_id);

ALTER TABLE ONLY deals.store_subscription
    ADD CONSTRAINT "PK_store_subscription" PRIMARY KEY (store_subscription_id);

ALTER TABLE ONLY housekeeping.dismissal
    ADD CONSTRAINT "PK_dismissal" PRIMARY KEY (dismissal_id);

ALTER TABLE ONLY identity."AspNetRoleClaims"
    ADD CONSTRAINT "PK_AspNetRoleClaims" PRIMARY KEY ("Id");

ALTER TABLE ONLY identity."AspNetRoles"
    ADD CONSTRAINT "PK_AspNetRoles" PRIMARY KEY ("Id");

ALTER TABLE ONLY identity."AspNetUserClaims"
    ADD CONSTRAINT "PK_AspNetUserClaims" PRIMARY KEY ("Id");

ALTER TABLE ONLY identity."AspNetUserLogins"
    ADD CONSTRAINT "PK_AspNetUserLogins" PRIMARY KEY ("LoginProvider", "ProviderKey");

ALTER TABLE ONLY identity."AspNetUserRoles"
    ADD CONSTRAINT "PK_AspNetUserRoles" PRIMARY KEY ("UserId", "RoleId");

ALTER TABLE ONLY identity."AspNetUserTokens"
    ADD CONSTRAINT "PK_AspNetUserTokens" PRIMARY KEY ("UserId", "LoginProvider", "Name");

ALTER TABLE ONLY identity.household_invites
    ADD CONSTRAINT "PK_household_invites" PRIMARY KEY (id);

ALTER TABLE ONLY identity.households
    ADD CONSTRAINT "PK_households" PRIMARY KEY (id);

ALTER TABLE ONLY identity.users
    ADD CONSTRAINT "PK_users" PRIMARY KEY ("Id");

ALTER TABLE ONLY intake.import_line
    ADD CONSTRAINT "PK_import_line" PRIMARY KEY (line_id);

ALTER TABLE ONLY intake.import_receipt
    ADD CONSTRAINT "PK_import_receipt" PRIMARY KEY (session_id);

ALTER TABLE ONLY intake.import_session
    ADD CONSTRAINT "PK_import_session" PRIMARY KEY (session_id);

ALTER TABLE ONLY intake.staged_product
    ADD CONSTRAINT "PK_staged_product" PRIMARY KEY (staged_product_id);

ALTER TABLE ONLY intake.import_session
    ADD CONSTRAINT uq_import_session_household_session UNIQUE (household_id, session_id);

ALTER TABLE ONLY intake.staged_product
    ADD CONSTRAINT uq_staged_product_household_session_id UNIQUE (household_id, session_id, staged_product_id);

ALTER TABLE ONLY inventory.household_inventory_settings
    ADD CONSTRAINT "PK_household_inventory_settings" PRIMARY KEY (household_id);

ALTER TABLE ONLY inventory.low_stock_rule
    ADD CONSTRAINT "PK_low_stock_rule" PRIMARY KEY (household_id, product_id);

ALTER TABLE ONLY inventory.product_stock
    ADD CONSTRAINT "PK_product_stock" PRIMARY KEY (household_id, product_id);

ALTER TABLE ONLY inventory.stock_entry
    ADD CONSTRAINT "PK_stock_entry" PRIMARY KEY (entry_id);

ALTER TABLE ONLY inventory.stock_journal_entry
    ADD CONSTRAINT "PK_stock_journal_entry" PRIMARY KEY (journal_id);

ALTER TABLE ONLY inventory.stock_entry
    ADD CONSTRAINT uq_stock_entry_household_entry UNIQUE (household_id, entry_id);

ALTER TABLE ONLY meal_planning.household_planning_settings
    ADD CONSTRAINT "PK_household_planning_settings" PRIMARY KEY (household_id);

ALTER TABLE ONLY meal_planning.meal_plan
    ADD CONSTRAINT "PK_meal_plan" PRIMARY KEY (meal_plan_id);

ALTER TABLE ONLY meal_planning.meal_slot
    ADD CONSTRAINT "PK_meal_slot" PRIMARY KEY (meal_slot_id);

ALTER TABLE ONLY meal_planning.meal_slot_config
    ADD CONSTRAINT "PK_meal_slot_config" PRIMARY KEY (meal_slot_config_id);

ALTER TABLE ONLY meal_planning.planned_dish
    ADD CONSTRAINT "PK_planned_dish" PRIMARY KEY (planned_dish_id);

ALTER TABLE ONLY meal_planning.planned_meal
    ADD CONSTRAINT "PK_planned_meal" PRIMARY KEY (planned_meal_id);

ALTER TABLE ONLY meal_planning.tag_stance
    ADD CONSTRAINT "PK_tag_stance" PRIMARY KEY (tag_stance_id);

ALTER TABLE ONLY meal_planning.user_preference
    ADD CONSTRAINT "PK_user_preference" PRIMARY KEY (user_preference_id);

ALTER TABLE ONLY meal_planning.week_planning_override
    ADD CONSTRAINT "PK_week_planning_override" PRIMARY KEY (household_id, week_start);

ALTER TABLE ONLY pricing.price_observation
    ADD CONSTRAINT "PK_price_observation" PRIMARY KEY (observation_id);

ALTER TABLE ONLY recipes.cook_consume_line
    ADD CONSTRAINT "PK_cook_consume_line" PRIMARY KEY (cook_consume_line_id);

ALTER TABLE ONLY recipes.cook_event
    ADD CONSTRAINT "PK_cook_event" PRIMARY KEY (cook_event_id);

ALTER TABLE ONLY recipes.cook_produce_line
    ADD CONSTRAINT "PK_cook_produce_line" PRIMARY KEY (cook_produce_line_id);

ALTER TABLE ONLY recipes.recipe
    ADD CONSTRAINT "PK_recipe" PRIMARY KEY (recipe_id);

ALTER TABLE ONLY recipes.recipe_inclusion
    ADD CONSTRAINT "PK_recipe_inclusion" PRIMARY KEY (inclusion_id);

ALTER TABLE ONLY recipes.recipe_ingredient
    ADD CONSTRAINT "PK_recipe_ingredient" PRIMARY KEY (ingredient_id);

ALTER TABLE ONLY recipes.recipe_photo
    ADD CONSTRAINT "PK_recipe_photo" PRIMARY KEY (recipe_id);

ALTER TABLE ONLY recipes.recipe_rating
    ADD CONSTRAINT "PK_recipe_rating" PRIMARY KEY (recipe_rating_id);

ALTER TABLE ONLY recipes.recipe_tag
    ADD CONSTRAINT "PK_recipe_tag" PRIMARY KEY (recipe_id, tag_id);

ALTER TABLE ONLY recipes.substitution
    ADD CONSTRAINT "PK_substitution" PRIMARY KEY (substitution_id);

ALTER TABLE ONLY recipes.tag
    ADD CONSTRAINT "PK_tag" PRIMARY KEY (tag_id);

ALTER TABLE ONLY recipes.cook_event
    ADD CONSTRAINT uq_cook_event_household_event UNIQUE (household_id, cook_event_id);

ALTER TABLE ONLY recipes.recipe
    ADD CONSTRAINT uq_recipe_household_recipe UNIQUE (household_id, recipe_id);

ALTER TABLE ONLY recipes.tag
    ADD CONSTRAINT uq_tag_household_tag UNIQUE (household_id, tag_id);

ALTER TABLE ONLY shopping.shopping_list
    ADD CONSTRAINT "PK_shopping_list" PRIMARY KEY (shopping_list_id);

ALTER TABLE ONLY shopping.shopping_list_item
    ADD CONSTRAINT "PK_shopping_list_item" PRIMARY KEY (shopping_list_item_id);

ALTER TABLE ONLY shopping.shopping_list_item_contribution
    ADD CONSTRAINT "PK_shopping_list_item_contribution" PRIMARY KEY (contribution_id);

CREATE UNIQUE INDEX "IX_categories_household_id_name" ON catalog.categories USING btree (household_id, name);

CREATE UNIQUE INDEX "IX_locations_household_id_name" ON catalog.locations USING btree (household_id, name);

CREATE INDEX "IX_product_conversions_household_id" ON catalog.product_conversions USING btree (household_id);

CREATE INDEX "IX_product_conversions_product_id" ON catalog.product_conversions USING btree (product_id);

CREATE INDEX "IX_product_skus_household_id" ON catalog.product_skus USING btree (household_id);

CREATE INDEX "IX_product_skus_product_id" ON catalog.product_skus USING btree (product_id);

CREATE INDEX "IX_products_household_id" ON catalog.products USING btree (household_id);

CREATE UNIQUE INDEX "IX_products_household_id_name" ON catalog.products USING btree (household_id, name);

CREATE UNIQUE INDEX "IX_stores_household_id_external_ref" ON catalog.stores USING btree (household_id, external_ref) WHERE (external_ref IS NOT NULL);

CREATE UNIQUE INDEX "IX_stores_household_id_name" ON catalog.stores USING btree (household_id, name);

CREATE UNIQUE INDEX "IX_units_household_id_symbol" ON catalog.units USING btree (household_id, symbol);

CREATE UNIQUE INDEX ix_product_conversions_product_unordered_pair ON catalog.product_conversions USING btree (product_id, LEAST(from_unit_id, to_unit_id), GREATEST(from_unit_id, to_unit_id));

CREATE INDEX ix_deal_household_flyer_import ON deals.deal USING btree (household_id, flyer_import_id);

CREATE INDEX ix_deal_household_store_status ON deals.deal USING btree (household_id, store_id, status);

CREATE UNIQUE INDEX ux_deal_match_memory_household_store_name ON deals.deal_match_memory USING btree (household_id, store_id, normalized_name);

CREATE UNIQUE INDEX ux_flyer_import_household_id ON deals.flyer_import USING btree (household_id, flyer_import_id);

CREATE UNIQUE INDEX ux_flyer_import_household_store_external ON deals.flyer_import USING btree (household_id, store_id, flyer_external_id) WHERE (status = 'parsed'::text);

CREATE UNIQUE INDEX ux_store_subscription_household_store ON deals.store_subscription USING btree (household_id, store_id);

CREATE UNIQUE INDEX ux_dismissal_household_detector_subject ON housekeeping.dismissal USING btree (household_id, detector_id, subject_id);

CREATE INDEX "EmailIndex" ON identity.users USING btree ("NormalizedEmail");

CREATE INDEX "IX_AspNetRoleClaims_RoleId" ON identity."AspNetRoleClaims" USING btree ("RoleId");

CREATE INDEX "IX_AspNetUserClaims_UserId" ON identity."AspNetUserClaims" USING btree ("UserId");

CREATE INDEX "IX_AspNetUserLogins_UserId" ON identity."AspNetUserLogins" USING btree ("UserId");

CREATE INDEX "IX_AspNetUserRoles_RoleId" ON identity."AspNetUserRoles" USING btree ("RoleId");

CREATE UNIQUE INDEX "RoleNameIndex" ON identity."AspNetRoles" USING btree ("NormalizedName");

CREATE UNIQUE INDEX "UserNameIndex" ON identity.users USING btree ("NormalizedUserName") WHERE ("NormalizedUserName" IS NOT NULL);

CREATE INDEX ix_household_invites_household_id ON identity.household_invites USING btree (household_id);

CREATE UNIQUE INDEX ux_household_invites_token ON identity.household_invites USING btree (token);

CREATE INDEX "IX_import_line_household_id_session_id_staged_product_id" ON intake.import_line USING btree (household_id, session_id, staged_product_id);

CREATE UNIQUE INDEX "IX_import_receipt_household_id_session_id" ON intake.import_receipt USING btree (household_id, session_id);

CREATE INDEX ix_import_line_household_journal ON intake.import_line USING btree (household_id, journal_id);

CREATE INDEX ix_import_line_session ON intake.import_line USING btree (session_id);

CREATE INDEX ix_import_line_staged_product ON intake.import_line USING btree (staged_product_id);

CREATE INDEX ix_import_session_household ON intake.import_session USING btree (household_id);

CREATE INDEX ix_staged_product_session ON intake.staged_product USING btree (household_id, session_id);

CREATE UNIQUE INDEX uq_staged_product_household_id ON intake.staged_product USING btree (household_id, staged_product_id);

CREATE UNIQUE INDEX uq_staged_product_household_session_normalized_name ON intake.staged_product USING btree (household_id, session_id, normalized_name);

CREATE INDEX "IX_stock_journal_entry_entry_id" ON inventory.stock_journal_entry USING btree (entry_id);

CREATE INDEX "IX_stock_journal_entry_household_id" ON inventory.stock_journal_entry USING btree (household_id);

CREATE INDEX "IX_stock_journal_entry_household_id_product_id" ON inventory.stock_journal_entry USING btree (household_id, product_id);

CREATE INDEX ix_stock_entry_by_location ON inventory.stock_entry USING btree (household_id, location_id, product_id) WHERE (depleted_at IS NULL);

CREATE INDEX ix_stock_entry_fefo ON inventory.stock_entry USING btree (household_id, product_id, expiry_date, created_at);

CREATE INDEX ix_stock_journal_idempotency ON inventory.stock_journal_entry USING btree (household_id, source_ref, source_line_ref);

CREATE INDEX "IX_meal_slot_meal_slot_config_id" ON meal_planning.meal_slot USING btree (meal_slot_config_id);

CREATE UNIQUE INDEX ux_meal_plan_household_id ON meal_planning.meal_plan USING btree (household_id, meal_plan_id);

CREATE UNIQUE INDEX ux_meal_plan_household_week ON meal_planning.meal_plan USING btree (household_id, week_start);

CREATE UNIQUE INDEX ux_meal_slot_config_household ON meal_planning.meal_slot_config USING btree (household_id);

CREATE UNIQUE INDEX ux_meal_slot_config_household_id ON meal_planning.meal_slot_config USING btree (household_id, meal_slot_config_id);

CREATE UNIQUE INDEX ux_meal_slot_household_id ON meal_planning.meal_slot USING btree (household_id, meal_slot_id);

CREATE UNIQUE INDEX ux_planned_dish_meal_ordinal ON meal_planning.planned_dish USING btree (planned_meal_id, ordinal);

CREATE UNIQUE INDEX ux_planned_meal_household_id ON meal_planning.planned_meal USING btree (household_id, planned_meal_id);

CREATE UNIQUE INDEX ux_planned_meal_plan_date_slot_ordinal ON meal_planning.planned_meal USING btree (meal_plan_id, date, meal_slot_id, ordinal);

CREATE UNIQUE INDEX ux_tag_stance_pref_tag ON meal_planning.tag_stance USING btree (user_preference_id, tag_id);

CREATE UNIQUE INDEX ux_user_preference_household_id ON meal_planning.user_preference USING btree (household_id, user_preference_id);

CREATE UNIQUE INDEX ux_user_preference_household_user ON meal_planning.user_preference USING btree (household_id, user_id);

CREATE INDEX "IX_price_observation_amends_id" ON pricing.price_observation USING btree (amends_id);

CREATE INDEX "IX_price_observation_superseded_by_id" ON pricing.price_observation USING btree (superseded_by_id);

CREATE INDEX ix_price_observation_deal ON pricing.price_observation USING btree (household_id, product_id) WHERE ((source)::text = 'Deal'::text);

CREATE INDEX ix_price_observation_product ON pricing.price_observation USING btree (household_id, product_id, observed_at);

CREATE INDEX ix_price_observation_sku ON pricing.price_observation USING btree (household_id, sku_id, observed_at) WHERE (sku_id IS NOT NULL);

CREATE INDEX "IX_cook_consume_line_cook_event_id" ON recipes.cook_consume_line USING btree (cook_event_id);

CREATE INDEX "IX_cook_produce_line_cook_event_id" ON recipes.cook_produce_line USING btree (cook_event_id);

CREATE INDEX ix_cook_consume_line_household_event_status ON recipes.cook_consume_line USING btree (household_id, cook_event_id, status);

CREATE INDEX ix_cook_event_household_planned_dish ON recipes.cook_event USING btree (household_id, planned_dish_id);

CREATE INDEX ix_cook_event_household_recipe_cooked ON recipes.cook_event USING btree (household_id, recipe_id, cooked_at);

CREATE INDEX ix_cook_produce_line_household_event_status ON recipes.cook_produce_line USING btree (household_id, cook_event_id, status);

CREATE INDEX ix_recipe_household_cook_time ON recipes.recipe USING btree (household_id, cook_time_minutes);

CREATE INDEX ix_recipe_household_created ON recipes.recipe USING btree (household_id, created_at);

CREATE INDEX ix_recipe_inclusion_household_sub ON recipes.recipe_inclusion USING btree (household_id, sub_recipe_id);

CREATE INDEX ix_recipe_tag_household_tag ON recipes.recipe_tag USING btree (household_id, tag_id);

CREATE UNIQUE INDEX ux_recipe_household_name ON recipes.recipe USING btree (household_id, name);

CREATE UNIQUE INDEX ux_recipe_inclusion_recipe_ordinal ON recipes.recipe_inclusion USING btree (recipe_id, ordinal);

CREATE UNIQUE INDEX ux_recipe_ingredient_recipe_ordinal ON recipes.recipe_ingredient USING btree (recipe_id, ordinal);

CREATE UNIQUE INDEX ux_recipe_rating_household_recipe_user ON recipes.recipe_rating USING btree (household_id, recipe_id, user_id);

CREATE UNIQUE INDEX ux_substitution_household_substitute_target ON recipes.substitution USING btree (household_id, substitute_product_id, target_product_id);

CREATE UNIQUE INDEX ux_tag_household_name ON recipes.tag USING btree (household_id, name);

CREATE INDEX "IX_shopping_list_item_shopping_list_id" ON shopping.shopping_list_item USING btree (shopping_list_id);

CREATE INDEX ix_shopping_list_item_contribution_item ON shopping.shopping_list_item_contribution USING btree (shopping_list_item_id);

CREATE INDEX ix_shopping_list_item_household_list ON shopping.shopping_list_item USING btree (household_id, shopping_list_id);

CREATE UNIQUE INDEX uq_shopping_list_household_list ON shopping.shopping_list USING btree (household_id, shopping_list_id);

ALTER TABLE ONLY catalog.product_conversions
    ADD CONSTRAINT "FK_product_conversions_products_household_id_product_id" FOREIGN KEY (household_id, product_id) REFERENCES catalog.products(household_id, id) ON DELETE CASCADE;

ALTER TABLE ONLY catalog.product_skus
    ADD CONSTRAINT "FK_product_skus_products_household_id_product_id" FOREIGN KEY (household_id, product_id) REFERENCES catalog.products(household_id, id) ON DELETE CASCADE;

ALTER TABLE ONLY catalog.products
    ADD CONSTRAINT "FK_products_products_household_id_parent_product_id" FOREIGN KEY (household_id, parent_product_id) REFERENCES catalog.products(household_id, id);

ALTER TABLE ONLY deals.deal
    ADD CONSTRAINT fk_deal_flyer_import_composite FOREIGN KEY (household_id, flyer_import_id) REFERENCES deals.flyer_import(household_id, flyer_import_id) ON DELETE RESTRICT;

ALTER TABLE ONLY identity."AspNetRoleClaims"
    ADD CONSTRAINT "FK_AspNetRoleClaims_AspNetRoles_RoleId" FOREIGN KEY ("RoleId") REFERENCES identity."AspNetRoles"("Id") ON DELETE CASCADE;

ALTER TABLE ONLY identity."AspNetUserClaims"
    ADD CONSTRAINT "FK_AspNetUserClaims_users_UserId" FOREIGN KEY ("UserId") REFERENCES identity.users("Id") ON DELETE CASCADE;

ALTER TABLE ONLY identity."AspNetUserLogins"
    ADD CONSTRAINT "FK_AspNetUserLogins_users_UserId" FOREIGN KEY ("UserId") REFERENCES identity.users("Id") ON DELETE CASCADE;

ALTER TABLE ONLY identity."AspNetUserRoles"
    ADD CONSTRAINT "FK_AspNetUserRoles_AspNetRoles_RoleId" FOREIGN KEY ("RoleId") REFERENCES identity."AspNetRoles"("Id") ON DELETE CASCADE;

ALTER TABLE ONLY identity."AspNetUserRoles"
    ADD CONSTRAINT "FK_AspNetUserRoles_users_UserId" FOREIGN KEY ("UserId") REFERENCES identity.users("Id") ON DELETE CASCADE;

ALTER TABLE ONLY identity."AspNetUserTokens"
    ADD CONSTRAINT "FK_AspNetUserTokens_users_UserId" FOREIGN KEY ("UserId") REFERENCES identity.users("Id") ON DELETE CASCADE;

ALTER TABLE ONLY intake.import_line
    ADD CONSTRAINT "FK_import_line_staged_product_household_id_session_id_staged_p~" FOREIGN KEY (household_id, session_id, staged_product_id) REFERENCES intake.staged_product(household_id, session_id, staged_product_id) ON DELETE RESTRICT;

ALTER TABLE ONLY intake.staged_product
    ADD CONSTRAINT "FK_staged_product_import_session_household_id_session_id" FOREIGN KEY (household_id, session_id) REFERENCES intake.import_session(household_id, session_id) ON DELETE CASCADE;

ALTER TABLE ONLY intake.import_line
    ADD CONSTRAINT fk_import_line_import_session FOREIGN KEY (household_id, session_id) REFERENCES intake.import_session(household_id, session_id) ON DELETE CASCADE;

ALTER TABLE ONLY intake.import_receipt
    ADD CONSTRAINT fk_import_receipt_import_session FOREIGN KEY (household_id, session_id) REFERENCES intake.import_session(household_id, session_id) ON DELETE CASCADE;

ALTER TABLE ONLY inventory.stock_entry
    ADD CONSTRAINT "FK_stock_entry_product_stock_household_id_product_id" FOREIGN KEY (household_id, product_id) REFERENCES inventory.product_stock(household_id, product_id) ON DELETE CASCADE;

ALTER TABLE ONLY inventory.stock_journal_entry
    ADD CONSTRAINT "FK_stock_journal_entry_product_stock_household_id_product_id" FOREIGN KEY (household_id, product_id) REFERENCES inventory.product_stock(household_id, product_id) ON DELETE CASCADE;

ALTER TABLE ONLY inventory.stock_journal_entry
    ADD CONSTRAINT fk_stock_journal_entry_stock_entry FOREIGN KEY (household_id, entry_id) REFERENCES inventory.stock_entry(household_id, entry_id);

ALTER TABLE ONLY meal_planning.meal_slot
    ADD CONSTRAINT "FK_meal_slot_meal_slot_config_meal_slot_config_id" FOREIGN KEY (meal_slot_config_id) REFERENCES meal_planning.meal_slot_config(meal_slot_config_id) ON DELETE CASCADE;

ALTER TABLE ONLY meal_planning.planned_dish
    ADD CONSTRAINT "FK_planned_dish_planned_meal_planned_meal_id" FOREIGN KEY (planned_meal_id) REFERENCES meal_planning.planned_meal(planned_meal_id) ON DELETE CASCADE;

ALTER TABLE ONLY meal_planning.planned_meal
    ADD CONSTRAINT "FK_planned_meal_meal_plan_meal_plan_id" FOREIGN KEY (meal_plan_id) REFERENCES meal_planning.meal_plan(meal_plan_id) ON DELETE CASCADE;

ALTER TABLE ONLY meal_planning.tag_stance
    ADD CONSTRAINT "FK_tag_stance_user_preference_user_preference_id" FOREIGN KEY (user_preference_id) REFERENCES meal_planning.user_preference(user_preference_id) ON DELETE CASCADE;

ALTER TABLE ONLY meal_planning.meal_slot
    ADD CONSTRAINT fk_meal_slot_config_composite FOREIGN KEY (household_id, meal_slot_config_id) REFERENCES meal_planning.meal_slot_config(household_id, meal_slot_config_id) ON DELETE CASCADE;

ALTER TABLE ONLY meal_planning.planned_dish
    ADD CONSTRAINT fk_planned_dish_meal_composite FOREIGN KEY (household_id, planned_meal_id) REFERENCES meal_planning.planned_meal(household_id, planned_meal_id) ON DELETE CASCADE;

ALTER TABLE ONLY meal_planning.planned_meal
    ADD CONSTRAINT fk_planned_meal_plan_composite FOREIGN KEY (household_id, meal_plan_id) REFERENCES meal_planning.meal_plan(household_id, meal_plan_id) ON DELETE CASCADE;

ALTER TABLE ONLY meal_planning.planned_meal
    ADD CONSTRAINT fk_planned_meal_slot_composite FOREIGN KEY (household_id, meal_slot_id) REFERENCES meal_planning.meal_slot(household_id, meal_slot_id) ON DELETE RESTRICT;

ALTER TABLE ONLY meal_planning.tag_stance
    ADD CONSTRAINT fk_tag_stance_preference_composite FOREIGN KEY (household_id, user_preference_id) REFERENCES meal_planning.user_preference(household_id, user_preference_id) ON DELETE CASCADE;

ALTER TABLE ONLY pricing.price_observation
    ADD CONSTRAINT "FK_price_observation_price_observation_amends_id" FOREIGN KEY (amends_id) REFERENCES pricing.price_observation(observation_id) ON DELETE RESTRICT;

ALTER TABLE ONLY pricing.price_observation
    ADD CONSTRAINT "FK_price_observation_price_observation_superseded_by_id" FOREIGN KEY (superseded_by_id) REFERENCES pricing.price_observation(observation_id) ON DELETE RESTRICT;

ALTER TABLE ONLY recipes.recipe_ingredient
    ADD CONSTRAINT "FK_recipe_ingredient_recipe_recipe_id" FOREIGN KEY (recipe_id) REFERENCES recipes.recipe(recipe_id) ON DELETE CASCADE;

ALTER TABLE ONLY recipes.recipe_photo
    ADD CONSTRAINT "FK_recipe_photo_recipe_recipe_id" FOREIGN KEY (recipe_id) REFERENCES recipes.recipe(recipe_id) ON DELETE CASCADE;

ALTER TABLE ONLY recipes.recipe_tag
    ADD CONSTRAINT "FK_recipe_tag_recipe_recipe_id" FOREIGN KEY (recipe_id) REFERENCES recipes.recipe(recipe_id) ON DELETE CASCADE;

ALTER TABLE ONLY recipes.cook_consume_line
    ADD CONSTRAINT fk_cook_consume_line_cook_event FOREIGN KEY (household_id, cook_event_id) REFERENCES recipes.cook_event(household_id, cook_event_id) ON DELETE CASCADE;

ALTER TABLE ONLY recipes.cook_event
    ADD CONSTRAINT fk_cook_event_recipe FOREIGN KEY (household_id, recipe_id) REFERENCES recipes.recipe(household_id, recipe_id) ON DELETE RESTRICT;

ALTER TABLE ONLY recipes.cook_produce_line
    ADD CONSTRAINT fk_cook_produce_line_cook_event FOREIGN KEY (household_id, cook_event_id) REFERENCES recipes.cook_event(household_id, cook_event_id) ON DELETE CASCADE;

ALTER TABLE ONLY recipes.recipe_inclusion
    ADD CONSTRAINT fk_recipe_inclusion_recipe FOREIGN KEY (household_id, recipe_id) REFERENCES recipes.recipe(household_id, recipe_id) ON DELETE CASCADE;

ALTER TABLE ONLY recipes.recipe_inclusion
    ADD CONSTRAINT fk_recipe_inclusion_sub_recipe FOREIGN KEY (household_id, sub_recipe_id) REFERENCES recipes.recipe(household_id, recipe_id) ON DELETE RESTRICT;

ALTER TABLE ONLY recipes.recipe_ingredient
    ADD CONSTRAINT fk_recipe_ingredient_recipe FOREIGN KEY (household_id, recipe_id) REFERENCES recipes.recipe(household_id, recipe_id) ON DELETE CASCADE;

ALTER TABLE ONLY recipes.recipe_photo
    ADD CONSTRAINT fk_recipe_photo_recipe FOREIGN KEY (household_id, recipe_id) REFERENCES recipes.recipe(household_id, recipe_id) ON DELETE CASCADE;

ALTER TABLE ONLY recipes.recipe_rating
    ADD CONSTRAINT fk_recipe_rating_recipe FOREIGN KEY (household_id, recipe_id) REFERENCES recipes.recipe(household_id, recipe_id) ON DELETE RESTRICT;

ALTER TABLE ONLY recipes.recipe_tag
    ADD CONSTRAINT fk_recipe_tag_recipe FOREIGN KEY (household_id, recipe_id) REFERENCES recipes.recipe(household_id, recipe_id) ON DELETE CASCADE;

ALTER TABLE ONLY recipes.recipe_tag
    ADD CONSTRAINT fk_recipe_tag_tag FOREIGN KEY (household_id, tag_id) REFERENCES recipes.tag(household_id, tag_id) ON DELETE RESTRICT;

ALTER TABLE ONLY shopping.shopping_list_item_contribution
    ADD CONSTRAINT "FK_shopping_list_item_contribution_shopping_list_item_shopping~" FOREIGN KEY (shopping_list_item_id) REFERENCES shopping.shopping_list_item(shopping_list_item_id) ON DELETE CASCADE;

ALTER TABLE ONLY shopping.shopping_list_item
    ADD CONSTRAINT fk_shopping_list_item_shopping_list FOREIGN KEY (household_id, shopping_list_id) REFERENCES shopping.shopping_list(household_id, shopping_list_id) ON DELETE CASCADE;

ALTER TABLE catalog.categories ENABLE ROW LEVEL SECURITY;

CREATE POLICY household_isolation ON catalog.categories USING ((household_id = (NULLIF(current_setting('app.household_id'::text, true), ''::text))::uuid));

CREATE POLICY household_isolation ON catalog.locations USING ((household_id = (NULLIF(current_setting('app.household_id'::text, true), ''::text))::uuid));

CREATE POLICY household_isolation ON catalog.product_conversions USING ((household_id = (NULLIF(current_setting('app.household_id'::text, true), ''::text))::uuid));

CREATE POLICY household_isolation ON catalog.product_skus USING ((household_id = (NULLIF(current_setting('app.household_id'::text, true), ''::text))::uuid));

CREATE POLICY household_isolation ON catalog.products USING ((household_id = (NULLIF(current_setting('app.household_id'::text, true), ''::text))::uuid));

CREATE POLICY household_isolation ON catalog.stores USING ((household_id = (NULLIF(current_setting('app.household_id'::text, true), ''::text))::uuid));

CREATE POLICY household_isolation ON catalog.units USING ((household_id = (NULLIF(current_setting('app.household_id'::text, true), ''::text))::uuid));

ALTER TABLE catalog.locations ENABLE ROW LEVEL SECURITY;

ALTER TABLE catalog.product_conversions ENABLE ROW LEVEL SECURITY;

ALTER TABLE catalog.product_skus ENABLE ROW LEVEL SECURITY;

ALTER TABLE catalog.products ENABLE ROW LEVEL SECURITY;

ALTER TABLE catalog.stores ENABLE ROW LEVEL SECURITY;

ALTER TABLE catalog.units ENABLE ROW LEVEL SECURITY;

ALTER TABLE deals.deal ENABLE ROW LEVEL SECURITY;

ALTER TABLE deals.deal_match_memory ENABLE ROW LEVEL SECURITY;

ALTER TABLE deals.flyer_import ENABLE ROW LEVEL SECURITY;

CREATE POLICY household_isolation ON deals.deal USING ((household_id = (NULLIF(current_setting('app.household_id'::text, true), ''::text))::uuid));

CREATE POLICY household_isolation ON deals.deal_match_memory USING ((household_id = (NULLIF(current_setting('app.household_id'::text, true), ''::text))::uuid));

CREATE POLICY household_isolation ON deals.flyer_import USING ((household_id = (NULLIF(current_setting('app.household_id'::text, true), ''::text))::uuid));

CREATE POLICY household_isolation ON deals.store_subscription USING (((NULLIF(current_setting('app.household_id'::text, true), ''::text) IS NULL) OR (household_id = (NULLIF(current_setting('app.household_id'::text, true), ''::text))::uuid)));

ALTER TABLE deals.store_subscription ENABLE ROW LEVEL SECURITY;

ALTER TABLE housekeeping.dismissal ENABLE ROW LEVEL SECURITY;

CREATE POLICY household_isolation ON housekeeping.dismissal USING ((household_id = (NULLIF(current_setting('app.household_id'::text, true), ''::text))::uuid));

ALTER TABLE identity.household_invites ENABLE ROW LEVEL SECURITY;

CREATE POLICY household_isolation ON identity.household_invites USING (((NULLIF(current_setting('app.household_id'::text, true), ''::text) IS NULL) OR (household_id = (NULLIF(current_setting('app.household_id'::text, true), ''::text))::uuid)));

CREATE POLICY household_isolation ON identity.households USING (((NULLIF(current_setting('app.household_id'::text, true), ''::text) IS NULL) OR (id = (NULLIF(current_setting('app.household_id'::text, true), ''::text))::uuid)));

CREATE POLICY household_isolation ON identity.users USING (((NULLIF(current_setting('app.household_id'::text, true), ''::text) IS NULL) OR (household_id = (NULLIF(current_setting('app.household_id'::text, true), ''::text))::uuid)));

ALTER TABLE identity.households ENABLE ROW LEVEL SECURITY;

ALTER TABLE identity.users ENABLE ROW LEVEL SECURITY;

CREATE POLICY household_isolation ON intake.import_line USING ((household_id = (NULLIF(current_setting('app.household_id'::text, true), ''::text))::uuid));

CREATE POLICY household_isolation ON intake.import_receipt USING ((household_id = (NULLIF(current_setting('app.household_id'::text, true), ''::text))::uuid));

CREATE POLICY household_isolation ON intake.import_session USING ((household_id = (NULLIF(current_setting('app.household_id'::text, true), ''::text))::uuid));

CREATE POLICY household_isolation ON intake.staged_product USING ((household_id = (NULLIF(current_setting('app.household_id'::text, true), ''::text))::uuid));

ALTER TABLE intake.import_line ENABLE ROW LEVEL SECURITY;

ALTER TABLE intake.import_receipt ENABLE ROW LEVEL SECURITY;

ALTER TABLE intake.import_session ENABLE ROW LEVEL SECURITY;

ALTER TABLE intake.staged_product ENABLE ROW LEVEL SECURITY;

ALTER TABLE inventory.household_inventory_settings ENABLE ROW LEVEL SECURITY;

CREATE POLICY household_isolation ON inventory.household_inventory_settings USING ((household_id = (NULLIF(current_setting('app.household_id'::text, true), ''::text))::uuid));

CREATE POLICY household_isolation ON inventory.low_stock_rule USING ((household_id = (NULLIF(current_setting('app.household_id'::text, true), ''::text))::uuid));

CREATE POLICY household_isolation ON inventory.product_stock USING ((household_id = (NULLIF(current_setting('app.household_id'::text, true), ''::text))::uuid));

CREATE POLICY household_isolation ON inventory.stock_entry USING ((household_id = (NULLIF(current_setting('app.household_id'::text, true), ''::text))::uuid));

CREATE POLICY household_isolation ON inventory.stock_journal_entry USING ((household_id = (NULLIF(current_setting('app.household_id'::text, true), ''::text))::uuid));

ALTER TABLE inventory.low_stock_rule ENABLE ROW LEVEL SECURITY;

ALTER TABLE inventory.product_stock ENABLE ROW LEVEL SECURITY;

ALTER TABLE inventory.stock_entry ENABLE ROW LEVEL SECURITY;

ALTER TABLE inventory.stock_journal_entry ENABLE ROW LEVEL SECURITY;

CREATE POLICY household_isolation ON meal_planning.household_planning_settings USING ((household_id = (NULLIF(current_setting('app.household_id'::text, true), ''::text))::uuid));

CREATE POLICY household_isolation ON meal_planning.meal_plan USING ((household_id = (NULLIF(current_setting('app.household_id'::text, true), ''::text))::uuid));

CREATE POLICY household_isolation ON meal_planning.meal_slot USING ((household_id = (NULLIF(current_setting('app.household_id'::text, true), ''::text))::uuid));

CREATE POLICY household_isolation ON meal_planning.meal_slot_config USING ((household_id = (NULLIF(current_setting('app.household_id'::text, true), ''::text))::uuid));

CREATE POLICY household_isolation ON meal_planning.planned_dish USING ((household_id = (NULLIF(current_setting('app.household_id'::text, true), ''::text))::uuid));

CREATE POLICY household_isolation ON meal_planning.planned_meal USING ((household_id = (NULLIF(current_setting('app.household_id'::text, true), ''::text))::uuid));

CREATE POLICY household_isolation ON meal_planning.tag_stance USING ((household_id = (NULLIF(current_setting('app.household_id'::text, true), ''::text))::uuid));

CREATE POLICY household_isolation ON meal_planning.user_preference USING ((household_id = (NULLIF(current_setting('app.household_id'::text, true), ''::text))::uuid));

CREATE POLICY household_isolation ON meal_planning.week_planning_override USING ((household_id = (NULLIF(current_setting('app.household_id'::text, true), ''::text))::uuid));

ALTER TABLE meal_planning.household_planning_settings ENABLE ROW LEVEL SECURITY;

ALTER TABLE meal_planning.meal_plan ENABLE ROW LEVEL SECURITY;

ALTER TABLE meal_planning.meal_slot ENABLE ROW LEVEL SECURITY;

ALTER TABLE meal_planning.meal_slot_config ENABLE ROW LEVEL SECURITY;

ALTER TABLE meal_planning.planned_dish ENABLE ROW LEVEL SECURITY;

ALTER TABLE meal_planning.planned_meal ENABLE ROW LEVEL SECURITY;

ALTER TABLE meal_planning.tag_stance ENABLE ROW LEVEL SECURITY;

ALTER TABLE meal_planning.user_preference ENABLE ROW LEVEL SECURITY;

ALTER TABLE meal_planning.week_planning_override ENABLE ROW LEVEL SECURITY;

CREATE POLICY household_isolation ON pricing.price_observation USING ((household_id = (NULLIF(current_setting('app.household_id'::text, true), ''::text))::uuid));

ALTER TABLE pricing.price_observation ENABLE ROW LEVEL SECURITY;

ALTER TABLE recipes.cook_consume_line ENABLE ROW LEVEL SECURITY;

ALTER TABLE recipes.cook_event ENABLE ROW LEVEL SECURITY;

ALTER TABLE recipes.cook_produce_line ENABLE ROW LEVEL SECURITY;

CREATE POLICY household_isolation ON recipes.cook_consume_line USING ((household_id = (NULLIF(current_setting('app.household_id'::text, true), ''::text))::uuid));

CREATE POLICY household_isolation ON recipes.cook_event USING ((household_id = (NULLIF(current_setting('app.household_id'::text, true), ''::text))::uuid));

CREATE POLICY household_isolation ON recipes.cook_produce_line USING ((household_id = (NULLIF(current_setting('app.household_id'::text, true), ''::text))::uuid));

CREATE POLICY household_isolation ON recipes.recipe USING ((household_id = (NULLIF(current_setting('app.household_id'::text, true), ''::text))::uuid));

CREATE POLICY household_isolation ON recipes.recipe_inclusion USING ((household_id = (NULLIF(current_setting('app.household_id'::text, true), ''::text))::uuid));

CREATE POLICY household_isolation ON recipes.recipe_ingredient USING ((household_id = (NULLIF(current_setting('app.household_id'::text, true), ''::text))::uuid));

CREATE POLICY household_isolation ON recipes.recipe_photo USING ((household_id = (NULLIF(current_setting('app.household_id'::text, true), ''::text))::uuid));

CREATE POLICY household_isolation ON recipes.recipe_rating USING ((household_id = (NULLIF(current_setting('app.household_id'::text, true), ''::text))::uuid));

CREATE POLICY household_isolation ON recipes.recipe_tag USING ((household_id = (NULLIF(current_setting('app.household_id'::text, true), ''::text))::uuid));

CREATE POLICY household_isolation ON recipes.substitution USING ((household_id = (NULLIF(current_setting('app.household_id'::text, true), ''::text))::uuid));

CREATE POLICY household_isolation ON recipes.tag USING ((household_id = (NULLIF(current_setting('app.household_id'::text, true), ''::text))::uuid));

ALTER TABLE recipes.recipe ENABLE ROW LEVEL SECURITY;

ALTER TABLE recipes.recipe_inclusion ENABLE ROW LEVEL SECURITY;

ALTER TABLE recipes.recipe_ingredient ENABLE ROW LEVEL SECURITY;

ALTER TABLE recipes.recipe_photo ENABLE ROW LEVEL SECURITY;

ALTER TABLE recipes.recipe_rating ENABLE ROW LEVEL SECURITY;

ALTER TABLE recipes.recipe_tag ENABLE ROW LEVEL SECURITY;

ALTER TABLE recipes.substitution ENABLE ROW LEVEL SECURITY;

ALTER TABLE recipes.tag ENABLE ROW LEVEL SECURITY;

CREATE POLICY household_isolation ON shopping.shopping_list USING ((household_id = (NULLIF(current_setting('app.household_id'::text, true), ''::text))::uuid));

CREATE POLICY household_isolation ON shopping.shopping_list_item USING ((household_id = (NULLIF(current_setting('app.household_id'::text, true), ''::text))::uuid));

CREATE POLICY household_isolation ON shopping.shopping_list_item_contribution USING ((shopping_list_item_id IN ( SELECT shopping_list_item.shopping_list_item_id
   FROM shopping.shopping_list_item
  WHERE (shopping_list_item.household_id = (NULLIF(current_setting('app.household_id'::text, true), ''::text))::uuid))));

ALTER TABLE shopping.shopping_list ENABLE ROW LEVEL SECURITY;

ALTER TABLE shopping.shopping_list_item ENABLE ROW LEVEL SECURITY;

ALTER TABLE shopping.shopping_list_item_contribution ENABLE ROW LEVEL SECURITY;

GRANT USAGE ON SCHEMA catalog TO app_user;

GRANT USAGE ON SCHEMA deals TO app_user;

GRANT USAGE ON SCHEMA housekeeping TO app_user;

GRANT USAGE ON SCHEMA identity TO app_user;

GRANT USAGE ON SCHEMA intake TO app_user;

GRANT USAGE ON SCHEMA inventory TO app_user;

GRANT USAGE ON SCHEMA meal_planning TO app_user;

GRANT USAGE ON SCHEMA pricing TO app_user;

GRANT USAGE ON SCHEMA recipes TO app_user;

GRANT USAGE ON SCHEMA shopping TO app_user;

GRANT SELECT,INSERT,DELETE,UPDATE ON TABLE catalog.categories TO app_user;

GRANT SELECT,INSERT,DELETE,UPDATE ON TABLE catalog.locations TO app_user;

GRANT SELECT,INSERT,DELETE,UPDATE ON TABLE catalog.product_conversions TO app_user;

GRANT SELECT,INSERT,DELETE,UPDATE ON TABLE catalog.product_skus TO app_user;

GRANT SELECT,INSERT,DELETE,UPDATE ON TABLE catalog.products TO app_user;

GRANT SELECT,INSERT,DELETE,UPDATE ON TABLE catalog.stores TO app_user;

GRANT SELECT,INSERT,DELETE,UPDATE ON TABLE catalog.units TO app_user;

GRANT SELECT,INSERT,DELETE,UPDATE ON TABLE deals.deal TO app_user;

GRANT SELECT,INSERT,DELETE,UPDATE ON TABLE deals.deal_match_memory TO app_user;

GRANT SELECT,INSERT,DELETE,UPDATE ON TABLE deals.flyer_import TO app_user;

GRANT SELECT,INSERT,DELETE,UPDATE ON TABLE deals.store_subscription TO app_user;

GRANT SELECT,INSERT,DELETE,UPDATE ON TABLE housekeeping.dismissal TO app_user;

GRANT SELECT,INSERT,DELETE,UPDATE ON TABLE identity."AspNetRoleClaims" TO app_user;

GRANT SELECT,USAGE ON SEQUENCE identity."AspNetRoleClaims_Id_seq" TO app_user;

GRANT SELECT,INSERT,DELETE,UPDATE ON TABLE identity."AspNetRoles" TO app_user;

GRANT SELECT,INSERT,DELETE,UPDATE ON TABLE identity."AspNetUserClaims" TO app_user;

GRANT SELECT,USAGE ON SEQUENCE identity."AspNetUserClaims_Id_seq" TO app_user;

GRANT SELECT,INSERT,DELETE,UPDATE ON TABLE identity."AspNetUserLogins" TO app_user;

GRANT SELECT,INSERT,DELETE,UPDATE ON TABLE identity."AspNetUserRoles" TO app_user;

GRANT SELECT,INSERT,DELETE,UPDATE ON TABLE identity."AspNetUserTokens" TO app_user;

GRANT SELECT,INSERT,DELETE,UPDATE ON TABLE identity.household_invites TO app_user;

GRANT SELECT,INSERT,DELETE,UPDATE ON TABLE identity.households TO app_user;

GRANT SELECT,INSERT,DELETE,UPDATE ON TABLE identity.users TO app_user;

GRANT SELECT,INSERT,DELETE,UPDATE ON TABLE intake.import_line TO app_user;

GRANT SELECT,INSERT,DELETE,UPDATE ON TABLE intake.import_receipt TO app_user;

GRANT SELECT,INSERT,DELETE,UPDATE ON TABLE intake.import_session TO app_user;

GRANT SELECT,INSERT,DELETE,UPDATE ON TABLE intake.staged_product TO app_user;

GRANT SELECT,INSERT,DELETE,UPDATE ON TABLE inventory.household_inventory_settings TO app_user;

GRANT SELECT,INSERT,DELETE,UPDATE ON TABLE inventory.low_stock_rule TO app_user;

GRANT SELECT,INSERT,DELETE,UPDATE ON TABLE inventory.product_stock TO app_user;

GRANT SELECT,INSERT,DELETE,UPDATE ON TABLE inventory.stock_entry TO app_user;

GRANT SELECT,INSERT,DELETE,UPDATE ON TABLE inventory.stock_journal_entry TO app_user;

GRANT SELECT,INSERT,DELETE,UPDATE ON TABLE meal_planning.household_planning_settings TO app_user;

GRANT SELECT,INSERT,DELETE,UPDATE ON TABLE meal_planning.meal_plan TO app_user;

GRANT SELECT,INSERT,DELETE,UPDATE ON TABLE meal_planning.meal_slot TO app_user;

GRANT SELECT,INSERT,DELETE,UPDATE ON TABLE meal_planning.meal_slot_config TO app_user;

GRANT SELECT,INSERT,DELETE,UPDATE ON TABLE meal_planning.planned_dish TO app_user;

GRANT SELECT,INSERT,DELETE,UPDATE ON TABLE meal_planning.planned_meal TO app_user;

GRANT SELECT,INSERT,DELETE,UPDATE ON TABLE meal_planning.tag_stance TO app_user;

GRANT SELECT,INSERT,DELETE,UPDATE ON TABLE meal_planning.user_preference TO app_user;

GRANT SELECT,INSERT,DELETE,UPDATE ON TABLE meal_planning.week_planning_override TO app_user;

GRANT SELECT,INSERT,DELETE,UPDATE ON TABLE pricing.price_observation TO app_user;

GRANT SELECT,INSERT,DELETE,UPDATE ON TABLE recipes.cook_consume_line TO app_user;

GRANT SELECT,INSERT,DELETE,UPDATE ON TABLE recipes.cook_event TO app_user;

GRANT SELECT,INSERT,DELETE,UPDATE ON TABLE recipes.cook_produce_line TO app_user;

GRANT SELECT,INSERT,DELETE,UPDATE ON TABLE recipes.recipe TO app_user;

GRANT SELECT,INSERT,DELETE,UPDATE ON TABLE recipes.recipe_inclusion TO app_user;

GRANT SELECT,INSERT,DELETE,UPDATE ON TABLE recipes.recipe_ingredient TO app_user;

GRANT SELECT,INSERT,DELETE,UPDATE ON TABLE recipes.recipe_photo TO app_user;

GRANT SELECT,INSERT,DELETE,UPDATE ON TABLE recipes.recipe_rating TO app_user;

GRANT SELECT,INSERT,DELETE,UPDATE ON TABLE recipes.recipe_tag TO app_user;

GRANT SELECT,INSERT,DELETE,UPDATE ON TABLE recipes.substitution TO app_user;

GRANT SELECT,INSERT,DELETE,UPDATE ON TABLE recipes.tag TO app_user;

GRANT SELECT,INSERT,DELETE,UPDATE ON TABLE shopping.shopping_list TO app_user;

GRANT SELECT,INSERT,DELETE,UPDATE ON TABLE shopping.shopping_list_item TO app_user;

GRANT SELECT,INSERT,DELETE,UPDATE ON TABLE shopping.shopping_list_item_contribution TO app_user;
