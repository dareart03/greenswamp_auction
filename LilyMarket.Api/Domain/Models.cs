using System.ComponentModel.DataAnnotations;

namespace LilyMarket.Api.Domain;

public enum AuctionStatus { Active, Ended, Sold, Canceled }

public class User
{
    public int Id { get; set; }
    [Required, MaxLength(100)] public string Username { get; set; } = "";
    [Required, MaxLength(200)] public string Email { get; set; } = "";
    [Required] public string PasswordHash { get; set; } = "";
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;

    public ICollection<Auction> Auctions { get; set; } = new List<Auction>();
    public ICollection<Bid> Bids { get; set; } = new List<Bid>();
    public ICollection<Notification> Notifications { get; set; } = new List<Notification>();
}

public class Auction
{
    public int Id { get; set; }
    [Required, MaxLength(200)] public string Title { get; set; } = "";
    [MaxLength(2000)] public string Description { get; set; } = "";
    [MaxLength(100)] public string Category { get; set; } = "";
    /// <summary>Condition of the item: New, Like new, Good, Fair, Acceptable, etc.</summary>
    [MaxLength(50)] public string Condition { get; set; } = "";
    /// <summary>Where the buyer can pick up the item, e.g. "Main Library, 1st floor".</summary>
    [MaxLength(200)] public string PickupLocation { get; set; } = "";
    public string? ImageUrl { get; set; }

    public decimal StartingBid { get; set; }
    public decimal MinimumIncrement { get; set; }
    public decimal? BuyNowPrice { get; set; }
    public decimal CurrentBid { get; set; }
    public int BidCount { get; set; }

    public DateTime EndTime { get; set; }
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;

    public AuctionStatus Status { get; set; } = AuctionStatus.Active;

    public int SellerId { get; set; }
    public User Seller { get; set; } = null!;

    public int? WinnerId { get; set; }
    public User? Winner { get; set; }

    public ICollection<Bid> Bids { get; set; } = new List<Bid>();
}

public class Bid
{
    public int Id { get; set; }
    public decimal Amount { get; set; }
    public DateTime PlacedAt { get; set; } = DateTime.UtcNow;

    public int AuctionId { get; set; }
    public Auction Auction { get; set; } = null!;

    public int BidderId { get; set; }
    public User Bidder { get; set; } = null!;
}

public class Notification
{
    public int Id { get; set; }
    [Required, MaxLength(50)] public string Type { get; set; } = "";
    [Required, MaxLength(500)] public string Message { get; set; } = "";
    public bool IsRead { get; set; }
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    public int? AuctionId { get; set; }

    public int UserId { get; set; }
    public User User { get; set; } = null!;
}