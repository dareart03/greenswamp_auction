using System.Security.Claims;
using LilyMarket.Api.Features.Bids;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace LilyMarket.Api.Features.Bids;

[ApiController]
[Route("api/auctions/{auctionId:int}/bids")]
public class BidsController : ControllerBase
{
    private readonly BidService _svc;
    public BidsController(BidService svc) => _svc = svc;

    private int UserId => int.Parse(
        User.FindFirstValue(ClaimTypes.NameIdentifier)
        ?? User.FindFirstValue(System.IdentityModel.Tokens.Jwt.JwtRegisteredClaimNames.Sub)!);

    /// <summary>Get all bids for an auction, sorted highest first.</summary>
    [HttpGet]
    [ProducesResponseType(typeof(IReadOnlyList<BidDto>), 200)]
    public async Task<IActionResult> List(int auctionId)
    {
        var bids = await _svc.GetBidsAsync(auctionId);
        return Ok(bids);
    }

    /// <summary>
    /// Place a bid. Requires authentication.
    /// Server validates amount, timing and ownership server-side.
    /// </summary>
    [HttpPost]
    [Authorize]
    [ProducesResponseType(typeof(BidDto), 201)]
    [ProducesResponseType(400), ProducesResponseType(401), ProducesResponseType(404)]
    public async Task<IActionResult> Place(int auctionId, [FromBody] PlaceBidRequest req)
    {
        try
        {
            var dto = await _svc.PlaceAsync(auctionId, UserId, req);
            return StatusCode(201, dto);
        }
        catch (KeyNotFoundException) { return NotFound(); }
        catch (InvalidOperationException ex) { return BadRequest(new { error = ex.Message }); }
    }
}
