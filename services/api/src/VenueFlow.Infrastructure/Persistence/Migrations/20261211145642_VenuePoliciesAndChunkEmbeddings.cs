using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace VenueFlow.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class VenuePoliciesAndChunkEmbeddings : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "venue_policies",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    venue_id = table.Column<Guid>(type: "uuid", nullable: false),
                    kind = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    current_version = table.Column<int>(type: "integer", nullable: false),
                    current_content_sha256 = table.Column<string>(type: "character(64)", fixedLength: true, maxLength: 64, nullable: true),
                    created_at_utc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    updated_at_utc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_venue_policies", x => x.id);
                    table.UniqueConstraint("ak_venue_policies_id_venue_id", x => new { x.id, x.venue_id });
                    table.CheckConstraint("ck_venue_policies_current_version", "(current_version = 0 AND current_content_sha256 IS NULL) OR (current_version > 0 AND current_content_sha256 ~ '^[0-9a-f]{64}$')");
                    table.CheckConstraint("ck_venue_policies_kind", "kind IN ('house_rules', 'cancellation', 'accessibility', 'arrival_and_parking', 'food_and_drink', 'safety')");
                    table.ForeignKey(
                        name: "fk_venue_policies_venues_venue_id",
                        column: x => x.venue_id,
                        principalTable: "venues",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "venue_policy_versions",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    policy_id = table.Column<Guid>(type: "uuid", nullable: false),
                    venue_id = table.Column<Guid>(type: "uuid", nullable: false),
                    kind = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    version = table.Column<int>(type: "integer", nullable: false),
                    title = table.Column<string>(type: "character varying(120)", maxLength: 120, nullable: false),
                    body = table.Column<string>(type: "text", nullable: false),
                    content_sha256 = table.Column<string>(type: "character(64)", fixedLength: true, maxLength: 64, nullable: false),
                    chunker_version = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false),
                    created_by_user_id = table.Column<Guid>(type: "uuid", nullable: false),
                    created_at_utc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_venue_policy_versions", x => x.id);
                    table.UniqueConstraint("ak_venue_policy_versions_id_venue_id", x => new { x.id, x.venue_id });
                    table.CheckConstraint("ck_venue_policy_versions_content_sha256", "content_sha256 ~ '^[0-9a-f]{64}$'");
                    table.CheckConstraint("ck_venue_policy_versions_kind", "kind IN ('house_rules', 'cancellation', 'accessibility', 'arrival_and_parking', 'food_and_drink', 'safety')");
                    table.CheckConstraint("ck_venue_policy_versions_text", "length(title) BETWEEN 1 AND 120 AND length(body) BETWEEN 1 AND 20000");
                    table.CheckConstraint("ck_venue_policy_versions_version", "version >= 1");
                    table.ForeignKey(
                        name: "fk_venue_policy_versions_users_created_by_user_id",
                        column: x => x.created_by_user_id,
                        principalTable: "users",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_venue_policy_versions_venue_policies_policy_id_venue_id",
                        columns: x => new { x.policy_id, x.venue_id },
                        principalTable: "venue_policies",
                        principalColumns: new[] { "id", "venue_id" },
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_venue_policy_versions_venues_venue_id",
                        column: x => x.venue_id,
                        principalTable: "venues",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "venue_policy_chunks",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    version_id = table.Column<Guid>(type: "uuid", nullable: false),
                    venue_id = table.Column<Guid>(type: "uuid", nullable: false),
                    ordinal = table.Column<int>(type: "integer", nullable: false),
                    heading = table.Column<string>(type: "character varying(120)", maxLength: 120, nullable: true),
                    text = table.Column<string>(type: "text", nullable: false),
                    start = table.Column<int>(type: "integer", nullable: false),
                    length = table.Column<int>(type: "integer", nullable: false),
                    text_sha256 = table.Column<string>(type: "character(64)", fixedLength: true, maxLength: 64, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_venue_policy_chunks", x => x.id);
                    table.UniqueConstraint("ak_venue_policy_chunks_id_venue_id", x => new { x.id, x.venue_id });
                    table.CheckConstraint("ck_venue_policy_chunks_ordinal", "ordinal >= 0");
                    table.CheckConstraint("ck_venue_policy_chunks_span", "start >= 0 AND length >= 1 AND length = length(text)");
                    table.CheckConstraint("ck_venue_policy_chunks_text_sha256", "text_sha256 ~ '^[0-9a-f]{64}$'");
                    table.ForeignKey(
                        name: "fk_venue_policy_chunks_versions_version_id_venue_id",
                        columns: x => new { x.version_id, x.venue_id },
                        principalTable: "venue_policy_versions",
                        principalColumns: new[] { "id", "venue_id" },
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "policy_chunk_embeddings",
                columns: table => new
                {
                    chunk_id = table.Column<Guid>(type: "uuid", nullable: false),
                    model = table.Column<string>(type: "character varying(80)", maxLength: 80, nullable: false),
                    venue_id = table.Column<Guid>(type: "uuid", nullable: false),
                    dimensions = table.Column<int>(type: "integer", nullable: false),
                    vector = table.Column<float[]>(type: "real[]", nullable: false),
                    text_sha256 = table.Column<string>(type: "character(64)", fixedLength: true, maxLength: 64, nullable: false),
                    created_at_utc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_policy_chunk_embeddings", x => new { x.chunk_id, x.model });
                    table.CheckConstraint("ck_policy_chunk_embeddings_dimensions", "dimensions BETWEEN 1 AND 4096 AND cardinality(vector) = dimensions");
                    table.CheckConstraint("ck_policy_chunk_embeddings_text_sha256", "text_sha256 ~ '^[0-9a-f]{64}$'");
                    table.ForeignKey(
                        name: "fk_policy_chunk_embeddings_chunks_chunk_id_venue_id",
                        columns: x => new { x.chunk_id, x.venue_id },
                        principalTable: "venue_policy_chunks",
                        principalColumns: new[] { "id", "venue_id" },
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "IX_policy_chunk_embeddings_chunk_id_venue_id",
                table: "policy_chunk_embeddings",
                columns: new[] { "chunk_id", "venue_id" });

            migrationBuilder.CreateIndex(
                name: "ix_policy_chunk_embeddings_venue_id_model",
                table: "policy_chunk_embeddings",
                columns: new[] { "venue_id", "model" });

            migrationBuilder.CreateIndex(
                name: "ux_venue_policies_venue_id_kind",
                table: "venue_policies",
                columns: new[] { "venue_id", "kind" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_venue_policy_chunks_venue_id",
                table: "venue_policy_chunks",
                column: "venue_id");

            migrationBuilder.CreateIndex(
                name: "IX_venue_policy_chunks_version_id_venue_id",
                table: "venue_policy_chunks",
                columns: new[] { "version_id", "venue_id" });

            migrationBuilder.CreateIndex(
                name: "ux_venue_policy_chunks_version_id_ordinal",
                table: "venue_policy_chunks",
                columns: new[] { "version_id", "ordinal" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_venue_policy_versions_created_by_user_id",
                table: "venue_policy_versions",
                column: "created_by_user_id");

            migrationBuilder.CreateIndex(
                name: "IX_venue_policy_versions_policy_id_venue_id",
                table: "venue_policy_versions",
                columns: new[] { "policy_id", "venue_id" });

            migrationBuilder.CreateIndex(
                name: "ix_venue_policy_versions_venue_id",
                table: "venue_policy_versions",
                column: "venue_id");

            migrationBuilder.CreateIndex(
                name: "ux_venue_policy_versions_policy_id_version",
                table: "venue_policy_versions",
                columns: new[] { "policy_id", "version" },
                unique: true);

            // Published text, its passages and their vectors never change; a new
            // version or model adds rows. The policy row only moves forward by one.
            migrationBuilder.Sql(
                """
                CREATE TRIGGER trg_venue_policy_versions_append_only
                    BEFORE UPDATE OR DELETE ON venue_policy_versions
                    FOR EACH ROW EXECUTE FUNCTION venueflow_refuse_change();

                CREATE TRIGGER trg_venue_policy_chunks_append_only
                    BEFORE UPDATE OR DELETE ON venue_policy_chunks
                    FOR EACH ROW EXECUTE FUNCTION venueflow_refuse_change();

                CREATE TRIGGER trg_policy_chunk_embeddings_append_only
                    BEFORE UPDATE OR DELETE ON policy_chunk_embeddings
                    FOR EACH ROW EXECUTE FUNCTION venueflow_refuse_change();

                CREATE FUNCTION venueflow_policy_forward_only() RETURNS trigger
                LANGUAGE plpgsql AS $$
                BEGIN
                    IF TG_OP = 'DELETE' THEN
                        RAISE EXCEPTION 'venue_policies rows are never deleted'
                            USING ERRCODE = 'restrict_violation';
                    END IF;
                    IF NEW.id <> OLD.id OR NEW.venue_id <> OLD.venue_id OR NEW.kind <> OLD.kind
                        OR NEW.created_at_utc <> OLD.created_at_utc
                        OR NEW.current_version <> OLD.current_version + 1 THEN
                        RAISE EXCEPTION 'venue_policies only move to the next version'
                            USING ERRCODE = 'restrict_violation';
                    END IF;
                    RETURN NEW;
                END;
                $$;

                CREATE TRIGGER trg_venue_policies_forward_only
                    BEFORE UPDATE OR DELETE ON venue_policies
                    FOR EACH ROW EXECUTE FUNCTION venueflow_policy_forward_only();
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql(
                """
                DROP TRIGGER trg_venue_policies_forward_only ON venue_policies;
                DROP FUNCTION venueflow_policy_forward_only();
                DROP TRIGGER trg_policy_chunk_embeddings_append_only ON policy_chunk_embeddings;
                DROP TRIGGER trg_venue_policy_chunks_append_only ON venue_policy_chunks;
                DROP TRIGGER trg_venue_policy_versions_append_only ON venue_policy_versions;
                """);

            migrationBuilder.DropTable(
                name: "policy_chunk_embeddings");

            migrationBuilder.DropTable(
                name: "venue_policy_chunks");

            migrationBuilder.DropTable(
                name: "venue_policy_versions");

            migrationBuilder.DropTable(
                name: "venue_policies");
        }
    }
}
