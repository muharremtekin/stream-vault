using CatalogService.Application.DTOs;
using CatalogService.Application.Interfaces;
using CatalogService.Application.Mappings;
using CatalogService.Domain.Enums;
using MediatR;

namespace CatalogService.Application.Queries.GetContentById;

public class GetContentByIdHandler : IRequestHandler<GetContentByIdQuery, ContentSummaryDto?>
{
    private readonly IMovieRepository _movieRepository;
    private readonly ISeriesRepository _seriesRepository;

    public GetContentByIdHandler(
        IMovieRepository movieRepository,
        ISeriesRepository seriesRepository)
    {
        _movieRepository = movieRepository ?? throw new ArgumentNullException(nameof(movieRepository));
        _seriesRepository = seriesRepository ?? throw new ArgumentNullException(nameof(seriesRepository));
    }

    public async Task<ContentSummaryDto?> Handle(GetContentByIdQuery request, CancellationToken cancellationToken)
    {
        switch (request.ContentType)
        {
            case ContentType.Movie:
                var movie = await _movieRepository.GetByIdAsync(request.Id, cancellationToken);
                return movie?.ToSummaryDto();

            case ContentType.Series:
                var series = await _seriesRepository.GetByIdAsync(request.Id, cancellationToken);
                return series?.ToSummaryDto();

            default:
                throw new ArgumentOutOfRangeException(nameof(request.ContentType), "Invalid content type.");
        }
    }
}
