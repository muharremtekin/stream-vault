using CatalogService.Application.DTOs;
using CatalogService.Application.Interfaces;
using CatalogService.Application.Mappings;
using CatalogService.Application.Queries.GetMovies;
using CatalogService.Domain.Enums;
using MediatR;

namespace CatalogService.Application.Queries.GetByGenre;

public class GetByGenreHandler : IRequestHandler<GetByGenreQuery, PagedResult<ContentSummaryDto>>
{
    private readonly IMovieRepository _movieRepository;
    private readonly ISeriesRepository _seriesRepository;
    private readonly IGenreRepository _genreRepository;

    public GetByGenreHandler(
        IMovieRepository movieRepository,
        ISeriesRepository seriesRepository,
        IGenreRepository genreRepository)
    {
        _movieRepository = movieRepository ?? throw new ArgumentNullException(nameof(movieRepository));
        _seriesRepository = seriesRepository ?? throw new ArgumentNullException(nameof(seriesRepository));
        _genreRepository = genreRepository ?? throw new ArgumentNullException(nameof(genreRepository));
    }

    public async Task<PagedResult<ContentSummaryDto>> Handle(GetByGenreQuery request, CancellationToken cancellationToken)
    {
        var genre = await _genreRepository.GetBySlugAsync(request.Slug, cancellationToken);

        if (genre is null)
            throw new KeyNotFoundException($"Genre with slug '{request.Slug}' was not found.");

        var movies = await _movieRepository.GetAllAsync(
            page: 1,
            pageSize: int.MaxValue,
            genre: genre.Name,
            cancellationToken: cancellationToken
        );

        var series = await _seriesRepository.GetAllAsync(
            page: 1,
            pageSize: int.MaxValue,
            genre: genre.Name,
            cancellationToken: cancellationToken
        );

        var allContent = new List<ContentSummaryDto>();
        allContent.AddRange(movies.Select(m => m.ToSummaryDto()));
        allContent.AddRange(series.Select(s => s.ToSummaryDto()));

        var totalCount = allContent.Count;

        var pagedContent = allContent
            .OrderByDescending(c => c.ReleaseYear)
            .Skip((request.Page - 1) * request.PageSize)
            .Take(request.PageSize)
            .ToList();

        return new PagedResult<ContentSummaryDto>
        {
            Items = pagedContent,
            TotalCount = totalCount,
            Page = request.Page,
            PageSize = request.PageSize
        };
    }
}
