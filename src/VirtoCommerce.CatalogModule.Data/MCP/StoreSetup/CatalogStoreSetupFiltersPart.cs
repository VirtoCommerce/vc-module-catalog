using System;
using System.Threading.Tasks;
using VirtoCommerce.CatalogModule.Core.MCP.StoreSetup;
using VirtoCommerce.MCP.Core.Models;
using VirtoCommerce.Platform.Core.Common;
using VirtoCommerce.StoreModule.Core.MCP.StoreSetup;
using VirtoCommerce.StoreModule.Core.Model;
using CatalogPermissions = VirtoCommerce.CatalogModule.Core.ModuleConstants.Security.Permissions;

namespace VirtoCommerce.CatalogModule.Data.MCP.StoreSetup;

// Catalog's filtering part of a store's setup, the back office's Filtering properties: the storefront's filters, the
// sidebar of its category and search pages (CatalogStoreSetupFilters). A part of its own, as the back office keeps the filters behind permissions of their own: a
// part has one read permission, and its state has no user, so the catalog part could not ask for them. Store plans and
// applies its own parts first and the others by name, so this part follows the catalog part and sees the store as that
// part leaves it: the filters are checked against the catalog the same call gives the store, and saved after it. Catalog
// registers this part in its Module.Initialize with AddStoreSetupPart.
public class CatalogStoreSetupFiltersPart(CatalogStoreSetupFilters storeFilters)
    : IStoreSetupState, IStoreSetupSection
{
    public const string PartName = "filtering";

    public virtual string Name => PartName;

    public virtual string Title => "Filtering properties";

    // The permissions of the back office's filters screen and API. Catalog registers no scope for them, so only a global
    // grant counts, as in the API.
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

    // The store's filters as the section takes them: copied into a new store's setup, the section makes the same filters.
    // A store whose filters were never saved shows none, which sent back leaves them as they are.
    public virtual async Task<object> GetStateAsync(Store store)
    {
        ArgumentNullException.ThrowIfNull(store);

        var section = AbstractTypeFactory<CatalogStoreSetupFiltersSection>.TryCreateInstance();
        section.Filters = await storeFilters.GetStateAsync(store);

        return section;
    }

    // Plans without side effects: the section's complete list, checked against the catalog the store sells from as the
    // parts before this one leave it. The plan shows the store's filters and the section is sent to change them, so the
    // plan needs both permissions whatever it finds, as the back office's screen does, and Store refuses the section to a
    // user without them.
    public virtual async Task<McpSetupPartPlan> PlanAsync(StoreSetupContext context, object section)
    {
        ArgumentNullException.ThrowIfNull(context);

        var filtersSection = (CatalogStoreSetupFiltersSection)section;
        var plan = AbstractTypeFactory<CatalogStoreSetupFiltersPlan>.TryCreateInstance();
        plan.RequirePermission(Permissions.Read);
        plan.RequirePermission(Permissions.Update);

        // Left out, the filters stay as they are. A catalog section that the catalog part refuses leaves no catalog to check
        // the filters against, and its errors refuse the call.
        if (filtersSection.Filters == null ||
            (context.Plans.TryGetValue(CatalogStoreSetupPart.PartName, out var catalogPlan) && catalogPlan.Errors.Count > 0))
        {
            return plan;
        }

        await storeFilters.PlanAsync(plan, context.Store, GetCatalogId(context), filtersSection.Filters);

        return plan;
    }

    // Saves the planned filters. Store applies them after the parts before this one: a new store's row is saved by basics
    // first, so its filters have a store to be saved in, and a store that switches catalogs is saved with its new catalog.
    public virtual async Task ApplyAsync(StoreSetupContext context, McpSetupPartPlan plan)
    {
        var filtersPlan = (CatalogStoreSetupFiltersPlan)plan;

        if (filtersPlan.Filters != null)
        {
            await storeFilters.SaveAsync(context.Store.Id, filtersPlan.Filters);
        }
    }

    // The catalog whose properties the filters name: the store's, as the catalog part's plan leaves it; none for a catalog
    // that plan creates, which has no property yet.
    protected virtual string GetCatalogId(StoreSetupContext context)
    {
        return context.Plans.TryGetValue(CatalogStoreSetupPart.PartName, out var plan) && plan is CatalogStoreSetupPlan { IsNewCatalog: true }
            ? null
            : context.Store.Catalog;
    }
}
