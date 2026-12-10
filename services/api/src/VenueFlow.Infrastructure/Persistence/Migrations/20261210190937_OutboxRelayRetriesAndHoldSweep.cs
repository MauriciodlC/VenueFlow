using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace VenueFlow.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class OutboxRelayRetriesAndHoldSweep : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "ix_outbox_events_pending",
                table: "outbox_events");

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "failed_at_utc",
                table: "outbox_events",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "last_error_code",
                table: "outbox_events",
                type: "character varying(64)",
                maxLength: 64,
                nullable: true);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "next_attempt_at_utc",
                table: "outbox_events",
                type: "timestamp with time zone",
                nullable: false,
                defaultValue: new DateTimeOffset(new DateTime(1, 1, 1, 0, 0, 0, 0, DateTimeKind.Unspecified), new TimeSpan(0, 0, 0, 0, 0)));

            // Existing events become due at the moment they happened (undelivered ones
            // are picked up by the first relay pass); new rows always set the column.
            migrationBuilder.Sql("UPDATE outbox_events SET next_attempt_at_utc = occurred_at_utc;");
            migrationBuilder.Sql("ALTER TABLE outbox_events ALTER COLUMN next_attempt_at_utc DROP DEFAULT;");

            migrationBuilder.CreateIndex(
                name: "ix_outbox_events_pending",
                table: "outbox_events",
                column: "next_attempt_at_utc",
                filter: "dispatched_at_utc IS NULL AND failed_at_utc IS NULL");

            migrationBuilder.AddCheckConstraint(
                name: "ck_outbox_events_failed",
                table: "outbox_events",
                sql: "failed_at_utc IS NULL OR (failed_at_utc >= occurred_at_utc AND last_error_code IS NOT NULL)");

            migrationBuilder.AddCheckConstraint(
                name: "ck_outbox_events_next_attempt",
                table: "outbox_events",
                sql: "next_attempt_at_utc >= occurred_at_utc");

            migrationBuilder.AddCheckConstraint(
                name: "ck_outbox_events_settled_once",
                table: "outbox_events",
                sql: "dispatched_at_utc IS NULL OR failed_at_utc IS NULL");

            migrationBuilder.CreateIndex(
                name: "ix_holds_active_expires_at_utc",
                table: "holds",
                column: "expires_at_utc",
                filter: "status = 'Active'");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "ix_outbox_events_pending",
                table: "outbox_events");

            migrationBuilder.DropCheckConstraint(
                name: "ck_outbox_events_failed",
                table: "outbox_events");

            migrationBuilder.DropCheckConstraint(
                name: "ck_outbox_events_next_attempt",
                table: "outbox_events");

            migrationBuilder.DropCheckConstraint(
                name: "ck_outbox_events_settled_once",
                table: "outbox_events");

            migrationBuilder.DropIndex(
                name: "ix_holds_active_expires_at_utc",
                table: "holds");

            migrationBuilder.DropColumn(
                name: "failed_at_utc",
                table: "outbox_events");

            migrationBuilder.DropColumn(
                name: "last_error_code",
                table: "outbox_events");

            migrationBuilder.DropColumn(
                name: "next_attempt_at_utc",
                table: "outbox_events");

            migrationBuilder.CreateIndex(
                name: "ix_outbox_events_pending",
                table: "outbox_events",
                column: "occurred_at_utc",
                filter: "dispatched_at_utc IS NULL");
        }
    }
}
