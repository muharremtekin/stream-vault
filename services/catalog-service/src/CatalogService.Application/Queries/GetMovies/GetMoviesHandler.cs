using CatalogService.Application.DTOs;
using CatalogService.Application.Interfaces;
using CatalogService.Application.Mappings;
using MediatR;

namespace CatalogService.Application.Queries.GetMovies;

public class GetMoviesHandler : IRequestHandler<GetMoviesQuery, PagedResult<MovieDto>>
{
    private readonly IMovieRepository _movieRepository;

    public GetMoviesHandler(IMovieRepository movieRepository)
    {
        _movieRepository = movieRepository ?? throw new ArgumentNullException(nameof(movieRepository));
    }

    public async Task<PagedResult<MovieDto>> Handle(GetMoviesQuery request, CancellationToken cancellationToken)
    {
        var movies = await _movieRepository.GetAllAsync(
            page: request.Page,
            pageSize: request.PageSize,
            genre: request.Genre,
            sort: request.Sort,
            year: request.Year,
            cancellationToken: cancellationToken
        );

        var totalCount = await _movieRepository.CountAsync(
            genre: request.Genre,
            year: request.Year,
            cancellationToken: cancellationToken
        );

        return new PagedResult<MovieDto>
        {
            Items = movies.Select(m => m.ToDto()).ToList(),
            TotalCount = totalCount,
            Page = request.Page,
            PageSize = request.PageSize
        };
    }
}
