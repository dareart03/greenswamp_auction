using LilyMarket.Api.Domain;
using LilyMarket.Api.Hubs;
using LilyMarket.Api.Infrastructure;
using Microsoft.AspNetCore.SignalR;
using Microsoft.EntityFrameworkCore;

namespace LilyMarket.Api.Features.Notifications;

/// <summary>
/// Queries and read-model for notifications.
/// All write logic lives in NotificationService.
/// </summary>
public record NotificationDto(int Id, string Type, string Message, bool IsRead, int? AuctionId, DateTime CreatedAt);

public class NotificationQueryService
{
    private readonly AppDbContext _db;
    public NotificationQueryService(AppDbContext db) => _db = db;

    public async Task<IReadOnlyList<NotificationDto>> GetForUserAsync(int userId)
    {
        return await _db.Notifications
            .Where(n => n.UserId == userId)
            .OrderByDescending(n => n.CreatedAt)
            .Take(50)
            .Select(n => new NotificationDto(n.Id, n.Type, n.Message, n.IsRead, n.AuctionId, n.CreatedAt))
            .ToListAsync();
    }

    public async Task MarkAllReadAsync(int userId)
    {
        await _db.Notifications
            .Where(n => n.UserId == userId && !n.IsRead)
            .ExecuteUpdateAsync(s => s.SetProperty(n => n.IsRead, true));
    }
}

public class NotificationService
{
    private readonly IServiceScopeFactory _scopeFactory;
    private readonly IHubContext<AuctionHub> _hub;
    private readonly ILogger<NotificationService> _logger;

    public NotificationService(
        IServiceScopeFactory scopeFactory,
        IHubContext<AuctionHub> hub,
        ILogger<NotificationService> logger)
    {
        _scopeFactory = scopeFactory;
        _hub = hub;
        _logger = logger;
    }

    public async Task OnBidPlacedAsync(Auction auction, Bid newBid, int? previousHighBidderId)
    {
        using var scope = _scopeFactory.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();

        await SaveAndPushAsync(db, newBid.BidderId, "BidAccepted",
            $"Your bid of ${newBid.Amount:F2} on \"{auction.Title}\" was accepted. You're the highest bidder!",
            auction.Id);

        if (previousHighBidderId.HasValue && previousHighBidderId != newBid.BidderId)
        {
            await SaveAndPushAsync(db, previousHighBidderId.Value, "Outbid",
                $"You've been outbid on \"{auction.Title}\". New highest bid: ${newBid.Amount:F2}.",
                auction.Id);
        }
    }

    public async Task OnAuctionEndedAsync(Auction auction)
    {
        using var scope = _scopeFactory.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();

        if (auction.WinnerId.HasValue)
        {
            await SaveAndPushAsync(db, auction.WinnerId.Value, "Won",
                $"Congratulations! You won the auction for \"{auction.Title}\" with a bid of ${auction.CurrentBid:F2}.",
                auction.Id);
            await SaveAndPushAsync(db, auction.SellerId, "AuctionSold",
                $"Your auction \"{auction.Title}\" ended. Winning bid: ${auction.CurrentBid:F2}.",
                auction.Id);
        }
        else
        {
            await SaveAndPushAsync(db, auction.SellerId, "AuctionEndedNoBids",
                $"Your auction \"{auction.Title}\" ended with no bids.",
                auction.Id);
        }

        _logger.LogInformation("Notifications sent for ended auction {Id}", auction.Id);
    }

    public async Task OnEndingSoonAsync(int auctionId, string title, List<int> subscriberIds)
    {
        using var scope = _scopeFactory.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();

        foreach (var userId in subscriberIds)
        {
            await SaveAndPushAsync(db, userId, "EndingSoon",
                $"\"{title}\" is ending in less than 5 minutes!", auctionId);
        }
    }

    private async Task SaveAndPushAsync(
        AppDbContext db, int userId, string type, string message, int? auctionId)
    {
        var n = new Notification
        {
            UserId = userId,
            Type = type,
            Message = message,
            AuctionId = auctionId
        };
        db.Notifications.Add(n);
        await db.SaveChangesAsync();

        await _hub.Clients.Group($"user-{userId}")
            .SendAsync("Notification", new
            {
                n.Id,
                n.Type,
                n.Message,
                n.AuctionId,
                n.CreatedAt
            });
    }
}