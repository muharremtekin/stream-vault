using System.ComponentModel.DataAnnotations;

namespace UserService.Infrastructure.Options;

public class RabbitMqOptions
{
    public const string SectionName = "RabbitMQ";

    [Required(ErrorMessage = "RabbitMQ:ConnectionString is required.")]
    public string ConnectionString { get; set; } = string.Empty;
}
