using LilyMarket.Api.Domain;
using LilyMarket.Api.Infrastructure;
using LilyMarket.Api.Hubs;
using Microsoft.AspNetCore.SignalR;
using Microsoft.EntityFrameworkCore;

namespace LilyMarket.Api.Features.Auctions;

// ── DTOs ─────────────────────────────────────────────────────────────────────

public record CreateAuctionRequest(
    string Title,
    string Description,
    string Category,
    string Condition,
    string PickupLocation,
    string? ImageUrl,
    decimal StartingBid,
    decimal MinimumIncrement,
    decimal? BuyNowPrice,
    DateTime EndTime);

public record UpdateAuctionRequest(
    string? Title,
    string? Description,
    string? Category,
    string? Condition,
    string? PickupLocation,
    string? ImageUrl,
    decimal? BuyNowPrice,
    DateTime? EndTime);

public record AuctionSummaryDto(
    int Id,
    string Title,
    string Category,
    string Condition,
    string? ImageUrl,
    decimal CurrentBid,
    decimal? BuyNowPrice,
    int BidCount,
    DateTime EndTime,
    string Status,
    string SellerUsername);

public record AuctionDetailDto(
    int Id,
    string Title,
    string Description,
    string Category,
    string Condition,
    string PickupLocation,
    string? ImageUrl,
    decimal StartingBid,
    decimal MinimumIncrement,
    decimal? BuyNowPrice,
    decimal CurrentBid,
    int BidCount,
    int ViewerCount,
    string? HighestBidderUsername,
    DateTime EndTime,
    DateTime CreatedAt,
    string Status,
    int SellerId,
    string SellerUsername,
    string SellerEmail,
    int? WinnerId,
    string? WinnerUsername);

public record PagedResult<T>(IReadOnlyList<T> Items, int Total, int Page, int PageSize);

// ── Service ──────────────────────────────────────────────────────────────────

public class AuctionService
{
    private readonly AppDbContext _db;
    private readonly IHubContext<AuctionHub> _hub;
    private readonly ILogger<AuctionService> _logger;

    public AuctionService(AppDbContext db, IHubContext<AuctionHub> hub, ILogger<AuctionService> logger)
    {
        _db = db;
        _hub = hub;
        _logger = logger;
    }

    public async Task<PagedResult<AuctionSummaryDto>> ListAsync(
        string? sort, string? category, string? search, int page, int pageSize)
    {
        pageSize = Math.Clamp(pageSize, 1, 50);
        page = Math.Max(1, page);

        var q = _db.Auctions
            .Include(a => a.Seller)
            .Where(a => a.Status != AuctionStatus.Canceled);

        if (!string.IsNullOrWhiteSpace(category))
            q = q.Where(a => a.Category == category);

        if (!string.IsNullOrWhiteSpace(search))
            q = q.Where(a => a.Title.Contains(search) || a.Description.Contains(search));

        q = sort switch
        {
            "newest" => q.OrderByDescending(a => a.CreatedAt),
            "price_asc" => q.OrderBy(a => a.CurrentBid),
            "price_desc" => q.OrderByDescending(a => a.CurrentBid),
            "most_bids" => q.OrderByDescending(a => a.BidCount),
            _ => q.OrderBy(a => a.Status == AuctionStatus.Active ? 0 : 1)
                             .ThenBy(a => a.EndTime)  // ending_soon default
        };

        var total = await q.CountAsync();
        var items = await q
            .Skip((page - 1) * pageSize)
            .Take(pageSize)
            .Select(a => ToSummary(a))
            .ToListAsync();

        return new PagedResult<AuctionSummaryDto>(items, total, page, pageSize);
    }

    public async Task<AuctionDetailDto?> GetAsync(int id)
    {
        var a = await _db.Auctions
            .Include(a => a.Seller)
            .Include(a => a.Winner)
            .FirstOrDefaultAsync(a => a.Id == id);
        if (a == null) return null;

        string? highestBidderUsername = null;
        if (a.BidCount > 0)
        {
            highestBidderUsername = await _db.Bids
                .Where(b => b.AuctionId == id)
                .Include(b => b.Bidder)
                .OrderByDescending(b => b.Amount)
                .Select(b => b.Bidder.Username)
                .FirstOrDefaultAsync();
        }

        var viewerCount = AuctionHub.GetViewerCount(id);
        return ToDetail(a, viewerCount, highestBidderUsername);
    }

    public async Task<AuctionDetailDto> CreateAsync(int sellerId, CreateAuctionRequest req)
    {
        if (req.EndTime <= DateTime.UtcNow)
            throw new ArgumentException("End time must be in the future.");
        if (req.StartingBid <= 0)
            throw new ArgumentException("Starting bid must be positive.");
        if (req.MinimumIncrement <= 0)
            throw new ArgumentException("Minimum increment must be positive.");
        if (req.BuyNowPrice.HasValue && req.BuyNowPrice <= req.StartingBid)
            throw new ArgumentException("Buy-now price must exceed the starting bid.");

        var auction = new Auction
        {
            Title = req.Title,
            Description = req.Description,
            Category = req.Category,
            Condition = req.Condition,
            PickupLocation = req.PickupLocation,
            ImageUrl = req.ImageUrl,
            StartingBid = req.StartingBid,
            MinimumIncrement = req.MinimumIncrement,
            BuyNowPrice = req.BuyNowPrice,
            CurrentBid = req.StartingBid,
            EndTime = req.EndTime,
            SellerId = sellerId
        };

        _db.Auctions.Add(auction);
        await _db.SaveChangesAsync();
        await _db.Entry(auction).Reference(a => a.Seller).LoadAsync();

        _logger.LogInformation("Auction {Id} '{Title}' created by user {SellerId}", auction.Id, auction.Title, sellerId);
        return ToDetail(auction, 0, null);
    }

    public async Task<AuctionDetailDto> UpdateAsync(int auctionId, int sellerId, UpdateAuctionRequest req)
    {
        var auction = await _db.Auctions.Include(a => a.Seller)
            .FirstOrDefaultAsync(a => a.Id == auctionId)
            ?? throw new KeyNotFoundException("Auction not found.");

        if (auction.SellerId != sellerId)
            throw new UnauthorizedAccessException("Only the seller can edit this auction.");
        if (auction.Status != AuctionStatus.Active)
            throw new InvalidOperationException("Cannot edit a non-active auction.");
        if (auction.BidCount > 0)
            throw new InvalidOperationException("Cannot edit an auction that already has bids.");

        if (req.Title != null) auction.Title = req.Title;
        if (req.Description != null) auction.Description = req.Description;
        if (req.Category != null) auction.Category = req.Category;
        if (req.Condition != null) auction.Condition = req.Condition;
        if (req.PickupLocation != null) auction.PickupLocation = req.PickupLocation;
        if (req.ImageUrl != null) auction.ImageUrl = req.ImageUrl;
        if (req.BuyNowPrice.HasValue) auction.BuyNowPrice = req.BuyNowPrice;
        if (req.EndTime.HasValue)
        {
            if (req.EndTime.Value <= DateTime.UtcNow)
                throw new ArgumentException("End time must be in the future.");
            auction.EndTime = req.EndTime.Value;
        }

        await _db.SaveChangesAsync();
        return ToDetail(auction, AuctionHub.GetViewerCount(auctionId), null);
    }

    public async Task CancelAsync(int auctionId, int sellerId)
    {
        var auction = await _db.Auctions.FindAsync(auctionId)
            ?? throw new KeyNotFoundException("Auction not found.");

        if (auction.SellerId != sellerId)
            throw new UnauthorizedAccessException("Only the seller can cancel this auction.");
        if (auction.Status != AuctionStatus.Active)
            throw new InvalidOperationException("Cannot cancel a non-active auction.");
        if (auction.BidCount > 0)
            throw new InvalidOperationException("Cannot cancel an auction that already has bids.");

        auction.Status = AuctionStatus.Canceled;
        await _db.SaveChangesAsync();

        await _hub.Clients.Group($"auction-{auctionId}")
            .SendAsync("AuctionCanceled", new { auctionId });

        _logger.LogInformation("Auction {Id} canceled by seller {SellerId}", auctionId, sellerId);
    }

    public async Task ConfirmAsync(int auctionId, int userId)
    {
        var auction = await _db.Auctions.FindAsync(auctionId)
            ?? throw new KeyNotFoundException("Auction not found.");

        if (auction.Status != AuctionStatus.Ended)
            throw new InvalidOperationException("Only ended auctions can be confirmed.");
        if (auction.WinnerId != userId)
            throw new UnauthorizedAccessException("Only the winner can confirm the deal.");

        auction.Status = AuctionStatus.Sold;
        await _db.SaveChangesAsync();

        _logger.LogInformation(
            "Auction {Id} '{Title}' confirmed as Sold by winner {UserId}",
            auctionId, auction.Title, userId);
    }

    // ── Helpers ───────────────────────────────────────────────────────────────

    internal static AuctionSummaryDto ToSummary(Auction a) => new(
        a.Id, a.Title, a.Category, a.Condition, a.ImageUrl,
        a.CurrentBid, a.BuyNowPrice, a.BidCount, a.EndTime,
        a.Status.ToString(), a.Seller.Username);

    internal static AuctionDetailDto ToDetail(Auction a, int viewerCount, string? highestBidderUsername) => new(
        a.Id, a.Title, a.Description, a.Category, a.Condition, a.PickupLocation,
        a.ImageUrl, a.StartingBid, a.MinimumIncrement, a.BuyNowPrice,
        a.CurrentBid, a.BidCount, viewerCount, highestBidderUsername,
        a.EndTime, a.CreatedAt, a.Status.ToString(),
        a.SellerId, a.Seller.Username, a.Seller.Email,
        a.WinnerId, a.Winner?.Username);
}