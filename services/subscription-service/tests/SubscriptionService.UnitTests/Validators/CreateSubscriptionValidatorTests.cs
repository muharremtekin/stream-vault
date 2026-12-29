using FluentAssertions;
using FluentValidation.TestHelper;
using Xunit;
using SubscriptionService.Application.Commands.ChangePlan;
using SubscriptionService.Application.Commands.CreateSubscription;

namespace SubscriptionService.UnitTests.Validators;

public class CreateSubscriptionValidatorTests
{
    private readonly CreateSubscriptionValidator _validator = new();

    [Fact]
    public void Validate_ValidCommand_IsValid()
    {
        var command = new CreateSubscriptionCommand(
            Guid.NewGuid(),
            Guid.NewGuid(),
            "4242424242424242");

        var result = _validator.TestValidate(command);

        result.ShouldNotHaveAnyValidationErrors();
    }

    [Fact]
    public void Validate_EmptyUserId_HasValidationError()
    {
        var command = new CreateSubscriptionCommand(
            Guid.Empty,
            Guid.NewGuid(),
            "4242424242424242");

        var result = _validator.TestValidate(command);

        result.ShouldHaveValidationErrorFor(x => x.UserId);
    }

    [Fact]
    public void Validate_EmptyPlanId_HasValidationError()
    {
        var command = new CreateSubscriptionCommand(
            Guid.NewGuid(),
            Guid.Empty,
            "4242424242424242");

        var result = _validator.TestValidate(command);

        result.ShouldHaveValidationErrorFor(x => x.PlanId);
    }

    [Fact]
    public void Validate_InvalidCardNumber_HasValidationError()
    {
        var command = new CreateSubscriptionCommand(
            Guid.NewGuid(),
            Guid.NewGuid(),
            "1234");

        var result = _validator.TestValidate(command);

        result.ShouldHaveValidationErrorFor(x => x.CardNumber);
    }

    // Both pass the Luhn check, so only the length rule rejects them.
    [Theory]
    [InlineData("000000000000")]
    [InlineData("000000000000000000000000")]
    public void Validate_CardNumberOfWrongLength_HasValidationError(string cardNumber)
    {
        var command = new CreateSubscriptionCommand(Guid.NewGuid(), Guid.NewGuid(), cardNumber);

        _validator.TestValidate(command).ShouldHaveValidationErrorFor(x => x.CardNumber);
        new ChangePlanValidator()
            .TestValidate(new ChangePlanCommand(command.UserId, command.PlanId, cardNumber))
            .ShouldHaveValidationErrorFor(x => x.CardNumber);
    }
}
