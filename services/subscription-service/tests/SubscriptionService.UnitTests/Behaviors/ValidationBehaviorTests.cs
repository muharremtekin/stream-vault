using FluentValidation;
using SubscriptionService.Application.Behaviors;
using SubscriptionService.Application.Commands.CreateSubscription;
using Xunit;

namespace SubscriptionService.UnitTests.Behaviors;

public class ValidationBehaviorTests
{
    private const string InvalidCardNumber = "1234567812345678";

    private readonly ValidationBehavior<CreateSubscriptionCommand, CreateSubscriptionResult> _behavior =
        new(new IValidator<CreateSubscriptionCommand>[] { new CreateSubscriptionValidator() });

    [Fact]
    public async Task Handle_WithInvalidCommand_ThrowsValidationException()
    {
        var command = new CreateSubscriptionCommand(Guid.NewGuid(), Guid.NewGuid(), InvalidCardNumber);
        var nextCalled = false;

        var exception = await Assert.ThrowsAsync<ValidationException>(() => _behavior.Handle(
            command,
            () =>
            {
                nextCalled = true;
                return Task.FromResult<CreateSubscriptionResult>(null!);
            },
            CancellationToken.None));

        Assert.False(nextCalled);
        Assert.DoesNotContain(InvalidCardNumber, exception.ToString());
    }

    [Fact]
    public async Task Handle_WithValidCommand_CallsNext()
    {
        var command = new CreateSubscriptionCommand(Guid.NewGuid(), Guid.NewGuid(), "4242 4242 4242 4242");
        var nextCalled = false;

        await _behavior.Handle(
            command,
            () =>
            {
                nextCalled = true;
                return Task.FromResult<CreateSubscriptionResult>(null!);
            },
            CancellationToken.None);

        Assert.True(nextCalled);
    }
}
