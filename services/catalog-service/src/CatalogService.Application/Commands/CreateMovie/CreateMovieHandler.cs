using CatalogService.Application.Events;
using CatalogService.Application.Interfaces;
using CatalogService.Domain.Entities;
using CatalogService.Domain.Enums;
using CatalogService.Domain.ValueObjects;
using MediatR;

namespace CatalogService.Application.Commands.CreateMovie;

public class CreateMovieHandler : IRequestHandler<CreateMovieCommand, string>
{
    private readonly IMovieRepository _movieRepository;
    private readonly IOutboxRepository _outboxRepository;

    public CreateMovieHandler(IMovieRepository movieRepository, IOutboxRepository outboxRepository)
    {
        _movieRepository = movieRepository ?? throw new ArgumentNullException(nameof(movieRepository));
        _outboxRepository = outboxRepository ?? throw new ArgumentNullException(nameof(outboxRepository));
    }

    public async Task<string> Handle(CreateMovieCommand request, CancellationToken cancellationToken)
    {
        var movie = new Movie
        {
            Title = request.Title,
            OriginalTitle = request.OriginalTitle,
            Description = request.Description,
            ReleaseYear = request.ReleaseYear,
            Duration = Duration.FromMinutes(request.DurationMinutes),
            MaturityRating = request.MaturityRating,
            Genres = request.Genres,
            Cast = request.Cast.Select(c => new CastMember(c.Name, c.Role, c.PhotoUrl)).ToList(),
            Director = request.Director,
            ThumbnailUrl = request.ThumbnailUrl,
            BannerUrl = request.BannerUrl,
            TrailerUrl = request.TrailerUrl,
            Tags = request.Tags,
            Status = ContentStatus.Draft,
            AverageRating = 0,
            RatingCount = 0,
            CreatedAt = DateTime.UtcNow,
            UpdatedAt = DateTime.UtcNow
        };

        await _movieRepository.AddAsync(movie, cancellationToken);

        var outboxMessage = CatalogEvents.Created(new
        {
            contentId = movie.Id,
            contentType = "movie",
            title = movie.Title ?? string.Empty,
            originalTitle = movie.OriginalTitle ?? string.Empty,
            description = movie.Description ?? string.Empty,
            genres = movie.Genres ?? [],
            tags = movie.Tags ?? [],
            castNames = movie.Cast.Select(c => c.Name),
            director = movie.Director ?? string.Empty,
            creator = string.Empty,
            releaseYear = movie.ReleaseYear,
            maturityRating = movie.MaturityRating.ToString(),
            thumbnailUrl = movie.ThumbnailUrl ?? string.Empty,
            bannerUrl = movie.BannerUrl ?? string.Empty,
            durationSeconds = request.DurationMinutes * 60
        });

        await _outboxRepository.AddAsync(outboxMessage, cancellationToken);

        return movie.Id;
    }
}
