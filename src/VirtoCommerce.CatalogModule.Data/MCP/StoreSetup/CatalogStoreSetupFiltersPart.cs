using System;
using System.Threading.Tasks;
using VirtoCommerce.CatalogModule.Core.MCP.StoreSetup;
using VirtoCommerce.MCP.Core.Models;
using VirtoCommerce.Platform.Core.Common;
using VirtoCommerce.StoreModule.Core.MCP.StoreSetup;
using VirtoCommerce.StoreModule.Core.Model;
using CatalogPermissions = VirtoCommerce.CatalogModule.Core.ModuleConstants.Security.Permissions;

namespace VirtoCommerce.CatalogModule.Data.MCP.StoreSetup;

// A part of its own, as the back office keeps the filters behind permissions of their own. Store runs its own parts
// first, then the others by name, so this part sees the store's catalog as the catalog part leaves it.
public class CatalogStoreSetupFiltersPart(CatalogStoreSetupFilters storeFilters)
    : IStoreSetupState, IStoreSetupSection
{
    public const string PartName = "filtering";

    public virtual string Name => PartName;

    public virtual string Title => "Filtering properties";

    // Catalog registers no scope for the filters' permissions, so only a global grant counts, as in the API.
    public virtual McpSetupPermissions Permissions
    {
        get
        {
            var permissions = AbstractTypeFactory<McpSetupPermissions>.TryCreateInstance();
            permissions.Read = CatalogPermissions.CatalogBrowseFiltersRead;
            permissions.Update = CatalogPermissions.CatalogBrowseFiltersUpdate;
            permissions.Create = CatalogPermissions.CatalogBrowseFiltersUpdate;

            return permissions;
        }
    }

    public virtual Type SectionType => typeof(CatalogStoreSetupFiltersSection);

    public virtual bool IsRequiredForNewStore => false;

    // A store whose filters were never saved shows none, which sent back leaves them as they are.
    public virtual async Task<object> GetStateAsync(Store store)
    {
        ArgumentNullException.ThrowIfNull(store);

        var section = AbstractTypeFactory<CatalogStoreSetupFiltersSection>.TryCreateInstance();
        section.Filters = await storeFilters.GetStateAsync(store);

        return section;
    }

    // It needs both permissions whatever it finds, as the filters screen does; Store refuses the section without them.
    public virtual async Task<McpSetupPartPlan> PlanAsync(StoreSetupContext context, object section)
    {
        ArgumentNullException.ThrowIfNull(context);

        var filtersSection = (CatalogStoreSetupFiltersSection)section;
        var plan = AbstractTypeFactory<CatalogStoreSetupFiltersPlan>.TryCreateInstance();
        plan.RequirePermission(Permissions.Read);
        plan.RequirePermission(Permissions.Update);

        // A refused catalog section leaves no catalog to check the filters against, and its errors refuse the call.
        if (filtersSection.Filters == null ||
            (context.Plans.TryGetValue(CatalogStoreSetupPart.PartName, out var catalogPlan) && catalogPlan.Errors.Count > 0))
        {
            return plan;
        }

        await storeFilters.PlanAsync(plan, context.Store, GetCatalogId(context), filtersSection.Filters);

        return plan;
    }

    // Applied after the parts before this one, so a new store's row exists and a switched catalog is saved.
    public virtual async Task ApplyAsync(StoreSetupContext context, McpSetupPartPlan plan)
    {
        var filtersPlan = (CatalogStoreSetupFiltersPlan)plan;

        if (filtersPlan.Filters != null)
        {
            await storeFilters.SaveAsync(context.Store.Id, filtersPlan.Filters);
        }
    }

    // None for a catalog the catalog part's plan creates, which has no property yet.
    protected virtual string GetCatalogId(StoreSetupContext context)
    {
        return context.Plans.TryGetValue(CatalogStoreSetupPart.PartName, out var plan) && plan is CatalogStoreSetupPlan { IsNewCatalog: true }
            ? null
            : context.Store.Catalog;
    }
}
