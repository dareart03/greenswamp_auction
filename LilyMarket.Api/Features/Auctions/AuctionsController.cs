using System.Security.Claims;
using LilyMarket.Api.Features.Auctions;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace LilyMarket.Api.Features.Auctions;

[ApiController]
[Route("api/auctions")]
public class AuctionsController : ControllerBase
{
    private readonly AuctionService _svc;
    public AuctionsController(AuctionService svc) => _svc = svc;

    private int UserId => int.Parse(
        User.FindFirstValue(ClaimTypes.NameIdentifier)
        ?? User.FindFirstValue(System.IdentityModel.Tokens.Jwt.JwtRegisteredClaimNames.Sub)!);

    /// <summary>List active auctions with pagination, filtering and sorting.</summary>
    /// <param name="sort">ending_soon | newest | price_asc | price_desc</param>
    /// <param name="category">Optional category filter</param>
    /// <param name="search">Full-text search on title/description</param>
    /// <param name="page">Page number (1-based)</param>
    /// <param name="pageSize">Items per page (1-50)</param>
    [HttpGet]
    [ProducesResponseType(typeof(PagedResult<AuctionSummaryDto>), 200)]
    public async Task<IActionResult> List(
        [FromQuery] string? sort = "ending_soon",
        [FromQuery] string? category = null,
        [FromQuery] string? search = null,
        [FromQuery] int page = 1,
        [FromQuery] int pageSize = 20)
    {
        var result = await _svc.ListAsync(sort, category, search, page, pageSize);
        return Ok(result);
    }

    /// <summary>Get full auction details including bid history.</summary>
    [HttpGet("{id:int}")]
    [ProducesResponseType(typeof(AuctionDetailDto), 200)]
    [ProducesResponseType(404)]
    public async Task<IActionResult> Get(int id)
    {
        var dto = await _svc.GetAsync(id);
        return dto == null ? NotFound() : Ok(dto);
    }

    /// <summary>Create a new auction. Requires authentication.</summary>
    [HttpPost]
    [Authorize]
    [ProducesResponseType(typeof(AuctionDetailDto), 201)]
    [ProducesResponseType(400)]
    public async Task<IActionResult> Create([FromBody] CreateAuctionRequest req)
    {
        try
        {
            var dto = await _svc.CreateAsync(UserId, req);
            return CreatedAtAction(nameof(Get), new { id = dto.Id }, dto);
        }
        catch (ArgumentException ex) { return BadRequest(new { error = ex.Message }); }
    }

    /// <summary>Update auction metadata. Only seller, only before first bid.</summary>
    [HttpPatch("{id:int}")]
    [Authorize]
    [ProducesResponseType(typeof(AuctionDetailDto), 200)]
    [ProducesResponseType(400), ProducesResponseType(403), ProducesResponseType(404)]
    public async Task<IActionResult> Update(int id, [FromBody] UpdateAuctionRequest req)
    {
        try
        {
            var dto = await _svc.UpdateAsync(id, UserId, req);
            return Ok(dto);
        }
        catch (KeyNotFoundException) { return NotFound(); }
        catch (UnauthorizedAccessException ex) { return Forbid(); }
        catch (InvalidOperationException ex) { return BadRequest(new { error = ex.Message }); }
        catch (ArgumentException ex) { return BadRequest(new { error = ex.Message }); }
    }

    /// <summary>Cancel an auction. Only seller, only before first bid.</summary>
    [HttpDelete("{id:int}")]
    [Authorize]
    [ProducesResponseType(204)]
    [ProducesResponseType(400), ProducesResponseType(403), ProducesResponseType(404)]
    public async Task<IActionResult> Cancel(int id)
    {
        try
        {
            await _svc.CancelAsync(id, UserId);
            return NoContent();
        }
        catch (KeyNotFoundException) { return NotFound(); }
        catch (UnauthorizedAccessException) { return Forbid(); }
        catch (InvalidOperationException ex) { return BadRequest(new { error = ex.Message }); }
    }
    /// <summary>Winner confirms the deal — transitions auction to Sold.</summary>
    [HttpPost("{id:int}/confirm")]
    [Authorize]
    [ProducesResponseType(200)]
    [ProducesResponseType(400), ProducesResponseType(403), ProducesResponseType(404)]
    public async Task<IActionResult> Confirm(int id)
    {
        try
        {
            await _svc.ConfirmAsync(id, UserId);
            return Ok(new { message = "Auction marked as Sold." });
        }
        catch (KeyNotFoundException) { return NotFound(); }
        catch (UnauthorizedAccessException) { return Forbid(); }
        catch (InvalidOperationException ex) { return BadRequest(new { error = ex.Message }); }
    }
}
