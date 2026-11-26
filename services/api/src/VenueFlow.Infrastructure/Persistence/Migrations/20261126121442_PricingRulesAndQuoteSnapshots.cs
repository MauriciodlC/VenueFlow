using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace VenueFlow.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class PricingRulesAndQuoteSnapshots : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "quote_snapshots",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    guest_id = table.Column<Guid>(type: "uuid", nullable: false),
                    venue_id = table.Column<Guid>(type: "uuid", nullable: false),
                    room_id = table.Column<Guid>(type: "uuid", nullable: false),
                    slot_start_utc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    slot_end_utc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    local_date = table.Column<DateOnly>(type: "date", nullable: false),
                    local_start = table.Column<TimeOnly>(type: "time without time zone", nullable: false),
                    local_end = table.Column<TimeOnly>(type: "time without time zone", nullable: false),
                    time_zone_id = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    party_size = table.Column<int>(type: "integer", nullable: false),
                    currency = table.Column<string>(type: "character(3)", fixedLength: true, maxLength: 3, nullable: false),
                    price_rule_id = table.Column<Guid>(type: "uuid", nullable: false),
                    price_rule_label = table.Column<string>(type: "character varying(60)", maxLength: 60, nullable: false),
                    hourly_rate_minor = table.Column<long>(type: "bigint", nullable: false),
                    slot_minutes = table.Column<int>(type: "integer", nullable: false),
                    subtotal_minor = table.Column<long>(type: "bigint", nullable: false),
                    service_fee_basis_points = table.Column<int>(type: "integer", nullable: false),
                    service_fee_fixed_minor = table.Column<long>(type: "bigint", nullable: false),
                    service_fee_minor = table.Column<long>(type: "bigint", nullable: false),
                    tax_label = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false),
                    tax_rate_basis_points = table.Column<int>(type: "integer", nullable: false),
                    tax_minor = table.Column<long>(type: "bigint", nullable: false),
                    total_minor = table.Column<long>(type: "bigint", nullable: false),
                    pricing_revision = table.Column<int>(type: "integer", nullable: false),
                    created_at_utc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    expires_at_utc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_quote_snapshots", x => x.id);
                    table.CheckConstraint("ck_quote_snapshots_amounts", "hourly_rate_minor >= 0 AND subtotal_minor >= 0 AND service_fee_minor >= 0 AND tax_minor >= 0");
                    table.CheckConstraint("ck_quote_snapshots_currency", "currency ~ '^[A-Z]{3}$'");
                    table.CheckConstraint("ck_quote_snapshots_expiry", "expires_at_utc > created_at_utc");
                    table.CheckConstraint("ck_quote_snapshots_party_size", "party_size BETWEEN 1 AND 1000");
                    table.CheckConstraint("ck_quote_snapshots_slot", "slot_end_utc > slot_start_utc AND slot_minutes > 0");
                    table.CheckConstraint("ck_quote_snapshots_total", "total_minor = subtotal_minor + service_fee_minor + tax_minor");
                    table.ForeignKey(
                        name: "fk_quote_snapshots_rooms_room_id",
                        column: x => x.room_id,
                        principalTable: "rooms",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_quote_snapshots_users_guest_id",
                        column: x => x.guest_id,
                        principalTable: "users",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_quote_snapshots_venues_venue_id",
                        column: x => x.venue_id,
                        principalTable: "venues",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "venue_pricing",
                columns: table => new
                {
                    venue_id = table.Column<Guid>(type: "uuid", nullable: false),
                    currency = table.Column<string>(type: "character(3)", fixedLength: true, maxLength: 3, nullable: false),
                    service_fee_basis_points = table.Column<int>(type: "integer", nullable: false),
                    service_fee_fixed_minor = table.Column<long>(type: "bigint", nullable: false),
                    tax_label = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false),
                    tax_rate_basis_points = table.Column<int>(type: "integer", nullable: false),
                    revision = table.Column<int>(type: "integer", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_venue_pricing", x => x.venue_id);
                    table.CheckConstraint("ck_venue_pricing_currency", "currency ~ '^[A-Z]{3}$'");
                    table.CheckConstraint("ck_venue_pricing_service_fee", "service_fee_basis_points BETWEEN 0 AND 3000 AND service_fee_fixed_minor BETWEEN 0 AND 1000000");
                    table.CheckConstraint("ck_venue_pricing_tax_rate", "tax_rate_basis_points BETWEEN 0 AND 5000");
                    table.ForeignKey(
                        name: "fk_venue_pricing_venues_venue_id",
                        column: x => x.venue_id,
                        principalTable: "venues",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "price_rules",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    venue_id = table.Column<Guid>(type: "uuid", nullable: false),
                    position = table.Column<int>(type: "integer", nullable: false),
                    label = table.Column<string>(type: "character varying(60)", maxLength: 60, nullable: false),
                    room_id = table.Column<Guid>(type: "uuid", nullable: true),
                    weekday_mask = table.Column<int>(type: "integer", nullable: false),
                    start_local = table.Column<TimeOnly>(type: "time without time zone", nullable: true),
                    end_local = table.Column<TimeOnly>(type: "time without time zone", nullable: true),
                    hourly_rate_minor = table.Column<long>(type: "bigint", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_price_rules", x => x.id);
                    table.CheckConstraint("ck_price_rules_hourly_rate", "hourly_rate_minor BETWEEN 0 AND 10000000");
                    table.CheckConstraint("ck_price_rules_position", "position >= 0");
                    table.CheckConstraint("ck_price_rules_weekday_mask", "weekday_mask BETWEEN 0 AND 127");
                    table.CheckConstraint("ck_price_rules_window", "(start_local IS NULL AND end_local IS NULL) OR (start_local IS NOT NULL AND end_local IS NOT NULL AND end_local > start_local)");
                    table.ForeignKey(
                        name: "fk_price_rules_rooms_room_id",
                        column: x => x.room_id,
                        principalTable: "rooms",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "fk_price_rules_venue_pricing_venue_id",
                        column: x => x.venue_id,
                        principalTable: "venue_pricing",
                        principalColumn: "venue_id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "ix_venues_status_city_name",
                table: "venues",
                columns: new[] { "status", "city", "name" });

            migrationBuilder.CreateIndex(
                name: "ix_price_rules_room_id",
                table: "price_rules",
                column: "room_id");

            migrationBuilder.CreateIndex(
                name: "ux_price_rules_venue_id_position",
                table: "price_rules",
                columns: new[] { "venue_id", "position" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_quote_snapshots_guest_id_created_at_utc",
                table: "quote_snapshots",
                columns: new[] { "guest_id", "created_at_utc" });

            migrationBuilder.CreateIndex(
                name: "ix_quote_snapshots_room_id",
                table: "quote_snapshots",
                column: "room_id");

            migrationBuilder.CreateIndex(
                name: "ix_quote_snapshots_venue_id",
                table: "quote_snapshots",
                column: "venue_id");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "price_rules");

            migrationBuilder.DropTable(
                name: "quote_snapshots");

            migrationBuilder.DropTable(
                name: "venue_pricing");

            migrationBuilder.DropIndex(
                name: "ix_venues_status_city_name",
                table: "venues");
        }
    }
}
