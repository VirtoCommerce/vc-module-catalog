using System.Globalization;
using VirtoCommerce.CatalogModule.Core.MCP.ProductSetup;

namespace VirtoCommerce.CatalogModule.MCP.Services;

// Shared, so every product tool words a row alike.
internal static class ProductRowTexts
{
    public static string GetRefusalText(ProductSetupRow row)
    {
        return $"Row {row.Number}{GetSkuText(row)}: {string.Join(" ", row.GetErrors())}";
    }

    public static string CountProducts(int count)
    {
        return count == 1 ? "1 product" : string.Create(CultureInfo.InvariantCulture, $"{count:N0} products");
    }

    private static string GetSkuText(ProductSetupRow row)
    {
        return string.IsNullOrEmpty(row.Sku) ? string.Empty : $" ({row.Sku})";
    }
}
