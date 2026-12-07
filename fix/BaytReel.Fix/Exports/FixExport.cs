using BaytReel.Core.Tenancy;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace BaytReel.Fix.Exports;

/// <summary>
/// One export of approved fixes (architecture §5, step 5): the proposals it carries are fixed when
/// it is requested (<see cref="Proposals.Proposal.ExportId"/>), and the worker writes the file.
/// </summary>
public class FixExport : ITenantOwned
{
    public Guid AgencyId { get; set; }

    public Guid Id { get; set; }

    public FixExportStatus Status { get; set; }

    /// <summary>Column headings and decision words: "en" or "ar".</summary>
    public required string Language { get; set; }

    /// <summary>"xlsx" (a sheet of changes and one of listings to take down) or "csv" (one file of every row).</summary>
    public string Format { get; set; } = ExportFormats.Csv;

    /// <summary>One file per agent, named by the agency's REF pattern, in a zip.</summary>
    public bool ByAgent { get; set; }

    /// <summary>How many proposals it carries.</summary>
    public int Rows { get; set; }

    /// <summary>The file in object storage, once written.</summary>
    public string? FileKey { get; set; }

    public Guid RequestedByUserId { get; set; }

    public DateTimeOffset RequestedAt { get; set; }

    public DateTimeOffset? CompletedAt { get; set; }
}

public static class ExportFormats
{
    public const string Csv = "csv";
    public const string Xlsx = "xlsx";

    public static bool IsValid(string? format) => format is Csv or Xlsx;
}

public enum FixExportStatus
{
    Pending,
    Ready,
    Failed,
}

public class FixExportConfiguration : IEntityTypeConfiguration<FixExport>
{
    public void Configure(EntityTypeBuilder<FixExport> builder)
    {
        builder.ToTable("exports");
        builder.HasKey(e => e.Id);
        builder.HasAlternateKey(e => new { e.AgencyId, e.Id });
        builder.HasIndex(e => new { e.AgencyId, e.RequestedAt });
        builder.Property(e => e.Status).HasConversion<string>().HasMaxLength(20);
        builder.Property(e => e.Language).HasMaxLength(5);
        builder.Property(e => e.Format).HasMaxLength(10).HasDefaultValue(ExportFormats.Csv);
        builder.Property(e => e.FileKey).HasMaxLength(300);
    }
}
