using CatalogService.Application.DTOs;
using CatalogService.Application.Mappings;
using CatalogService.Domain.Entities;
using CatalogService.Domain.Enums;
using CatalogService.Domain.ValueObjects;
using Xunit;

namespace CatalogService.UnitTests.Mappings;

public class DtoMappingsTests
{
    private static readonly DateTime Created = new(2026, 1, 2, 3, 4, 5, DateTimeKind.Utc);
    private static readonly DateTime Updated = new(2026, 6, 7, 8, 9, 10, DateTimeKind.Utc);

    private static readonly Movie Movie = new()
    {
        Id = "507f1f77bcf86cd799439011",
        Title = "Title",
        OriginalTitle = "Original",
        Description = "Description",
        ReleaseYear = 1999,
        Duration = new Duration(2, 16),
        MaturityRating = MaturityRating.R,
        Genres = ["Action", "Drama"],
        Cast = [new CastMember("Actor", "Hero", "http://photo"), new CastMember("Other", "Villain")],
        Director = "Director",
        ThumbnailUrl = "http://thumbnail",
        BannerUrl = "http://banner",
        TrailerUrl = "http://trailer",
        AverageRating = 8.7,
        RatingCount = 42,
        Status = ContentStatus.Published,
        VideoStatus = VideoStatus.Ready,
        Tags = ["classic"],
        CreatedAt = Created,
        UpdatedAt = Updated
    };

    private static readonly Series Series = new()
    {
        Id = "507f1f77bcf86cd799439012",
        Title = "Series",
        Description = "Description",
        ReleaseYear = 2008,
        MaturityRating = MaturityRating.R,
        Genres = ["Drama"],
        Cast = [new CastMember("Actor", "Hero", "http://photo")],
        Creator = "Creator",
        ThumbnailUrl = "http://thumbnail",
        BannerUrl = "http://banner",
        Status = ContentStatus.Published,
        Seasons =
        [
            new Season(1, 2008, "First")
            {
                Episodes =
                [
                    new Episode(1, "Pilot", "Start", new Duration(0, 58), "http://e1") { VideoStatus = VideoStatus.Ready },
                    new Episode(2, "Second", "Next", new Duration(1, 5), "http://e2")
                ]
            },
            new Season(2, 2009) { Episodes = [new Episode(1, "Return", "Back", new Duration(0, 47), "http://e3")] }
        ],
        CreatedAt = Created,
        UpdatedAt = Updated
    };

    [Fact]
    public void ToDto_Movie_CopiesEveryField()
    {
        var expected = new MovieDto
        {
            Id = "507f1f77bcf86cd799439011",
            Title = "Title",
            OriginalTitle = "Original",
            Description = "Description",
            ReleaseYear = 1999,
            DurationMinutes = 136,
            DurationFormatted = "2h 16m",
            MaturityRating = "R",
            Genres = ["Action", "Drama"],
            Cast =
            [
                new CastMemberDto { Name = "Actor", Role = "Hero", PhotoUrl = "http://photo" },
                new CastMemberDto { Name = "Other", Role = "Villain" }
            ],
            Director = "Director",
            ThumbnailUrl = "http://thumbnail",
            BannerUrl = "http://banner",
            TrailerUrl = "http://trailer",
            AverageRating = 8.7,
            RatingCount = 42,
            Status = "Published",
            VideoStatus = "Ready",
            Tags = ["classic"],
            CreatedAt = Created,
            UpdatedAt = Updated
        };

        Assert.Equivalent(expected, Movie.ToDto(), strict: true);
    }

    [Fact]
    public void ToSummaryDto_Movie_CopiesEveryField()
    {
        var expected = new ContentSummaryDto
        {
            Id = "507f1f77bcf86cd799439011",
            Title = "Title",
            Description = "Description",
            ReleaseYear = 1999,
            ContentType = ContentType.Movie,
            MaturityRating = "R",
            Genres = ["Action", "Drama"],
            ThumbnailUrl = "http://thumbnail",
            BannerUrl = "http://banner",
            AverageRating = 8.7,
            Status = "Published"
        };

        Assert.Equivalent(expected, Movie.ToSummaryDto(), strict: true);
    }

    [Fact]
    public void ToDto_Series_CopiesEveryFieldAndCountsEpisodes()
    {
        var expected = new SeriesDto
        {
            Id = "507f1f77bcf86cd799439012",
            Title = "Series",
            Description = "Description",
            ReleaseYear = 2008,
            MaturityRating = "R",
            Genres = ["Drama"],
            Cast = [new CastMemberDto { Name = "Actor", Role = "Hero", PhotoUrl = "http://photo" }],
            Creator = "Creator",
            ThumbnailUrl = "http://thumbnail",
            BannerUrl = "http://banner",
            Status = "Published",
            Seasons =
            [
                new SeasonDto
                {
                    SeasonNumber = 1,
                    Title = "First",
                    ReleaseYear = 2008,
                    EpisodeCount = 2,
                    Episodes =
                    [
                        new EpisodeDto
                        {
                            EpisodeNumber = 1, Title = "Pilot", Description = "Start", DurationMinutes = 58,
                            DurationFormatted = "0h 58m", ThumbnailUrl = "http://e1", VideoStatus = "Ready"
                        },
                        new EpisodeDto
                        {
                            EpisodeNumber = 2, Title = "Second", Description = "Next", DurationMinutes = 65,
                            DurationFormatted = "1h 5m", ThumbnailUrl = "http://e2", VideoStatus = "NotUploaded"
                        }
                    ]
                },
                new SeasonDto
                {
                    SeasonNumber = 2,
                    ReleaseYear = 2009,
                    EpisodeCount = 1,
                    Episodes =
                    [
                        new EpisodeDto
                        {
                            EpisodeNumber = 1, Title = "Return", Description = "Back", DurationMinutes = 47,
                            DurationFormatted = "0h 47m", ThumbnailUrl = "http://e3", VideoStatus = "NotUploaded"
                        }
                    ]
                }
            ],
            TotalSeasons = 2,
            TotalEpisodes = 3,
            CreatedAt = Created,
            UpdatedAt = Updated
        };

        Assert.Equivalent(expected, Series.ToDto(), strict: true);
    }

    [Fact]
    public void ToSummaryDto_Series_HasNoRating()
    {
        var expected = new ContentSummaryDto
        {
            Id = "507f1f77bcf86cd799439012",
            Title = "Series",
            Description = "Description",
            ReleaseYear = 2008,
            ContentType = ContentType.Series,
            MaturityRating = "R",
            Genres = ["Drama"],
            ThumbnailUrl = "http://thumbnail",
            BannerUrl = "http://banner",
            AverageRating = null,
            Status = "Published"
        };

        Assert.Equivalent(expected, Series.ToSummaryDto(), strict: true);
    }

    [Fact]
    public void ToDto_Genre_TakesTheContentCount()
    {
        var genre = new Genre("Drama", "drama", "Serious", "http://icon") { Id = "507f1f77bcf86cd799439013" };

        var expected = new GenreDto
        {
            Id = "507f1f77bcf86cd799439013",
            Name = "Drama",
            Slug = "drama",
            Description = "Serious",
            IconUrl = "http://icon",
            ContentCount = 7
        };

        Assert.Equal(expected, genre.ToDto(7));
    }
}
