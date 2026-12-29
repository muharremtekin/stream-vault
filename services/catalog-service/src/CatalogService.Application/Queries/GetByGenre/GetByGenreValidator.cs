using FluentValidation;

namespace CatalogService.Application.Queries.GetByGenre;

public class GetByGenreValidator : AbstractValidator<GetByGenreQuery>
{
    public GetByGenreValidator()
    {
        RuleFor(x => x.Page)
            // The upper bound keeps the skip count within an int.
            .InclusiveBetween(1, 1_000_000).WithMessage("Page must be between 1 and 1000000.");

        RuleFor(x => x.PageSize)
            .InclusiveBetween(1, 100).WithMessage("Page size must be between 1 and 100.");
    }
}
