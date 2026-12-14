using Microsoft.EntityFrameworkCore;
using Plantry.SharedKernel;
using Plantry.Composition.Infrastructure;

namespace Plantry.Infrastructure;

public sealed partial class PlantryDbContext
{
    public DbSet<Dismissal> Dismissals => Set<Dismissal>();

    private void ConfigureHousekeeping(ModelBuilder builder)
    {
        builder.Entity<Dismissal>(b =>
        {
            b.ToTable("dismissal", "housekeeping");
            b.HasKey(d => d.Id);
            b.Property(d => d.Id)
                .HasConversion(id => id.Value, v => DismissalId.From(v))
                .HasColumnName("dismissal_id")
                .ValueGeneratedNever();
            b.Property(d => d.HouseholdId)
                .HasConversion(id => id.Value, v => HouseholdId.From(v))
                .HasColumnName("household_id")
                .IsRequired();
            b.Property(d => d.DetectorId)
                .HasConversion(id => id.Value, v => new DetectorId(v))
                .HasColumnName("detector_id")
                .IsRequired();
            b.Property(d => d.SubjectId).HasColumnName("subject_id").IsRequired();
            b.Property(d => d.FactsFingerprint).HasColumnName("facts_fingerprint").IsRequired();
            b.Property(d => d.DismissedAtUtc).HasColumnName("dismissed_at_utc").IsRequired();

            // One tombstone per finding key at any time (T5) — Dismiss upserts via Supersede rather
            // than inserting a second row for the same (household, detector, subject).
            b.HasIndex(d => new { d.HouseholdId, d.DetectorId, d.SubjectId })
                .IsUnique()
                .HasDatabaseName("ux_dismissal_household_detector_subject");

            b.HasQueryFilter(d => d.HouseholdId == HouseholdId.From(_householdId));
        });
    }
}
