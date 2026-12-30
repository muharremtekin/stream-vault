using System.Text.Json;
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

public class SubscriptionSagaTests
{
    private readonly Mock<IPlanRepository> _planRepo = new();
    private readonly Mock<ISubscriptionRepository> _subRepo = new();
    private readonly Mock<IPaymentRepository> _payRepo = new();
    private readonly Mock<IPaymentGateway> _payGateway = new();
    private readonly Mock<IInvoiceRepository> _invoiceRepo = new();
    private readonly Mock<IOutboxRepository> _outboxRepo = new();
    private readonly Mock<ISagaRepository> _sagaRepo = new();
    private readonly Mock<ISubscriptionUnitOfWork> _unitOfWork = new();
    private readonly CompensatingActions _compensatingActions;
    private readonly SubscriptionSaga _saga;

    private readonly Guid _userId = Guid.NewGuid();
    private readonly Guid _planId = Guid.NewGuid();
    private const string CardNumber = "4242424242424242";

    private readonly Plan _standardPlan;

    public SubscriptionSagaTests()
    {
        _standardPlan = new Plan
        {
            Id = _planId,
            Name = "Standard",
            Tier = PlanTier.Standard,
            PriceMonthly = 79.99m,
            IsActive = true,
            MaxScreens = 3,
            MaxQuality = "1080p"
        };

        _unitOfWork.Setup(u => u.SaveChangesAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync(1);

        _compensatingActions = new CompensatingActions(
            _subRepo.Object,
            _payGateway.Object,
            _sagaRepo.Object,
            _unitOfWork.Object,
            Mock.Of<ILogger<CompensatingActions>>());

        _saga = new SubscriptionSaga(
            _planRepo.Object,
            _subRepo.Object,
            _payRepo.Object,
            _payGateway.Object,
            _invoiceRepo.Object,
            _outboxRepo.Object,
            _sagaRepo.Object,
            _unitOfWork.Object,
            _compensatingActions,
            Mock.Of<ILogger<SubscriptionSaga>>());

        SetupHappyPath();
    }

    private void SetupHappyPath()
    {
        _planRepo.Setup(r => r.GetByIdAsync(_planId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(_standardPlan);

        _subRepo.Setup(r => r.GetActiveByUserIdAsync(_userId, It.IsAny<CancellationToken>()))
            .ReturnsAsync((Subscription?)null);

        _payGateway.Setup(g => g.ChargeAsync(CardNumber, _standardPlan.PriceMonthly, "TRY", It.IsAny<CancellationToken>()))
            .ReturnsAsync(new PaymentResult(true, "txn_123", null));

        _invoiceRepo.Setup(r => r.GenerateInvoiceNumberAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync("INV-20260419-000001");
    }

    [Fact]
    public async Task ExecuteAsync_HappyPath_ReturnsActiveSubscription()
    {
        var result = await _saga.ExecuteAsync(_userId, _planId, CardNumber, null, CancellationToken.None);

        result.Should().NotBeNull();
        result.Status.Should().Be(SubscriptionStatus.Active);
        result.PlanId.Should().Be(_planId);
        result.PeriodEnd.Should().BeAfter(result.PeriodStart);
    }

    [Fact]
    public async Task ExecuteAsync_HappyPath_CreatesPaymentRecord()
    {
        await _saga.ExecuteAsync(_userId, _planId, CardNumber, null, CancellationToken.None);

        _payRepo.Verify(r => r.AddAsync(
            It.Is<Payment>(p =>
                p.Amount == _standardPlan.PriceMonthly &&
                p.Currency == "TRY" &&
                p.Status == PaymentStatus.Succeeded),
            It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task ExecuteAsync_HappyPath_CreatesInvoice()
    {
        await _saga.ExecuteAsync(_userId, _planId, CardNumber, null, CancellationToken.None);

        _invoiceRepo.Verify(r => r.AddAsync(
            It.Is<Invoice>(i => i.InvoiceNumber == "INV-20260419-000001"),
            It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task ExecuteAsync_HappyPath_PublishesOutboxEvents()
    {
        await _saga.ExecuteAsync(_userId, _planId, CardNumber, null, CancellationToken.None);

        _outboxRepo.Verify(r => r.AddAsync(
            It.Is<OutboxMessage>(m => m.EventType == "subscription.created"),
            It.IsAny<CancellationToken>()), Times.Once);

        _outboxRepo.Verify(r => r.AddAsync(
            It.Is<OutboxMessage>(m => m.EventType == "subscription.payment.processed"),
            It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task CreateSubscription_Success_OutboxPayloadMatchesSample()
    {
        var messages = new List<OutboxMessage>();
        _outboxRepo.Setup(r => r.AddAsync(It.IsAny<OutboxMessage>(), It.IsAny<CancellationToken>()))
            .Callback<OutboxMessage, CancellationToken>((message, _) => messages.Add(message));

        await _saga.ExecuteAsync(_userId, _planId, CardNumber, null, CancellationToken.None);

        EventSample.ShouldMatch(
            messages.Single(m => m.EventType == "subscription.created").Payload,
            "subscription.subscription.created");

        using var payment = JsonDocument.Parse(
            messages.Single(m => m.EventType == "subscription.payment.processed").Payload);
        payment.RootElement.EnumerateObject().Select(p => p.Name).Should()
            .BeEquivalentTo("eventId", "eventType", "timestamp", "source", "correlationId", "data");
        payment.RootElement.GetProperty("data").GetProperty("userId").GetGuid().Should().Be(_userId);
    }

    [Fact]
    public async Task ExecuteAsync_HappyPath_SagaCompletedStatus()
    {
        await _saga.ExecuteAsync(_userId, _planId, CardNumber, null, CancellationToken.None);

        _sagaRepo.Verify(r => r.UpdateAsync(
            It.Is<SagaState>(s => s.Status == SagaStatus.Completed),
            It.IsAny<CancellationToken>()), Times.AtLeastOnce);
        _unitOfWork.Verify(u => u.SaveChangesAsync(It.IsAny<CancellationToken>()), Times.Exactly(2));
    }

    [Fact]
    public async Task ExecuteAsync_PlanNotFound_ThrowsPlanNotFoundException()
    {
        _planRepo.Setup(r => r.GetByIdAsync(_planId, It.IsAny<CancellationToken>()))
            .ReturnsAsync((Plan?)null);

        var act = () => _saga.ExecuteAsync(_userId, _planId, CardNumber, null, CancellationToken.None);

        await act.Should().ThrowAsync<PlanNotFoundException>();
    }

    [Fact]
    public async Task ExecuteAsync_ActiveSubscriptionExists_ThrowsActiveSubscriptionExistsException()
    {
        var existing = new Subscription
        {
            Id = Guid.NewGuid(),
            UserId = _userId,
            Status = SubscriptionStatus.Active
        };
        _subRepo.Setup(r => r.GetActiveByUserIdAsync(_userId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(existing);

        var act = () => _saga.ExecuteAsync(_userId, _planId, CardNumber, null, CancellationToken.None);

        await act.Should().ThrowAsync<ActiveSubscriptionExistsException>();
    }

    [Fact]
    public async Task ExecuteAsync_PaymentFails_ThrowsPaymentFailedException()
    {
        _payGateway.Setup(g => g.ChargeAsync(CardNumber, _standardPlan.PriceMonthly, "TRY", It.IsAny<CancellationToken>()))
            .ReturnsAsync(new PaymentResult(false, null, "Insufficient funds"));

        var act = () => _saga.ExecuteAsync(_userId, _planId, CardNumber, null, CancellationToken.None);

        await act.Should().ThrowAsync<PaymentFailedException>();
    }

    [Fact]
    public async Task ExecuteAsync_PaymentFails_SetsSubscriptionToFailed()
    {
        _payGateway.Setup(g => g.ChargeAsync(CardNumber, _standardPlan.PriceMonthly, "TRY", It.IsAny<CancellationToken>()))
            .ReturnsAsync(new PaymentResult(false, null, "Insufficient funds"));

        // Compensation calls GetByIdAsync to find and mark the subscription as Failed.
        // Capture the subscription that AddAsync creates so GetByIdAsync can return it.
        Subscription? addedSub = null;
        _subRepo.Setup(r => r.AddAsync(It.IsAny<Subscription>(), It.IsAny<CancellationToken>()))
            .Callback<Subscription, CancellationToken>((s, _) => addedSub = s)
            .Returns(Task.CompletedTask);
        _subRepo.Setup(r => r.GetByIdAsync(It.IsAny<Guid>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(() => addedSub);

        try
        {
            await _saga.ExecuteAsync(_userId, _planId, CardNumber, null, CancellationToken.None);
        }
        catch (PaymentFailedException) { }

        // Subscription should be created first then set to Failed by compensation
        addedSub.Should().NotBeNull();
        addedSub!.Status.Should().Be(SubscriptionStatus.Failed);
    }

    [Fact]
    public async Task ExecuteAsync_InvoiceError_TriggersCompensation()
    {
        _invoiceRepo.Setup(r => r.GenerateInvoiceNumberAsync(It.IsAny<CancellationToken>()))
            .ThrowsAsync(new InvalidOperationException("DB error"));

        var act = () => _saga.ExecuteAsync(_userId, _planId, CardNumber, null, CancellationToken.None);

        await act.Should().ThrowAsync<PaymentFailedException>();

        // Compensation should have set saga to Failed
        _sagaRepo.Verify(r => r.UpdateAsync(
            It.Is<SagaState>(s => s.Status == SagaStatus.Failed),
            It.IsAny<CancellationToken>()), Times.AtLeastOnce);
        _unitOfWork.Verify(u => u.SaveChangesAsync(It.IsAny<CancellationToken>()), Times.Exactly(3));
    }

    [Theory]
    [InlineData("success")]
    [InlineData("declined")]
    [InlineData("error")]
    public async Task ExecuteAsync_AnyOutcome_DoesNotPersistCardNumber(string outcome)
    {
        if (outcome == "declined")
        {
            _payGateway.Setup(g => g.ChargeAsync(CardNumber, _standardPlan.PriceMonthly, "TRY", It.IsAny<CancellationToken>()))
                .ReturnsAsync(new PaymentResult(false, null, "Insufficient funds"));
        }
        else if (outcome == "error")
        {
            _invoiceRepo.Setup(r => r.GenerateInvoiceNumberAsync(It.IsAny<CancellationToken>()))
                .ThrowsAsync(new InvalidOperationException("DB error"));
        }

        // The saga instance is mutated in place, so snapshot state_data at each write.
        var persisted = new List<string>();
        _sagaRepo.Setup(r => r.AddAsync(It.IsAny<SagaState>(), It.IsAny<CancellationToken>()))
            .Callback<SagaState, CancellationToken>((s, _) => persisted.Add(s.StateData));
        _sagaRepo.Setup(r => r.UpdateAsync(It.IsAny<SagaState>(), It.IsAny<CancellationToken>()))
            .Callback<SagaState, CancellationToken>((s, _) => persisted.Add(s.StateData));

        try
        {
            await _saga.ExecuteAsync(_userId, _planId, CardNumber, null, CancellationToken.None);
        }
        catch (PaymentFailedException) { }

        persisted.Should().NotBeEmpty();
        persisted.Should().OnlyContain(data => !data.Contains(CardNumber) && data.Contains("\"CardLastFour\":\"4242\""));
    }

    [Fact]
    public async Task ExecuteAsync_CardNumberShorterThanFour_DoesNotThrow()
    {
        _payGateway.Setup(g => g.ChargeAsync("12", _standardPlan.PriceMonthly, "TRY", It.IsAny<CancellationToken>()))
            .ReturnsAsync(new PaymentResult(true, "txn_short", null));

        await _saga.ExecuteAsync(_userId, _planId, "12", null, CancellationToken.None);

        _payRepo.Verify(r => r.AddAsync(
            It.Is<Payment>(p => p.CardLastFour == "12"),
            It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task ExecuteAsync_DuplicatePendingInsert_ThrowsConflictWithoutCharge()
    {
        _unitOfWork.Setup(u => u.SaveChangesAsync(It.IsAny<CancellationToken>()))
            .ThrowsAsync(new ActiveSubscriptionExistsException(_userId));

        var act = () => _saga.ExecuteAsync(_userId, _planId, CardNumber, null, CancellationToken.None);

        await act.Should().ThrowAsync<ActiveSubscriptionExistsException>();
        VerifyNoCharge();
    }

    [Fact]
    public async Task ExecuteAsync_RepeatedIdempotencyKey_ThrowsConflictBeforeAnythingElse()
    {
        _sagaRepo.Setup(r => r.ExistsByIdempotencyKeyAsync($"{_userId}:key-1", It.IsAny<CancellationToken>()))
            .ReturnsAsync(true);
        _subRepo.Setup(r => r.GetActiveByUserIdAsync(_userId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new Subscription { UserId = _userId, Status = SubscriptionStatus.Active });

        var act = () => _saga.ExecuteAsync(_userId, _planId, CardNumber, "key-1", CancellationToken.None);

        await act.Should().ThrowAsync<IdempotencyConflictException>();
        VerifyNoCharge();
    }

    [Theory]
    [InlineData("key-1")]
    [InlineData(null)]
    public async Task ExecuteAsync_IdempotencyKey_IsStoredWithUserId(string? key)
    {
        SagaState? added = null;
        _sagaRepo.Setup(r => r.AddAsync(It.IsAny<SagaState>(), It.IsAny<CancellationToken>()))
            .Callback<SagaState, CancellationToken>((s, _) => added = s);

        await _saga.ExecuteAsync(_userId, _planId, CardNumber, key, CancellationToken.None);

        added!.IdempotencyKey.Should().Be(key is null ? null : $"{_userId}:{key}");
    }

    [Fact]
    public async Task ExecuteAsync_RequestCancelledAfterCharge_CompletesOrRefunds()
    {
        using var request = new CancellationTokenSource();
        _payGateway.Setup(g => g.ChargeAsync(CardNumber, _standardPlan.PriceMonthly, "TRY", It.IsAny<CancellationToken>()))
            .Callback(() => request.Cancel())
            .ReturnsAsync(new PaymentResult(true, "txn_123", null));
        _unitOfWork.Setup(u => u.SaveChangesAsync(It.IsAny<CancellationToken>()))
            .Returns<CancellationToken>(token => token.IsCancellationRequested
                ? Task.FromCanceled<int>(token)
                : Task.FromResult(1));

        var result = await _saga.ExecuteAsync(_userId, _planId, CardNumber, null, request.Token);

        result.Status.Should().Be(SubscriptionStatus.Active);
        _payGateway.Verify(g => g.ChargeAsync(
            It.IsAny<string>(), It.IsAny<decimal>(), It.IsAny<string>(), CancellationToken.None), Times.Once);
        _invoiceRepo.Verify(r => r.GenerateInvoiceNumberAsync(CancellationToken.None), Times.Once);
    }

    [Theory]
    [InlineData("payment")]
    [InlineData("invoice")]
    [InlineData("save")]
    public async Task ExecuteAsync_FailureAfterCharge_RefundsTransaction(string failingStep)
    {
        var error = new TimeoutException("DB error");
        if (failingStep == "payment")
        {
            _payRepo.Setup(r => r.AddAsync(It.IsAny<Payment>(), It.IsAny<CancellationToken>()))
                .ThrowsAsync(error);
        }
        else if (failingStep == "invoice")
        {
            _invoiceRepo.Setup(r => r.GenerateInvoiceNumberAsync(It.IsAny<CancellationToken>()))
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

        var act = () => _saga.ExecuteAsync(_userId, _planId, CardNumber, null, CancellationToken.None);

        await act.Should().ThrowAsync<PaymentFailedException>();
        _payGateway.Verify(g => g.RefundAsync("txn_123", 0, CancellationToken.None), Times.Once);
    }

    [Fact]
    public async Task ExecuteAsync_SagaStatusCannotBeSaved_StillRefunds()
    {
        _unitOfWork.SetupSequence(u => u.SaveChangesAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync(1)
            .ThrowsAsync(new TimeoutException("DB error"))
            .ThrowsAsync(new TimeoutException("DB error"))
            .ThrowsAsync(new TimeoutException("DB error"));

        var act = () => _saga.ExecuteAsync(_userId, _planId, CardNumber, null, CancellationToken.None);

        await act.Should().ThrowAsync<Exception>();
        _payGateway.Verify(g => g.RefundAsync("txn_123", 0, CancellationToken.None), Times.Once);
    }

    [Theory]
    [InlineData("check")]
    [InlineData("save")]
    public async Task ExecuteAsync_ActiveSubscriptionAppearsAfterCharge_RefundsAndThrowsConflict(string detectedBy)
    {
        if (detectedBy == "check")
        {
            _subRepo.SetupSequence(r => r.GetActiveByUserIdAsync(_userId, It.IsAny<CancellationToken>()))
                .ReturnsAsync((Subscription?)null)
                .ReturnsAsync(new Subscription { UserId = _userId, Status = SubscriptionStatus.Active });
        }
        else
        {
            _unitOfWork.SetupSequence(u => u.SaveChangesAsync(It.IsAny<CancellationToken>()))
                .ReturnsAsync(1)
                .ThrowsAsync(new ActiveSubscriptionExistsException(_userId))
                .ReturnsAsync(1)
                .ReturnsAsync(1);
        }

        var act = () => _saga.ExecuteAsync(_userId, _planId, CardNumber, null, CancellationToken.None);

        await act.Should().ThrowAsync<ActiveSubscriptionExistsException>();
        _payGateway.Verify(g => g.RefundAsync("txn_123", 0, CancellationToken.None), Times.Once);
    }

    [Theory]
    [InlineData(6, SubscriptionStatus.Failed)]
    [InlineData(4, SubscriptionStatus.PendingPayment)]
    public async Task ExecuteAsync_PendingSubscription_IsFailedOnlyWhenStale(int ageMinutes, SubscriptionStatus expected)
    {
        var pending = new Subscription
        {
            UserId = _userId,
            Status = SubscriptionStatus.PendingPayment,
            CreatedAt = DateTime.UtcNow.AddMinutes(-ageMinutes)
        };
        _subRepo.Setup(r => r.GetPendingByUserIdAsync(_userId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(pending);

        await _saga.ExecuteAsync(_userId, _planId, CardNumber, null, CancellationToken.None);

        pending.Status.Should().Be(expected);
        _subRepo.Verify(
            r => r.UpdateAsync(pending, It.IsAny<CancellationToken>()),
            expected == SubscriptionStatus.Failed ? Times.Once() : Times.Never());
    }

    private void VerifyNoCharge()
    {
        _payGateway.Verify(g => g.ChargeAsync(
            It.IsAny<string>(), It.IsAny<decimal>(), It.IsAny<string>(), It.IsAny<CancellationToken>()),
            Times.Never);
    }

    [Fact]
    public void Deserialize_StateWithoutCardLastFour_DoesNotThrow()
    {
        // Shape of a row after the scrub migration removed CardNumber.
        var data = JsonSerializer.Deserialize<CreateSubscriptionSagaData>(
            $$"""{"UserId": "{{_userId}}", "PlanId": "{{_planId}}"}""");

        data!.CardLastFour.Should().BeEmpty();
    }
}
