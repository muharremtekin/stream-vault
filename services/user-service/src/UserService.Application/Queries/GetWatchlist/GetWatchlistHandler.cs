using MediatR;
using UserService.Application.DTOs;
using UserService.Application.Interfaces;
using UserService.Domain.Exceptions;

namespace UserService.Application.Queries.GetWatchlist;

public class GetWatchlistHandler : IRequestHandler<GetWatchlistQuery, List<WatchlistItemDto>>
{
    private readonly IWatchlistRepository _watchlistRepository;

    private readonly IProfileRepository _profileRepository;

    public GetWatchlistHandler(
        IWatchlistRepository watchlistRepository,
        IProfileRepository profileRepository)
    {
        _watchlistRepository = watchlistRepository;
        _profileRepository = profileRepository;
    }

    public async Task<List<WatchlistItemDto>> Handle(GetWatchlistQuery request, CancellationToken cancellationToken)
    {
        var ownsProfile = await _profileRepository.ExistsAsync(request.ProfileId, request.UserId, cancellationToken);
        if (!ownsProfile)
        {
            throw new ProfileNotFoundException(request.ProfileId);
        }

        var items = await _watchlistRepository.GetByProfileIdAsync(request.ProfileId, cancellationToken);

        return items.Select(i => new WatchlistItemDto
        {
            Id = i.Id,
            ContentId = i.ContentId,
            ContentType = i.ContentType.ToString(),
            AddedAt = i.AddedAt,
            Note = i.Note
        }).ToList();
    }
}
