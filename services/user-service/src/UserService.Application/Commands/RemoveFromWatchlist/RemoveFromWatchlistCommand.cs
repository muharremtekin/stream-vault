using MediatR;

namespace UserService.Application.Commands.RemoveFromWatchlist;

public record RemoveFromWatchlistCommand(Guid UserId, Guid ItemId) : IRequest;
