using CatalogService.Application.DTOs;
using CatalogService.Domain.Entities;
using CatalogService.Domain.Enums;

namespace CatalogService.Application.Mappings;

public static class DtoMappings
{
    public static MovieDto ToDto(this Movie movie) => new()
    {
        Id = movie.Id,
        Title = movie.Title,
        OriginalTitle = movie.OriginalTitle,
        Description = movie.Description,
        ReleaseYear = movie.ReleaseYear,
        DurationMinutes = movie.Duration.TotalMinutes,
        DurationFormatted = movie.Duration.ToString(),
        MaturityRating = movie.MaturityRating.ToString(),
        Genres = movie.Genres,
        Cast = movie.Cast.Select(ToDto).ToList(),
        Director = movie.Director,
        ThumbnailUrl = movie.ThumbnailUrl,
        BannerUrl = movie.BannerUrl,
        TrailerUrl = movie.TrailerUrl,
        AverageRating = movie.AverageRating,
        RatingCount = movie.RatingCount,
        Status = movie.Status.ToString(),
        VideoStatus = movie.VideoStatus.ToString(),
        Tags = movie.Tags,
        CreatedAt = movie.CreatedAt,
        UpdatedAt = movie.UpdatedAt
    };

    public static ContentSummaryDto ToSummaryDto(this Movie movie) => new()
    {
        Id = movie.Id,
        Title = movie.Title,
        Description = movie.Description,
        ReleaseYear = movie.ReleaseYear,
        ContentType = ContentType.Movie,
        MaturityRating = movie.MaturityRating.ToString(),
        Genres = movie.Genres,
        ThumbnailUrl = movie.ThumbnailUrl,
        BannerUrl = movie.BannerUrl,
        AverageRating = movie.AverageRating,
        Status = movie.Status.ToString()
    };

    public static SeriesDto ToDto(this Series series) => new()
    {
        Id = series.Id,
        Title = series.Title,
        Description = series.Description,
        ReleaseYear = series.ReleaseYear,
        MaturityRating = series.MaturityRating.ToString(),
        Genres = series.Genres,
        Cast = series.Cast.Select(ToDto).ToList(),
        Creator = series.Creator,
        ThumbnailUrl = series.ThumbnailUrl,
        BannerUrl = series.BannerUrl,
        Status = series.Status.ToString(),
        Seasons = series.Seasons.Select(ToDto).ToList(),
        TotalSeasons = series.Seasons.Count,
        TotalEpisodes = series.Seasons.Sum(s => s.Episodes.Count),
        CreatedAt = series.CreatedAt,
        UpdatedAt = series.UpdatedAt
    };

    /// <summary>Series have no rating, so AverageRating stays null.</summary>
    public static ContentSummaryDto ToSummaryDto(this Series series) => new()
    {
        Id = series.Id,
        Title = series.Title,
        Description = series.Description,
        ReleaseYear = series.ReleaseYear,
        ContentType = ContentType.Series,
        MaturityRating = series.MaturityRating.ToString(),
        Genres = series.Genres,
        ThumbnailUrl = series.ThumbnailUrl,
        BannerUrl = series.BannerUrl,
        Status = series.Status.ToString()
    };

    public static GenreDto ToDto(this Genre genre, int contentCount) => new()
    {
        Id = genre.Id,
        Name = genre.Name,
        Slug = genre.Slug,
        Description = genre.Description,
        IconUrl = genre.IconUrl,
        ContentCount = contentCount
    };

    private static SeasonDto ToDto(Season season) => new()
    {
        SeasonNumber = season.SeasonNumber,
        Title = season.Title,
        ReleaseYear = season.ReleaseYear,
        Episodes = season.Episodes.Select(ToDto).ToList(),
        EpisodeCount = season.Episodes.Count
    };

    private static EpisodeDto ToDto(Episode episode) => new()
    {
        EpisodeNumber = episode.EpisodeNumber,
        Title = episode.Title,
        Description = episode.Description,
        DurationMinutes = episode.Duration.TotalMinutes,
        DurationFormatted = episode.Duration.ToString(),
        ThumbnailUrl = episode.ThumbnailUrl,
        VideoStatus = episode.VideoStatus.ToString()
    };

    private static CastMemberDto ToDto(CastMember member) => new()
    {
        Name = member.Name,
        Role = member.Role,
        PhotoUrl = member.PhotoUrl
    };
}
