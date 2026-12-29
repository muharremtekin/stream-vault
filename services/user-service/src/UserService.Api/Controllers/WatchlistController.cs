using MediatR;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using UserService.Api.Extensions;
using UserService.Application.Commands.AddToWatchlist;
using UserService.Application.Commands.RemoveFromWatchlist;
using UserService.Application.DTOs;
using UserService.Application.Queries.GetWatchlist;
using UserService.Domain.Enums;

namespace UserService.Api.Controllers;

[ApiController]
[Route("api/[controller]")]
[Authorize]
public class WatchlistController : ControllerBase
{
    private readonly IMediator _mediator;

    public WatchlistController(IMediator mediator)
    {
        _mediator = mediator;
    }

    /// <summary>
    /// Get all watchlist items for a profile.
    /// </summary>
    [HttpGet("profile/{profileId:guid}")]
    [ProducesResponseType(typeof(List<WatchlistItemDto>), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public async Task<IActionResult> GetWatchlist(
        Guid profileId,
        CancellationToken cancellationToken)
    {
        if (!User.TryGetUserId(out var userId))
        {
            return Unauthorized();
        }

        var query = new GetWatchlistQuery(userId, profileId);
        var result = await _mediator.Send(query, cancellationToken);
        return Ok(result);
    }

    /// <summary>
    /// Add an item to the watchlist.
    /// </summary>
    [HttpPost]
    [ProducesResponseType(typeof(WatchlistItemDto), StatusCodes.Status201Created)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public async Task<IActionResult> AddToWatchlist(
        [FromBody] AddToWatchlistRequest request,
        CancellationToken cancellationToken)
    {
        if (!User.TryGetUserId(out var userId))
        {
            return Unauthorized();
        }

        var command = new AddToWatchlistCommand(
            userId,
            request.ProfileId,
            request.ContentId,
            request.ContentType);

        var result = await _mediator.Send(command, cancellationToken);
        return CreatedAtAction(nameof(GetWatchlist), new { profileId = request.ProfileId }, result);
    }

    /// <summary>
    /// Remove an item from the watchlist.
    /// </summary>
    [HttpDelete("{id:guid}")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public async Task<IActionResult> RemoveFromWatchlist(
        Guid id,
        CancellationToken cancellationToken)
    {
        if (!User.TryGetUserId(out var userId))
        {
            return Unauthorized();
        }

        await _mediator.Send(new RemoveFromWatchlistCommand(userId, id), cancellationToken);
        return NoContent();
    }
}

public record AddToWatchlistRequest(
    Guid ProfileId,
    string ContentId,
    ContentType ContentType);
