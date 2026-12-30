using System.ComponentModel.DataAnnotations;

namespace SubscriptionService.Api.BackgroundServices;

public class OutboxProcessorOptions
{
    public const string SectionName = "OutboxProcessor";

    /// <summary>Her döngü arasındaki bekleme süresi (saniye). Varsayılan: 5</summary>
    [Range(1, int.MaxValue, ErrorMessage = "OutboxProcessor:IntervalSeconds must be positive.")]
    public int IntervalSeconds { get; set; } = 5;

    /// <summary>Bir mesajın dead-letter'a taşınmadan önce yapabileceği maksimum deneme sayısı. Varsayılan: 10</summary>
    [Range(1, int.MaxValue, ErrorMessage = "OutboxProcessor:MaxRetryCount must be positive.")]
    public int MaxRetryCount { get; set; } = 10;

    /// <summary>Her döngüde işlenecek maksimum mesaj sayısı. Varsayılan: 50</summary>
    [Range(1, int.MaxValue, ErrorMessage = "OutboxProcessor:BatchSize must be positive.")]
    public int BatchSize { get; set; } = 50;

    /// <summary>Graceful shutdown sırasında kalan mesajları işlemek için tanınan süre (saniye). Varsayılan: 10</summary>
    [Range(1, int.MaxValue, ErrorMessage = "OutboxProcessor:ShutdownTimeoutSeconds must be positive.")]
    public int ShutdownTimeoutSeconds { get; set; } = 10;
}
