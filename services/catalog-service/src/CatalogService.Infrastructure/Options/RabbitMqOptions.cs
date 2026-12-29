using System.ComponentModel.DataAnnotations;

namespace CatalogService.Infrastructure.Options;

public class RabbitMqOptions
{
    public const string SectionName = "RabbitMQ";

    [Required(ErrorMessage = "RabbitMQ:ConnectionString is required.")]
    public string ConnectionString { get; set; } = string.Empty;

    [Required(ErrorMessage = "RabbitMQ:QueueName is required.")]
    public string QueueName { get; set; } = string.Empty;
}
