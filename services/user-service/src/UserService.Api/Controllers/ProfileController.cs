using MediatR;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using UserService.Api.Extensions;
using UserService.Application.Commands.CreateProfile;
using UserService.Application.Commands.DeleteProfile;
using UserService.Application.Commands.UpdateProfile;
using UserService.Application.DTOs;
using UserService.Application.Queries.GetUserProfiles;
using UserService.Domain.Enums;
using UserService.Domain.Exceptions;

namespace UserService.Api.Controllers;

[ApiController]
[Route("api/[controller]")]
[Authorize]
public class ProfileController : ControllerBase
{
    private readonly IMediator _mediator;

    public ProfileController(IMediator mediator)
    {
        _mediator = mediator;
    }

    /// <summary>
    /// Get all profiles for a user.
    /// </summary>
    [HttpGet("user/{userId:guid}")]
    [ProducesResponseType(typeof(List<ProfileDto>), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public async Task<IActionResult> GetUserProfiles(
        Guid userId,
        CancellationToken cancellationToken)
    {
        if (!User.TryGetUserId(out var currentUserId))
        {
            return Unauthorized();
        }

        if (userId != currentUserId)
        {
            throw new UserNotFoundException(userId);
        }

        var query = new GetUserProfilesQuery(userId);
        var result = await _mediator.Send(query, cancellationToken);
        return Ok(result);
    }

    /// <summary>
    /// Create a new profile for a user.
    /// </summary>
    [HttpPost]
    [ProducesResponseType(typeof(ProfileDto), StatusCodes.Status201Created)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    public async Task<IActionResult> CreateProfile(
        [FromBody] CreateProfileRequest request,
        CancellationToken cancellationToken)
    {
        if (!User.TryGetUserId(out var userId))
        {
            return Unauthorized();
        }

        var command = new CreateProfileCommand(
            userId,
            request.Name,
            request.Icon,
            request.IsKids);

        var result = await _mediator.Send(command, cancellationToken);
        return CreatedAtAction(nameof(GetUserProfiles), new { userId }, result);
    }

    /// <summary>
    /// Update a profile of the current user.
    /// </summary>
    [HttpPut("{id:guid}")]
    [ProducesResponseType(typeof(ProfileDto), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public async Task<IActionResult> UpdateProfile(
        Guid id,
        [FromBody] UpdateProfileRequest request,
        CancellationToken cancellationToken)
    {
        if (!User.TryGetUserId(out var userId))
        {
            return Unauthorized();
        }

        var command = new UpdateProfileCommand(
            userId,
            id,
            request.Name,
            request.Icon,
            request.IsKids);

        var result = await _mediator.Send(command, cancellationToken);
        return Ok(result);
    }

    /// <summary>
    /// Delete a profile of the current user, including its watchlist.
    /// </summary>
    [HttpDelete("{id:guid}")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public async Task<IActionResult> DeleteProfile(
        Guid id,
        CancellationToken cancellationToken)
    {
        if (!User.TryGetUserId(out var userId))
        {
            return Unauthorized();
        }

        await _mediator.Send(new DeleteProfileCommand(userId, id), cancellationToken);
        return NoContent();
    }
}

public record CreateProfileRequest(
    string Name,
    ProfileIcon Icon,
    bool IsKids);

public record UpdateProfileRequest(
    string Name,
    ProfileIcon Icon,
    bool IsKids);
