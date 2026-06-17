using FluentAssertions;
using LilyMarket.Api.Domain;
using LilyMarket.Api.Features.Bids;
using Xunit;
using static LilyMarket.Api.Features.Bids.BidValidator;

namespace LilyMarket.Tests;

/// <summary>
/// Pure unit tests for BidValidator.
/// No I/O, no database — fast and exhaustive.
/// </summary>
public class BidValidatorTests
{
    private static Auction MakeAuction(
        AuctionStatus status = AuctionStatus.Active,
        decimal startingBid = 100m,
        decimal increment = 10m,
        decimal currentBid = 100m,
        int bidCount = 0,
        decimal? buyNow = null,
        int sellerId = 1,
        DateTime? endTime = null) => new()
    {
        Id = 1,
        SellerId = sellerId,
        Status = status,
        StartingBid = startingBid,
        MinimumIncrement = increment,
        CurrentBid = currentBid,
        BidCount = bidCount,
        BuyNowPrice = buyNow,
        EndTime = endTime ?? DateTime.UtcNow.AddHours(1)
    };

    private static readonly DateTime Now = DateTime.UtcNow;

    // ── Happy path ────────────────────────────────────────────────────────────

    [Fact]
    public void Valid_first_bid_at_starting_price_is_accepted()
    {
        var auction = MakeAuction(bidCount: 0, startingBid: 100m);
        var outcome = Validate(auction, bidderId: 2, amount: 100m, Now);
        outcome.Result.Should().Be(ValidationResult.Ok);
    }

    [Fact]
    public void Valid_subsequent_bid_above_minimum_is_accepted()
    {
        var auction = MakeAuction(bidCount: 3, currentBid: 200m, increment: 10m);
        var outcome = Validate(auction, bidderId: 2, amount: 210m, Now);
        outcome.Result.Should().Be(ValidationResult.Ok);
    }

    // ── Rejection cases ───────────────────────────────────────────────────────

    [Fact]
    public void Bid_on_ended_auction_is_rejected()
    {
        var auction = MakeAuction(status: AuctionStatus.Ended);
        var outcome = Validate(auction, bidderId: 2, amount: 150m, Now);
        outcome.Result.Should().Be(ValidationResult.AuctionNotActive);
    }

    [Fact]
    public void Bid_on_canceled_auction_is_rejected()
    {
        var auction = MakeAuction(status: AuctionStatus.Canceled);
        var outcome = Validate(auction, bidderId: 2, amount: 150m, Now);
        outcome.Result.Should().Be(ValidationResult.AuctionNotActive);
    }

    [Fact]
    public void Bid_after_end_time_is_rejected_using_server_time()
    {
        var auction = MakeAuction(endTime: DateTime.UtcNow.AddHours(-1)); // expired
        var outcome = Validate(auction, bidderId: 2, amount: 150m, serverNow: DateTime.UtcNow);
        outcome.Result.Should().Be(ValidationResult.AuctionExpired);
    }

    [Fact]
    public void Seller_cannot_bid_on_own_auction()
    {
        var auction = MakeAuction(sellerId: 5);
        var outcome = Validate(auction, bidderId: 5, amount: 150m, Now);
        outcome.Result.Should().Be(ValidationResult.SellerCannotBid);
    }

    [Fact]
    public void Bid_below_starting_price_is_rejected()
    {
        var auction = MakeAuction(bidCount: 0, startingBid: 100m);
        var outcome = Validate(auction, bidderId: 2, amount: 50m, Now);
        outcome.Result.Should().Be(ValidationResult.BelowMinimum);
    }

    [Fact]
    public void Bid_below_minimum_increment_is_rejected()
    {
        var auction = MakeAuction(bidCount: 2, currentBid: 200m, increment: 10m);
        // minimum allowed = 210, bidding 205 should fail
        var outcome = Validate(auction, bidderId: 2, amount: 205m, Now);
        outcome.Result.Should().Be(ValidationResult.BelowMinimum);
        outcome.Error.Should().Contain("210");
    }

    [Fact]
    public void Bid_exactly_at_minimum_increment_is_accepted()
    {
        var auction = MakeAuction(bidCount: 1, currentBid: 200m, increment: 10m);
        var outcome = Validate(auction, bidderId: 2, amount: 210m, Now);
        outcome.Result.Should().Be(ValidationResult.Ok);
    }

    // ── Buy-now ───────────────────────────────────────────────────────────────

    [Fact]
    public void Bid_reaching_buy_now_price_triggers_immediate_close()
    {
        var auction = MakeAuction(bidCount: 1, currentBid: 200m, increment: 10m, buyNow: 500m);
        var outcome = Validate(auction, bidderId: 2, amount: 500m, Now);
        outcome.Result.Should().Be(ValidationResult.BuyNowTriggered);
    }

    [Fact]
    public void Bid_exceeding_buy_now_price_also_triggers_close()
    {
        var auction = MakeAuction(bidCount: 0, currentBid: 100m, buyNow: 300m);
        var outcome = Validate(auction, bidderId: 2, amount: 400m, Now);
        outcome.Result.Should().Be(ValidationResult.BuyNowTriggered);
    }

    [Fact]
    public void Bid_below_buy_now_price_is_treated_normally()
    {
        var auction = MakeAuction(bidCount: 1, currentBid: 200m, increment: 10m, buyNow: 500m);
        var outcome = Validate(auction, bidderId: 2, amount: 250m, Now);
        outcome.Result.Should().Be(ValidationResult.Ok);
    }

    // ── NextMinimum helper ────────────────────────────────────────────────────

    [Fact]
    public void NextMinimum_returns_starting_bid_when_no_bids_yet()
    {
        var auction = MakeAuction(bidCount: 0, startingBid: 100m);
        NextMinimum(auction).Should().Be(100m);
    }

    [Fact]
    public void NextMinimum_returns_current_plus_increment_when_bids_exist()
    {
        var auction = MakeAuction(bidCount: 3, currentBid: 250m, increment: 25m);
        NextMinimum(auction).Should().Be(275m);
    }
}
