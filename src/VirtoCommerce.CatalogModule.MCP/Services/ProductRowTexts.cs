using System.Globalization;
using VirtoCommerce.CatalogModule.Core.MCP.ProductSetup;

namespace VirtoCommerce.CatalogModule.MCP.Services;

// The words the product tools' previews and refusals give a row and a number of products, alike in every tool.
internal static class ProductRowTexts
{
    // "Row 3 (HP-M404DN): " and the row's reasons.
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
