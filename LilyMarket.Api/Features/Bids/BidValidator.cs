using LilyMarket.Api.Domain;

namespace LilyMarket.Api.Features.Bids;

/// <summary>
/// Pure domain logic for validating bids.
/// No infrastructure dependencies — fast and easily unit-testable.
/// </summary>
public static class BidValidator
{
    public enum ValidationResult
    {
        Ok,
        AuctionNotActive,
        AuctionExpired,
        SellerCannotBid,
        BelowMinimum,
        BuyNowTriggered   // not an error — signals immediate close
    }

    public record ValidationOutcome(ValidationResult Result, string? Error = null);

    /// <param name="auction">The auction being bid on.</param>
    /// <param name="bidderId">ID of the user placing the bid.</param>
    /// <param name="amount">The proposed bid amount.</param>
    /// <param name="serverNow">Server UTC time (injected for testability).</param>
    public static ValidationOutcome Validate(
        Auction auction, int bidderId, decimal amount, DateTime serverNow)
    {
        if (auction.Status != AuctionStatus.Active)
            return new(ValidationResult.AuctionNotActive, "Auction is not active.");

        if (serverNow.ToUniversalTime() >= DateTime.SpecifyKind(auction.EndTime, DateTimeKind.Utc))
            return new(ValidationResult.AuctionExpired, "Auction has already ended.");

        if (auction.SellerId == bidderId)
            return new(ValidationResult.SellerCannotBid, "Sellers cannot bid on their own auctions.");

        var minimumAllowed = auction.BidCount == 0
            ? auction.StartingBid
            : auction.CurrentBid + auction.MinimumIncrement;

        if (amount < minimumAllowed)
            return new(ValidationResult.BelowMinimum,
                $"Bid must be at least {minimumAllowed:F2} (current: {auction.CurrentBid:F2}, increment: {auction.MinimumIncrement:F2}).");

        if (auction.BuyNowPrice.HasValue && amount >= auction.BuyNowPrice.Value)
            return new(ValidationResult.BuyNowTriggered);

        return new(ValidationResult.Ok);
    }

    public static decimal NextMinimum(Auction auction) =>
        auction.BidCount == 0
            ? auction.StartingBid
            : auction.CurrentBid + auction.MinimumIncrement;
}
