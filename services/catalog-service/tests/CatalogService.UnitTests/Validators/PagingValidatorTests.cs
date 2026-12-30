using CatalogService.Application.Queries.GetByGenre;
using CatalogService.Application.Queries.GetMovies;
using FluentValidation.TestHelper;
using Xunit;

namespace CatalogService.UnitTests.Validators;

public class PagingValidatorTests
{
    [Theory]
    [InlineData(0, 20, false)]
    [InlineData(int.MaxValue, 100, false)]
    [InlineData(1, 0, false)]
    [InlineData(1, 101, false)]
    [InlineData(1, 1, true)]
    [InlineData(1, 100, true)]
    public void Validate_Paging_AcceptsOnlyValuesInRange(int page, int pageSize, bool isValid)
    {
        var movies = new GetMoviesValidator()
            .TestValidate(new GetMoviesQuery { Page = page, PageSize = pageSize });
        var genre = new GetByGenreValidator()
            .TestValidate(new GetByGenreQuery { Slug = "dram", Page = page, PageSize = pageSize });

        Assert.Equal(isValid, movies.IsValid);
        Assert.Equal(isValid, genre.IsValid);
    }
}
