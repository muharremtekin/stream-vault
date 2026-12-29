using System.ComponentModel.DataAnnotations;

namespace CatalogService.Infrastructure.Options;

public class MongoDbOptions
{
    public const string SectionName = "MongoDB";

    [Required(ErrorMessage = "MongoDB:ConnectionString is required.")]
    public string ConnectionString { get; set; } = string.Empty;

    [Required(ErrorMessage = "MongoDB:DatabaseName is required.")]
    public string DatabaseName { get; set; } = string.Empty;
}
