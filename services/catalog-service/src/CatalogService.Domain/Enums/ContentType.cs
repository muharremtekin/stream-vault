using System.Text.Json.Serialization;

namespace CatalogService.Domain.Enums;

[JsonConverter(typeof(JsonStringEnumConverter))]
public enum ContentType
{
    Movie = 0,
    Series = 1
}
