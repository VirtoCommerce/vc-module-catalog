using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.EntityFrameworkCore;
using VirtoCommerce.CatalogModule.Data.Repositories;
using VirtoCommerce.Platform.Data.Infrastructure;

namespace VirtoCommerce.CatalogModule.MCP.Services;

// The variations of products, read from the database in one query: a deletion takes them with their product, and a
// change of a product's state leaves them as they are, which the answer says.
public class ProductVariations(Func<ICatalogRepository> repositoryFactory)
{
    // The ids of each product's variations, by product id; a product without variations is left out.
    public virtual async Task<IDictionary<string, IList<string>>> GetIdsByProductAsync(IList<string> productIds)
    {
        var result = new Dictionary<string, IList<string>>(StringComparer.OrdinalIgnoreCase);
        var ids = productIds.Where(x => !string.IsNullOrEmpty(x)).Distinct(StringComparer.OrdinalIgnoreCase).ToList();

        if (ids.Count == 0)
        {
            return result;
        }

        using var repository = repositoryFactory();
        repository.DisableChangesTracking();

        var variations = await repository.Items
            .Where(x => ids.Contains(x.ParentId))
            .Select(x => new { x.Id, x.ParentId })
            .ToListAsync();

        foreach (var group in variations.GroupBy(x => x.ParentId, StringComparer.OrdinalIgnoreCase))
        {
            result[group.Key] = group.Select(x => x.Id).ToList();
        }

        return result;
    }
}
