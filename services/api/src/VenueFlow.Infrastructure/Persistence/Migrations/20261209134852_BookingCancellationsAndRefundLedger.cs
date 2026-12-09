using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace VenueFlow.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class BookingCancellationsAndRefundLedger : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "booking_cancellations",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    booking_id = table.Column<Guid>(type: "uuid", nullable: false),
                    cancelled_by_id = table.Column<Guid>(type: "uuid", nullable: false),
                    policy_version = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    window_code = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    notice_minutes = table.Column<int>(type: "integer", nullable: false),
                    refund_basis_points = table.Column<int>(type: "integer", nullable: false),
                    currency = table.Column<string>(type: "character(3)", fixedLength: true, maxLength: 3, nullable: false),
                    total_minor = table.Column<long>(type: "bigint", nullable: false),
                    refund_minor = table.Column<long>(type: "bigint", nullable: false),
                    fee_minor = table.Column<long>(type: "bigint", nullable: false),
                    cancelled_at_utc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_booking_cancellations", x => x.id);
                    table.CheckConstraint("ck_booking_cancellations_amounts", "refund_minor >= 0 AND fee_minor >= 0 AND refund_minor + fee_minor = total_minor");
                    table.CheckConstraint("ck_booking_cancellations_currency", "currency ~ '^[A-Z]{3}$'");
                    table.CheckConstraint("ck_booking_cancellations_notice", "notice_minutes >= 0");
                    table.CheckConstraint("ck_booking_cancellations_refund_basis_points", "refund_basis_points BETWEEN 0 AND 10000");
                    table.ForeignKey(
                        name: "fk_booking_cancellations_bookings_booking_id",
                        column: x => x.booking_id,
                        principalTable: "bookings",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_booking_cancellations_users_cancelled_by_id",
                        column: x => x.cancelled_by_id,
                        principalTable: "users",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "booking_status_changes",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    booking_id = table.Column<Guid>(type: "uuid", nullable: false),
                    version = table.Column<int>(type: "integer", nullable: false),
                    from_status = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: true),
                    to_status = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    actor_id = table.Column<Guid>(type: "uuid", nullable: true),
                    reason = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    occurred_at_utc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_booking_status_changes", x => x.id);
                    table.CheckConstraint("ck_booking_status_changes_from_status", "from_status IS NULL OR from_status IN ('Confirmed', 'CheckedIn', 'Completed', 'Cancelled', 'NoShow', 'RefundPending', 'Refunded')");
                    table.CheckConstraint("ck_booking_status_changes_reason", "char_length(reason) BETWEEN 1 AND 32");
                    table.CheckConstraint("ck_booking_status_changes_to_status", "to_status IN ('Confirmed', 'CheckedIn', 'Completed', 'Cancelled', 'NoShow', 'RefundPending', 'Refunded')");
                    table.CheckConstraint("ck_booking_status_changes_version", "version >= 1 AND (from_status IS NULL) = (version = 1)");
                    table.ForeignKey(
                        name: "fk_booking_status_changes_bookings_booking_id",
                        column: x => x.booking_id,
                        principalTable: "bookings",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_booking_status_changes_users_actor_id",
                        column: x => x.actor_id,
                        principalTable: "users",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "refund_ledger_entries",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    booking_id = table.Column<Guid>(type: "uuid", nullable: false),
                    cancellation_id = table.Column<Guid>(type: "uuid", nullable: false),
                    kind = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    currency = table.Column<string>(type: "character(3)", fixedLength: true, maxLength: 3, nullable: false),
                    amount_minor = table.Column<long>(type: "bigint", nullable: false),
                    recorded_at_utc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_refund_ledger_entries", x => x.id);
                    table.CheckConstraint("ck_refund_ledger_entries_amount", "amount_minor > 0");
                    table.CheckConstraint("ck_refund_ledger_entries_currency", "currency ~ '^[A-Z]{3}$'");
                    table.CheckConstraint("ck_refund_ledger_entries_kind", "kind IN ('RefundDue', 'RefundSettled')");
                    table.ForeignKey(
                        name: "fk_refund_ledger_entries_booking_cancellations_cancellation_id",
                        column: x => x.cancellation_id,
                        principalTable: "booking_cancellations",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_refund_ledger_entries_bookings_booking_id",
                        column: x => x.booking_id,
                        principalTable: "bookings",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "ix_booking_cancellations_cancelled_by_id",
                table: "booking_cancellations",
                column: "cancelled_by_id");

            migrationBuilder.CreateIndex(
                name: "ux_booking_cancellations_booking_id",
                table: "booking_cancellations",
                column: "booking_id",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_booking_status_changes_actor_id",
                table: "booking_status_changes",
                column: "actor_id");

            migrationBuilder.CreateIndex(
                name: "ux_booking_status_changes_booking_id_version",
                table: "booking_status_changes",
                columns: new[] { "booking_id", "version" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_refund_ledger_entries_cancellation_id",
                table: "refund_ledger_entries",
                column: "cancellation_id");

            migrationBuilder.CreateIndex(
                name: "ux_refund_ledger_entries_booking_id_kind",
                table: "refund_ledger_entries",
                columns: new[] { "booking_id", "kind" },
                unique: true);

            // Bookings confirmed before the audit trail existed get their confirmation row.
            migrationBuilder.Sql(
                """
                INSERT INTO booking_status_changes (id, booking_id, version, from_status, to_status, actor_id, reason, occurred_at_utc)
                SELECT gen_random_uuid(), id, 1, NULL, 'Confirmed', guest_id, 'guest_confirmed', confirmed_at_utc
                FROM bookings
                WHERE version = 1;
                """);

            // The audit trail, the refund ledger and cancellations are append-only.
            migrationBuilder.Sql(
                """
                CREATE FUNCTION venueflow_refuse_change() RETURNS trigger
                LANGUAGE plpgsql AS $$
                BEGIN
                    RAISE EXCEPTION '% rows are append-only', TG_TABLE_NAME
                        USING ERRCODE = 'restrict_violation';
                END;
                $$;

                CREATE TRIGGER trg_booking_cancellations_append_only
                    BEFORE UPDATE OR DELETE ON booking_cancellations
                    FOR EACH ROW EXECUTE FUNCTION venueflow_refuse_change();

                CREATE TRIGGER trg_refund_ledger_entries_append_only
                    BEFORE UPDATE OR DELETE ON refund_ledger_entries
                    FOR EACH ROW EXECUTE FUNCTION venueflow_refuse_change();

                CREATE TRIGGER trg_booking_status_changes_append_only
                    BEFORE UPDATE OR DELETE ON booking_status_changes
                    FOR EACH ROW EXECUTE FUNCTION venueflow_refuse_change();
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql(
                """
                DROP TRIGGER trg_booking_status_changes_append_only ON booking_status_changes;
                DROP TRIGGER trg_refund_ledger_entries_append_only ON refund_ledger_entries;
                DROP TRIGGER trg_booking_cancellations_append_only ON booking_cancellations;
                DROP FUNCTION venueflow_refuse_change();
                """);

            migrationBuilder.DropTable(
                name: "booking_status_changes");

            migrationBuilder.DropTable(
                name: "refund_ledger_entries");

            migrationBuilder.DropTable(
                name: "booking_cancellations");
        }
    }
}
