using System.Collections.Concurrent;
using System.Security.Claims;
using LilyMarket.Api.Infrastructure;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.SignalR;
using Microsoft.EntityFrameworkCore;

namespace LilyMarket.Api.Hubs;

/// <summary>
/// Real-time hub for auction events.
/// Client workflow:
///   1. Connect with JWT in query string: ?access_token=&lt;jwt&gt;
///   2. Call JoinAuction(auctionId) to subscribe to a specific auction feed.
///   3. Call LeaveAuction(auctionId) when navigating away.
///   4. Server pushes: BidPlaced, AuctionEnded, AuctionCanceled, Notification, ViewerCountUpdated.
/// On reconnect the client should call JoinAuction again — the server replies with
/// AuctionState so the UI can sync without polling.
/// </summary>
[Authorize]
public class AuctionHub : Hub
{
    private readonly ILogger<AuctionHub> _logger;
    private readonly IServiceScopeFactory _scopeFactory;

    // Maps connectionId → auctionId for cleanup on disconnect
    private static readonly ConcurrentDictionary<string, int> _connectionAuction = new();
    // Maps auctionId → viewer count
    private static readonly ConcurrentDictionary<int, int> _viewerCounts = new();

    public AuctionHub(ILogger<AuctionHub> logger, IServiceScopeFactory scopeFactory)
    {
        _logger = logger;
        _scopeFactory = scopeFactory;
    }

    public override async Task OnConnectedAsync()
    {
        var userId = UserId();
        await Groups.AddToGroupAsync(Context.ConnectionId, $"user-{userId}");
        _logger.LogDebug("User {UserId} connected (connection {ConnId})", userId, Context.ConnectionId);
        await base.OnConnectedAsync();
    }

    public override async Task OnDisconnectedAsync(Exception? exception)
    {
        if (_connectionAuction.TryRemove(Context.ConnectionId, out var auctionId))
        {
            var newCount = _viewerCounts.AddOrUpdate(auctionId, 0, (_, c) => Math.Max(0, c - 1));
            await Clients.Group($"auction-{auctionId}")
                .SendAsync("ViewerCountUpdated", new { auctionId, viewerCount = newCount });
        }

        _logger.LogDebug("User {UserId} disconnected", UserId());
        await base.OnDisconnectedAsync(exception);
    }

    /// <summary>
    /// Subscribe to live updates for an auction room.
    /// Always sends AuctionState back to the caller so the client can sync
    /// after a reconnect without needing a separate REST call.
    /// </summary>
    public async Task JoinAuction(int auctionId)
    {
        // Leave previous room if switching auctions
        if (_connectionAuction.TryGetValue(Context.ConnectionId, out var prevId) && prevId != auctionId)
            await LeaveAuction(prevId);

        await Groups.AddToGroupAsync(Context.ConnectionId, $"auction-{auctionId}");
        _connectionAuction[Context.ConnectionId] = auctionId;
        var viewerCount = _viewerCounts.AddOrUpdate(auctionId, 1, (_, c) => c + 1);

        // Broadcast updated viewer count to everyone in the room
        await Clients.Group($"auction-{auctionId}")
            .SendAsync("ViewerCountUpdated", new { auctionId, viewerCount });

        // Send current auction state back to the caller only (for reconnect sync)
        using var scope = _scopeFactory.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var auction = await db.Auctions
            .AsNoTracking()
            .FirstOrDefaultAsync(a => a.Id == auctionId);

        if (auction != null)
        {
            await Clients.Caller.SendAsync("AuctionState", new
            {
                auctionId,
                currentBid = auction.CurrentBid,
                bidCount = auction.BidCount,
                status = auction.Status.ToString(),
                endTime = auction.EndTime,
                viewerCount
            });
        }

        _logger.LogDebug("User {UserId} joined auction {AuctionId} (viewers: {Count})",
            UserId(), auctionId, viewerCount);
    }

    /// <summary>Unsubscribe from an auction room.</summary>
    public async Task LeaveAuction(int auctionId)
    {
        await Groups.RemoveFromGroupAsync(Context.ConnectionId, $"auction-{auctionId}");
        _connectionAuction.TryRemove(Context.ConnectionId, out _);
        var newCount = _viewerCounts.AddOrUpdate(auctionId, 0, (_, c) => Math.Max(0, c - 1));

        await Clients.Group($"auction-{auctionId}")
            .SendAsync("ViewerCountUpdated", new { auctionId, viewerCount = newCount });
    }

    /// <summary>Get current viewer count for an auction (used by REST API).</summary>
    public static int GetViewerCount(int auctionId) =>
        _viewerCounts.TryGetValue(auctionId, out var count) ? count : 0;

    private int UserId() => int.Parse(
        Context.User?.FindFirstValue(ClaimTypes.NameIdentifier)
        ?? Context.User?.FindFirstValue(System.IdentityModel.Tokens.Jwt.JwtRegisteredClaimNames.Sub)
        ?? "0");
}