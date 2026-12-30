using AutoMapper;
using CatalogService.Api.Controllers;
using CatalogService.Application.Interfaces;
using MediatR;
using Moq;
using Xunit;

namespace CatalogService.UnitTests.Controllers;

public class SeriesPagingTests
{
    [Theory]
    [InlineData(0, 0, 1, 1)]
    [InlineData(-1, 101, 1, 100)]
    [InlineData(int.MaxValue, 100, 1_000_000, 100)]
    [InlineData(2, 50, 2, 50)]
    public async Task GetSeries_WithPagingOutOfRange_ClampsValues(
        int page, int pageSize, int expectedPage, int expectedPageSize)
    {
        var repository = new Mock<ISeriesRepository>();
        var controller = new SeriesController(Mock.Of<IMediator>(), repository.Object, Mock.Of<IMapper>());

        await controller.GetSeries(page, pageSize);

        repository.Verify(
            item => item.GetAllAsync(
                expectedPage, expectedPageSize, null, null, null, It.IsAny<CancellationToken>()),
            Times.Once);
    }
}
