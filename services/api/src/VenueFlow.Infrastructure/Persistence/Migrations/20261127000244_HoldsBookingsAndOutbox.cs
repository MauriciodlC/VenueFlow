using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace VenueFlow.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class HoldsBookingsAndOutbox : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "holds",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    guest_id = table.Column<Guid>(type: "uuid", nullable: false),
                    slot_id = table.Column<Guid>(type: "uuid", nullable: false),
                    quote_id = table.Column<Guid>(type: "uuid", nullable: false),
                    quantity = table.Column<int>(type: "integer", nullable: false),
                    status = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    idempotency_key = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: false),
                    created_at_utc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    expires_at_utc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    closed_at_utc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_holds", x => x.id);
                    table.CheckConstraint("ck_holds_closed", "(status = 'Active') = (closed_at_utc IS NULL)");
                    table.CheckConstraint("ck_holds_expiry", "expires_at_utc > created_at_utc");
                    table.CheckConstraint("ck_holds_idempotency_key", "char_length(idempotency_key) BETWEEN 8 AND 128");
                    table.CheckConstraint("ck_holds_quantity", "quantity BETWEEN 1 AND 1000");
                    table.CheckConstraint("ck_holds_status", "status IN ('Active', 'Confirmed', 'Expired')");
                    table.ForeignKey(
                        name: "fk_holds_inventory_slots_slot_id",
                        column: x => x.slot_id,
                        principalTable: "inventory_slots",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_holds_quote_snapshots_quote_id",
                        column: x => x.quote_id,
                        principalTable: "quote_snapshots",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_holds_users_guest_id",
                        column: x => x.guest_id,
                        principalTable: "users",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "outbox_events",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    type = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    aggregate_type = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    aggregate_id = table.Column<Guid>(type: "uuid", nullable: false),
                    payload = table.Column<string>(type: "jsonb", nullable: false),
                    occurred_at_utc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    dispatched_at_utc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    attempts = table.Column<int>(type: "integer", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_outbox_events", x => x.id);
                    table.CheckConstraint("ck_outbox_events_attempts", "attempts >= 0");
                    table.CheckConstraint("ck_outbox_events_dispatched", "dispatched_at_utc IS NULL OR dispatched_at_utc >= occurred_at_utc");
                });

            migrationBuilder.CreateTable(
                name: "bookings",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    guest_id = table.Column<Guid>(type: "uuid", nullable: false),
                    hold_id = table.Column<Guid>(type: "uuid", nullable: false),
                    quote_id = table.Column<Guid>(type: "uuid", nullable: false),
                    slot_id = table.Column<Guid>(type: "uuid", nullable: false),
                    quantity = table.Column<int>(type: "integer", nullable: false),
                    status = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    confirmation_code = table.Column<string>(type: "character(12)", fixedLength: true, maxLength: 12, nullable: false),
                    idempotency_key = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: false),
                    currency = table.Column<string>(type: "character(3)", fixedLength: true, maxLength: 3, nullable: false),
                    total_minor = table.Column<long>(type: "bigint", nullable: false),
                    confirmed_at_utc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    updated_at_utc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    version = table.Column<int>(type: "integer", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_bookings", x => x.id);
                    table.CheckConstraint("ck_bookings_confirmation_code", "confirmation_code ~ '^VF-[0-9A-HJKMNP-TV-Z]{4}-[0-9A-HJKMNP-TV-Z]{4}$'");
                    table.CheckConstraint("ck_bookings_currency", "currency ~ '^[A-Z]{3}$'");
                    table.CheckConstraint("ck_bookings_idempotency_key", "char_length(idempotency_key) BETWEEN 8 AND 128");
                    table.CheckConstraint("ck_bookings_quantity", "quantity BETWEEN 1 AND 1000");
                    table.CheckConstraint("ck_bookings_status", "status IN ('Confirmed', 'CheckedIn', 'Completed', 'Cancelled', 'NoShow', 'RefundPending', 'Refunded')");
                    table.CheckConstraint("ck_bookings_total", "total_minor >= 0");
                    table.ForeignKey(
                        name: "fk_bookings_holds_hold_id",
                        column: x => x.hold_id,
                        principalTable: "holds",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_bookings_inventory_slots_slot_id",
                        column: x => x.slot_id,
                        principalTable: "inventory_slots",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_bookings_quote_snapshots_quote_id",
                        column: x => x.quote_id,
                        principalTable: "quote_snapshots",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_bookings_users_guest_id",
                        column: x => x.guest_id,
                        principalTable: "users",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "ix_bookings_guest_id_confirmed_at_utc",
                table: "bookings",
                columns: new[] { "guest_id", "confirmed_at_utc" });

            migrationBuilder.CreateIndex(
                name: "ix_bookings_quote_id",
                table: "bookings",
                column: "quote_id");

            migrationBuilder.CreateIndex(
                name: "ix_bookings_slot_id_status",
                table: "bookings",
                columns: new[] { "slot_id", "status" });

            migrationBuilder.CreateIndex(
                name: "ux_bookings_confirmation_code",
                table: "bookings",
                column: "confirmation_code",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ux_bookings_guest_id_idempotency_key",
                table: "bookings",
                columns: new[] { "guest_id", "idempotency_key" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ux_bookings_hold_id",
                table: "bookings",
                column: "hold_id",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_holds_quote_id",
                table: "holds",
                column: "quote_id");

            migrationBuilder.CreateIndex(
                name: "ix_holds_slot_id_status_expires_at_utc",
                table: "holds",
                columns: new[] { "slot_id", "status", "expires_at_utc" });

            migrationBuilder.CreateIndex(
                name: "ux_holds_guest_id_idempotency_key",
                table: "holds",
                columns: new[] { "guest_id", "idempotency_key" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_outbox_events_pending",
                table: "outbox_events",
                column: "occurred_at_utc",
                filter: "dispatched_at_utc IS NULL");

            migrationBuilder.CreateIndex(
                name: "ux_outbox_events_type_aggregate_id",
                table: "outbox_events",
                columns: new[] { "type", "aggregate_id" },
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "bookings");

            migrationBuilder.DropTable(
                name: "outbox_events");

            migrationBuilder.DropTable(
                name: "holds");
        }
    }
}
