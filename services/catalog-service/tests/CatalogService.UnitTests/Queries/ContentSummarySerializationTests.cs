using System.Text.Json;
using CatalogService.Application.DTOs;
using CatalogService.Domain.Enums;
using Xunit;

namespace CatalogService.UnitTests.Queries;

public class ContentSummarySerializationTests
{
    [Fact]
    public void SerializeContentSummary_WithSeries_ReturnsStringContentType()
    {
        var summary = new ContentSummaryDto { ContentType = ContentType.Series };

        var json = JsonSerializer.SerializeToElement(summary);

        Assert.Equal("Series", json.GetProperty("ContentType").GetString());
    }
}
