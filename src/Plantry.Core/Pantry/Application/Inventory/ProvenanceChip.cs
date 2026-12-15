namespace Plantry.Pantry.Application;

public enum ProvenanceChipKind
{
    Intake,
    Cook,
}

/// <summary>Identifies a receipt line or recipe without coupling the stock history to Web routes.</summary>
public sealed record ProvenanceChip(ProvenanceChipKind Kind, string Label, Guid TargetId, Guid? LineAnchorId = null);
