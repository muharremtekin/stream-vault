using MediatR;
using UserService.Application.Interfaces;
using UserService.Domain.Exceptions;

namespace UserService.Application.Commands.RemoveFromWatchlist;

public class RemoveFromWatchlistHandler : IRequestHandler<RemoveFromWatchlistCommand>
{
    private readonly IWatchlistRepository _watchlistRepository;
    private readonly IProfileRepository _profileRepository;

    public RemoveFromWatchlistHandler(
        IWatchlistRepository watchlistRepository,
        IProfileRepository profileRepository)
    {
        _watchlistRepository = watchlistRepository;
        _profileRepository = profileRepository;
    }

    public async Task Handle(RemoveFromWatchlistCommand request, CancellationToken cancellationToken)
    {
        var item = await _watchlistRepository.GetByIdAsync(request.ItemId, cancellationToken);
        if (item is null)
        {
            // Deleting a missing item stays a no-op, as before.
            return;
        }

        var ownsProfile = await _profileRepository.ExistsAsync(item.ProfileId, request.UserId, cancellationToken);
        if (!ownsProfile)
        {
            // No profile ID in the message: the caller does not own it and did not send it.
            throw new ProfileNotFoundException();
        }

        await _watchlistRepository.DeleteAsync(request.ItemId, cancellationToken);
    }
}
