using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.ChangeTracking;
using Microsoft.EntityFrameworkCore.Storage.ValueConversion;
using Plantry.Intake.Domain;
using Plantry.SharedKernel;

namespace Plantry.Infrastructure;

public sealed partial class PlantryDbContext
{
    public DbSet<ImportSession> ImportSessions => Set<ImportSession>();
    public DbSet<ImportLine> ImportLines => Set<ImportLine>();
    public DbSet<PurchaseAllocation> PurchaseAllocations => Set<PurchaseAllocation>();
    public DbSet<StagedProduct> StagedProducts => Set<StagedProduct>();
    public DbSet<ImportReceipt> ImportReceipts => Set<ImportReceipt>();

    private void ConfigureIntake(ModelBuilder builder)
    {
        builder.Entity<ImportSession>(b =>
        {
            b.ToTable("import_session", "intake");
            b.HasKey(s => s.Id);
            b.Property(s => s.RequiresPurchaseReview).HasColumnName("requires_purchase_review");
            // Every child FK carries the household discriminator as well as the session id. The
            // alternate key is already present in the initial migration (it was added there via SQL
            // while the original EF model still used single-column relationships).
            b.HasAlternateKey(s => new { s.HouseholdId, s.Id })
                .HasName("uq_import_session_household_session");
            b.Property(s => s.Id)
                .HasConversion(id => id.Value, v => ImportSessionId.From(v))
                .HasColumnName("session_id")
                .ValueGeneratedNever();
            b.Property(s => s.HouseholdId)
                .HasConversion(id => id.Value, v => HouseholdId.From(v))
                .HasColumnName("household_id")
                .IsRequired();
            b.Property(s => s.SourceType)
                .HasConversion(t => t.ToDbValue(), v => ImportSourceTypeExtensions.Parse(v))
                .HasColumnName("source_type")
                .HasMaxLength(20)
                .IsRequired();
            b.Property(s => s.UserId).HasColumnName("user_id").IsRequired();
            b.Property(s => s.ManualSubmission).HasColumnName("manual_submission").HasColumnType("jsonb");
            b.Property(s => s.ReviewToken).HasColumnName("review_token").IsConcurrencyToken();
            b.Property(s => s.Status).IsConcurrencyToken()
                .HasConversion(s => s.ToDbValue(), v => ImportStatusExtensions.Parse(v))
                .HasColumnName("status")
                .HasMaxLength(20)
                .IsRequired();
            b.Property(s => s.MerchantText).HasColumnName("merchant_text").HasMaxLength(200);
            b.Property(s => s.OriginalMerchantText).HasColumnName("original_merchant_text");
            b.Property(s => s.EffectiveStoreId).HasColumnName("effective_store_id");
            // User-picked catalog store id (plantry-yobz) — a bare cross-context ref (no FK, Gate 7).
            b.Property(s => s.SelectedStoreId).HasColumnName("selected_store_id");
            // Receipt-header metadata (AI-parsed display data; PurchaseDate is read on commit since plantry-yobz).
            b.Property(s => s.StoreBranch).HasColumnName("store_branch").HasMaxLength(200);
            b.Property(s => s.PurchaseDate).HasColumnName("purchase_date");
            b.Property(s => s.PurchaseTime).HasColumnName("purchase_time");
            b.Property(s => s.Subtotal).HasColumnName("subtotal").HasPrecision(12, 2);
            b.Property(s => s.Tax).HasColumnName("tax").HasPrecision(12, 2);
            b.Property(s => s.Total).HasColumnName("total").HasPrecision(12, 2);
            b.Property(s => s.PaymentDescriptor).HasColumnName("payment_descriptor").HasMaxLength(100);
            b.Property(s => s.ReceiptNumber).HasColumnName("receipt_number").HasMaxLength(100);
            b.Property(s => s.ParseError).HasColumnName("parse_error").HasMaxLength(2000);
            b.Property(s => s.ParsedAt).HasColumnName("parsed_at");
            b.Property(s => s.CommittedAt).HasColumnName("committed_at");
            b.Property(s => s.CreatedAt).HasColumnName("created_at");
            b.Property(s => s.UpdatedAt).HasColumnName("updated_at");

            b.HasMany(s => s.Lines)
                .WithOne()
                .HasForeignKey(l => new { l.HouseholdId, l.SessionId })
                .HasPrincipalKey(s => new { s.HouseholdId, s.Id })
                .OnDelete(DeleteBehavior.Cascade);
            b.Navigation(s => s.Lines)
                .UsePropertyAccessMode(PropertyAccessMode.Field)
                .HasField("_lines");

            b.HasMany(s => s.StagedProducts)
                .WithOne()
                .HasForeignKey(p => new { p.HouseholdId, p.SessionId })
                .HasPrincipalKey(s => new { s.HouseholdId, s.Id })
                .OnDelete(DeleteBehavior.Cascade);
            b.Navigation(s => s.StagedProducts)
                .UsePropertyAccessMode(PropertyAccessMode.Field)
                .HasField("_stagedProducts");

            b.HasIndex(s => s.HouseholdId).HasDatabaseName("ix_import_session_household");
            b.HasQueryFilter(s => s.HouseholdId == HouseholdId.From(_householdId));
        });

        builder.Entity<ImportLine>(b =>
        {
            b.ToTable("import_line", "intake");
            b.HasKey(l => l.Id);
            b.HasAlternateKey(l => new { l.HouseholdId, l.Id }).HasName("uq_import_line_household_line");
            b.Property(l => l.StockRestriction).HasColumnName("stock_restriction").HasConversion<string>();
            b.HasMany(l => l.Allocations).WithOne()
                .HasForeignKey(a => new { a.HouseholdId, a.LineId })
                .HasPrincipalKey(l => new { l.HouseholdId, l.Id })
                .HasConstraintName("fk_allocation_line")
                .OnDelete(DeleteBehavior.NoAction);
            b.Navigation(l => l.Allocations).HasField("_allocations").UsePropertyAccessMode(PropertyAccessMode.Field);
            b.Property(l => l.Id)
                .HasConversion(id => id.Value, v => ImportLineId.From(v))
                .HasColumnName("line_id")
                .ValueGeneratedNever();
            b.Property(l => l.SessionId)
                .HasConversion(id => id.Value, v => ImportSessionId.From(v))
                .HasColumnName("session_id")
                .IsRequired();
            b.Property(l => l.HouseholdId)
                .HasConversion(id => id.Value, v => HouseholdId.From(v))
                .HasColumnName("household_id")
                .IsRequired();
            b.Property(l => l.LineNo).HasColumnName("line_no").IsRequired();
            b.Property(l => l.ReceiptText).HasColumnName("receipt_text").HasMaxLength(500).IsRequired();
            b.Property(l => l.ObservedDescription).HasColumnName("observed_description").HasMaxLength(500);
            b.Property(l => l.ItemIdentifier).HasColumnName("item_identifier");
            b.Property(l => l.ObservedCases).HasColumnName("observed_cases");
            b.Property(l => l.PrintedPerCase).HasColumnName("printed_per_case");
            b.Property(l => l.StoreItemApproved).HasColumnName("store_item_approved");
            b.Property(l => l.ApprovedPerCase).HasColumnName("approved_per_case");
            b.Property(l => l.Breakdown).HasColumnName("purchase_breakdown").HasColumnType("jsonb")
                .HasConversion(
                    value => JsonSerializer.Serialize(value, (JsonSerializerOptions?)null),
                    value => JsonSerializer.Deserialize<PurchaseBreakdown>(value, (JsonSerializerOptions?)null));
            b.Property(l => l.Match).HasColumnName("receipt_match").HasColumnType("jsonb")
                .HasConversion(
                    value => JsonSerializer.Serialize(value, (JsonSerializerOptions?)null),
                    value => JsonSerializer.Deserialize<ReceiptMatch>(value, (JsonSerializerOptions?)null));
            b.Property(l => l.SuggestedConfidence)
                .HasConversion(c => c.ToDbValue(), v => SuggestedConfidenceExtensions.Parse(v))
                .HasColumnName("suggested_confidence")
                .HasMaxLength(10)
                .IsRequired();
            // raw_parse is stored as jsonb and never overwritten after creation (ACL invariant).
            b.Property(l => l.RawParse)
                .HasColumnName("raw_parse")
                .HasColumnType("jsonb");
            b.Property(l => l.SuggestedProductId).HasColumnName("suggested_product_id");
            b.Property(l => l.SuggestedProductName).HasColumnName("suggested_product_name").HasMaxLength(200);
            b.Property(l => l.SuggestedQuantity).HasColumnName("suggested_quantity").HasPrecision(12, 3);
            b.Property(l => l.SuggestedUnitLabel).HasColumnName("suggested_unit_label").HasMaxLength(20);
            b.Property(l => l.SuggestedPrice).HasColumnName("suggested_price").HasPrecision(12, 2);
            // Weight→each ground truth (plantry-1mu) — set once at parse, preserved through commit.
            b.Property(l => l.QuantityEntered).HasColumnName("quantity_entered");
            b.Property(l => l.AssociationFlagged).HasColumnName("association_flagged");
            b.Property(l => l.CountCorrected).HasColumnName("count_corrected");
            b.Property(l => l.CountSuggestion)
                .HasColumnName("count_suggestion")
                .HasColumnType("jsonb")
                .HasConversion(
                    value => JsonSerializer.Serialize(value, (JsonSerializerOptions?)null),
                    value => JsonSerializer.Deserialize<MeasuredCount>(value, (JsonSerializerOptions?)null));
            b.Property(l => l.ReceiptWeight).HasColumnName("receipt_weight").HasPrecision(12, 3);
            b.Property(l => l.ReceiptWeightUnitId).HasColumnName("receipt_weight_unit_id");
            b.Property(l => l.ReceiptWeightUnitLabel).HasColumnName("receipt_weight_unit_label").HasMaxLength(20);
            b.Property(l => l.EstimatedEachCount).HasColumnName("estimated_each_count").HasPrecision(12, 3);
            b.Property(l => l.EstimatedEachConfidence)
                .HasColumnName("estimated_each_confidence")
                .HasMaxLength(10)
                .HasConversion(
                    c => c == null ? null : c.Value.ToDbValue(),
                    v => v == null ? null : SuggestedConfidenceExtensions.Parse(v));
            // suggested_alternatives is stored as jsonb — AI-populated at parse time, never overwritten.
            b.Property(l => l.SuggestedAlternatives)
                .HasColumnName("suggested_alternatives")
                .HasColumnType("jsonb")
                .HasConversion(
                    v => v == null ? null : JsonSerializer.Serialize(v, (JsonSerializerOptions?)null),
                    v => v == null ? null : JsonSerializer.Deserialize<List<AlternativeCandidate>>(v, (JsonSerializerOptions?)null),
                    new ValueComparer<IReadOnlyList<AlternativeCandidate>?>(
                        (l, r) => (l == null && r == null) || (l != null && r != null && l.SequenceEqual(r)),
                        l => l == null ? 0 : l.Aggregate(0, (h, c) => HashCode.Combine(h, c.GetHashCode())),
                        l => l == null ? null : l.ToList()));
            b.Property(l => l.ProductId).HasColumnName("product_id");
            b.Property(l => l.SkuId).HasColumnName("sku_id");
            b.Property(l => l.Quantity).HasColumnName("quantity").HasPrecision(15, 6);
            b.Property(l => l.UnitId).HasColumnName("unit_id");
            b.Property(l => l.LocationId).HasColumnName("location_id");
            b.Property(l => l.ExpiryDate).HasColumnName("expiry_date");
            b.Property(l => l.Price).HasColumnName("price").HasPrecision(12, 2);
            b.Property(l => l.NewProductName).HasColumnName("new_product_name").HasMaxLength(200);
            b.Property(l => l.NewProductCategoryId).HasColumnName("new_product_category_id");
            b.Property(l => l.NewProductDefaultUnitId).HasColumnName("new_product_default_unit_id");
            b.Property(l => l.NewProductDefaultLocationId).HasColumnName("new_product_default_location_id");
            b.Property(l => l.StagedProductId).HasColumnName("staged_product_id");
            b.Property(l => l.Status)
                .HasConversion(s => s.ToDbValue(), v => LineStatusExtensions.Parse(v))
                .HasColumnName("status")
                .HasMaxLength(20)
                .IsRequired();
            b.Property(l => l.JournalId).HasColumnName("journal_id");
            b.Property(l => l.PriceObservationId).HasColumnName("price_observation_id");
            b.Property(l => l.CreatedProductId).HasColumnName("created_product_id");
            b.Property(l => l.AmendedQuantity).HasColumnName("amended_quantity").HasPrecision(15, 6);
            b.Property(l => l.AmendedAt).HasColumnName("amended_at");

            b.HasIndex(l => l.SessionId).HasDatabaseName("ix_import_line_session");
            b.HasIndex(l => l.StagedProductId).HasDatabaseName("ix_import_line_staged_product");
            // A nullable alias reference must still carry the line's household/session boundary, so a
            // line cannot point at a staged decision from a different session or tenant.
            b.HasOne<StagedProduct>()
                .WithMany()
                .HasForeignKey(l => new { l.HouseholdId, l.SessionId, l.StagedProductId })
                .HasPrincipalKey(p => new { p.HouseholdId, p.SessionId, p.Id })
                .OnDelete(DeleteBehavior.Restrict);
            // Legacy provenance-chip reverse lookup (receipt-intake-history.md H2): a pre-H1 committed
            // journal row carries no SourceRef, so the reader resolves it by matching the journal row's own
            // id against THIS column instead. Every committed line has written journal_id since the initial
            // schema, so the index gives complete legacy coverage without a backfill migration.
            b.HasIndex(l => new { l.HouseholdId, l.JournalId }).HasDatabaseName("ix_import_line_household_journal");
            b.HasQueryFilter(l => l.HouseholdId == HouseholdId.From(_householdId));
        });

        builder.Entity<PurchaseAllocation>(b =>
        {
            b.ToTable("purchase_allocation", "intake");
            b.HasKey(a => a.Id);
            b.Property(a => a.Id).HasColumnName("allocation_id").ValueGeneratedNever();
            b.Property(a => a.HouseholdId)
                .HasConversion(id => id.Value, v => HouseholdId.From(v)).HasColumnName("household_id");
            b.Property(a => a.LineId)
                .HasConversion(id => id.Value, v => ImportLineId.From(v)).HasColumnName("line_id");
            b.Property(a => a.ProductId).HasColumnName("product_id");
            b.Property(a => a.Quantity).HasColumnName("quantity").HasPrecision(15, 6);
            b.Property(a => a.UnitId).HasColumnName("unit_id");
            b.Property(a => a.DestinationId).HasColumnName("destination_id");
            b.Property(a => a.ExpiryDate).HasColumnName("expiry_date");
            b.Property(a => a.ExpiryBasis).HasColumnName("expiry_basis").HasConversion<string>();
            b.Property(a => a.ExpiryDays).HasColumnName("expiry_days");
            b.Property(a => a.AcquisitionCondition).HasColumnName("acquisition_condition").HasConversion<string>();
            b.HasAlternateKey(a => new { a.HouseholdId, a.ProductId, a.Id }).HasName("uq_allocation_household_product_id");
            b.HasQueryFilter(a => a.HouseholdId == HouseholdId.From(_householdId));
        });

        builder.Entity<StagedProduct>(b =>
        {
            b.ToTable("staged_product", "intake");
            b.HasKey(p => p.Id);
            b.HasAlternateKey(p => new { p.HouseholdId, p.SessionId, p.Id })
                .HasName("uq_staged_product_household_session_id");
            b.Property(p => p.Id)
                .HasColumnName("staged_product_id")
                .ValueGeneratedNever();
            b.Property(p => p.SessionId)
                .HasConversion(id => id.Value, v => ImportSessionId.From(v))
                .HasColumnName("session_id")
                .IsRequired();
            b.Property(p => p.HouseholdId)
                .HasConversion(id => id.Value, v => HouseholdId.From(v))
                .HasColumnName("household_id")
                .IsRequired();
            b.Property(p => p.Name).HasColumnName("name").HasMaxLength(200).IsRequired();
            b.Property(p => p.NormalizedName).HasColumnName("normalized_name").HasMaxLength(200).IsRequired();
            b.Property(p => p.CategoryId).HasColumnName("category_id");
            b.Property(p => p.DefaultUnitId).HasColumnName("default_unit_id").IsRequired();
            b.Property(p => p.DefaultLocationId).HasColumnName("default_location_id");
            b.Property(p => p.CreatedProductId).HasColumnName("created_product_id");

            b.HasIndex(p => new { p.HouseholdId, p.SessionId }).HasDatabaseName("ix_staged_product_session");
            b.HasIndex(p => new { p.HouseholdId, p.SessionId, p.NormalizedName })
                .IsUnique()
                .HasDatabaseName(StagedProduct.NormalizedNameUniqueIndexName);
            b.HasIndex(p => new { p.HouseholdId, p.Id })
                .IsUnique()
                .HasDatabaseName("uq_staged_product_household_id");
            b.HasQueryFilter(p => p.HouseholdId == HouseholdId.From(_householdId));
        });

        builder.Entity<ImportReceipt>(b =>
        {
            b.ToTable("import_receipt", "intake");
            b.HasKey(r => r.Id);
            b.Property(r => r.Id)
                .HasConversion(id => id.Value, v => ImportSessionId.From(v))
                .HasColumnName("session_id")
                .ValueGeneratedNever();
            b.Property(r => r.HouseholdId)
                .HasConversion(id => id.Value, v => HouseholdId.From(v))
                .HasColumnName("household_id")
                .IsRequired();
            b.Property(r => r.Content).HasColumnName("content").IsRequired();
            b.Property(r => r.ContentType).HasColumnName("content_type").HasMaxLength(100).IsRequired();
            b.Property(r => r.ByteSize).HasColumnName("byte_size").IsRequired();
            b.Property(r => r.Sha256).HasColumnName("sha256").HasMaxLength(64).IsRequired();
            b.Property(r => r.RawText).HasColumnName("raw_text");

            // 1:1 FK — receipt shares PK with session; cascade so deleting session removes receipt.
            b.HasOne<ImportSession>()
                .WithOne()
                .HasForeignKey<ImportReceipt>(r => new { r.HouseholdId, r.Id })
                .HasPrincipalKey<ImportSession>(s => new { s.HouseholdId, s.Id })
                .OnDelete(DeleteBehavior.Cascade);

            b.HasQueryFilter(r => r.HouseholdId == HouseholdId.From(_householdId));
        });
    }
}
