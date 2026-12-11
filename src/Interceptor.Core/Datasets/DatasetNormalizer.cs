using System.Text.Json;

namespace Interceptor.Core.Datasets;

public interface IDatasetNormalizer
{
    string Module { get; }
    string Name { get; }
    int SchemaVersion { get; }
    string Model { get; }
    JsonElement Normalize(JsonElement data);
}

public sealed class DatasetNormalizer<T>(string module, string name, Func<JsonElement,T> normalize,int schemaVersion=1)
    : IDatasetNormalizer
{
    private static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web);
    public string Module => module;
    public string Name => name;
    public int SchemaVersion => schemaVersion;
    public string Model => typeof(T).Name;
    public JsonElement Normalize(JsonElement data) => JsonSerializer.SerializeToElement(normalize(data),Options);
}
