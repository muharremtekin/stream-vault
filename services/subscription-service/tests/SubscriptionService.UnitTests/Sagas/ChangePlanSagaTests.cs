using FluentAssertions;
using Microsoft.Extensions.Logging;
using Moq;
using SubscriptionService.UnitTests.Events;
using Xunit;
using SubscriptionService.Application.Interfaces;
using SubscriptionService.Application.Sagas;
using SubscriptionService.Domain.Entities;
using SubscriptionService.Domain.Enums;
using SubscriptionService.Domain.Exceptions;

namespace SubscriptionService.UnitTests.Sagas;

public class ChangePlanSagaTests
{
    private readonly Mock<IPlanRepository> _planRepo = new();
    private readonly Mock<ISubscriptionRepository> _subRepo = new();
    private readonly Mock<IPaymentRepository> _payRepo = new();
    private readonly Mock<IPaymentGateway> _payGateway = new();
    private readonly Mock<IOutboxRepository> _outboxRepo = new();
    private readonly Mock<ISagaRepository> _sagaRepo = new();
    private readonly Mock<ISubscriptionUnitOfWork> _unitOfWork = new();
    private readonly CompensatingActions _compensatingActions;
    private readonly ChangePlanSaga _saga;

    private readonly Guid _subscriptionId = Guid.NewGuid();
    private readonly Guid _standardPlanId = Guid.NewGuid();
    private readonly Guid _premiumPlanId = Guid.NewGuid();
    private readonly Guid _basicPlanId = Guid.NewGuid();
    private readonly Guid _userId = Guid.NewGuid();
    private const string CardNumber = "4242424242424242";

    private readonly Plan _standardPlan;
    private readonly Plan _premiumPlan;
    private readonly Plan _basicPlan;
    private readonly Subscription _activeSubscription;

    public ChangePlanSagaTests()
    {
        _standardPlan = new Plan
        {
            Id = _standardPlanId,
            Name = "Standard",
            Tier = PlanTier.Standard,
            PriceMonthly = 79.99m,
            IsActive = true
        };

        _premiumPlan = new Plan
        {
            Id = _premiumPlanId,
            Name = "Premium",
            Tier = PlanTier.Premium,
            PriceMonthly = 119.99m,
            IsActive = true
        };

        _basicPlan = new Plan
        {
            Id = _basicPlanId,
            Name = "Basic",
            Tier = PlanTier.Basic,
            PriceMonthly = 49.99m,
            IsActive = true
        };

        _activeSubscription = new Subscription
        {
            Id = _subscriptionId,
            UserId = _userId,
            PlanId = _standardPlanId,
            Plan = _standardPlan,
            Status = SubscriptionStatus.Active,
            PeriodStart = DateTime.UtcNow.AddDays(-5),
            PeriodEnd = DateTime.UtcNow.AddDays(25),
            AutoRenew = true
        };

        _unitOfWork.Setup(u => u.SaveChangesAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync(1);

        _compensatingActions = new CompensatingActions(
            _subRepo.Object,
            _payGateway.Object,
            _sagaRepo.Object,
            _unitOfWork.Object,
            Mock.Of<ILogger<CompensatingActions>>());

        _saga = new ChangePlanSaga(
            _planRepo.Object,
            _subRepo.Object,
            _payRepo.Object,
            _payGateway.Object,
            _outboxRepo.Object,
            _sagaRepo.Object,
            _unitOfWork.Object,
            _compensatingActions,
            Mock.Of<ILogger<ChangePlanSaga>>());
    }

    private void SetupUpgrade()
    {
        _subRepo.Setup(r => r.GetByIdAsync(_subscriptionId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(_activeSubscription);
        _planRepo.Setup(r => r.GetByIdAsync(_premiumPlanId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(_premiumPlan);
        _payGateway.Setup(g => g.ChargeAsync(CardNumber, It.IsAny<decimal>(), "TRY", It.IsAny<CancellationToken>()))
            .ReturnsAsync(new PaymentResult(true, "txn_upgrade", null));
    }

    private void SetupDowngrade()
    {
        _subRepo.Setup(r => r.GetByIdAsync(_subscriptionId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(_activeSubscription);
        _planRepo.Setup(r => r.GetByIdAsync(_basicPlanId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(_basicPlan);
    }

    [Fact]
    public async Task ExecuteAsync_Upgrade_ChargesPositivePriceDifference()
    {
        SetupUpgrade();

        await _saga.ExecuteAsync(_subscriptionId, _premiumPlanId, CardNumber, null, CancellationToken.None);

        _payGateway.Verify(g => g.ChargeAsync(
            CardNumber,
            It.Is<decimal>(amount => amount > 0),
            "TRY",
            It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task ExecuteAsync_Upgrade_UpdatesSubscriptionPlan()
    {
        SetupUpgrade();

        var result = await _saga.ExecuteAsync(_subscriptionId, _premiumPlanId, CardNumber, null, CancellationToken.None);

        result.PlanId.Should().Be(_premiumPlanId);
    }

    [Fact]
    public async Task ExecuteAsync_Upgrade_PublishesPlanChangedEvent()
    {
        SetupUpgrade();

        await _saga.ExecuteAsync(_subscriptionId, _premiumPlanId, CardNumber, null, CancellationToken.None);

        _outboxRepo.Verify(r => r.AddAsync(
            It.Is<OutboxMessage>(m => m.EventType == "plan.changed"),
            It.IsAny<CancellationToken>()), Times.Once);
        _unitOfWork.Verify(u => u.SaveChangesAsync(It.IsAny<CancellationToken>()), Times.Exactly(2));
    }

    [Fact]
    public async Task ChangePlan_Success_OutboxPayloadMatchesSample()
    {
        SetupUpgrade();
        var messages = new List<OutboxMessage>();
        _outboxRepo.Setup(r => r.AddAsync(It.IsAny<OutboxMessage>(), It.IsAny<CancellationToken>()))
            .Callback<OutboxMessage, CancellationToken>((message, _) => messages.Add(message));

        await _saga.ExecuteAsync(_subscriptionId, _premiumPlanId, CardNumber, null, CancellationToken.None);

        EventSample.ShouldMatch(
            messages.Single(m => m.EventType == "plan.changed").Payload,
            "subscription.plan.changed");
    }

    [Fact]
    public async Task ExecuteAsync_CancelledSubscription_IsRefusedWithoutCharge()
    {
        SetupUpgrade();
        _activeSubscription.CancelledAt = DateTime.UtcNow;

        var act = () => _saga.ExecuteAsync(
            _subscriptionId, _premiumPlanId, CardNumber, null, CancellationToken.None);

        await act.Should().ThrowAsync<SubscriptionCancelledException>();
        _payGateway.Verify(g => g.ChargeAsync(
            It.IsAny<string>(), It.IsAny<decimal>(), It.IsAny<string>(), It.IsAny<CancellationToken>()), Times.Never);
        _activeSubscription.PlanId.Should().Be(_standardPlanId);
    }

    [Fact]
    public async Task ExecuteAsync_CancelledWhileCharging_RefundsAndThrowsConflict()
    {
        SetupUpgrade();
        _unitOfWork.SetupSequence(u => u.SaveChangesAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync(1)
            .ThrowsAsync(new SubscriptionCancelledException("cancelled"))
            .ReturnsAsync(1)
            .ReturnsAsync(1);

        var act = () => _saga.ExecuteAsync(
            _subscriptionId, _premiumPlanId, CardNumber, null, CancellationToken.None);

        await act.Should().ThrowAsync<SubscriptionCancelledException>();
        _payGateway.Verify(g => g.RefundAsync(
            "txn_upgrade", It.IsAny<decimal>(), It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task ExecuteAsync_Downgrade_CreatesNegativePayment()
    {
        SetupDowngrade();

        await _saga.ExecuteAsync(_subscriptionId, _basicPlanId, CardNumber, null, CancellationToken.None);

        _payRepo.Verify(r => r.AddAsync(
            It.Is<Payment>(p => p.Amount < 0 && p.Status == PaymentStatus.Succeeded),
            It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task ExecuteAsync_Downgrade_DoesNotCallPaymentGateway()
    {
        SetupDowngrade();

        await _saga.ExecuteAsync(_subscriptionId, _basicPlanId, CardNumber, null, CancellationToken.None);

        _payGateway.Verify(g => g.ChargeAsync(
            It.IsAny<string>(), It.IsAny<decimal>(), It.IsAny<string>(), It.IsAny<CancellationToken>()),
            Times.Never);
        _unitOfWork.Verify(u => u.SaveChangesAsync(It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task ExecuteAsync_SubscriptionNotFound_ThrowsSubscriptionNotFoundException()
    {
        _subRepo.Setup(r => r.GetByIdAsync(_subscriptionId, It.IsAny<CancellationToken>()))
            .ReturnsAsync((Subscription?)null);

        var act = () => _saga.ExecuteAsync(_subscriptionId, _premiumPlanId, CardNumber, null, CancellationToken.None);

        await act.Should().ThrowAsync<SubscriptionNotFoundException>();
    }

    [Fact]
    public async Task ExecuteAsync_SamePlan_ThrowsInvalidOperationException()
    {
        _subRepo.Setup(r => r.GetByIdAsync(_subscriptionId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(_activeSubscription);
        // Same plan as current
        _planRepo.Setup(r => r.GetByIdAsync(_standardPlanId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(_standardPlan);

        var act = () => _saga.ExecuteAsync(_subscriptionId, _standardPlanId, CardNumber, null, CancellationToken.None);

        await act.Should().ThrowAsync<InvalidOperationException>()
            .WithMessage("*already on this plan*");
    }

    [Fact]
    public async Task ExecuteAsync_UpgradePaymentFails_ThrowsPaymentFailedException()
    {
        _subRepo.Setup(r => r.GetByIdAsync(_subscriptionId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(_activeSubscription);
        _planRepo.Setup(r => r.GetByIdAsync(_premiumPlanId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(_premiumPlan);
        _payGateway.Setup(g => g.ChargeAsync(CardNumber, It.IsAny<decimal>(), "TRY", It.IsAny<CancellationToken>()))
            .ReturnsAsync(new PaymentResult(false, null, "Card declined"));

        var act = () => _saga.ExecuteAsync(_subscriptionId, _premiumPlanId, CardNumber, null, CancellationToken.None);

        await act.Should().ThrowAsync<PaymentFailedException>();
    }

    [Fact]
    public async Task ChangePlan_WithRepeatedIdempotencyKey_ChargesOnce()
    {
        SetupUpgrade();
        var stored = new HashSet<string>();
        _sagaRepo.Setup(r => r.AddAsync(It.IsAny<SagaState>(), It.IsAny<CancellationToken>()))
            .Callback<SagaState, CancellationToken>((s, _) => stored.Add(s.IdempotencyKey!));
        _sagaRepo.Setup(r => r.ExistsByIdempotencyKeyAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((string key, CancellationToken _) => stored.Contains(key));

        await _saga.ExecuteAsync(_subscriptionId, _premiumPlanId, CardNumber, "key-1", CancellationToken.None);
        // The subscription is already on the new plan now; the repeat must still answer with a conflict.
        var act = () => _saga.ExecuteAsync(_subscriptionId, _premiumPlanId, CardNumber, "key-1", CancellationToken.None);

        await act.Should().ThrowAsync<IdempotencyConflictException>();
        stored.Should().ContainSingle().Which.Should().Be($"{_userId}:key-1");
        _payGateway.Verify(g => g.ChargeAsync(
            It.IsAny<string>(), It.IsAny<decimal>(), It.IsAny<string>(), It.IsAny<CancellationToken>()),
            Times.Once);
    }

    [Theory]
    [InlineData("upgrade")]
    [InlineData("downgrade")]
    public async Task ExecuteAsync_IdempotencyKeyRejectedOnSave_ThrowsConflictWithoutCharge(string direction)
    {
        var targetPlanId = _premiumPlanId;
        if (direction == "downgrade")
        {
            SetupDowngrade();
            targetPlanId = _basicPlanId;
        }
        else
        {
            SetupUpgrade();
        }

        _unitOfWork.Setup(u => u.SaveChangesAsync(It.IsAny<CancellationToken>()))
            .ThrowsAsync(new IdempotencyConflictException());

        var act = () => _saga.ExecuteAsync(_subscriptionId, targetPlanId, CardNumber, "key-1", CancellationToken.None);

        await act.Should().ThrowAsync<IdempotencyConflictException>();
        _payGateway.Verify(g => g.ChargeAsync(
            It.IsAny<string>(), It.IsAny<decimal>(), It.IsAny<string>(), It.IsAny<CancellationToken>()),
            Times.Never);
    }

    [Fact]
    public async Task ExecuteAsync_RequestCancelledAfterCharge_CompletesOrRefunds()
    {
        SetupUpgrade();
        using var request = new CancellationTokenSource();
        _payGateway.Setup(g => g.ChargeAsync(CardNumber, It.IsAny<decimal>(), "TRY", It.IsAny<CancellationToken>()))
            .Callback(() => request.Cancel())
            .ReturnsAsync(new PaymentResult(true, "txn_upgrade", null));
        _unitOfWork.Setup(u => u.SaveChangesAsync(It.IsAny<CancellationToken>()))
            .Returns<CancellationToken>(token => token.IsCancellationRequested
                ? Task.FromCanceled<int>(token)
                : Task.FromResult(1));

        var result = await _saga.ExecuteAsync(_subscriptionId, _premiumPlanId, CardNumber, null, request.Token);

        result.PlanId.Should().Be(_premiumPlanId);
        _payGateway.Verify(g => g.ChargeAsync(
            It.IsAny<string>(), It.IsAny<decimal>(), It.IsAny<string>(), CancellationToken.None), Times.Once);
    }

    [Theory]
    [InlineData("payment")]
    [InlineData("save")]
    public async Task ExecuteAsync_FailureAfterCharge_RefundsTransaction(string failingStep)
    {
        SetupUpgrade();
        var error = new TimeoutException("DB error");
        if (failingStep == "payment")
        {
            _payRepo.Setup(r => r.AddAsync(It.IsAny<Payment>(), It.IsAny<CancellationToken>()))
                .ThrowsAsync(error);
        }
        else
        {
            _unitOfWork.SetupSequence(u => u.SaveChangesAsync(It.IsAny<CancellationToken>()))
                .ReturnsAsync(1)
                .ThrowsAsync(error)
                .ReturnsAsync(1)
                .ReturnsAsync(1);
        }

        var act = () => _saga.ExecuteAsync(_subscriptionId, _premiumPlanId, CardNumber, null, CancellationToken.None);

        await act.Should().ThrowAsync<PaymentFailedException>();
        _payGateway.Verify(
            g => g.RefundAsync("txn_upgrade", It.Is<decimal>(amount => amount > 0), CancellationToken.None),
            Times.Once);
    }

    [Theory]
    [InlineData("upgrade")]
    [InlineData("downgrade")]
    [InlineData("declined")]
    [InlineData("error")]
    public async Task ExecuteAsync_AnyOutcome_DoesNotPersistCardNumber(string outcome)
    {
        var targetPlanId = _premiumPlanId;
        if (outcome == "downgrade")
        {
            SetupDowngrade();
            targetPlanId = _basicPlanId;
        }
        else
        {
            SetupUpgrade();
        }

        if (outcome == "declined")
        {
            _payGateway.Setup(g => g.ChargeAsync(CardNumber, It.IsAny<decimal>(), "TRY", It.IsAny<CancellationToken>()))
                .ReturnsAsync(new PaymentResult(false, null, "Card declined"));
        }
        else if (outcome == "error")
        {
            _outboxRepo.Setup(r => r.AddAsync(It.IsAny<OutboxMessage>(), It.IsAny<CancellationToken>()))
                .ThrowsAsync(new InvalidOperationException("DB error"));
        }

        // The saga instance is mutated in place and the upgrade path saves without calling
        // UpdateAsync first, so snapshot state_data at each save.
        var persisted = new List<string>();
        SagaState? tracked = null;
        _sagaRepo.Setup(r => r.AddAsync(It.IsAny<SagaState>(), It.IsAny<CancellationToken>()))
            .Callback<SagaState, CancellationToken>((s, _) => tracked = s);
        _unitOfWork.Setup(u => u.SaveChangesAsync(It.IsAny<CancellationToken>()))
            .Callback(() => persisted.Add(tracked!.StateData))
            .ReturnsAsync(1);

        try
        {
            await _saga.ExecuteAsync(_subscriptionId, targetPlanId, CardNumber, null, CancellationToken.None);
        }
        catch (PaymentFailedException) { }

        persisted.Should().NotBeEmpty();
        persisted.Should().OnlyContain(data => !data.Contains(CardNumber) && data.Contains("\"CardLastFour\":\"4242\""));
    }
}
