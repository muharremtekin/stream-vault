namespace SubscriptionService.Domain.Exceptions;

public class IdempotencyConflictException : Exception
{
    public IdempotencyConflictException()
        : base("A request with this Idempotency-Key was already received.") { }

    public IdempotencyConflictException(string message)
        : base(message) { }

    public IdempotencyConflictException(string message, Exception innerException)
        : base(message, innerException) { }
}
