using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Linq;
using System.Security.Claims;
using System.Text.Json;
using System.Threading.Tasks;
using ModelContextProtocol;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;
using VirtoCommerce.CatalogModule.Core.Model;
using VirtoCommerce.CatalogModule.Core.Search;
using VirtoCommerce.CatalogModule.Data.MCP.ProductSetup;
using VirtoCommerce.CatalogModule.MCP.Models;
using VirtoCommerce.CatalogModule.MCP.Services;
using VirtoCommerce.MCP.Core;
using VirtoCommerce.MCP.Core.Attributes;
using VirtoCommerce.MCP.Core.Extensions;
using VirtoCommerce.Platform.Core.Common;
using VirtoCommerce.Platform.Core.Settings;
using VirtoCommerce.StoreModule.Core.Model;
using CatalogPermissions = VirtoCommerce.CatalogModule.Core.ModuleConstants.Security.Permissions;

namespace VirtoCommerce.CatalogModule.MCP.Tools;

// A catalog's categories, properties and links: a physical catalog's tree set up in one call and changed afterwards, and a
// virtual catalog created from links and changed afterwards (CatalogSetupTools.Virtual.cs). Each takes the catalog by its
// id, as a catalog may be shared by several stores, and waits for approval; the preview says how many stores the change
// reaches.
[McpServerToolType]
[McpScope(McpScopes.Admin)]
public partial class CatalogSetupTools(
    CatalogAccess access,
    CatalogDraftTree draftTree,
    CatalogChangePlanner planner,
    CatalogChangeApplier applier,
    CatalogReach reach,
    CatalogBackOfficeLinks links,
    ProductIndexingTexts indexingTexts,
    CatalogLinkPlanner linkPlanner,
    ICatalogSearchService catalogSearchService,
    ISettingsManager settingsManager)
{
    // The most categories and properties of one setup_catalog call, and changes of one apply_catalog_changes call: an
    // approved change runs within one request. The tools' descriptions name the same numbers; a test keeps them equal.
    public const int MaxCategories = 100;
    public const int MaxProperties = 50;
    public const int MaxChanges = 100;

    // The most applied changes a partial failure names.
    public const int MaxNamedChanges = 10;

    // The actions of the previews and answers.
    public const string SetupAction = "setup";
    public const string ApplyAction = "apply";
    public const string CreateVirtualAction = "create";
    public const string ApplyVirtualAction = "apply_virtual";

    // The operations each changes tool takes.
    public static readonly IReadOnlyList<string> PhysicalOperations =
    [
        CatalogChangeOperations.AddCategory, CatalogChangeOperations.RenameCategory, CatalogChangeOperations.MoveCategory,
        CatalogChangeOperations.RemoveCategory, CatalogChangeOperations.AddProperty, CatalogChangeOperations.ChangeProperty,
        CatalogChangeOperations.RemoveProperty,
    ];

    public static readonly IReadOnlyList<string> VirtualOperations =
    [
        CatalogChangeOperations.AddCategory, CatalogChangeOperations.RenameCategory, CatalogChangeOperations.MoveCategory,
        CatalogChangeOperations.RemoveCategory, CatalogChangeOperations.AddLink, CatalogChangeOperations.RemoveLink,
    ];

    [McpServerTool(Name = "setup_catalog", ReadOnly = false, Destructive = false, Idempotent = true)]
    [McpPermission(CatalogPermissions.CategoriesCreate)]
    [McpRequiresApproval]
    [Description("Set up a physical catalog's category tree and its categories' properties in one call. Categories are matched by name " +
        "under their parent, ignoring case: what exists is left as it is, the rest is added, and nothing is removed, so the call is safe " +
        "to repeat. A category is { name, properties?, children? }; a property is { name, display_name?, type?, required?, multivalue?, " +
        "values?, applies_to? }: type short_text (the default), long_text, number, integer, boolean or date_time; applies_to product (the " +
        "default) or variation, for the variation axes; values make it a dictionary property with those values. A property's name has " +
        "Latin letters, digits and underscores; display_name carries the words customers see. A category's products have the properties " +
        "of the categories above it too. At most 100 categories and 50 properties a call. Call it with dryRun first. The change is " +
        "submitted for approval: tell the user an approver must approve it.")]
    public async Task<CatalogChangePreview> SetupCatalog(
        RequestContext<CallToolRequestParams> context,
        [Description("Id of a physical catalog, as get_catalog_overview names it.")] string catalog_id,
        [Description("The top-level categories, each with its properties and children.")] List<JsonElement> categories,
        bool dryRun = false)
    {
        var user = context.User;
        var catalog = await GetPhysicalCatalogAsync(user, catalog_id);
        var request = ReadCategories(categories);
        var draft = await draftTree.CreateAsync(user, catalog, isApprovedRun: !dryRun);
        var plan = await planner.PlanSetupAsync(draft, request);

        if (plan.Errors.Count == 0 && plan.Changes.Count == 0)
        {
            throw new McpException($"Nothing to change: catalog '{catalog.Name}' already has these categories and properties." +
                (plan.Warnings.Count > 0 ? $" {string.Join(" ", plan.Warnings)}" : string.Empty));
        }

        return await RunAsync(user, SetupAction, plan, dryRun);
    }

    [McpServerTool(Name = "apply_catalog_changes", ReadOnly = false, Destructive = true, Idempotent = false)]
    [McpPermission(CatalogPermissions.Update)]
    [McpRequiresApproval]
    [Description("Change an existing physical catalog: one change or several, applied in order with one approval. Each change is an " +
        "object with one key, its operation: add_category { parent?, name }; rename_category { category, name }; move_category { category, " +
        "parent? }; remove_category { category }; add_property { category?, property: { name, display_name?, type?, required?, multivalue?, " +
        "values?, applies_to? } }; change_property { category?, property, display_name?, required?, add_values?, remove_values? }; " +
        "remove_property { category?, property }. A category is its path as get_catalog_structure shows it, such as 'Printers > Laser', or " +
        "its id; parent left out is the catalog's root; a property is named by its name, and category says whose, the catalog's own when " +
        "left out. A change sees the changes before it. The preview of a removal says what is lost: a category goes with its " +
        "subcategories and the products filed under them, a property with its values; neither can be undone. At most 100 changes a call. " +
        "Call it with dryRun first. The change is submitted for approval: tell the user an approver must approve it.")]
    public async Task<CatalogChangePreview> ApplyCatalogChanges(
        RequestContext<CallToolRequestParams> context,
        [Description("Id of a physical catalog, as get_catalog_overview names it.")] string catalog_id,
        [Description("The changes, in the order they are applied, each { \"<operation>\": { fields } }.")] List<JsonElement> changes,
        bool dryRun = false)
    {
        var user = context.User;
        var catalog = await GetPhysicalCatalogAsync(user, catalog_id);
        var request = ReadChanges(changes, PhysicalOperations);
        var draft = await draftTree.CreateAsync(user, catalog, isApprovedRun: !dryRun);
        var plan = await planner.PlanChangesAsync(draft, request);

        return await RunAsync(user, ApplyAction, plan, dryRun);
    }

    // A physical catalog whose categories the user may read; one the user may not read is answered as an unknown one.
    protected virtual async Task<Catalog> GetPhysicalCatalogAsync(ClaimsPrincipal user, string catalogId)
    {
        var catalog = await access.GetReadableCatalogAsync(user, catalogId);
        await access.EnsureAllowedAsync(user, catalog, CatalogPermissions.CategoriesRead,
            $"Your {CatalogPermissions.CategoriesRead} permission does not cover catalog '{catalogId}'.");

        if (catalog.IsVirtual)
        {
            throw new McpException($"Catalog '{catalog.Name}' is a virtual catalog: its categories link to categories of physical catalogs. " +
                "create_virtual_catalog and apply_virtual_catalog_changes build it.");
        }

        return catalog;
    }

    // The plan comes first, in the approved change too: the permissions it needs are checked before it is shown, refused or
    // applied. The requester's dry run is repeated at approval, and the approved run checks them again for the approver.
    protected virtual async Task<CatalogChangePreview> RunAsync(ClaimsPrincipal user, string action, CatalogChangePlan plan, bool dryRun)
    {
        if (plan.Errors.Count > 0)
        {
            throw await CreateRefusalAsync(plan.Errors);
        }

        await EnsurePermissionsAsync(user, plan);

        // The stores the change reaches, read before it: removing a category linked into a virtual catalog takes it out of
        // the stores of that catalog too.
        var storesByCatalog = await reach.GetStoresByCatalogAsync();

        if (!dryRun)
        {
            var result = await applier.ApplyAsync(plan);

            if (result.Failed != null)
            {
                throw new McpException(GetPartialFailureMessage(action, plan, result));
            }
        }

        return await CreatePreviewAsync(user, action, plan, storesByCatalog, dryRun);
    }

    // Each permission a planned change needs, on its object, through the catalog handler; every refusal at once.
    protected virtual async Task EnsurePermissionsAsync(ClaimsPrincipal user, CatalogChangePlan plan)
    {
        var refusals = new List<string>();

        foreach (var need in plan.Changes.SelectMany(x => x.Permissions))
        {
            if (!refusals.Contains(need.Refusal) && !await access.IsAllowedAsync(user, need.Resource, need.Permission))
            {
                refusals.Add(need.Refusal);
            }
        }

        if (refusals.Count > 0)
        {
            throw new McpForbiddenException(string.Join(" ", refusals));
        }
    }

    protected virtual IList<CatalogSetupCategory> ReadCategories(List<JsonElement> categories)
    {
        if (categories.IsNullOrEmpty())
        {
            throw new McpException("categories is empty: send the top-level categories, each with its properties and children.");
        }

        var errors = new List<string>();
        var result = ReadEach<CatalogSetupCategory>(categories, "categories", errors);

        if (errors.Count > 0)
        {
            throw new McpException(string.Join(" ", errors));
        }

        var (categoryCount, propertyCount) = CountTree(result);

        if (categoryCount > MaxCategories || propertyCount > MaxProperties)
        {
            throw new McpException($"The tree has {CountThings(categoryCount, "category", "categories") ?? "0 categories"} and " +
                $"{CountThings(propertyCount, "property", "properties") ?? "0 properties"}; a call takes at most {MaxCategories} categories and " +
                $"{MaxProperties} properties. Send it in parts: setup_catalog leaves what exists as it is, so a part repeats nothing.");
        }

        return result;
    }

    protected virtual IList<CatalogChangeRequest> ReadChanges(List<JsonElement> changes, IReadOnlyList<string> operations)
    {
        if (changes.IsNullOrEmpty())
        {
            throw new McpException("changes is empty: send one change or several, each { \"<operation>\": { fields } }.");
        }

        if (changes.Count > MaxChanges)
        {
            throw new McpException($"{changes.Count} changes were sent; a call takes at most {MaxChanges}. Send them in several calls.");
        }

        var result = new List<CatalogChangeRequest>();
        var errors = new List<string>();

        for (var i = 0; i < changes.Count; i++)
        {
            var change = ReadChange(changes[i], i, operations, errors);

            if (change != null)
            {
                result.Add(change);
            }
        }

        if (errors.Count > 0)
        {
            throw new McpException(string.Join(" ", errors));
        }

        return result;
    }

    // The change at index: an object with one key, an operation the tool takes, whose value is that operation's fields;
    // null when it cannot be read, with the error.
    protected virtual CatalogChangeRequest ReadChange(JsonElement json, int index, IReadOnlyList<string> operations, IList<string> errors)
    {
        var path = $"changes[{index}]";
        var fields = json.ValueKind == JsonValueKind.Object ? json.EnumerateObject().ToList() : null;

        if (fields?.Count != 1)
        {
            errors.Add($"{path}: a change is an object with one key, its operation, such as {{ \"rename_category\": {{ \"category\": " +
                "\"Printers > Laser\", \"name\": \"Laser printers\" }} }}.");
            return null;
        }

        var operation = fields[0].Name.ToLowerInvariant();
        var payloadType = operations.Contains(operation) ? GetPayloadType(operation) : null;

        if (payloadType == null)
        {
            errors.Add($"{path}: '{fields[0].Name}' is not an operation. The operations are {string.Join(", ", operations.Take(operations.Count - 1))} " +
                $"and {operations[^1]}.");
            return null;
        }

        var payload = Read(fields[0].Value, payloadType, $"{path}.{operation}", errors);

        if (payload == null)
        {
            return null;
        }

        var change = AbstractTypeFactory<CatalogChangeRequest>.TryCreateInstance();
        change.Number = index + 1;
        change.Operation = operation;
        change.Payload = payload;

        return change;
    }

    // The type of an operation's fields; null for a name that is no operation.
    protected virtual Type GetPayloadType(string operation)
    {
        return operation switch
        {
            CatalogChangeOperations.AddCategory => typeof(AddCategoryChange),
            CatalogChangeOperations.RenameCategory => typeof(RenameCategoryChange),
            CatalogChangeOperations.MoveCategory => typeof(MoveCategoryChange),
            CatalogChangeOperations.RemoveCategory => typeof(RemoveCategoryChange),
            CatalogChangeOperations.AddProperty => typeof(AddPropertyChange),
            CatalogChangeOperations.ChangeProperty => typeof(ChangePropertyChange),
            CatalogChangeOperations.RemoveProperty => typeof(RemovePropertyChange),
            CatalogChangeOperations.AddLink => typeof(AddLinkChange),
            CatalogChangeOperations.RemoveLink => typeof(RemoveLinkChange),
            _ => null,
        };
    }

    protected virtual T Read<T>(JsonElement json, string path, IList<string> errors)
    {
        return (T)Read(json, typeof(T), path, errors);
    }

    // One input object, read with McpSerialization.StrictOptions; a field it does not have, or a value of the wrong kind, is
    // an error with its path.
    protected virtual object Read(JsonElement json, Type type, string path, IList<string> errors)
    {
        if (json.ValueKind != JsonValueKind.Object)
        {
            errors.Add($"{path}: an object is expected.");
            return null;
        }

        try
        {
            return json.Deserialize(type, McpSerialization.StrictOptions);
        }
        catch (JsonException ex)
        {
            var at = string.IsNullOrEmpty(ex.Path) || ex.Path == "$" ? path : $"{path}{ex.Path.TrimStart('$')}";
            errors.Add(McpSerialization.TryGetUnmappedMember(ex, out _)
                ? $"{at}: not a field it takes. The tool's description lists the fields."
                : $"{at}: a value of the wrong kind. The tool's description lists the fields.");

            return null;
        }
    }

    // Each element read with Read<T> at its path, "categories[0]" and on; an element that cannot be read adds its error and
    // is left out.
    private List<T> ReadEach<T>(List<JsonElement> elements, string path, IList<string> errors)
        where T : class
    {
        var result = new List<T>();

        for (var i = 0; i < (elements?.Count ?? 0); i++)
        {
            var item = Read<T>(elements[i], $"{path}[{i}]", errors);

            if (item != null)
            {
                result.Add(item);
            }
        }

        return result;
    }

    protected virtual (int Categories, int Properties) CountTree(IList<CatalogSetupCategory> categories)
    {
        var categoryCount = 0;
        var propertyCount = 0;
        var stack = new Stack<CatalogSetupCategory>(categories.Where(x => x != null));

        while (stack.Count > 0)
        {
            var category = stack.Pop();
            categoryCount++;
            propertyCount += category.Properties?.Count ?? 0;

            foreach (var child in (category.Children ?? []).Where(x => x != null))
            {
                stack.Push(child);
            }
        }

        return (categoryCount, propertyCount);
    }

    // A refusal names every error, then the Catalog screen, where a person can also make the change.
    protected virtual async Task<McpException> CreateRefusalAsync(IEnumerable<string> errors)
    {
        var link = await links.GetCatalogLinkAsync();

        return new McpException($"The change was refused, and nothing was changed. {string.Join(" ", errors)} Back office: {"Catalog".WithLink(link)}.");
    }

    protected virtual async Task<CatalogChangePreview> CreatePreviewAsync(ClaimsPrincipal user, string action, CatalogChangePlan plan,
        IDictionary<string, IList<Store>> storesByCatalog, bool dryRun)
    {
        var catalog = plan.Draft.Catalog;
        var preview = AbstractTypeFactory<CatalogChangePreview>.TryCreateInstance();
        preview.Action = action;
        preview.ObjectType = "catalog";
        // A catalog the call creates gets its id when it is saved: a dry run's id is not the one it will have.
        preview.ObjectId = plan.Draft.IsNewCatalog && dryRun ? null : catalog.Id;
        preview.ObjectName = catalog.Name;
        preview.DryRun = dryRun;
        preview.Summary = GetSummary(plan);

        foreach (var row in plan.Changes.SelectMany(x => x.Changes))
        {
            preview.Changes.Add(row);
        }

        // Every store that sells from the catalog sees the change: the readable ones are named; the approved run's answer is
        // kept for the requester, so it counts them only.
        var storeCount = storesByCatalog.TryGetValue(catalog.Id, out var stores) ? stores.Count : 0;
        preview.SoldBy = plan.Draft.IsApprovedRun ? CountStores(storeCount) : reach.Describe(user, storesByCatalog, catalog.Id);
        AddWarnings(preview, action, plan, storeCount);

        preview.Storefront = await indexingTexts.GetIndexingSentenceAsync(await links.GetSearchIndexLinkAsync());
        preview.BackOffice = await links.GetCatalogLinkAsync();
        preview.NextStep = dryRun
            ? "Show the user the changes and the warnings. A dry run is submitted by calling again without dryRun; the change then waits in " +
                "Agent approvals."
            : GetAppliedNextStep(action, catalog);

        return preview;
    }

    // The preview's warnings: the stores the change reaches, the plan's own warnings, and that several changes are not one
    // transaction.
    protected virtual void AddWarnings(CatalogChangePreview preview, string action, CatalogChangePlan plan, int storeCount)
    {
        if (storeCount > 0)
        {
            preview.AddWarning($"The change reaches the {CountStores(storeCount)} that sell from this catalog.");
        }

        foreach (var warning in plan.Changes.SelectMany(x => x.Warnings).Concat(plan.Warnings))
        {
            preview.AddWarning(warning);
        }

        if (plan.Changes.Count > 1)
        {
            preview.AddWarning(action == SetupAction
                ? "Not a transaction: if a step fails, the steps before it stay applied; the answer says which, and the same call repeated finishes it."
                : "Not a transaction: if a change fails, the changes before it stay applied; the answer says which.");
        }
    }

    // "Adds 3 categories and 5 properties; removes 1 category. Already there, left as they are: 2 categories."
    protected virtual string GetSummary(CatalogChangePlan plan)
    {
        var counts = new List<(string Verb, string Things)>
        {
            ("creates", Count(plan, CatalogChangeOperations.CreateCatalog, "virtual catalog", "virtual catalogs")),
            ("adds", Count(plan, CatalogChangeOperations.AddCategory, "category", "categories")),
            ("adds", Count(plan, CatalogChangeOperations.AddLink, "link", "links")),
            ("adds", Count(plan, CatalogChangeOperations.AddProperty, "property", "properties")),
            ("renames", Count(plan, CatalogChangeOperations.RenameCategory, "category", "categories")),
            ("moves", Count(plan, CatalogChangeOperations.MoveCategory, "category", "categories")),
            ("changes", Count(plan, CatalogChangeOperations.ChangeProperty, "property", "properties")),
            ("removes", Count(plan, CatalogChangeOperations.RemoveCategory, "category", "categories")),
            ("removes", Count(plan, CatalogChangeOperations.RemoveProperty, "property", "properties")),
            ("removes", Count(plan, CatalogChangeOperations.RemoveLink, "link", "links")),
        };
        var parts = counts
            .Where(x => x.Things != null)
            .GroupBy(x => x.Verb)
            .Select(x => $"{x.Key} {string.Join(" and ", x.Select(item => item.Things))}")
            .ToList();
        var unchanged = new[]
        {
            CountThings(plan.UnchangedCategories, "category", "categories"),
            CountThings(plan.UnchangedProperties, "property", "properties"),
        }.Where(x => x != null).ToList();

        var summary = string.Join("; ", parts);
        summary = summary.Length == 0 ? summary : $"{char.ToUpperInvariant(summary[0])}{summary[1..]}.";

        return unchanged.Count == 0 ? summary : $"{summary} Already there, left as they are: {string.Join(" and ", unchanged)}.";
    }

    protected virtual string Count(CatalogChangePlan plan, string operation, string one, string many)
    {
        return CountThings(plan.Changes.Count(x => x.Operation == operation), one, many);
    }

    // "1 category", "3 categories"; null for none.
    protected virtual string CountThings(int count, string one, string many)
    {
        return count switch
        {
            0 => null,
            1 => $"1 {one}",
            _ => $"{count} {many}",
        };
    }

    protected virtual string GetPartialFailureMessage(string action, CatalogChangePlan plan, CatalogChangeApplyResult result)
    {
        var applied = DescribeApplied(result);
        var notApplied = DescribeNotApplied(result);
        var created = result.Applied.Any(x => x.Operation == CatalogChangeOperations.CreateCatalog);
        var repeat = action switch
        {
            SetupAction => " Repeat the same call to finish it: what exists is left as it is.",
            CreateVirtualAction when created => $" The virtual catalog exists, with id {plan.Draft.Catalog.Id}: send what was not applied with " +
                "apply_virtual_catalog_changes.",
            CreateVirtualAction => " The same call repeated tries again.",
            _ => " Send the changes that were not applied again.",
        };
        var show = plan.Draft.Catalog.IsVirtual ? "get_virtual_catalog" : "get_catalog_structure";

        return $"Catalog '{plan.Draft.Catalog.Name}' is changed only in part. Applied: {applied}. Failed: {result.Failed.Label}: {result.Error}" +
            $"{notApplied} Nothing was rolled back.{repeat} {show} shows the catalog as it is now.";
    }

    // The applied changes by their labels, the first MaxNamedChanges named and the rest counted; "nothing" for none.
    protected virtual string DescribeApplied(CatalogChangeApplyResult result)
    {
        if (result.Applied.Count == 0)
        {
            return "nothing";
        }

        var more = result.Applied.Count > MaxNamedChanges ? $" and {result.Applied.Count - MaxNamedChanges} more" : string.Empty;

        return string.Join("; ", result.Applied.Take(MaxNamedChanges).Select(x => x.Label)) + more;
    }

    // " Not applied: 3 changes after it."; empty when the failed change was the last.
    protected virtual string DescribeNotApplied(CatalogChangeApplyResult result)
    {
        if (result.NotApplied.Count == 0)
        {
            return string.Empty;
        }

        var changes = result.NotApplied.Count == 1 ? "change" : "changes";

        return $" Not applied: {result.NotApplied.Count} {changes} after it.";
    }

    // What follows an applied change: a new virtual catalog is given to a store with store setup, which this tool never does.
    protected virtual string GetAppliedNextStep(string action, Catalog catalog)
    {
        return action switch
        {
            CreateVirtualAction => $"Applied. Give the virtual catalog to a store with store setup: apply_store_setup with the section catalog: " +
                $"{{ \"id\": \"{catalog.Id}\" }} for an existing store, or create_configured_store for a new one. The store's customers then browse it.",
            ApplyVirtualAction => "Applied. get_virtual_catalog shows the catalog's categories and links.",
            _ => "Applied. get_catalog_structure shows the catalog's categories and properties.",
        };
    }

    protected virtual string CountStores(int count)
    {
        return count == 1 ? "1 store" : $"{count} stores";
    }
}
