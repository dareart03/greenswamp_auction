using LilyMarket.Api.Domain;
using LilyMarket.Api.Features.Notifications;
using LilyMarket.Api.Hubs;
using LilyMarket.Api.Infrastructure;
using Microsoft.AspNetCore.SignalR;
using Microsoft.EntityFrameworkCore;

namespace LilyMarket.Api.Features.Bids;

public record PlaceBidRequest(decimal Amount);

public record BidDto(int Id, decimal Amount, DateTime PlacedAt, int BidderId, string BidderUsername);

public record BidPlacedEvent(
    int AuctionId,
    decimal NewCurrentBid,
    int BidCount,
    BidDto LatestBid,
    bool AuctionClosed,
    string? WinnerUsername);

public class BidService
{
    private readonly AppDbContext _db;
    private readonly IHubContext<AuctionHub> _hub;
    private readonly NotificationService _notifications;
    private readonly ILogger<BidService> _logger;

    // Per-auction locks prevent concurrent bid corruption without a global lock.
    private static readonly LockTable _locks = new();

    public BidService(
        AppDbContext db,
        IHubContext<AuctionHub> hub,
        NotificationService notifications,
        ILogger<BidService> logger)
    {
        _db = db;
        _hub = hub;
        _notifications = notifications;
        _logger = logger;
    }

    public async Task<BidDto> PlaceAsync(int auctionId, int bidderId, PlaceBidRequest req)
    {
        // Acquire per-auction semaphore so concurrent requests queue up
        using var handle = await _locks.AcquireAsync(auctionId);

        var auction = await _db.Auctions
            .Include(a => a.Seller)
            .FirstOrDefaultAsync(a => a.Id == auctionId)
            ?? throw new KeyNotFoundException("Auction not found.");

        var now = DateTime.UtcNow;
        var outcome = BidValidator.Validate(auction, bidderId, req.Amount, now);

        switch (outcome.Result)
        {
            case BidValidator.ValidationResult.AuctionNotActive:
            case BidValidator.ValidationResult.AuctionExpired:
            case BidValidator.ValidationResult.SellerCannotBid:
            case BidValidator.ValidationResult.BelowMinimum:
                throw new InvalidOperationException(outcome.Error);
        }

        // Find the previous highest bidder (for "outbid" notification)
        var previousHighBid = await _db.Bids
            .Where(b => b.AuctionId == auctionId)
            .OrderByDescending(b => b.Amount)
            .FirstOrDefaultAsync();

        // Record the bid
        var bid = new Bid
        {
            AuctionId = auctionId,
            BidderId = bidderId,
            Amount = req.Amount,
            PlacedAt = now
        };
        _db.Bids.Add(bid);

        auction.CurrentBid = req.Amount;
        auction.BidCount++;

        bool auctionClosed = false;
        string? winnerUsername = null;

        if (outcome.Result == BidValidator.ValidationResult.BuyNowTriggered)
        {
            auction.Status = AuctionStatus.Ended;
            auction.WinnerId = bidderId;
            auctionClosed = true;
            _logger.LogInformation(
                "Auction {Id} closed immediately via buy-now. Winner: {BidderId}, Amount: {Amount}",
                auctionId, bidderId, req.Amount);
        }

        await _db.SaveChangesAsync();

        // Eager-load bidder for DTO
        await _db.Entry(bid).Reference(b => b.Bidder).LoadAsync();

        var bidDto = ToDto(bid);

        // If buy-now closed the auction, load winner username
        if (auctionClosed)
        {
            await _db.Entry(auction).Reference(a => a.Winner).LoadAsync();
            winnerUsername = auction.Winner?.Username;
        }

        _logger.LogInformation(
            "Bid placed on auction {AuctionId}: user {BidderId} bid {Amount}",
            auctionId, bidderId, req.Amount);

        // Broadcast via SignalR to all subscribers of this auction
        var evt = new BidPlacedEvent(
            auctionId, auction.CurrentBid, auction.BidCount,
            bidDto, auctionClosed, winnerUsername);

        await _hub.Clients.Group($"auction-{auctionId}")
            .SendAsync("BidPlaced", evt);

        // Send notifications (fire-and-forget, non-blocking)
        _ = _notifications.OnBidPlacedAsync(auction, bid, previousHighBid?.BidderId);

        return bidDto;
    }

    public async Task<IReadOnlyList<BidDto>> GetBidsAsync(int auctionId)
    {
        return await _db.Bids
            .Include(b => b.Bidder)
            .Where(b => b.AuctionId == auctionId)
            .OrderByDescending(b => b.Amount)
            .Select(b => ToDto(b))
            .ToListAsync();
    }

    private static BidDto ToDto(Bid b) =>
        new(b.Id, b.Amount, b.PlacedAt, b.BidderId, b.Bidder.Username);
}

/// <summary>
/// Provides per-key SemaphoreSlim instances so concurrent bids on the same
/// auction serialise without blocking other auctions.
/// </summary>
internal sealed class LockTable
{
    private readonly Dictionary<int, SemaphoreSlim> _sems = new();
    private readonly object _sync = new();

    public async Task<IDisposable> AcquireAsync(int key)
    {
        SemaphoreSlim sem;
        lock (_sync)
        {
            if (!_sems.TryGetValue(key, out sem!))
                _sems[key] = sem = new SemaphoreSlim(1, 1);
        }
        await sem.WaitAsync();
        return new Handle(sem);
    }

    private sealed class Handle : IDisposable
    {
        private readonly SemaphoreSlim _sem;
        public Handle(SemaphoreSlim sem) => _sem = sem;
        public void Dispose() => _sem.Release();
    }
}
