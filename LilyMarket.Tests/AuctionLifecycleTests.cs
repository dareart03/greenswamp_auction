using FluentAssertions;
using LilyMarket.Api.Domain;
using LilyMarket.Api.Features.Auctions;
using LilyMarket.Api.Features.Bids;
using LilyMarket.Api.Features.Notifications;
using LilyMarket.Api.Hubs;
using LilyMarket.Api.Infrastructure;
using Microsoft.AspNetCore.SignalR;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using Xunit;

namespace LilyMarket.Tests;

/// <summary>
/// Integration-style tests using EF Core InMemory provider.
/// Covers auction lifecycle, bid service, and concurrency.
/// </summary>
public class AuctionLifecycleTests : IDisposable
{
    private readonly AppDbContext _db;
    private readonly BidService _bidService;
    private readonly AuctionService _auctionService;

    private const int SellerId = 1;
    private const int BuyerId1 = 2;
    private const int BuyerId2 = 3;

    public AuctionLifecycleTests()
    {
        var options = new DbContextOptionsBuilder<AppDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString())
            .Options;
        _db = new AppDbContext(options);

        // Seed users
        _db.Users.AddRange(
            new User { Id = SellerId, Username = "seller", Email = "seller@uni.edu", PasswordHash = "x" },
            new User { Id = BuyerId1, Username = "buyer1", Email = "buyer1@uni.edu", PasswordHash = "x" },
            new User { Id = BuyerId2, Username = "buyer2", Email = "buyer2@uni.edu", PasswordHash = "x" });
        _db.SaveChanges();

        var hubMock = new Mock<IHubContext<AuctionHub>>();
        hubMock.Setup(h => h.Clients.Group(It.IsAny<string>())
            .SendCoreAsync(It.IsAny<string>(), It.IsAny<object[]>(), default))
            .Returns(Task.CompletedTask);

        var scopeFactoryMock = new Mock<IServiceScopeFactory>();
        var scopeMock = new Mock<IServiceScope>();
        var spMock = new Mock<IServiceProvider>();
        spMock.Setup(p => p.GetService(typeof(AppDbContext))).Returns(_db);
        scopeMock.Setup(s => s.ServiceProvider).Returns(spMock.Object);
        scopeFactoryMock.Setup(f => f.CreateScope()).Returns(scopeMock.Object);

        var notifService = new NotificationService(
            scopeFactoryMock.Object, hubMock.Object,
            NullLogger<NotificationService>.Instance);

        _bidService = new BidService(_db, hubMock.Object, notifService,
            NullLogger<BidService>.Instance);

        _auctionService = new AuctionService(_db, hubMock.Object,
            NullLogger<AuctionService>.Instance);
    }

    // ── Helpers ───────────────────────────────────────────────────────────────

    private Auction CreateAuction(decimal startingBid = 100, decimal increment = 10,
        decimal? buyNow = null, int minutesUntilEnd = 60)
    {
        var auction = new Auction
        {
            Title = "Test Item",
            Description = "Desc",
            Category = "Electronics",
            StartingBid = startingBid,
            MinimumIncrement = increment,
            CurrentBid = startingBid,
            BuyNowPrice = buyNow,
            EndTime = DateTime.UtcNow.AddMinutes(minutesUntilEnd),
            SellerId = SellerId,
            Status = AuctionStatus.Active
        };
        // Attach seller so navigation works
        var seller = _db.Users.Find(SellerId)!;
        auction.Seller = seller;
        _db.Auctions.Add(auction);
        _db.SaveChanges();
        return auction;
    }

    // ── Bid acceptance ────────────────────────────────────────────────────────

    [Fact]
    public async Task Valid_bid_is_saved_and_current_bid_updated()
    {
        var auction = CreateAuction(startingBid: 100);
        await _bidService.PlaceAsync(auction.Id, BuyerId1, new PlaceBidRequest(100));

        var updated = await _db.Auctions.FindAsync(auction.Id);
        updated!.CurrentBid.Should().Be(100);
        updated.BidCount.Should().Be(1);
    }

    [Fact]
    public async Task Second_valid_bid_updates_current_bid()
    {
        var auction = CreateAuction(startingBid: 100, increment: 10);
        await _bidService.PlaceAsync(auction.Id, BuyerId1, new PlaceBidRequest(100));
        await _bidService.PlaceAsync(auction.Id, BuyerId2, new PlaceBidRequest(110));

        var updated = await _db.Auctions.FindAsync(auction.Id);
        updated!.CurrentBid.Should().Be(110);
        updated.BidCount.Should().Be(2);
    }

    // ── Rejection ─────────────────────────────────────────────────────────────

    [Fact]
    public async Task Bid_below_minimum_increment_throws()
    {
        var auction = CreateAuction(startingBid: 100, increment: 10);
        await _bidService.PlaceAsync(auction.Id, BuyerId1, new PlaceBidRequest(100));

        var act = () => _bidService.PlaceAsync(auction.Id, BuyerId2, new PlaceBidRequest(105));
        await act.Should().ThrowAsync<InvalidOperationException>()
            .WithMessage("*110*");
    }

    [Fact]
    public async Task Seller_bid_on_own_auction_throws()
    {
        var auction = CreateAuction();
        var act = () => _bidService.PlaceAsync(auction.Id, SellerId, new PlaceBidRequest(100));
        await act.Should().ThrowAsync<InvalidOperationException>()
            .WithMessage("*Sellers*");
    }

    [Fact]
    public async Task Bid_on_ended_auction_throws()
    {
        var auction = CreateAuction(minutesUntilEnd: -10); // already ended
        auction.Status = AuctionStatus.Ended;
        await _db.SaveChangesAsync();

        var act = () => _bidService.PlaceAsync(auction.Id, BuyerId1, new PlaceBidRequest(100));
        await act.Should().ThrowAsync<InvalidOperationException>();
    }

    // ── Buy-now ───────────────────────────────────────────────────────────────

    [Fact]
    public async Task Buy_now_bid_closes_auction_immediately_with_correct_winner()
    {
        var auction = CreateAuction(startingBid: 100, increment: 10, buyNow: 500);

        await _bidService.PlaceAsync(auction.Id, BuyerId1, new PlaceBidRequest(500));

        var updated = await _db.Auctions.FindAsync(auction.Id);
        updated!.Status.Should().Be(AuctionStatus.Ended);
        updated.WinnerId.Should().Be(BuyerId1);
    }

    // ── Auction cancellation ──────────────────────────────────────────────────

    [Fact]
    public async Task Seller_can_cancel_auction_with_no_bids()
    {
        var auction = CreateAuction();
        await _auctionService.CancelAsync(auction.Id, SellerId);

        var updated = await _db.Auctions.FindAsync(auction.Id);
        updated!.Status.Should().Be(AuctionStatus.Canceled);
    }

    [Fact]
    public async Task Seller_cannot_cancel_auction_that_has_bids()
    {
        var auction = CreateAuction();
        await _bidService.PlaceAsync(auction.Id, BuyerId1, new PlaceBidRequest(100));

        var act = () => _auctionService.CancelAsync(auction.Id, SellerId);
        await act.Should().ThrowAsync<InvalidOperationException>()
            .WithMessage("*bids*");
    }

    // ── Winner selection logic ────────────────────────────────────────────────

    [Fact]
    public void Auction_with_no_bids_has_no_winner()
    {
        var auction = CreateAuction();
        auction.BidCount.Should().Be(0);
        auction.WinnerId.Should().BeNull();
    }

    [Fact]
    public async Task Highest_bidder_is_selected_as_winner_on_end()
    {
        // Simulate what AuctionExpiryService does:
        var auction = CreateAuction(startingBid: 100, increment: 10);

        // Two competing bids
        await _bidService.PlaceAsync(auction.Id, BuyerId1, new PlaceBidRequest(100));
        await _bidService.PlaceAsync(auction.Id, BuyerId2, new PlaceBidRequest(110));
        await _bidService.PlaceAsync(auction.Id, BuyerId1, new PlaceBidRequest(120));

        // Manually close (as background service would)
        var a = await _db.Auctions.Include(x => x.Bids).FirstAsync(x => x.Id == auction.Id);
        a.Status = AuctionStatus.Ended;
        var winner = a.Bids.OrderByDescending(b => b.Amount).First();
        a.WinnerId = winner.BidderId;
        await _db.SaveChangesAsync();

        var updated = await _db.Auctions.FindAsync(auction.Id);
        updated!.WinnerId.Should().Be(BuyerId1); // buyer1 bid 120, the highest
    }

    // ── Concurrency ───────────────────────────────────────────────────────────

    [Fact]
    public async Task Concurrent_bids_do_not_corrupt_state()
    {
        var auction = CreateAuction(startingBid: 100, increment: 1);

        // Fire 10 bids concurrently. Because of LockTable, they will serialise.
        // Exactly one per unique amount will win; some will fail validation.
        var tasks = Enumerable.Range(0, 10).Select(i =>
            _bidService.PlaceAsync(auction.Id, BuyerId1, new PlaceBidRequest(100 + i))
                .ContinueWith(t => t.Exception == null ? 1 : 0));

        var results = await Task.WhenAll(tasks);
        var successCount = results.Sum();

        var updated = await _db.Auctions
            .AsNoTracking()
            .FirstAsync(a => a.Id == auction.Id);

        // BidCount must equal the number of accepted bids
        updated.BidCount.Should().Be(successCount);

        // Current bid must be consistent with bid count
        var allBids = await _db.Bids.Where(b => b.AuctionId == auction.Id).ToListAsync();
        allBids.Count.Should().Be(successCount);

        // No two bids can both be "winning"
        // i.e. currentBid == the highest bid in the table
        updated.CurrentBid.Should().Be(allBids.Max(b => b.Amount));
    }

    [Fact]
    public async Task Two_simultaneous_bids_cannot_both_be_accepted_as_highest()
    {
        // Specific regression: two buyers bid the same amount simultaneously.
        var auction = CreateAuction(startingBid: 100, increment: 10);

        var t1 = _bidService.PlaceAsync(auction.Id, BuyerId1, new PlaceBidRequest(100));
        var t2 = _bidService.PlaceAsync(auction.Id, BuyerId2, new PlaceBidRequest(100));

        var results = await Task.WhenAll(
            t1.ContinueWith(t => t.Exception is null),
            t2.ContinueWith(t => t.Exception is null));

        // At most one can succeed at the same amount
        results.Count(ok => ok).Should().BeLessOrEqualTo(1);
    }

    public void Dispose() => _db.Dispose();
}
