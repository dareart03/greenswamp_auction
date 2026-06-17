using LilyMarket.Api.Domain;
using Microsoft.EntityFrameworkCore;

namespace LilyMarket.Api.Infrastructure;

public class AppDbContext : DbContext
{
    public AppDbContext(DbContextOptions<AppDbContext> options) : base(options) { }

    public DbSet<User> Users => Set<User>();
    public DbSet<Auction> Auctions => Set<Auction>();
    public DbSet<Bid> Bids => Set<Bid>();
    public DbSet<Notification> Notifications => Set<Notification>();

    protected override void OnModelCreating(ModelBuilder mb)
    {
        mb.Entity<User>(e =>
        {
            e.HasIndex(u => u.Email).IsUnique();
            e.HasIndex(u => u.Username).IsUnique();
        });

        mb.Entity<Auction>(e =>
        {
            e.Property(a => a.StartingBid).HasPrecision(18, 2);
            e.Property(a => a.MinimumIncrement).HasPrecision(18, 2);
            e.Property(a => a.BuyNowPrice).HasPrecision(18, 2);
            e.Property(a => a.CurrentBid).HasPrecision(18, 2);
            e.Property(a => a.Status).HasConversion<string>();

            e.HasOne(a => a.Seller)
             .WithMany(u => u.Auctions)
             .HasForeignKey(a => a.SellerId)
             .OnDelete(DeleteBehavior.Restrict);

            e.HasOne(a => a.Winner)
             .WithMany()
             .HasForeignKey(a => a.WinnerId)
             .OnDelete(DeleteBehavior.SetNull);

            e.Property(a => a.EndTime)
             .HasConversion(v => v,v => DateTime.SpecifyKind(v, DateTimeKind.Utc));
        });

        mb.Entity<Bid>(e =>
        {
            e.Property(b => b.Amount).HasPrecision(18, 2);
            e.HasOne(b => b.Auction)
             .WithMany(a => a.Bids)
             .HasForeignKey(b => b.AuctionId)
             .OnDelete(DeleteBehavior.Cascade);

            e.HasOne(b => b.Bidder)
             .WithMany(u => u.Bids)
             .HasForeignKey(b => b.BidderId)
             .OnDelete(DeleteBehavior.Restrict);
        });

        mb.Entity<Notification>(e =>
        {
            e.HasOne(n => n.User)
             .WithMany(u => u.Notifications)
             .HasForeignKey(n => n.UserId)
             .OnDelete(DeleteBehavior.Cascade);
        });
    }
}
