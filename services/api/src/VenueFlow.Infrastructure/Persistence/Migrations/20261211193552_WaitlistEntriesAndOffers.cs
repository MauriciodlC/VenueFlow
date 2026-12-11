using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace VenueFlow.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class WaitlistEntriesAndOffers : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropCheckConstraint(
                name: "ck_holds_status",
                table: "holds");

            migrationBuilder.CreateTable(
                name: "waitlist_entries",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    guest_id = table.Column<Guid>(type: "uuid", nullable: false),
                    slot_id = table.Column<Guid>(type: "uuid", nullable: false),
                    quote_id = table.Column<Guid>(type: "uuid", nullable: false),
                    party_size = table.Column<int>(type: "integer", nullable: false),
                    status = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    idempotency_key = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: false),
                    joined_at_utc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    closed_at_utc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_waitlist_entries", x => x.id);
                    table.CheckConstraint("ck_waitlist_entries_closed", "(status IN ('Waiting', 'Offered')) = (closed_at_utc IS NULL)");
                    table.CheckConstraint("ck_waitlist_entries_idempotency_key", "char_length(idempotency_key) BETWEEN 8 AND 128");
                    table.CheckConstraint("ck_waitlist_entries_party_size", "party_size BETWEEN 1 AND 1000");
                    table.CheckConstraint("ck_waitlist_entries_status", "status IN ('Waiting', 'Offered', 'Booked', 'Declined', 'Lapsed')");
                    table.ForeignKey(
                        name: "fk_waitlist_entries_inventory_slots_slot_id",
                        column: x => x.slot_id,
                        principalTable: "inventory_slots",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_waitlist_entries_quote_snapshots_quote_id",
                        column: x => x.quote_id,
                        principalTable: "quote_snapshots",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_waitlist_entries_users_guest_id",
                        column: x => x.guest_id,
                        principalTable: "users",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "waitlist_offers",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    entry_id = table.Column<Guid>(type: "uuid", nullable: false),
                    guest_id = table.Column<Guid>(type: "uuid", nullable: false),
                    slot_id = table.Column<Guid>(type: "uuid", nullable: false),
                    hold_id = table.Column<Guid>(type: "uuid", nullable: false),
                    status = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    created_at_utc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    expires_at_utc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    decided_at_utc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    booking_id = table.Column<Guid>(type: "uuid", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_waitlist_offers", x => x.id);
                    table.CheckConstraint("ck_waitlist_offers_booking", "(status = 'Accepted') = (booking_id IS NOT NULL)");
                    table.CheckConstraint("ck_waitlist_offers_decided", "(status = 'Pending') = (decided_at_utc IS NULL)");
                    table.CheckConstraint("ck_waitlist_offers_expiry", "expires_at_utc > created_at_utc");
                    table.CheckConstraint("ck_waitlist_offers_status", "status IN ('Pending', 'Accepted', 'Declined', 'Expired')");
                    table.ForeignKey(
                        name: "fk_waitlist_offers_bookings_booking_id",
                        column: x => x.booking_id,
                        principalTable: "bookings",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_waitlist_offers_holds_hold_id",
                        column: x => x.hold_id,
                        principalTable: "holds",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_waitlist_offers_inventory_slots_slot_id",
                        column: x => x.slot_id,
                        principalTable: "inventory_slots",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_waitlist_offers_users_guest_id",
                        column: x => x.guest_id,
                        principalTable: "users",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_waitlist_offers_waitlist_entries_entry_id",
                        column: x => x.entry_id,
                        principalTable: "waitlist_entries",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.AddCheckConstraint(
                name: "ck_holds_status",
                table: "holds",
                sql: "status IN ('Active', 'Confirmed', 'Expired', 'Released')");

            migrationBuilder.CreateIndex(
                name: "ix_waitlist_entries_quote_id",
                table: "waitlist_entries",
                column: "quote_id");

            migrationBuilder.CreateIndex(
                name: "ix_waitlist_entries_waiting_queue",
                table: "waitlist_entries",
                columns: new[] { "slot_id", "joined_at_utc", "id" },
                filter: "status = 'Waiting'");

            migrationBuilder.CreateIndex(
                name: "ux_waitlist_entries_guest_id_idempotency_key",
                table: "waitlist_entries",
                columns: new[] { "guest_id", "idempotency_key" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ux_waitlist_entries_live_slot_id_guest_id",
                table: "waitlist_entries",
                columns: new[] { "slot_id", "guest_id" },
                unique: true,
                filter: "status IN ('Waiting', 'Offered')");

            migrationBuilder.CreateIndex(
                name: "ix_waitlist_offers_guest_id",
                table: "waitlist_offers",
                column: "guest_id");

            migrationBuilder.CreateIndex(
                name: "ix_waitlist_offers_pending_expires_at_utc",
                table: "waitlist_offers",
                column: "expires_at_utc",
                filter: "status = 'Pending'");

            migrationBuilder.CreateIndex(
                name: "ix_waitlist_offers_slot_id",
                table: "waitlist_offers",
                column: "slot_id");

            migrationBuilder.CreateIndex(
                name: "ux_waitlist_offers_booking_id",
                table: "waitlist_offers",
                column: "booking_id",
                unique: true,
                filter: "booking_id IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "ux_waitlist_offers_hold_id",
                table: "waitlist_offers",
                column: "hold_id",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ux_waitlist_offers_pending_entry_id",
                table: "waitlist_offers",
                column: "entry_id",
                unique: true,
                filter: "status = 'Pending'");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "waitlist_offers");

            migrationBuilder.DropTable(
                name: "waitlist_entries");

            migrationBuilder.DropCheckConstraint(
                name: "ck_holds_status",
                table: "holds");

            // Without offers there is no released status; those seats are free either way.
            migrationBuilder.Sql("UPDATE holds SET status = 'Expired' WHERE status = 'Released';");

            migrationBuilder.AddCheckConstraint(
                name: "ck_holds_status",
                table: "holds",
                sql: "status IN ('Active', 'Confirmed', 'Expired')");
        }
    }
}
