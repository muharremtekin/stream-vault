namespace SubscriptionService.Domain.Exceptions;

public class SubscriptionCancelledException : Exception
{
    public SubscriptionCancelledException(string message)
        : base(message) { }

    public SubscriptionCancelledException(string message, Exception innerException)
        : base(message, innerException) { }
}
