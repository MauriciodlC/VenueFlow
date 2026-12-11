using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using VenueFlow.Domain.Policies;
using VenueFlow.Domain.Venues;

namespace VenueFlow.Infrastructure.Persistence.Configurations;

internal sealed class VenuePolicyConfiguration : IEntityTypeConfiguration<VenuePolicy>
{
    public static readonly string KindCheck =
        $"kind IN ({string.Join(", ", PolicyKinds.All.Select(kind => $"'{kind}'"))})";

    public void Configure(EntityTypeBuilder<VenuePolicy> builder)
    {
        builder.ToTable("venue_policies", table =>
        {
            table.HasCheckConstraint("ck_venue_policies_kind", KindCheck);
            table.HasCheckConstraint(
                "ck_venue_policies_current_version",
                "(current_version = 0 AND current_content_sha256 IS NULL) OR (current_version > 0 AND current_content_sha256 ~ '^[0-9a-f]{64}$')");
        });

        builder.HasKey(policy => policy.Id).HasName("pk_venue_policies");
        builder.Property(policy => policy.Id).HasColumnName("id").ValueGeneratedNever();
        builder.Property(policy => policy.VenueId).HasColumnName("venue_id");
        builder.Property(policy => policy.Kind).HasColumnName("kind").HasMaxLength(PolicyKinds.MaxLength).IsRequired();

        // Each publication moves it by one; a save based on an older version loses.
        builder.Property(policy => policy.CurrentVersion).HasColumnName("current_version").IsConcurrencyToken();
        builder.Property(policy => policy.CurrentContentSha256).HasColumnName("current_content_sha256").HasMaxLength(64).IsFixedLength();
        builder.Property(policy => policy.CreatedAtUtc).HasColumnName("created_at_utc");
        builder.Property(policy => policy.UpdatedAtUtc).HasColumnName("updated_at_utc");

        builder.HasIndex(policy => new { policy.VenueId, policy.Kind })
            .IsUnique()
            .HasDatabaseName("ux_venue_policies_venue_id_kind");

        builder.HasAlternateKey(policy => new { policy.Id, policy.VenueId }).HasName("ak_venue_policies_id_venue_id");

        // Policies outlive nothing: venues are never deleted while versions exist.
        builder.HasOne<Venue>()
            .WithMany()
            .HasForeignKey(policy => policy.VenueId)
            .HasConstraintName("fk_venue_policies_venues_venue_id")
            .OnDelete(DeleteBehavior.Restrict);
    }
}

internal sealed class VenuePolicyVersionConfiguration : IEntityTypeConfiguration<VenuePolicyVersion>
{
    public void Configure(EntityTypeBuilder<VenuePolicyVersion> builder)
    {
        builder.ToTable("venue_policy_versions", table =>
        {
            table.HasCheckConstraint("ck_venue_policy_versions_version", "version >= 1");
            table.HasCheckConstraint("ck_venue_policy_versions_kind", VenuePolicyConfiguration.KindCheck);
            table.HasCheckConstraint("ck_venue_policy_versions_content_sha256", "content_sha256 ~ '^[0-9a-f]{64}$'");
            table.HasCheckConstraint(
                "ck_venue_policy_versions_text",
                $"length(title) BETWEEN 1 AND {VenuePolicyVersion.TitleMaxLength} AND length(body) BETWEEN 1 AND {VenuePolicyVersion.BodyMaxLength}");
        });

        builder.HasKey(version => version.Id).HasName("pk_venue_policy_versions");
        builder.Property(version => version.Id).HasColumnName("id").ValueGeneratedNever();
        builder.Property(version => version.PolicyId).HasColumnName("policy_id");
        builder.Property(version => version.VenueId).HasColumnName("venue_id");
        builder.Property(version => version.Kind).HasColumnName("kind").HasMaxLength(PolicyKinds.MaxLength).IsRequired();
        builder.Property(version => version.Version).HasColumnName("version");
        builder.Property(version => version.Title).HasColumnName("title").HasMaxLength(VenuePolicyVersion.TitleMaxLength).IsRequired();
        builder.Property(version => version.Body).HasColumnName("body").IsRequired();
        builder.Property(version => version.ContentSha256).HasColumnName("content_sha256").HasMaxLength(64).IsFixedLength().IsRequired();
        builder.Property(version => version.ChunkerVersion).HasColumnName("chunker_version").HasMaxLength(40).IsRequired();
        builder.Property(version => version.CreatedByUserId).HasColumnName("created_by_user_id");
        builder.Property(version => version.CreatedAtUtc).HasColumnName("created_at_utc");

        // One row per version number; two racing publications can't both become version N.
        builder.HasIndex(version => new { version.PolicyId, version.Version })
            .IsUnique()
            .HasDatabaseName("ux_venue_policy_versions_policy_id_version");
        builder.HasIndex(version => version.VenueId).HasDatabaseName("ix_venue_policy_versions_venue_id");

        builder.HasOne<VenuePolicy>()
            .WithMany()
            .HasForeignKey(version => new { version.PolicyId, version.VenueId })
            .HasPrincipalKey(policy => new { policy.Id, policy.VenueId })
            .HasConstraintName("fk_venue_policy_versions_venue_policies_policy_id_venue_id")
            .OnDelete(DeleteBehavior.Restrict);
        builder.HasOne<Venue>()
            .WithMany()
            .HasForeignKey(version => version.VenueId)
            .HasConstraintName("fk_venue_policy_versions_venues_venue_id")
            .OnDelete(DeleteBehavior.Restrict);
        builder.HasOne<VenueFlow.Domain.Accounts.UserAccount>()
            .WithMany()
            .HasForeignKey(version => version.CreatedByUserId)
            .HasConstraintName("fk_venue_policy_versions_users_created_by_user_id")
            .OnDelete(DeleteBehavior.Restrict);

        // Composite key so a chunk can only carry its own version's venue: the
        // venue filter on chunks is as trustworthy as the version row.
        builder.HasAlternateKey(version => new { version.Id, version.VenueId }).HasName("ak_venue_policy_versions_id_venue_id");
        builder.HasMany(version => version.Chunks)
            .WithOne()
            .HasForeignKey(chunk => new { chunk.VersionId, chunk.VenueId })
            .HasPrincipalKey(version => new { version.Id, version.VenueId })
            .HasConstraintName("fk_venue_policy_chunks_versions_version_id_venue_id")
            .OnDelete(DeleteBehavior.Restrict);
        builder.Navigation(version => version.Chunks).HasField("_chunks").UsePropertyAccessMode(PropertyAccessMode.Field);
    }
}

internal sealed class VenuePolicyChunkConfiguration : IEntityTypeConfiguration<VenuePolicyChunk>
{
    public void Configure(EntityTypeBuilder<VenuePolicyChunk> builder)
    {
        builder.ToTable("venue_policy_chunks", table =>
        {
            table.HasCheckConstraint("ck_venue_policy_chunks_ordinal", "ordinal >= 0");
            table.HasCheckConstraint("ck_venue_policy_chunks_span", "start >= 0 AND length >= 1 AND length = length(text)");
            table.HasCheckConstraint("ck_venue_policy_chunks_text_sha256", "text_sha256 ~ '^[0-9a-f]{64}$'");
        });

        builder.HasKey(chunk => chunk.Id).HasName("pk_venue_policy_chunks");
        builder.Property(chunk => chunk.Id).HasColumnName("id").ValueGeneratedNever();
        builder.Property(chunk => chunk.VersionId).HasColumnName("version_id");
        builder.Property(chunk => chunk.VenueId).HasColumnName("venue_id");
        builder.Property(chunk => chunk.Ordinal).HasColumnName("ordinal");
        builder.Property(chunk => chunk.Heading).HasColumnName("heading").HasMaxLength(VenuePolicyChunk.HeadingMaxLength);
        builder.Property(chunk => chunk.Text).HasColumnName("text").IsRequired();
        builder.Property(chunk => chunk.Start).HasColumnName("start");
        builder.Property(chunk => chunk.Length).HasColumnName("length");
        builder.Property(chunk => chunk.TextSha256).HasColumnName("text_sha256").HasMaxLength(64).IsFixedLength().IsRequired();

        builder.HasIndex(chunk => new { chunk.VersionId, chunk.Ordinal })
            .IsUnique()
            .HasDatabaseName("ux_venue_policy_chunks_version_id_ordinal");

        // Retrieval always starts from one venue.
        builder.HasIndex(chunk => chunk.VenueId).HasDatabaseName("ix_venue_policy_chunks_venue_id");
        builder.HasAlternateKey(chunk => new { chunk.Id, chunk.VenueId }).HasName("ak_venue_policy_chunks_id_venue_id");
    }
}

internal sealed class PolicyChunkEmbeddingConfiguration : IEntityTypeConfiguration<PolicyChunkEmbedding>
{
    public void Configure(EntityTypeBuilder<PolicyChunkEmbedding> builder)
    {
        builder.ToTable("policy_chunk_embeddings", table =>
        {
            table.HasCheckConstraint(
                "ck_policy_chunk_embeddings_dimensions",
                $"dimensions BETWEEN 1 AND {PolicyChunkEmbedding.MaxDimensions} AND cardinality(vector) = dimensions");
            table.HasCheckConstraint("ck_policy_chunk_embeddings_text_sha256", "text_sha256 ~ '^[0-9a-f]{64}$'");
        });

        builder.HasKey(embedding => new { embedding.ChunkId, embedding.Model }).HasName("pk_policy_chunk_embeddings");
        builder.Property(embedding => embedding.ChunkId).HasColumnName("chunk_id");
        builder.Property(embedding => embedding.Model).HasColumnName("model").HasMaxLength(PolicyChunkEmbedding.ModelMaxLength);
        builder.Property(embedding => embedding.VenueId).HasColumnName("venue_id");
        builder.Property(embedding => embedding.Dimensions).HasColumnName("dimensions");
        builder.Property(embedding => embedding.Vector).HasColumnName("vector").HasColumnType("real[]").IsRequired();
        builder.Property(embedding => embedding.TextSha256).HasColumnName("text_sha256").HasMaxLength(64).IsFixedLength().IsRequired();
        builder.Property(embedding => embedding.CreatedAtUtc).HasColumnName("created_at_utc");

        builder.HasIndex(embedding => new { embedding.VenueId, embedding.Model })
            .HasDatabaseName("ix_policy_chunk_embeddings_venue_id_model");

        builder.HasOne<VenuePolicyChunk>()
            .WithMany()
            .HasForeignKey(embedding => new { embedding.ChunkId, embedding.VenueId })
            .HasPrincipalKey(chunk => new { chunk.Id, chunk.VenueId })
            .HasConstraintName("fk_policy_chunk_embeddings_chunks_chunk_id_venue_id")
            .OnDelete(DeleteBehavior.Restrict);
    }
}
