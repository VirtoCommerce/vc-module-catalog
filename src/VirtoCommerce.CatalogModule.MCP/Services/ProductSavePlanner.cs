using System.Collections.Generic;
using System.Linq;
using System.Security.Claims;
using System.Text.Json;
using System.Threading.Tasks;
using VirtoCommerce.CatalogModule.Core.MCP.ProductSetup;
using VirtoCommerce.CatalogModule.Data.MCP.ProductSetup;
using VirtoCommerce.CatalogModule.MCP.Models;
using VirtoCommerce.Platform.Core.Common;

namespace VirtoCommerce.CatalogModule.MCP.Services;

// The plan of product rows for a user in a store, as save_products and its job make it: the rows read, resolved for the
// user, planned by every part, and checked for the permissions the other parts' plans name.
public class ProductSavePlanner(ProductRowReader reader, ProductRowResolver resolver, IProductSetupService setupService, CatalogAccess access)
{
    // refusedSkus: SKUs of rows refused before, by an earlier batch of the same call, whose variations are refused too.
    // numbers: the rows' places in the call, when the products are a batch of it.
    public virtual async Task<IList<ProductSetupRow>> PlanAsync(ClaimsPrincipal user, CatalogStoreView view, IList<JsonElement> products,
        bool isApprovedRun, IDictionary<string, int> refusedSkus = null, IList<int> numbers = null)
    {
        var rows = reader.Read(products);

        for (var i = 0; i < rows.Count; i++)
        {
            var row = rows[i];
            row.Number = numbers?[i] ?? row.Number;
            var parentSku = (row.GetSection(CatalogProductSetupPart.PartName) as CatalogProductSection)?.ParentSku?.Trim();
            if (!string.IsNullOrEmpty(parentSku) && refusedSkus?.TryGetValue(parentSku, out var parentNumber) == true)
            {
                row.Errors.Add($"Its parent, row {parentNumber} (SKU '{parentSku}'), was refused.");
            }
        }

        await resolver.ResolveAsync(user, view, rows, isApprovedRun);
        await setupService.PlanAsync(view.Store, rows, view.StoreCatalogs);
        CheckPartPermissions(user, rows, isApprovedRun);
        resolver.RefuseVariationsOfRefusedParents(rows);

        return rows;
    }

    // The rows of an approved change that another user requested, as PlanAsync planned them for the user who runs it, the
    // approver: the rows are planned for the requester too, in the requester's view of the store, so a row is saved only
    // when both may save it. A row refused for the requester, or whose SKU the requester resolves to another product, is
    // the requester's row, refused with the requester's reasons as the requester's dry run gives them: they name nothing
    // the requester may not see. The variations of a row refused so are refused too.
    public virtual async Task<IList<ProductSetupRow>> RefuseForRequesterAsync(ClaimsPrincipal requester, CatalogStoreView requesterView,
        IList<JsonElement> products, IList<ProductSetupRow> rows, IDictionary<string, int> refusedSkus = null, IList<int> numbers = null)
    {
        var requesterRows = await PlanAsync(requester, requesterView, products, isApprovedRun: false, refusedSkus, numbers);
        var result = rows.Select((row, i) => MergeRequesterRow(row, requesterRows[i])).ToList();
        resolver.RefuseVariationsOfRefusedParents(result);

        return result;
    }

    // The row both may save: the user's, or the requester's when the requester's is refused or names another product.
    protected virtual ProductSetupRow MergeRequesterRow(ProductSetupRow row, ProductSetupRow requesterRow)
    {
        if (!row.IsRefused && !requesterRow.IsRefused && !IsSameProduct(row, requesterRow))
        {
            requesterRow.Errors.Add($"SKU '{requesterRow.Sku}' names another product for the user who runs the change: a row names one product.");
        }

        return requesterRow.IsRefused ? requesterRow : row;
    }

    // The same product: an existing one by its id, a new one in the same catalog, as the permissions to save it are the
    // catalog's.
    protected virtual bool IsSameProduct(ProductSetupRow row, ProductSetupRow requesterRow)
    {
        if (row.IsNewProduct != requesterRow.IsNewProduct)
        {
            return false;
        }

        return row.IsNewProduct
            ? row.Product.CatalogId.EqualsIgnoreCase(requesterRow.Product.CatalogId)
            : row.Product.Id.EqualsIgnoreCase(requesterRow.Product.Id);
    }

    // The permissions another part's plan names (or its module's create or update permission), each granted globally: those
    // modules cannot limit their permissions. Catalog's own permission is checked per catalog by the resolver.
    protected virtual void CheckPartPermissions(ClaimsPrincipal user, IList<ProductSetupRow> rows, bool isApprovedRun)
    {
        var parts = setupService.GetParts().ToDictionary(x => x.Name, System.StringComparer.OrdinalIgnoreCase);

        foreach (var row in rows.Where(x => !x.IsRefused))
        {
            foreach (var (partName, plan) in row.Plans.Where(x => !x.Key.EqualsIgnoreCase(CatalogProductSetupPart.PartName) && x.Value.Changes.Count > 0))
            {
                var part = parts[partName];
                var permissions = plan.RequiredPermissions ?? [row.IsNewProduct ? part.Permissions.Create : part.Permissions.Update];

                foreach (var permission in permissions.Where(x => !string.IsNullOrEmpty(x) && !access.IsGranted(user, x, null, null)))
                {
                    plan.Errors.Add(isApprovedRun
                        ? $"The user who runs the change has no {permission} permission, which the {part.Title.ToLowerInvariant()} of SKU '{row.Sku}' needs."
                        : $"The {part.Title.ToLowerInvariant()} of SKU '{row.Sku}' needs {permission}, granted for every store: you do not have it.");
                }
            }
        }
    }
}
