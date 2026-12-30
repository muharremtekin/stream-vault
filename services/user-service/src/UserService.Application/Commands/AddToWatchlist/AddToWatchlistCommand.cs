using MediatR;
using UserService.Application.DTOs;
using UserService.Domain.Enums;

namespace UserService.Application.Commands.AddToWatchlist;

public record AddToWatchlistCommand(
    Guid UserId,
    Guid ProfileId,
    string ContentId,
    ContentType ContentType
) : IRequest<WatchlistItemDto>;
