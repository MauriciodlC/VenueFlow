using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Metadata;
using Microsoft.EntityFrameworkCore.Migrations;
using VenueFlow.Domain.Accounts;
using VenueFlow.Domain.Bookings;
using VenueFlow.Domain.Inventory;
using VenueFlow.Domain.Messaging;
using VenueFlow.Domain.Policies;
using VenueFlow.Domain.Pricing;
using VenueFlow.Domain.Venues;
using VenueFlow.Domain.Waitlist;
using VenueFlow.Infrastructure.Persistence;

namespace VenueFlow.Tests.Persistence;

/// <summary>
/// Checks the EF Core model and the migration snapshot carry the database-level
/// guarantees the domain relies on. No database connection is opened.
/// </summary>
public sealed class SchemaIntegrityTests : IDisposable
{
    private readonly VenueFlowDbContext _db = new(
        new DbContextOptionsBuilder<VenueFlowDbContext>()
            .UseNpgsql("Host=127.0.0.1;Port=1;Database=venueflow_test;Username=test")
            .Options);

    private IModel Model => _db.GetService<IDesignTimeModel>().Model;

    public void Dispose() => _db.Dispose();

    [Fact]
    public void Venues_and_rooms_map_to_named_tables_and_keys()
    {
        var venue = Model.FindEntityType(typeof(Venue))!;
        var room = Model.FindEntityType(typeof(Room))!;

        Assert.Equal("venues", venue.GetTableName());
        Assert.Equal("pk_venues", venue.FindPrimaryKey()!.GetName());
        Assert.Equal("rooms", room.GetTableName());
        Assert.Equal("pk_rooms", room.FindPrimaryKey()!.GetName());
    }

    [Fact]
    public void Column_lengths_match_domain_limits()
    {
        var venue = Model.FindEntityType(typeof(Venue))!;
        var room = Model.FindEntityType(typeof(Room))!;

        Assert.Equal(Venue.NameMaxLength, venue.FindProperty(nameof(Venue.Name))!.GetMaxLength());
        Assert.Equal(Venue.TimeZoneIdMaxLength, venue.FindProperty(nameof(Venue.TimeZoneId))!.GetMaxLength());
        Assert.Equal(Room.NameMaxLength, room.FindProperty(nameof(Room.Name))!.GetMaxLength());
        Assert.False(venue.FindProperty(nameof(Venue.TimeZoneId))!.IsNullable);
    }

    [Fact]
    public void Room_names_are_unique_per_venue()
    {
        var room = Model.FindEntityType(typeof(Room))!;

        var index = Assert.Single(room.GetIndexes(), candidate => candidate.GetDatabaseName() == "ux_rooms_venue_id_name");
        Assert.True(index.IsUnique);
        Assert.Equal(new[] { nameof(Room.VenueId), nameof(Room.Name) }, index.Properties.Select(property => property.Name));
    }

    [Fact]
    public void Room_capacity_is_checked_by_the_database()
    {
        var room = Model.FindEntityType(typeof(Room))!;

        var check = Assert.Single(room.GetCheckConstraints());
        Assert.Equal("ck_rooms_capacity_range", check.Name);
        Assert.Equal($"capacity BETWEEN 1 AND {Room.MaxCapacity}", check.Sql);
    }

    [Fact]
    public void Deleting_a_venue_cascades_to_its_rooms()
    {
        var room = Model.FindEntityType(typeof(Room))!;

        var foreignKey = Assert.Single(room.GetForeignKeys());
        Assert.Equal(typeof(Venue), foreignKey.PrincipalEntityType.ClrType);
        Assert.Equal(DeleteBehavior.Cascade, foreignKey.DeleteBehavior);
        Assert.Equal("fk_rooms_venues_venue_id", foreignKey.GetConstraintName());
    }

    [Fact]
    public void Migration_snapshot_keeps_the_capacity_check_and_unique_room_index()
    {
        Assert.Contains("20261118160000_InitialVenuesAndRooms", _db.Database.GetMigrations());

        var snapshot = _db.GetService<IMigrationsAssembly>().ModelSnapshot;
        Assert.NotNull(snapshot);

        var room = snapshot.Model.FindEntityType(typeof(Room).FullName!)!;
        Assert.Contains(room.GetCheckConstraints(), check => check.Name == "ck_rooms_capacity_range");
        Assert.Contains(room.GetIndexes(), index => index.IsUnique && index.GetDatabaseName() == "ux_rooms_venue_id_name");
    }

    [Fact]
    public void Users_have_unique_emails_and_roles_stored_by_name()
    {
        var user = Model.FindEntityType(typeof(UserAccount))!;

        Assert.Equal("users", user.GetTableName());
        var email = Assert.Single(user.GetIndexes(), index => index.GetDatabaseName() == "ux_users_email");
        Assert.True(email.IsUnique);
        Assert.Equal(typeof(string), user.FindProperty(nameof(UserAccount.Role))!.GetProviderClrType());
        Assert.Equal("ck_users_role", Assert.Single(user.GetCheckConstraints()).Name);
        Assert.Null(user.FindProperty(nameof(UserAccount.IsHost)));
    }

    [Fact]
    public void Venues_belong_to_a_host_and_cannot_orphan_on_user_delete()
    {
        var venue = Model.FindEntityType(typeof(Venue))!;

        var host = Assert.Single(venue.GetForeignKeys(), key => key.PrincipalEntityType.ClrType == typeof(UserAccount));
        Assert.Equal("fk_venues_users_host_id", host.GetConstraintName());
        Assert.Equal(DeleteBehavior.Restrict, host.DeleteBehavior);
        Assert.True(host.IsRequired);
        Assert.Contains(venue.GetIndexes(), index => index.GetDatabaseName() == "ix_venues_host_id");
    }

    [Fact]
    public void Venue_revision_is_the_concurrency_token_and_status_is_checked()
    {
        var venue = Model.FindEntityType(typeof(Venue))!;

        Assert.True(venue.FindProperty(nameof(Venue.Revision))!.IsConcurrencyToken);
        Assert.Equal(typeof(string), venue.FindProperty(nameof(Venue.Status))!.GetProviderClrType());
        Assert.Equal("ck_venues_status", Assert.Single(venue.GetCheckConstraints()).Name);
        Assert.True(venue.FindProperty(nameof(Venue.Description))!.IsNullable);
    }

    [Fact]
    public void Check_constraints_list_every_enum_value()
    {
        var userCheck = Assert.Single(Model.FindEntityType(typeof(UserAccount))!.GetCheckConstraints()).Sql;
        var venueCheck = Assert.Single(Model.FindEntityType(typeof(Venue))!.GetCheckConstraints()).Sql;

        Assert.All(Enum.GetNames<UserRole>(), name => Assert.Contains($"'{name}'", userCheck, StringComparison.Ordinal));
        Assert.All(Enum.GetNames<VenueStatus>(), name => Assert.Contains($"'{name}'", venueCheck, StringComparison.Ordinal));
    }

    [Fact]
    public void Migration_snapshot_includes_host_accounts_and_venue_drafts()
    {
        Assert.Contains("20261120143000_HostAccountsAndVenueDrafts", _db.Database.GetMigrations());

        var snapshot = _db.GetService<IMigrationsAssembly>().ModelSnapshot!.Model;
        var venue = snapshot.FindEntityType(typeof(Venue).FullName!)!;
        Assert.NotNull(snapshot.FindEntityType(typeof(UserAccount).FullName!));
        Assert.True(venue.FindProperty(nameof(Venue.Revision))!.IsConcurrencyToken);
        Assert.Contains(venue.GetCheckConstraints(), check => check.Name == "ck_venues_status");
    }

    [Fact]
    public void Inventory_tables_have_named_keys()
    {
        Assert.Equal(("room_schedules", "pk_room_schedules"), TableAndKey<RoomSchedule>());
        Assert.Equal(("opening_rules", "pk_opening_rules"), TableAndKey<OpeningRule>());
        Assert.Equal(("schedule_exceptions", "pk_schedule_exceptions"), TableAndKey<ScheduleException>());
        Assert.Equal(("inventory_slots", "pk_inventory_slots"), TableAndKey<InventorySlot>());
    }

    [Fact]
    public void A_room_has_at_most_one_schedule_and_it_goes_with_the_room()
    {
        var schedule = Model.FindEntityType(typeof(RoomSchedule))!;

        var room = Assert.Single(schedule.GetForeignKeys());
        Assert.Equal(typeof(Room), room.PrincipalEntityType.ClrType);
        Assert.True(room.IsUnique);
        Assert.Equal(DeleteBehavior.Cascade, room.DeleteBehavior);
        Assert.Equal(new[] { nameof(RoomSchedule.RoomId) }, schedule.FindPrimaryKey()!.Properties.Select(property => property.Name));
        Assert.True(schedule.FindProperty(nameof(RoomSchedule.Revision))!.IsConcurrencyToken);
    }

    [Fact]
    public void Rules_and_exceptions_are_indexed_for_expansion_and_cascade_with_the_schedule()
    {
        var rule = Model.FindEntityType(typeof(OpeningRule))!;
        var exception = Model.FindEntityType(typeof(ScheduleException))!;

        Assert.Equal(
            new[] { nameof(OpeningRule.RoomId), nameof(OpeningRule.Weekday) },
            Assert.Single(rule.GetIndexes(), index => index.GetDatabaseName() == "ix_opening_rules_room_id_weekday").Properties.Select(property => property.Name));
        Assert.Equal(
            new[] { nameof(ScheduleException.RoomId), nameof(ScheduleException.Date) },
            Assert.Single(exception.GetIndexes(), index => index.GetDatabaseName() == "ix_schedule_exceptions_room_id_date").Properties.Select(property => property.Name));

        foreach (var entity in new[] { rule, exception })
        {
            var parent = Assert.Single(entity.GetForeignKeys());
            Assert.Equal(typeof(RoomSchedule), parent.PrincipalEntityType.ClrType);
            Assert.Equal(DeleteBehavior.Cascade, parent.DeleteBehavior);
        }
    }

    [Fact]
    public void Rule_and_exception_columns_use_local_time_and_date_types()
    {
        var rule = Model.FindEntityType(typeof(OpeningRule))!;
        var exception = Model.FindEntityType(typeof(ScheduleException))!;

        Assert.Equal("time without time zone", rule.FindProperty(nameof(OpeningRule.StartLocal))!.GetRelationalTypeMapping().StoreType);
        Assert.Equal("integer", rule.FindProperty(nameof(OpeningRule.Weekday))!.GetRelationalTypeMapping().StoreType);
        Assert.Equal("date", exception.FindProperty(nameof(ScheduleException.Date))!.GetRelationalTypeMapping().StoreType);
        Assert.True(exception.FindProperty(nameof(ScheduleException.StartLocal))!.IsNullable);
        Assert.Equal(typeof(string), exception.FindProperty(nameof(ScheduleException.Kind))!.GetProviderClrType());
        Assert.Null(exception.FindProperty(nameof(ScheduleException.IsWholeDay)));
    }

    [Fact]
    public void Schedule_check_constraints_cover_windows_weekdays_kinds_and_capacity()
    {
        var ruleChecks = Model.FindEntityType(typeof(OpeningRule))!.GetCheckConstraints().ToDictionary(check => check.Name!, check => check.Sql);
        var exceptionChecks = Model.FindEntityType(typeof(ScheduleException))!.GetCheckConstraints().ToDictionary(check => check.Name!, check => check.Sql);

        Assert.Equal("weekday BETWEEN 0 AND 6", ruleChecks["ck_opening_rules_weekday"]);
        Assert.Equal("end_local > start_local", ruleChecks["ck_opening_rules_window"]);
        Assert.Equal(
            $"slot_minutes BETWEEN {OpeningRule.MinSlotMinutes} AND {OpeningRule.MaxSlotMinutes}",
            ruleChecks["ck_opening_rules_slot_minutes"]);
        Assert.All(Enum.GetNames<ScheduleExceptionKind>(), name => Assert.Contains($"'{name}'", exceptionChecks["ck_schedule_exceptions_kind"], StringComparison.Ordinal));
        Assert.Contains("end_local > start_local", exceptionChecks["ck_schedule_exceptions_window"], StringComparison.Ordinal);
        Assert.Contains($"capacity BETWEEN 1 AND {Room.MaxCapacity}", exceptionChecks["ck_schedule_exceptions_capacity"], StringComparison.Ordinal);
    }

    [Fact]
    public void Inventory_slots_are_unique_per_room_and_start_and_versioned()
    {
        var slot = Model.FindEntityType(typeof(InventorySlot))!;

        var unique = Assert.Single(slot.GetIndexes(), index => index.GetDatabaseName() == "ux_inventory_slots_room_id_start_utc");
        Assert.True(unique.IsUnique);
        Assert.Equal(new[] { nameof(InventorySlot.RoomId), nameof(InventorySlot.StartUtc) }, unique.Properties.Select(property => property.Name));
        Assert.True(slot.FindProperty(nameof(InventorySlot.Version))!.IsConcurrencyToken);
        Assert.Equal("timestamp with time zone", slot.FindProperty(nameof(InventorySlot.StartUtc))!.GetRelationalTypeMapping().StoreType);

        var room = Assert.Single(slot.GetForeignKeys());
        Assert.Equal(typeof(Room), room.PrincipalEntityType.ClrType);
        Assert.Equal(DeleteBehavior.Restrict, room.DeleteBehavior);
        Assert.Equal(
            new[] { "ck_inventory_slots_interval", "ck_inventory_slots_total_capacity" },
            slot.GetCheckConstraints().Select(check => check.Name).Order());
    }

    [Fact]
    public void Migration_snapshot_includes_schedules_and_slots()
    {
        Assert.Contains("20261120170000_RoomSchedulesAndInventorySlots", _db.Database.GetMigrations());

        var snapshot = _db.GetService<IMigrationsAssembly>().ModelSnapshot!.Model;
        foreach (var type in new[] { typeof(RoomSchedule), typeof(OpeningRule), typeof(ScheduleException), typeof(InventorySlot) })
        {
            Assert.NotNull(snapshot.FindEntityType(type.FullName!));
        }

        var slot = snapshot.FindEntityType(typeof(InventorySlot).FullName!)!;
        Assert.Contains(slot.GetIndexes(), index => index.IsUnique && index.GetDatabaseName() == "ux_inventory_slots_room_id_start_utc");
        var exception = snapshot.FindEntityType(typeof(ScheduleException).FullName!)!;
        Assert.Equal(3, exception.GetCheckConstraints().Count());
    }

    [Fact]
    public void Pricing_tables_have_named_keys_and_money_columns_are_integers()
    {
        Assert.Equal(("venue_pricing", "pk_venue_pricing"), TableAndKey<VenuePricing>());
        Assert.Equal(("price_rules", "pk_price_rules"), TableAndKey<PriceRule>());
        Assert.Equal(("quote_snapshots", "pk_quote_snapshots"), TableAndKey<QuoteSnapshot>());

        var quote = Model.FindEntityType(typeof(QuoteSnapshot))!;
        foreach (var name in new[] { nameof(QuoteSnapshot.HourlyRateMinor), nameof(QuoteSnapshot.SubtotalMinor), nameof(QuoteSnapshot.ServiceFeeMinor), nameof(QuoteSnapshot.TaxMinor), nameof(QuoteSnapshot.TotalMinor) })
        {
            Assert.Equal("bigint", quote.FindProperty(name)!.GetColumnType());
        }

        Assert.Equal("character(3)", quote.FindProperty(nameof(QuoteSnapshot.Currency))!.GetColumnType());
        var rule = Model.FindEntityType(typeof(PriceRule))!;
        Assert.Equal("bigint", rule.FindProperty(nameof(PriceRule.HourlyRateMinor))!.GetColumnType());
    }

    [Fact]
    public void Price_rule_order_is_unique_per_venue_and_rules_go_with_their_pricing_or_room()
    {
        var rule = Model.FindEntityType(typeof(PriceRule))!;

        var order = Assert.Single(rule.GetIndexes(), index => index.GetDatabaseName() == "ux_price_rules_venue_id_position");
        Assert.True(order.IsUnique);
        Assert.Equal(new[] { nameof(PriceRule.VenueId), nameof(PriceRule.Position) }, order.Properties.Select(property => property.Name));
        Assert.All(rule.GetForeignKeys(), foreignKey => Assert.Equal(DeleteBehavior.Cascade, foreignKey.DeleteBehavior));
        Assert.Equal(
            new[] { "fk_price_rules_rooms_room_id", "fk_price_rules_venue_pricing_venue_id" },
            rule.GetForeignKeys().Select(foreignKey => foreignKey.GetConstraintName()).Order());
        Assert.Equal(
            new[] { "ck_price_rules_hourly_rate", "ck_price_rules_position", "ck_price_rules_weekday_mask", "ck_price_rules_window" },
            rule.GetCheckConstraints().Select(check => check.Name).Order());
    }

    [Fact]
    public void Quote_snapshots_keep_their_references_and_lines_must_add_up()
    {
        var quote = Model.FindEntityType(typeof(QuoteSnapshot))!;

        Assert.All(quote.GetForeignKeys(), foreignKey => Assert.Equal(DeleteBehavior.Restrict, foreignKey.DeleteBehavior));
        Assert.Equal(
            new[] { typeof(Room), typeof(UserAccount), typeof(Venue) },
            quote.GetForeignKeys().Select(foreignKey => foreignKey.PrincipalEntityType.ClrType).OrderBy(type => type.Name));
        var total = Assert.Single(quote.GetCheckConstraints(), check => check.Name == "ck_quote_snapshots_total");
        Assert.Equal("total_minor = subtotal_minor + service_fee_minor + tax_minor", total.Sql);
        Assert.Contains(quote.GetIndexes(), index => index.GetDatabaseName() == "ix_quote_snapshots_guest_id_created_at_utc");
        Assert.Equal(
            new[] { "ck_quote_snapshots_amounts", "ck_quote_snapshots_currency", "ck_quote_snapshots_expiry", "ck_quote_snapshots_party_size", "ck_quote_snapshots_slot", "ck_quote_snapshots_total" },
            quote.GetCheckConstraints().Select(check => check.Name).Order());
    }

    [Fact]
    public void Pricing_revision_is_the_concurrency_token_and_discovery_has_an_index()
    {
        var pricing = Model.FindEntityType(typeof(VenuePricing))!;
        var venue = Model.FindEntityType(typeof(Venue))!;

        Assert.True(pricing.FindProperty(nameof(VenuePricing.Revision))!.IsConcurrencyToken);
        var discovery = Assert.Single(venue.GetIndexes(), index => index.GetDatabaseName() == "ix_venues_status_city_name");
        Assert.Equal(new[] { nameof(Venue.Status), nameof(Venue.City), nameof(Venue.Name) }, discovery.Properties.Select(property => property.Name));
    }

    [Fact]
    public void Migration_snapshot_includes_pricing_and_quotes()
    {
        Assert.Contains("20261126121442_PricingRulesAndQuoteSnapshots", _db.Database.GetMigrations());

        var snapshot = _db.GetService<IMigrationsAssembly>().ModelSnapshot!.Model;
        foreach (var type in new[] { typeof(VenuePricing), typeof(PriceRule), typeof(QuoteSnapshot) })
        {
            Assert.NotNull(snapshot.FindEntityType(type.FullName!));
        }

        var rule = snapshot.FindEntityType(typeof(PriceRule).FullName!)!;
        Assert.Contains(rule.GetIndexes(), index => index.IsUnique && index.GetDatabaseName() == "ux_price_rules_venue_id_position");
        var quote = snapshot.FindEntityType(typeof(QuoteSnapshot).FullName!)!;
        Assert.Equal(6, quote.GetCheckConstraints().Count());
    }

    [Fact]
    public void Holds_bookings_and_outbox_events_have_named_keys_and_restrictive_references()
    {
        Assert.Equal(("holds", "pk_holds"), TableAndKey<Hold>());
        Assert.Equal(("bookings", "pk_bookings"), TableAndKey<Booking>());
        Assert.Equal(("outbox_events", "pk_outbox_events"), TableAndKey<OutboxEvent>());

        var hold = Model.FindEntityType(typeof(Hold))!;
        var booking = Model.FindEntityType(typeof(Booking))!;
        Assert.All(hold.GetForeignKeys().Concat(booking.GetForeignKeys()), foreignKey => Assert.Equal(DeleteBehavior.Restrict, foreignKey.DeleteBehavior));
        Assert.Equal(
            new[] { typeof(InventorySlot), typeof(QuoteSnapshot), typeof(UserAccount) },
            hold.GetForeignKeys().Select(foreignKey => foreignKey.PrincipalEntityType.ClrType).OrderBy(type => type.Name));
        Assert.Equal(
            new[] { typeof(Hold), typeof(InventorySlot), typeof(QuoteSnapshot), typeof(UserAccount) },
            booking.GetForeignKeys().Select(foreignKey => foreignKey.PrincipalEntityType.ClrType).OrderBy(type => type.Name));
        Assert.Equal("bigint", booking.FindProperty(nameof(Booking.TotalMinor))!.GetColumnType());
        Assert.True(booking.FindProperty(nameof(Booking.Version))!.IsConcurrencyToken);
        Assert.Equal("jsonb", Model.FindEntityType(typeof(OutboxEvent))!.FindProperty(nameof(OutboxEvent.Payload))!.GetColumnType());
    }

    [Theory]
    [InlineData(typeof(Hold), "ux_holds_guest_id_idempotency_key", new[] { nameof(Hold.GuestId), nameof(Hold.IdempotencyKey) })]
    [InlineData(typeof(Booking), "ux_bookings_guest_id_idempotency_key", new[] { nameof(Booking.GuestId), nameof(Booking.IdempotencyKey) })]
    [InlineData(typeof(Booking), "ux_bookings_hold_id", new[] { nameof(Booking.HoldId) })]
    [InlineData(typeof(Booking), "ux_bookings_confirmation_code", new[] { nameof(Booking.ConfirmationCode) })]
    [InlineData(typeof(OutboxEvent), "ux_outbox_events_type_aggregate_id", new[] { nameof(OutboxEvent.Type), nameof(OutboxEvent.AggregateId) })]
    public void Idempotency_and_exactly_once_rules_are_unique_indexes(Type entity, string name, string[] columns)
    {
        var index = Assert.Single(Model.FindEntityType(entity)!.GetIndexes(), candidate => candidate.GetDatabaseName() == name);

        Assert.True(index.IsUnique);
        Assert.Equal(columns, index.Properties.Select(property => property.Name));
    }

    [Fact]
    public void Hold_and_booking_statuses_are_checked_against_the_enums()
    {
        var hold = Model.FindEntityType(typeof(Hold))!;
        var booking = Model.FindEntityType(typeof(Booking))!;

        var holdStatus = Assert.Single(hold.GetCheckConstraints(), check => check.Name == "ck_holds_status");
        var bookingStatus = Assert.Single(booking.GetCheckConstraints(), check => check.Name == "ck_bookings_status");
        Assert.Equal($"status IN ({string.Join(", ", Enum.GetNames<HoldStatus>().Select(name => $"'{name}'"))})", holdStatus.Sql);
        Assert.Equal($"status IN ({string.Join(", ", Enum.GetNames<BookingStatus>().Select(name => $"'{name}'"))})", bookingStatus.Sql);
        Assert.Contains(hold.GetIndexes(), index => index.GetDatabaseName() == "ix_holds_slot_id_status_expires_at_utc");
    }

    [Fact]
    public void Migration_snapshot_includes_holds_bookings_and_outbox()
    {
        Assert.Contains("20261127000244_HoldsBookingsAndOutbox", _db.Database.GetMigrations());

        var snapshot = _db.GetService<IMigrationsAssembly>().ModelSnapshot!.Model;
        foreach (var type in new[] { typeof(Hold), typeof(Booking), typeof(OutboxEvent) })
        {
            Assert.NotNull(snapshot.FindEntityType(type.FullName!));
        }

        var booking = snapshot.FindEntityType(typeof(Booking).FullName!)!;
        Assert.Contains(booking.GetIndexes(), index => index.IsUnique && index.GetDatabaseName() == "ux_bookings_guest_id_idempotency_key");
        Assert.Equal(6, booking.GetCheckConstraints().Count());
    }

    [Fact]
    public void Cancellations_refunds_and_status_changes_are_recorded_once_with_restrictive_references()
    {
        Assert.Equal(("booking_cancellations", "pk_booking_cancellations"), TableAndKey<BookingCancellation>());
        Assert.Equal(("refund_ledger_entries", "pk_refund_ledger_entries"), TableAndKey<RefundLedgerEntry>());
        Assert.Equal(("booking_status_changes", "pk_booking_status_changes"), TableAndKey<BookingStatusChange>());

        var cancellation = Model.FindEntityType(typeof(BookingCancellation))!;
        var ledger = Model.FindEntityType(typeof(RefundLedgerEntry))!;
        var changes = Model.FindEntityType(typeof(BookingStatusChange))!;
        Assert.All(
            cancellation.GetForeignKeys().Concat(ledger.GetForeignKeys()).Concat(changes.GetForeignKeys()),
            foreignKey => Assert.Equal(DeleteBehavior.Restrict, foreignKey.DeleteBehavior));
        Assert.True(Assert.Single(cancellation.GetIndexes(), index => index.GetDatabaseName() == "ux_booking_cancellations_booking_id").IsUnique);
        Assert.Equal(
            new[] { nameof(RefundLedgerEntry.BookingId), nameof(RefundLedgerEntry.Kind) },
            Assert.Single(ledger.GetIndexes(), index => index.IsUnique).Properties.Select(property => property.Name));
        Assert.Equal(
            new[] { nameof(BookingStatusChange.BookingId), nameof(BookingStatusChange.Version) },
            Assert.Single(changes.GetIndexes(), index => index.IsUnique).Properties.Select(property => property.Name));
        Assert.Equal(
            "refund_minor >= 0 AND fee_minor >= 0 AND refund_minor + fee_minor = total_minor",
            Assert.Single(cancellation.GetCheckConstraints(), check => check.Name == "ck_booking_cancellations_amounts").Sql);
        Assert.Equal(
            $"kind IN ({string.Join(", ", Enum.GetNames<RefundLedgerEntryKind>().Select(name => $"'{name}'"))})",
            Assert.Single(ledger.GetCheckConstraints(), check => check.Name == "ck_refund_ledger_entries_kind").Sql);
        Assert.Equal(
            $"to_status IN ({string.Join(", ", Enum.GetNames<BookingStatus>().Select(name => $"'{name}'"))})",
            Assert.Single(changes.GetCheckConstraints(), check => check.Name == "ck_booking_status_changes_to_status").Sql);
    }

    [Fact]
    public void Cancellation_migration_adds_cancellations_and_the_refund_ledger()
    {
        Assert.Contains("20261209134852_BookingCancellationsAndRefundLedger", _db.Database.GetMigrations());

        var snapshot = _db.GetService<IMigrationsAssembly>().ModelSnapshot!.Model;
        foreach (var type in new[] { typeof(BookingCancellation), typeof(RefundLedgerEntry), typeof(BookingStatusChange) })
        {
            Assert.NotNull(snapshot.FindEntityType(type.FullName!));
        }
    }

    [Fact]
    public void Outbox_retry_migration_adds_retries_and_the_hold_sweep_index()
    {
        Assert.Contains("20261210190937_OutboxRelayRetriesAndHoldSweep", _db.Database.GetMigrations());

        var outbox = Model.FindEntityType(typeof(OutboxEvent))!;
        Assert.Equal(
            ["ck_outbox_events_attempts", "ck_outbox_events_dispatched", "ck_outbox_events_failed", "ck_outbox_events_next_attempt", "ck_outbox_events_settled_once"],
            outbox.GetCheckConstraints().Select(check => check.Name).Order(StringComparer.Ordinal));
        var pending = outbox.GetIndexes().Single(index => index.GetDatabaseName() == "ix_outbox_events_pending");
        Assert.Equal(nameof(OutboxEvent.NextAttemptAtUtc), Assert.Single(pending.Properties).Name);
        Assert.Equal("dispatched_at_utc IS NULL AND failed_at_utc IS NULL", pending.GetFilter());
        Assert.Equal(64, outbox.FindProperty(nameof(OutboxEvent.LastErrorCode))!.GetMaxLength());

        var sweep = Model.FindEntityType(typeof(Hold))!.GetIndexes().Single(index => index.GetDatabaseName() == "ix_holds_active_expires_at_utc");
        Assert.Equal(nameof(Hold.ExpiresAtUtc), Assert.Single(sweep.Properties).Name);
        Assert.Equal("status = 'Active'", sweep.GetFilter());
    }

    [Fact]
    public void Policy_migration_adds_venue_policies_with_venue_bound_passages_and_vectors()
    {
        Assert.Contains("20261211145642_VenuePoliciesAndChunkEmbeddings", _db.Database.GetMigrations());

        Assert.Equal(("venue_policies", "pk_venue_policies"), TableAndKey<VenuePolicy>());
        Assert.Equal(("venue_policy_versions", "pk_venue_policy_versions"), TableAndKey<VenuePolicyVersion>());
        Assert.Equal(("venue_policy_chunks", "pk_venue_policy_chunks"), TableAndKey<VenuePolicyChunk>());
        Assert.Equal(("policy_chunk_embeddings", "pk_policy_chunk_embeddings"), TableAndKey<PolicyChunkEmbedding>());

        var policy = Model.FindEntityType(typeof(VenuePolicy))!;
        Assert.True(policy.FindProperty(nameof(VenuePolicy.CurrentVersion))!.IsConcurrencyToken);
        Assert.True(policy.GetIndexes().Single(index => index.GetDatabaseName() == "ux_venue_policies_venue_id_kind").IsUnique);
        Assert.True(Model.FindEntityType(typeof(VenuePolicyVersion))!.GetIndexes()
            .Single(index => index.GetDatabaseName() == "ux_venue_policy_versions_policy_id_version").IsUnique);

        // Passages and vectors can only carry the venue of the row they belong to.
        var chunkKey = Model.FindEntityType(typeof(VenuePolicyChunk))!.GetForeignKeys()
            .Single(key => key.PrincipalEntityType.ClrType == typeof(VenuePolicyVersion));
        Assert.Equal(["VersionId", "VenueId"], chunkKey.Properties.Select(property => property.Name));
        var embedding = Model.FindEntityType(typeof(PolicyChunkEmbedding))!;
        Assert.Equal(["ChunkId", "VenueId"], Assert.Single(embedding.GetForeignKeys()).Properties.Select(property => property.Name));
        Assert.Equal("real[]", embedding.FindProperty(nameof(PolicyChunkEmbedding.Vector))!.GetColumnType());
        Assert.Contains("ck_policy_chunk_embeddings_dimensions", embedding.GetCheckConstraints().Select(check => check.Name));
    }

    [Fact]
    public void Latest_migration_adds_waitlist_entries_and_offers_with_one_live_place_and_one_pending_offer()
    {
        Assert.Equal("20261211193552_WaitlistEntriesAndOffers", _db.Database.GetMigrations().Last());
        Assert.Equal(("waitlist_entries", "pk_waitlist_entries"), TableAndKey<WaitlistEntry>());
        Assert.Equal(("waitlist_offers", "pk_waitlist_offers"), TableAndKey<WaitlistOffer>());

        var entry = Model.FindEntityType(typeof(WaitlistEntry))!;
        var offer = Model.FindEntityType(typeof(WaitlistOffer))!;
        Assert.All(entry.GetForeignKeys().Concat(offer.GetForeignKeys()), key => Assert.Equal(DeleteBehavior.Restrict, key.DeleteBehavior));

        var live = entry.GetIndexes().Single(index => index.GetDatabaseName() == "ux_waitlist_entries_live_slot_id_guest_id");
        Assert.True(live.IsUnique);
        Assert.Equal("status IN ('Waiting', 'Offered')", live.GetFilter());
        Assert.True(entry.GetIndexes().Single(index => index.GetDatabaseName() == "ux_waitlist_entries_guest_id_idempotency_key").IsUnique);
        var queue = entry.GetIndexes().Single(index => index.GetDatabaseName() == "ix_waitlist_entries_waiting_queue");
        Assert.Equal(["SlotId", "JoinedAtUtc", "Id"], queue.Properties.Select(property => property.Name));

        var pending = offer.GetIndexes().Single(index => index.GetDatabaseName() == "ux_waitlist_offers_pending_entry_id");
        Assert.Equal((true, "status = 'Pending'"), (pending.IsUnique, pending.GetFilter()));
        Assert.True(offer.GetIndexes().Single(index => index.GetDatabaseName() == "ux_waitlist_offers_hold_id").IsUnique);

        Assert.Equal(
            $"status IN ({string.Join(", ", Enum.GetNames<WaitlistEntryStatus>().Select(name => $"'{name}'"))})",
            Assert.Single(entry.GetCheckConstraints(), check => check.Name == "ck_waitlist_entries_status").Sql);
        Assert.Equal(
            $"status IN ({string.Join(", ", Enum.GetNames<WaitlistOfferStatus>().Select(name => $"'{name}'"))})",
            Assert.Single(offer.GetCheckConstraints(), check => check.Name == "ck_waitlist_offers_status").Sql);

        var snapshot = _db.GetService<IMigrationsAssembly>().ModelSnapshot!.Model;
        Assert.NotNull(snapshot.FindEntityType(typeof(WaitlistEntry).FullName!));
        Assert.NotNull(snapshot.FindEntityType(typeof(WaitlistOffer).FullName!));
    }

    private (string? Table, string? Key) TableAndKey<T>()
    {
        var entity = Model.FindEntityType(typeof(T))!;
        return (entity.GetTableName(), entity.FindPrimaryKey()!.GetName());
    }
}
