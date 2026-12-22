using System.IO;
using System.Reflection;
using System.Text.Json;

namespace TSKDetail.Desktop;

internal static class EffectCatalog
{
    internal static readonly IReadOnlyDictionary<int, string> Names = LoadNames();
    private static IReadOnlyDictionary<int, string> LoadNames()
    {
        using Stream stream = Assembly.GetExecutingAssembly().GetManifestResourceStream("TSKDetail.EffectTypes.json")
            ?? throw new InvalidDataException("The client effect catalog is missing.");
        using JsonDocument json = JsonDocument.Parse(stream);
        return json.RootElement.GetProperty("skillEffectTypes").EnumerateObject()
            .ToDictionary(property => int.Parse(property.Name, System.Globalization.CultureInfo.InvariantCulture), property => property.Value.GetString()!);
    }
    internal static string Name(int type) => Names.TryGetValue(type, out string? name) ? name : $"未识别效果 {type}";
}
