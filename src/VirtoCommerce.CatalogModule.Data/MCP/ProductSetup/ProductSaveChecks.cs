using System.Linq;
using System.Threading.Tasks;
using FluentValidation;
using VirtoCommerce.CatalogModule.Core.Model;

namespace VirtoCommerce.CatalogModule.Data.MCP.ProductSetup;

// The checks ItemService runs when it saves a product, so a plan refuses a product the save would refuse before the
// approval, instead of the job failing the whole batch that holds it.
public class ProductSaveChecks(AbstractValidator<CatalogProduct> productValidator, AbstractValidator<IHasProperties> propertiesValidator)
{
    // Null when the save takes the product.
    public virtual async Task<string> GetRefusalAsync(string sku, CatalogProduct product)
    {
        var results = new[] { await productValidator.ValidateAsync(product), await propertiesValidator.ValidateAsync(product) };
        var messages = results
            .SelectMany(x => x.Errors)
            .Select(x => x.ErrorMessage?.Trim())
            .Where(x => !string.IsNullOrEmpty(x))
            .Select(x => x.EndsWith('.') ? x : $"{x}.")
            .Distinct()
            .ToList();

        return messages.Count == 0 ? null : $"SKU '{sku}' cannot be saved: {string.Join(" ", messages)}";
    }
}
