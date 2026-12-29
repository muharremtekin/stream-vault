using System.ComponentModel.DataAnnotations;

namespace SubscriptionService.Api.BackgroundServices;

public class SubscriptionRenewalOptions
{
    public const string SectionName = "SubscriptionRenewal";

    [Range(1, int.MaxValue, ErrorMessage = "SubscriptionRenewal:IntervalSeconds must be positive.")]
    public int IntervalSeconds { get; set; } = 3600;

    [Range(1, int.MaxValue, ErrorMessage = "SubscriptionRenewal:BatchSize must be positive.")]
    public int BatchSize { get; set; } = 100;
}
