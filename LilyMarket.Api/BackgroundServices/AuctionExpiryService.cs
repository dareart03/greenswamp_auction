using LilyMarket.Api.Domain;
using LilyMarket.Api.Features.Notifications;
using LilyMarket.Api.Hubs;
using LilyMarket.Api.Infrastructure;
using Microsoft.AspNetCore.SignalR;
using Microsoft.EntityFrameworkCore;

namespace LilyMarket.Api.BackgroundServices;

/// <summary>
/// Runs every 30 seconds.
/// Responsibilities:
///   1. Expire auctions whose endTime has passed → pick winner, broadcast.
///   2. Warn bidders when auction is ending in ≤ 5 min (fires once).
/// </summary>
public class AuctionExpiryService : BackgroundService
{
    private readonly IServiceScopeFactory _scopeFactory;
    private readonly IHubContext<AuctionHub> _hub;
    private readonly ILogger<AuctionExpiryService> _logger;
    private readonly HashSet<int> _warnedAuctions = new();

    private static readonly TimeSpan Interval = TimeSpan.FromSeconds(30);
    private static readonly TimeSpan WarnWindow = TimeSpan.FromMinutes(5);

    public AuctionExpiryService(
        IServiceScopeFactory scopeFactory,
        IHubContext<AuctionHub> hub,
        ILogger<AuctionExpiryService> logger)
    {
        _scopeFactory = scopeFactory;
        _hub = hub;
        _logger = logger;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        _logger.LogInformation("AuctionExpiryService started.");

        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await TickAsync(stoppingToken);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error in AuctionExpiryService tick.");
            }

            await Task.Delay(Interval, stoppingToken);
        }
    }

    private async Task TickAsync(CancellationToken ct)
    {
        using var scope = _scopeFactory.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var notifications = scope.ServiceProvider.GetRequiredService<NotificationService>();

        var now = DateTime.UtcNow;

        // ── 1. Expire overdue active auctions ─────────────────────────────────
        var expired = await db.Auctions
            .Include(a => a.Bids)
            .Where(a => a.Status == AuctionStatus.Active && a.EndTime <= now.ToUniversalTime())
            .ToListAsync(ct);

        foreach (var auction in expired)
        {
            auction.Status = AuctionStatus.Ended;

            var winningBid = auction.Bids
                .OrderByDescending(b => b.Amount)
                .FirstOrDefault();

            if (winningBid != null)
                auction.WinnerId = winningBid.BidderId;

            _logger.LogInformation(
                "Auction {Id} '{Title}' ended. Winner: {Winner}, FinalBid: {Bid}",
                auction.Id, auction.Title,
                auction.WinnerId?.ToString() ?? "none",
                auction.CurrentBid);
        }

        if (expired.Count > 0)
            await db.SaveChangesAsync(ct);

        // Broadcast and notify after saving
        foreach (var auction in expired)
        {
            await _hub.Clients.Group($"auction-{auction.Id}")
                .SendAsync("AuctionEnded", new
                {
                    auctionId = auction.Id,
                    winnerId = auction.WinnerId,
                    finalBid = auction.CurrentBid
                }, ct);

            await notifications.OnAuctionEndedAsync(auction);
        }

        // ── 2. Ending-soon warnings ───────────────────────────────────────────
        var endingSoon = await db.Auctions
            .Include(a => a.Bids)
            .Where(a =>
                a.Status == AuctionStatus.Active &&
                a.EndTime > now &&
                a.EndTime <= now.Add(WarnWindow))
            .ToListAsync(ct);

        foreach (var auction in endingSoon)
        {
            if (_warnedAuctions.Contains(auction.Id)) continue;
            _warnedAuctions.Add(auction.Id);

            // Warn all unique bidders on this auction + the seller
            var bidderIds = auction.Bids.Select(b => b.BidderId).Distinct().ToList();
            var allIds = bidderIds.Append(auction.SellerId).Distinct().ToList();

            await notifications.OnEndingSoonAsync(auction.Id, auction.Title, allIds);

            _logger.LogInformation(
                "Ending-soon warning sent for auction {Id} to {Count} users",
                auction.Id, allIds.Count);
        }
    }
}
