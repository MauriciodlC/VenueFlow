using Microsoft.EntityFrameworkCore;
using VenueFlow.Domain.Accounts;
using VenueFlow.Domain.Bookings;
using VenueFlow.Domain.Inventory;
using VenueFlow.Domain.Messaging;
using VenueFlow.Domain.Policies;
using VenueFlow.Domain.Pricing;
using VenueFlow.Domain.Venues;
using VenueFlow.Domain.Waitlist;

namespace VenueFlow.Infrastructure.Persistence;

public sealed class VenueFlowDbContext(DbContextOptions<VenueFlowDbContext> options) : DbContext(options)
{
    public DbSet<UserAccount> Users => Set<UserAccount>();

    public DbSet<Venue> Venues => Set<Venue>();

    public DbSet<Room> Rooms => Set<Room>();

    public DbSet<RoomSchedule> RoomSchedules => Set<RoomSchedule>();

    public DbSet<InventorySlot> InventorySlots => Set<InventorySlot>();

    public DbSet<VenuePricing> VenuePricing => Set<VenuePricing>();

    public DbSet<PriceRule> PriceRules => Set<PriceRule>();

    public DbSet<QuoteSnapshot> QuoteSnapshots => Set<QuoteSnapshot>();

    public DbSet<Hold> Holds => Set<Hold>();

    public DbSet<Booking> Bookings => Set<Booking>();

    public DbSet<BookingCancellation> BookingCancellations => Set<BookingCancellation>();

    public DbSet<RefundLedgerEntry> RefundLedgerEntries => Set<RefundLedgerEntry>();

    public DbSet<BookingStatusChange> BookingStatusChanges => Set<BookingStatusChange>();

    public DbSet<OutboxEvent> OutboxEvents => Set<OutboxEvent>();

    public DbSet<VenuePolicy> VenuePolicies => Set<VenuePolicy>();

    public DbSet<VenuePolicyVersion> VenuePolicyVersions => Set<VenuePolicyVersion>();

    public DbSet<VenuePolicyChunk> VenuePolicyChunks => Set<VenuePolicyChunk>();

    public DbSet<PolicyChunkEmbedding> PolicyChunkEmbeddings => Set<PolicyChunkEmbedding>();

    public DbSet<WaitlistEntry> WaitlistEntries => Set<WaitlistEntry>();

    public DbSet<WaitlistOffer> WaitlistOffers => Set<WaitlistOffer>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.ApplyConfigurationsFromAssembly(typeof(VenueFlowDbContext).Assembly);
    }
}
