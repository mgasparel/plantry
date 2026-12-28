using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Plantry.Infrastructure.Migrations;

public partial class PrepareLotStorage : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        // EF runs all three steps with the history insert in one transaction.
        migrationBuilder.Sql(Capture);
        migrationBuilder.Sql(ConvertStorage);
        migrationBuilder.Sql(Verify);
    }

    protected override void Down(MigrationBuilder migrationBuilder) =>
        throw new NotSupportedException("Restore the pre-conversion backup with the previous release.");

    internal const string Capture = """
        -- Fail closed if the migrator cannot see every household under FORCE RLS.
        SET LOCAL row_security = off;
        LOCK TABLE inventory.product_stock, inventory.stock_entry, inventory.stock_journal_entry,
            intake.import_session, intake.import_line, pricing.price_observation IN ACCESS EXCLUSIVE MODE;

        CREATE TEMP TABLE before_facts ON COMMIT DROP AS
            SELECT 'lot' AS kind, household_id, entry_id AS id, to_jsonb(l) AS fact FROM inventory.stock_entry l
            UNION ALL SELECT 'movement', household_id, journal_id, to_jsonb(j) FROM inventory.stock_journal_entry j
            UNION ALL SELECT 'line', household_id, line_id, to_jsonb(i) FROM intake.import_line i
            UNION ALL SELECT 'session', household_id, session_id, to_jsonb(s) FROM intake.import_session s
            UNION ALL SELECT 'price', household_id, observation_id, to_jsonb(p) FROM pricing.price_observation p;

        -- JournalId on an import line is the original entry_id. The line holds the intended
        -- destination even after the actual lot has moved. Never use current location as evidence.
        CREATE TEMP TABLE expected_purchases ON COMMIT DROP AS
        WITH RECURSIVE price_chain AS (
            SELECT i.household_id, i.line_id, i.session_id, i.price_observation_id AS observation_id,
                   coalesce(i.product_id, i.created_product_id) AS product_id,
                   CASE WHEN i.receipt_weight IS NULL THEN i.unit_id ELSE i.receipt_weight_unit_id END AS sale_unit
            FROM intake.import_line i
            WHERE i.price_observation_id IS NOT NULL
            UNION
            SELECT c.household_id, c.line_id, c.session_id, p.superseded_by_id, c.product_id, c.sale_unit
            FROM price_chain c
            JOIN pricing.price_observation p
              ON p.household_id = c.household_id AND p.observation_id = c.observation_id
            WHERE p.superseded_by_id IS NOT NULL
        ), price_claims AS (
            SELECT c.*, count(*) OVER (PARTITION BY c.household_id, c.observation_id) AS claims
            FROM price_chain c
        ), price_conflicts AS (
            SELECT c.household_id, c.line_id, bool_or(c.claims > 1) AS shared
            FROM price_claims c
            LEFT JOIN pricing.price_observation p
              ON p.household_id = c.household_id AND p.observation_id = c.observation_id
            WHERE p.observation_id IS NULL OR p.product_id IS DISTINCT FROM c.product_id
               OR p.unit_id IS DISTINCT FROM c.sale_unit OR p.source <> 'Purchase'
               OR p.source_ref IS DISTINCT FROM c.session_id OR c.claims > 1
            GROUP BY c.household_id, c.line_id
        ), candidates AS (
            SELECT i.household_id, i.line_id, i.session_id, i.status, i.journal_id AS checkpoint,
                   coalesce(i.product_id, i.created_product_id) AS product_id,
                   (i.product_id IS NULL OR i.created_product_id IS NULL OR i.product_id = i.created_product_id)
                       AS consistent_product,
                   i.quantity, i.unit_id, i.location_id, i.expiry_date,
                   j.journal_id, j.entry_id, j.delta, j.unit_id AS movement_unit, j.occurred_at,
                   lot.unit_id AS lot_unit,
                   count(*) OVER (PARTITION BY i.household_id, i.line_id) AS line_matches,
                   count(*) OVER (PARTITION BY j.household_id, j.journal_id) AS movement_matches,
                   lot.entry_id IS NOT NULL AND j.product_id = coalesce(i.product_id, i.created_product_id)
                       AND j.delta > 0 AND j.reason = 'Purchase'
                       AND (j.source_type = 'Intake' OR j.source_type IS NULL)
                       AND (j.source_ref = i.line_id OR j.source_ref IS NULL)
                       AND (j.entry_id = i.journal_id OR (i.journal_id IS NULL AND j.source_ref = i.line_id))
                       -- An explicit Intake origin corroborates a single reference even if
                       -- the quantities or units disagree. Unknown origins require more evidence.
                       AND (j.source_type = 'Intake'
                            OR (j.source_ref IS NOT NULL AND i.journal_id IS NOT NULL)
                            OR (j.unit_id = i.unit_id AND j.delta = i.quantity))
                       AND NOT EXISTS (
                           SELECT FROM inventory.stock_journal_entry other
                           WHERE other.household_id = j.household_id AND other.entry_id = j.entry_id
                             AND other.reason = 'Purchase' AND other.journal_id <> j.journal_id
                       ) AS corroborated
            FROM intake.import_line i
            LEFT JOIN inventory.stock_journal_entry j
              ON j.household_id = i.household_id AND j.reason = 'Purchase'
             AND (j.entry_id = i.journal_id OR j.source_ref = i.line_id)
            LEFT JOIN inventory.stock_entry lot
              ON lot.household_id = j.household_id AND lot.product_id = j.product_id
             AND lot.entry_id = j.entry_id
        ), evidence AS (
            SELECT c.*,
                coalesce(c.corroborated AND c.consistent_product AND c.line_matches = 1 AND c.movement_matches = 1
                    AND c.quantity > 0 AND c.unit_id IS NOT NULL AND c.location_id IS NOT NULL, false) AS proven,
                p.line_id IS NOT NULL AS incompatible_price,
                coalesce(p.shared, false) AS shared_price,
                c.unit_id <> c.movement_unit OR c.unit_id <> c.lot_unit OR c.quantity <> c.delta
                OR EXISTS (
                    SELECT FROM inventory.stock_journal_entry movement
                    WHERE movement.household_id = c.household_id AND movement.product_id = c.product_id
                      AND movement.entry_id = c.entry_id AND movement.unit_id <> c.lot_unit
                ) OR EXISTS (
                    SELECT FROM inventory.stock_journal_entry amendment
                    WHERE amendment.household_id = c.household_id AND amendment.reason = 'Amendment'
                      AND (amendment.entry_id = c.entry_id OR amendment.source_ref = c.line_id)
                      AND (amendment.product_id <> c.product_id OR amendment.entry_id <> c.entry_id
                           OR amendment.unit_id <> c.unit_id)
                ) AS incompatible,
                EXISTS (
                    SELECT FROM inventory.stock_journal_entry correction
                    WHERE correction.household_id = c.household_id AND correction.product_id = c.product_id
                      AND correction.reason = 'Correction' AND correction.occurred_at > c.occurred_at
                ) AS later_correction
            FROM candidates c
            LEFT JOIN price_conflicts p USING (household_id, line_id)
            WHERE c.status = 'Committed'
        )
        SELECT DISTINCT household_id, line_id, product_id, quantity, unit_id, location_id, expiry_date,
            CASE WHEN proven THEN journal_id END AS movement_id,
            consistent_product AND product_id IS NOT NULL AND quantity > 0 AND unit_id IS NOT NULL
                AND location_id IS NOT NULL AS has_intent,
            incompatible_price, shared_price,
            CASE WHEN NOT proven OR shared_price THEN 'UnprovenPurchase'
                 WHEN incompatible OR incompatible_price THEN 'UnprovenConversion'
                 WHEN later_correction THEN 'LegacyCorrection' END AS restriction
        FROM evidence;

        -- A session-level price can establish a prior effect without identifying a line.
        CREATE TEMP TABLE expected_reviews ON COMMIT DROP AS
        SELECT s.household_id, s.session_id
        FROM intake.import_session s
        WHERE s.status <> 'Committed' AND (
            EXISTS (SELECT FROM pricing.price_observation p
                    WHERE p.household_id = s.household_id AND p.source_ref = s.session_id)
            OR EXISTS (
                SELECT FROM intake.import_line i
                WHERE i.household_id = s.household_id AND i.session_id = s.session_id
                  AND (i.status = 'Committed' OR i.journal_id IS NOT NULL OR i.price_observation_id IS NOT NULL
                       OR EXISTS (SELECT FROM inventory.stock_journal_entry j
                                  WHERE j.household_id = i.household_id AND j.source_ref = i.line_id))
            )
        );

        DO $$
        DECLARE issue record;
        BEGIN
            FOR issue IN
                SELECT l.household_id, l.entry_id, j.journal_id, j.unit_id AS movement_unit, l.unit_id AS lot_unit
                FROM inventory.stock_entry l
                JOIN inventory.stock_journal_entry j USING (household_id, product_id, entry_id)
                WHERE j.unit_id <> l.unit_id
            LOOP
                RAISE NOTICE 'Historical movement unit discrepancy household % lot % movement %: movement unit %, lot unit %',
                    issue.household_id, issue.entry_id, issue.journal_id, issue.movement_unit, issue.lot_unit;
            END LOOP;
            FOR issue IN
                SELECT l.household_id, l.entry_id, l.quantity, coalesce(sum(j.delta), 0) AS total
                FROM inventory.stock_entry l
                LEFT JOIN inventory.stock_journal_entry j USING (household_id, product_id, entry_id, unit_id)
                GROUP BY l.household_id, l.entry_id, l.quantity
                HAVING l.quantity <> coalesce(sum(j.delta), 0)
            LOOP
                RAISE NOTICE 'Historical balance difference household % lot %: balance %, movements %',
                    issue.household_id, issue.entry_id, issue.quantity, issue.total;
            END LOOP;
            FOR issue IN
                SELECT p.household_id, p.line_id, p.unit_id, j.unit_id AS movement_unit, lot.unit_id AS lot_unit,
                       p.quantity, j.delta, j.entry_id
                FROM expected_purchases p
                JOIN inventory.stock_journal_entry j
                  ON j.household_id = p.household_id AND j.journal_id = p.movement_id
                JOIN inventory.stock_entry lot
                  ON lot.household_id = j.household_id AND lot.entry_id = j.entry_id
                WHERE p.restriction = 'UnprovenConversion'
            LOOP
                RAISE NOTICE 'Purchase discrepancy household % line % lot %: intended % unit %, movement % unit %, lot unit %',
                    issue.household_id, issue.line_id, issue.entry_id, issue.quantity, issue.unit_id,
                    issue.delta, issue.movement_unit, issue.lot_unit;
            END LOOP;
            FOR issue IN
                SELECT household_id, journal_id, count(*) AS claims
                FROM intake.import_line WHERE journal_id IS NOT NULL
                GROUP BY household_id, journal_id HAVING count(*) > 1
            LOOP
                RAISE NOTICE 'Historical lot checkpoint conflict household % lot %: % claimants',
                    issue.household_id, issue.journal_id, issue.claims;
            END LOOP;
            FOR issue IN SELECT * FROM expected_purchases WHERE shared_price LOOP
                RAISE NOTICE 'Historical price claim conflict household % line %', issue.household_id, issue.line_id;
            END LOOP;
            FOR issue IN SELECT * FROM expected_purchases WHERE incompatible_price LOOP
                RAISE NOTICE 'Historical price basis discrepancy household % line %', issue.household_id, issue.line_id;
            END LOOP;
            FOR issue IN SELECT * FROM expected_purchases WHERE restriction IS NOT NULL LOOP
                RAISE NOTICE 'Historical purchase household % line %: %',
                    issue.household_id, issue.line_id, issue.restriction;
            END LOOP;
            FOR issue IN
                SELECT j.household_id, j.journal_id
                FROM inventory.stock_journal_entry j
                WHERE j.reason = 'Purchase' AND j.source_type = 'Intake'
                  AND NOT EXISTS (SELECT FROM expected_purchases p
                                  WHERE p.household_id = j.household_id AND p.movement_id = j.journal_id)
            LOOP
                RAISE NOTICE 'Unlinked historical purchase household % movement %', issue.household_id, issue.journal_id;
            END LOOP;
            FOR issue IN SELECT * FROM expected_reviews LOOP
                RAISE NOTICE 'Partial or ambiguous purchase household % session % requires review',
                    issue.household_id, issue.session_id;
            END LOOP;
        END $$;
        """;

    internal const string ConvertStorage = """
        ALTER TABLE inventory.stock_entry RENAME TO lot;
        ALTER TABLE inventory.lot RENAME CONSTRAINT "PK_stock_entry" TO "PK_lot";
        ALTER TABLE inventory.lot
            ALTER COLUMN quantity TYPE numeric(15,6),
            ADD COLUMN base_expiry_date date,
            ADD COLUMN opening_limit date,
            ADD COLUMN expiry_basis text NOT NULL DEFAULT 'Unknown',
            ADD COLUMN expiry_days integer,
            ADD COLUMN acquisition_condition text NOT NULL DEFAULT 'Unknown',
            ADD CONSTRAINT ck_lot_basis CHECK (expiry_basis IN ('Unknown','Explicit','Purchase','Frozen','Thawed','Never')),
            ADD CONSTRAINT ck_lot_acquisition CHECK (acquisition_condition IN ('Unknown','Frozen','Unfrozen')),
            ADD CONSTRAINT uq_lot_household_product_entry UNIQUE (household_id, product_id, entry_id);
        UPDATE inventory.lot SET base_expiry_date = expiry_date;

        ALTER TABLE inventory.stock_journal_entry
            DROP CONSTRAINT fk_stock_journal_entry_stock_entry,
            DROP CONSTRAINT ck_stock_journal_entry_reason,
            ALTER COLUMN delta TYPE numeric(15,6),
            ALTER COLUMN delta DROP NOT NULL,
            ALTER COLUMN unit_id DROP NOT NULL,
            ALTER COLUMN reason DROP NOT NULL,
            ADD COLUMN kind text NOT NULL DEFAULT 'Movement',
            ADD COLUMN lifecycle_action text,
            ADD COLUMN previous_expiry_date date,
            ADD COLUMN resulting_expiry_date date,
            ADD COLUMN allocation_id uuid,
            ADD COLUMN request_covered boolean,
            ADD CONSTRAINT ck_journal_coverage CHECK (request_covered IS NULL OR
                (kind = 'Movement' AND source_line_ref IS NOT NULL AND delta < 0)),
            ADD COLUMN reverses_journal_id uuid,
            ADD CONSTRAINT fk_journal_lot FOREIGN KEY (household_id, product_id, entry_id)
                REFERENCES inventory.lot (household_id, product_id, entry_id),
            ADD CONSTRAINT ck_stock_journal_entry_reason CHECK
                (reason IN ('Purchase','Consumed','Discarded','Correction','Amendment','Cook','Reversal')),
            ADD CONSTRAINT ck_journal_shape CHECK (
                (kind = 'Movement' AND delta IS NOT NULL AND unit_id IS NOT NULL AND reason IS NOT NULL
                    AND lifecycle_action IS NULL AND previous_expiry_date IS NULL AND resulting_expiry_date IS NULL)
                OR (kind = 'Lifecycle' AND delta IS NULL AND unit_id IS NULL AND reason IS NULL
                    AND lifecycle_action IS NOT NULL
                    AND lifecycle_action IN ('Opened','OpeningReversed','Frozen','Thawed','ExpiryCorrected')
                    AND allocation_id IS NULL AND reverses_journal_id IS NULL)),
            ADD CONSTRAINT ck_journal_reversal CHECK (
                (reason IS NOT DISTINCT FROM 'Reversal') = (reverses_journal_id IS NOT NULL)
                AND (reverses_journal_id IS NULL OR
                    (reverses_journal_id <> journal_id AND delta > 0 AND source_type IS NOT DISTINCT FROM 'Eat'
                     AND source_ref IS NOT NULL))),
            -- The FK can only match the negative Consumed posting for this exact Eat.
            -- Derived keys keep the amount and reason tied to the reversing movement.
            ADD COLUMN reversed_reason varchar(20) GENERATED ALWAYS AS
                (CASE WHEN reverses_journal_id IS NOT NULL THEN 'Consumed' END) STORED,
            ADD COLUMN reversed_delta numeric(15,6) GENERATED ALWAYS AS
                (CASE WHEN reverses_journal_id IS NOT NULL THEN -delta END) STORED,
            ADD CONSTRAINT uq_journal_movement UNIQUE
                (household_id, product_id, entry_id, unit_id, source_type, source_ref, journal_id, reason, delta),
            ADD CONSTRAINT fk_movement_reversal FOREIGN KEY
                (household_id, product_id, entry_id, unit_id, source_type, source_ref, reverses_journal_id,
                 reversed_reason, reversed_delta)
                REFERENCES inventory.stock_journal_entry
                (household_id, product_id, entry_id, unit_id, source_type, source_ref, journal_id, reason, delta);
        CREATE UNIQUE INDEX ux_movement_reversal ON inventory.stock_journal_entry (reverses_journal_id)
            WHERE reverses_journal_id IS NOT NULL;

        -- Remove both cascading owners only after protecting the surviving lot links.
        ALTER TABLE inventory.stock_journal_entry DROP CONSTRAINT "FK_stock_journal_entry_product_stock_household_id_product_id";
        ALTER TABLE inventory.lot DROP CONSTRAINT "FK_stock_entry_product_stock_household_id_product_id";
        DROP TABLE inventory.product_stock;

        ALTER TABLE intake.import_session ADD COLUMN requires_purchase_review boolean NOT NULL DEFAULT false;
        ALTER TABLE intake.import_line
            ALTER COLUMN quantity TYPE numeric(15,6),
            ALTER COLUMN amended_quantity TYPE numeric(15,6),
            ADD COLUMN stock_restriction text CHECK (stock_restriction IN ('UnprovenPurchase','UnprovenConversion','LegacyCorrection')),
            ADD CONSTRAINT uq_import_line_household_line UNIQUE (household_id, line_id);
        ALTER TABLE pricing.price_observation ALTER COLUMN quantity TYPE numeric(15,6);
        ALTER TABLE recipes.cook_consume_line
            ALTER COLUMN quantity TYPE numeric(15,6),
            ALTER COLUMN shortfall TYPE numeric(15,6);
        ALTER TABLE recipes.cook_produce_line ALTER COLUMN quantity TYPE numeric(15,6);

        CREATE TABLE intake.purchase_allocation (
            allocation_id uuid PRIMARY KEY,
            household_id uuid NOT NULL,
            line_id uuid NOT NULL,
            product_id uuid NOT NULL,
            quantity numeric(15,6) NOT NULL CHECK (quantity > 0),
            unit_id uuid NOT NULL,
            destination_id uuid NOT NULL,
            expiry_date date,
            expiry_basis text NOT NULL CHECK (expiry_basis IN ('Unknown','Explicit','Purchase','Frozen','Thawed','Never')),
            expiry_days integer,
            acquisition_condition text NOT NULL CHECK (acquisition_condition IN ('Unknown','Frozen','Unfrozen')),
            CONSTRAINT uq_allocation_household_product_id UNIQUE (household_id, product_id, allocation_id),
            CONSTRAINT uq_allocation_line_id UNIQUE (household_id, line_id, allocation_id),
            CONSTRAINT fk_allocation_line FOREIGN KEY (household_id, line_id)
                REFERENCES intake.import_line (household_id, line_id)
        );
        CREATE INDEX "IX_purchase_allocation_household_id_line_id" ON intake.purchase_allocation (household_id, line_id);
        ALTER TABLE intake.purchase_allocation ENABLE ROW LEVEL SECURITY;
        ALTER TABLE intake.purchase_allocation FORCE ROW LEVEL SECURITY;
        CREATE POLICY household_isolation ON intake.purchase_allocation
            USING (household_id = nullif(current_setting('app.household_id', true), '')::uuid);
        GRANT SELECT, INSERT, DELETE, UPDATE ON intake.purchase_allocation TO app_user;

        ALTER TABLE inventory.stock_journal_entry
            ADD CONSTRAINT fk_movement_allocation FOREIGN KEY (household_id, product_id, allocation_id)
                REFERENCES intake.purchase_allocation (household_id, product_id, allocation_id),
            ADD CONSTRAINT fk_movement_allocation_line FOREIGN KEY (household_id, source_ref, allocation_id)
                REFERENCES intake.purchase_allocation (household_id, line_id, allocation_id),
            ADD CONSTRAINT ck_movement_allocation CHECK (allocation_id IS NULL OR
                (reason = 'Purchase' AND delta > 0 AND (source_type IS NULL OR source_type = 'Intake')));
        CREATE UNIQUE INDEX ux_movement_allocation ON inventory.stock_journal_entry (allocation_id)
            WHERE allocation_id IS NOT NULL;

        -- A historical line represented at most one intended lot. Reuse its stable UUID
        -- for that allocation. New allocations receive their own identities.
        INSERT INTO intake.purchase_allocation
            (allocation_id, household_id, line_id, product_id, quantity, unit_id, destination_id,
             expiry_date, expiry_basis, acquisition_condition)
        SELECT line_id, household_id, line_id, product_id, quantity, unit_id, location_id,
               expiry_date, 'Unknown', 'Unknown'
        FROM expected_purchases WHERE has_intent;

        UPDATE inventory.stock_journal_entry j SET allocation_id = p.line_id
        FROM expected_purchases p WHERE j.household_id = p.household_id AND j.journal_id = p.movement_id;
        UPDATE intake.import_line i SET stock_restriction = p.restriction
        FROM expected_purchases p WHERE i.household_id = p.household_id AND i.line_id = p.line_id;
        UPDATE intake.import_session s SET requires_purchase_review = true
        FROM expected_reviews r WHERE s.household_id = r.household_id AND s.session_id = r.session_id;
        """;

    internal const string Verify = """
        DO $$
        BEGIN
            IF EXISTS (
                WITH after_facts AS (
                    SELECT 'lot' AS kind, household_id, entry_id AS id,
                        to_jsonb(l) - ARRAY['base_expiry_date','opening_limit','expiry_basis','expiry_days','acquisition_condition'] AS fact
                    FROM inventory.lot l
                    UNION ALL SELECT 'movement', household_id, journal_id,
                        to_jsonb(j) - ARRAY['kind','lifecycle_action','previous_expiry_date','resulting_expiry_date','allocation_id','request_covered','reverses_journal_id','reversed_reason','reversed_delta']
                    FROM inventory.stock_journal_entry j
                    UNION ALL SELECT 'line', household_id, line_id, to_jsonb(i) - 'stock_restriction' FROM intake.import_line i
                    UNION ALL SELECT 'session', household_id, session_id, to_jsonb(s) - 'requires_purchase_review' FROM intake.import_session s
                    UNION ALL SELECT 'price', household_id, observation_id, to_jsonb(p) FROM pricing.price_observation p
                )
                (SELECT * FROM before_facts EXCEPT ALL SELECT * FROM after_facts)
                UNION ALL
                (SELECT * FROM after_facts EXCEPT ALL SELECT * FROM before_facts)
            ) THEN RAISE EXCEPTION 'Lot migration changed historical facts'; END IF;

            IF EXISTS (
                SELECT FROM inventory.lot WHERE base_expiry_date IS DISTINCT FROM expiry_date
                    OR opening_limit IS NOT NULL OR expiry_basis <> 'Unknown'
                    OR expiry_days IS NOT NULL OR acquisition_condition <> 'Unknown'
            ) OR EXISTS (
                SELECT FROM inventory.stock_journal_entry WHERE kind <> 'Movement' OR reverses_journal_id IS NOT NULL OR request_covered IS NOT NULL
            ) THEN RAISE EXCEPTION 'Lot migration inferred historical state'; END IF;

            IF EXISTS (
                WITH expected AS (
                    SELECT household_id, line_id, line_id AS allocation_id, product_id, quantity,
                        unit_id, location_id, expiry_date, movement_id
                    FROM expected_purchases WHERE has_intent
                ), actual AS (
                    SELECT a.household_id, a.line_id, a.allocation_id, a.product_id, a.quantity,
                        a.unit_id, a.destination_id, a.expiry_date, j.journal_id
                    FROM intake.purchase_allocation a
                    LEFT JOIN inventory.stock_journal_entry j
                      ON j.household_id = a.household_id AND j.allocation_id = a.allocation_id
                )
                (SELECT * FROM expected EXCEPT ALL SELECT * FROM actual)
                UNION ALL
                (SELECT * FROM actual EXCEPT ALL SELECT * FROM expected)
            ) OR EXISTS (
                SELECT FROM intake.purchase_allocation WHERE expiry_basis <> 'Unknown'
                    OR expiry_days IS NOT NULL OR acquisition_condition <> 'Unknown'
            ) THEN RAISE EXCEPTION 'Lot migration changed purchase links'; END IF;

            IF EXISTS (
                SELECT FROM intake.import_line i
                LEFT JOIN expected_purchases p USING (household_id, line_id)
                WHERE i.stock_restriction IS DISTINCT FROM p.restriction
            ) OR EXISTS (
                SELECT FROM intake.import_session s
                LEFT JOIN expected_reviews r USING (household_id, session_id)
                WHERE s.requires_purchase_review <> (r.session_id IS NOT NULL)
            ) THEN RAISE EXCEPTION 'Lot migration changed purchase safeguards'; END IF;
            RAISE NOTICE 'Verified historical stock, movements, purchases, prices and safeguards by household and identity';
        END $$;
        """;
}
