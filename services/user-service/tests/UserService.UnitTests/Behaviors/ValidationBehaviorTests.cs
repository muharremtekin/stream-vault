using FluentValidation;
using MediatR;
using Microsoft.Extensions.DependencyInjection;
using UserService.Application.Behaviors;
using UserService.Application.Commands.AddToWatchlist;
using UserService.Application.Commands.CreateProfile;
using UserService.Application.Commands.RateContent;
using UserService.Application.Commands.RegisterUser;
using UserService.Application.Commands.UpdateProfile;
using UserService.Application.Queries.GetUserRatings;
using UserService.Domain.Enums;
using Xunit;

namespace UserService.UnitTests.Behaviors;

public class ValidationBehaviorTests
{
    private static readonly Guid UserId = Guid.NewGuid();

    public static TheoryData<IBaseRequest> InvalidRequests => new()
    {
        new RateContentCommand(UserId, "movie-1", 999),
        new CreateProfileCommand(UserId, "", ProfileIcon.Cat, false),
        new CreateProfileCommand(UserId, new string('a', 21), ProfileIcon.Cat, false),
        new CreateProfileCommand(UserId, "Name", (ProfileIcon)999, false),
        new UpdateProfileCommand(UserId, Guid.NewGuid(), "", ProfileIcon.Cat, false),
        new AddToWatchlistCommand(UserId, Guid.NewGuid(), "", ContentType.Movie),
        new AddToWatchlistCommand(UserId, Guid.NewGuid(), new string('a', 257), ContentType.Movie),
        new AddToWatchlistCommand(UserId, Guid.NewGuid(), "movie-1", (ContentType)999),
        new GetUserRatingsQuery(UserId, Page: 0),
        new GetUserRatingsQuery(UserId, Page: int.MaxValue),
        new GetUserRatingsQuery(UserId, PageSize: 101)
    };

    // No handler dependency is registered: a request that gets past validation fails differently.
    [Theory]
    [MemberData(nameof(InvalidRequests))]
    public async Task Handle_WithInvalidCommand_ThrowsValidationException(IBaseRequest request)
    {
        var assembly = typeof(RegisterUserCommand).Assembly;
        var services = new ServiceCollection();
        services.AddMediatR(cfg =>
        {
            cfg.RegisterServicesFromAssembly(assembly);
            cfg.AddOpenBehavior(typeof(ValidationBehavior<,>));
        });
        services.AddValidatorsFromAssembly(assembly);
        await using var provider = services.BuildServiceProvider();

        await Assert.ThrowsAsync<ValidationException>(
            () => provider.GetRequiredService<IMediator>().Send((object)request));
    }

    [Fact]
    public async Task Handle_WithValidCommand_CallsNext()
    {
        var behavior = new ValidationBehavior<AddToWatchlistCommand, string>([new AddToWatchlistValidator()]);
        var command = new AddToWatchlistCommand(UserId, Guid.NewGuid(), new string('a', 256), ContentType.Documentary);

        var result = await behavior.Handle(command, () => Task.FromResult("handled"), CancellationToken.None);

        Assert.Equal("handled", result);
    }
}
