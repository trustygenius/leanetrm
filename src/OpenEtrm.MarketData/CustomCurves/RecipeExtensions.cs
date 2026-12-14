using System.Collections.Concurrent;
using System.Collections.Immutable;

namespace OpenEtrm.MarketData.CustomCurves;

public interface IRecipeNodeExtension
{
    string Kind { get; }
    bool AcceptsAsOutputInput { get; }
    ImmutableArray<string> Parameters { get; }
    ImmutableDictionary<string, string> Ports(RecipeNode node);
    void ValidateSettings(RecipeNode node);
    string TopologyRefusalCode { get; }
    string TopologyRefusalMessage { get; }
}

public static partial class RecipeEngine
{
    private static readonly ConcurrentDictionary<string, IRecipeNodeExtension> Extensions = new(StringComparer.Ordinal);

    static RecipeEngine() => RegisterHostExtensions();

    static partial void RegisterHostExtensions();

    public static void RegisterExtension(IRecipeNodeExtension extension)
    {
        ArgumentNullException.ThrowIfNull(extension);
        if (string.IsNullOrWhiteSpace(extension.Kind))
            throw new ArgumentException("Recipe node extension kind is required.", nameof(extension));
        Extensions[extension.Kind] = extension;
    }

    public static IRecipeNodeExtension? GetExtension(string kind) => TryGetExtension(kind);

    public static bool HasOutputExtension(RecipeDefinition definition) => TryGetOutputExtension(definition) is not null;

    internal static IRecipeNodeExtension? TryGetExtension(string kind) =>
        Extensions.TryGetValue(kind, out var extension) ? extension : null;

    internal static IRecipeNodeExtension? TryGetOutputExtension(RecipeDefinition definition)
    {
        var output = definition.Nodes.FirstOrDefault(n => n.Id == definition.Output);
        if (output is null || !output.Inputs.TryGetValue("values", out var id))
            return null;
        var upstream = definition.Nodes.FirstOrDefault(n => n.Id == id);
        return upstream is not null && Extensions.TryGetValue(upstream.Kind, out var extension) && extension.AcceptsAsOutputInput
            ? extension
            : null;
    }
}
