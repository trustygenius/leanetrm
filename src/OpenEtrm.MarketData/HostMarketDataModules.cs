namespace OpenEtrm.MarketData.CustomCurves;

// D570 Host layer: composes enabled product-module extensions into Core MarketData registries.
public static partial class RecipeEngine
{
    static partial void RegisterHostExtensions()
    {
        RegisterExtension(new PowerIntervalRecipeExtension());
    }
}
