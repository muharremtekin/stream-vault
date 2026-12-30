using CatalogService.Application.Behaviors;
using CatalogService.Application.Commands.CreateSeries;
using FluentValidation;
using Xunit;

namespace CatalogService.UnitTests.Behaviors;

public class ValidationBehaviorTests
{
    [Fact]
    public async Task Handle_WithInvalidCommand_ThrowsValidationException()
    {
        var behavior = new ValidationBehavior<CreateSeriesCommand, string>(
            new IValidator<CreateSeriesCommand>[] { new CreateSeriesValidator() });
        var nextCalled = false;

        await Assert.ThrowsAsync<ValidationException>(() => behavior.Handle(
            new CreateSeriesCommand(),
            () =>
            {
                nextCalled = true;
                return Task.FromResult("id");
            },
            CancellationToken.None));

        Assert.False(nextCalled);
    }

    [Fact]
    public async Task Handle_WithoutValidator_CallsNext()
    {
        var behavior = new ValidationBehavior<CreateSeriesCommand, string>(
            Array.Empty<IValidator<CreateSeriesCommand>>());

        var result = await behavior.Handle(
            new CreateSeriesCommand(),
            () => Task.FromResult("id"),
            CancellationToken.None);

        Assert.Equal("id", result);
    }
}
