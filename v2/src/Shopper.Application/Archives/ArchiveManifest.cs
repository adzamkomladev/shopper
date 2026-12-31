using System.Text.Json.Serialization;

namespace Shopper.Application.Archives;

internal sealed record ArchiveManifest(
    int ArchiveFormat,
    string ProductVersion,
    int SchemaVersion,
    DateTimeOffset CreatedAt,
    string PublicKey,
    ArchiveShop Org,
    Dictionary<string, ArchiveRows> Tables,
    ArchivePart[] Blobs
);

internal sealed record ArchiveShop(Guid Id, string Name, string Slug);

internal sealed record ArchiveRows(long Rows, ArchivePart[] Files);

internal sealed record ArchivePart(
    string Path,
    int Bytes,
    string Sha256,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] int? Rows = null
);

[JsonSourceGenerationOptions(
    PropertyNamingPolicy = JsonKnownNamingPolicy.SnakeCaseLower,
    RespectNullableAnnotations = true,
    RespectRequiredConstructorParameters = true
)]
[JsonSerializable(typeof(ArchiveManifest))]
internal sealed partial class ArchiveJson : JsonSerializerContext;
