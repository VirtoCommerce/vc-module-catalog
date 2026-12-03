using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using FluentValidation;
using ModelContextProtocol;
using VirtoCommerce.CatalogModule.Core.Model;
using VirtoCommerce.CatalogModule.Core.Model.Search;
using VirtoCommerce.CatalogModule.Core.Search;
using VirtoCommerce.CatalogModule.Core.Services;
using VirtoCommerce.CatalogModule.Data.Validation;
using VirtoCommerce.CatalogModule.MCP.Models;
using VirtoCommerce.MCP.Core;
using VirtoCommerce.MCP.Core.Models;
using VirtoCommerce.Platform.Core.Common;
using CatalogPermissions = VirtoCommerce.CatalogModule.Core.ModuleConstants.Security.Permissions;

namespace VirtoCommerce.CatalogModule.MCP.Services;

// Plans setup_catalog and apply_catalog_changes on a draft of the catalog: each change is checked as the save and the back
// office check it, against the data of the moment and the changes before it, and nothing is saved. A change names the
// permissions it needs; the tools check them for the user of the call.
public class CatalogChangePlanner(
    CatalogDraftTree draftTree,
    CatalogAccess access,
    CatalogRemovalCounter removalCounter,
    CatalogLinkPlanner linkPlanner,
    ICatalogService catalogService,
    IPropertyService propertyService,
    IPropertyDictionaryItemSearchService dictionaryItemSearchService,
    AbstractValidator<Property> propertyValidator,
    AbstractValidator<CategoryPropertyValidationRequest> propertyNameValidator)
{
    // The longest category code CategoryValidator takes.
    public const int MaxCodeLength = 64;

    // The longest dictionary value and display name the database keeps (PropertyDictionaryItemEntity.Alias,
    // PropertyDisplayNameEntity.Name).
    public const int MaxTextLength = 512;

    // The failure of CategoryPropertyNameValidator, the back office's check of a new property's name, for a name that a
    // property of another type has.
    public const string NameTypeClash = "global-property-name-type";

    protected const string AddedByThisCall = "The property is added by this call: put its whole definition into its add_property.";

    public virtual async Task<CatalogChangePlan> PlanSetupAsync(CatalogDraft draft, IList<CatalogSetupCategory> categories)
    {
        var plan = CreatePlan(draft);
        var withProperties = new List<(CatalogDraftCategory Node, CatalogSetupCategory Request)>();
        var level = categories.Select(x => (Parent: draft.Root, Request: x)).ToList();

        // Categories first, level by level: a category is added after its parent, and one level's categories are saved
        // together.
        while (level.Count > 0)
        {
            var next = new List<(CatalogDraftCategory Parent, CatalogSetupCategory Request)>();

            foreach (var (parent, request) in level)
            {
                var label = $"category '{JoinPath(parent.Path, request?.Name)}'";
                var node = await TryPlanAsync(plan, label, () => PlanSetupCategoryAsync(plan, parent, request));

                // A refused category is not set up, nor anything under it.
                if (node == null)
                {
                    continue;
                }

                if (!request.Properties.IsNullOrEmpty())
                {
                    withProperties.Add((node, request));
                }

                next.AddRange((request.Children ?? []).Select(x => (node, x)));
            }

            level = next;
        }

        // Then the properties, a category's after those of the categories above it, which it inherits.
        foreach (var (node, request) in withProperties)
        {
            foreach (var property in request.Properties)
            {
                await TryPlanAsync(plan, $"property '{property?.Name}' of {draftTree.Describe(draft, node)}", () => PlanSetupPropertyAsync(plan, node, property));
            }
        }

        return plan;
    }

    public virtual async Task<CatalogChangePlan> PlanChangesAsync(CatalogDraft draft, IList<CatalogChangeRequest> changes)
    {
        var plan = CreatePlan(draft);

        foreach (var change in changes)
        {
            await TryPlanAsync(plan, $"change {change.Number} ({change.Operation})", () => PlanChangeAsync(plan, change));
        }

        return plan;
    }

    // create_virtual_catalog: the new catalog, then its own categories level by level, then the links into them and into its
    // root. Nothing is read of the new catalog, which does not exist yet.
    public virtual async Task<CatalogChangePlan> PlanVirtualCatalogAsync(CatalogDraft draft, IList<VirtualCatalogCategory> categories,
        IList<CatalogLinkRequest> rootLinks)
    {
        var plan = CreatePlan(draft);
        var catalog = draft.Catalog;
        var label = $"virtual catalog '{catalog.Name}'";
        var create = CreateChange(plan, 0, CatalogChangeOperations.CreateCatalog, draft.Root, label);
        create.Catalog = catalog;
        create.Changes.Add(CreateRow(label, null, "created"));
        create.Changes.Add(CreateRow($"{label}: languages", null,
            string.Join(", ", catalog.Languages.OrderByDescending(x => x.IsDefault).Select(x => x.IsDefault ? $"{x.LanguageCode} (default)" : x.LanguageCode))));

        var withLinks = new List<(CatalogDraftCategory Node, IList<CatalogLinkRequest> Links)> { (draft.Root, rootLinks ?? []) };
        var level = (categories ?? []).Select(x => (Parent: draft.Root, Request: x)).ToList();

        while (level.Count > 0)
        {
            var next = new List<(CatalogDraftCategory Parent, VirtualCatalogCategory Request)>();

            foreach (var (parent, request) in level)
            {
                var node = await TryPlanAsync(plan, $"category '{JoinPath(parent.Path, request?.Name)}'", () => PlanVirtualCategoryAsync(plan, parent, request));

                // A refused category is not set up, nor anything under it.
                if (node == null)
                {
                    continue;
                }

                withLinks.Add((node, request.Links ?? []));
                next.AddRange((request.Children ?? []).Select(x => (node, x)));
            }

            level = next;
        }

        foreach (var (node, links) in withLinks)
        {
            foreach (var link in links)
            {
                await TryPlanAsync(plan, $"a link into {draftTree.Describe(draft, node)}", () => PlanLinkAsync(plan, 0, node, link));
            }
        }

        return plan;
    }

    protected virtual Task<bool> PlanChangeAsync(CatalogChangePlan plan, CatalogChangeRequest change)
    {
        return change.Payload switch
        {
            AddLinkChange x => PlanAddLinkAsync(plan, change.Number, x),
            RemoveLinkChange x => PlanRemoveLinkAsync(plan, change.Number, x),
            AddCategoryChange x => PlanAddCategoryAsync(plan, change.Number, x),
            RenameCategoryChange x => PlanRenameCategoryAsync(plan, change.Number, x),
            MoveCategoryChange x => PlanMoveCategoryAsync(plan, change.Number, x),
            RemoveCategoryChange x => PlanRemoveCategoryAsync(plan, change.Number, x),
            AddPropertyChange x => PlanAddPropertyAsync(plan, change.Number, x),
            ChangePropertyChange x => PlanChangePropertyAsync(plan, change.Number, x),
            RemovePropertyChange x => PlanRemovePropertyAsync(plan, change.Number, x),
            _ => throw new McpException($"'{change.Operation}' is not an operation of apply_catalog_changes."),
        };
    }

    // An own category of a new virtual catalog: sibling names stay unique, ignoring case, so a path names one category.
    protected virtual async Task<CatalogDraftCategory> PlanVirtualCategoryAsync(CatalogChangePlan plan, CatalogDraftCategory parent, VirtualCatalogCategory request)
    {
        var name = RequireName(request?.Name, "A category needs a name.");

        await EnsureNameIsFreeAsync(plan.Draft, parent, name, except: null);

        return await PlanNewCategoryAsync(plan, 0, parent, name);
    }

    protected virtual async Task<bool> PlanAddLinkAsync(CatalogChangePlan plan, int number, AddLinkChange request)
    {
        var into = await FindCategoryOrRootAsync(plan.Draft, request.Into);
        await PlanLinkAsync(plan, number, into, request);

        return true;
    }

    // A category or product of a physical catalog linked into an own category of the virtual catalog, or into its root: the
    // link permission on the linked object, as the links API checks it.
    protected virtual async Task<CatalogPlannedChange> PlanLinkAsync(CatalogChangePlan plan, int number, CatalogDraftCategory into, CatalogLinkRequest request)
    {
        var draft = plan.Draft;
        var source = await linkPlanner.ResolveAsync(draft.User, request, draft.IsApprovedRun);
        var place = draftTree.Describe(draft, into);

        if (await linkPlanner.IsLinkedAsync(draft, into, source))
        {
            throw new McpException($"It changes nothing: {source.Label} is linked into {place} already.");
        }

        var change = CreateChange(plan, number, CatalogChangeOperations.AddLink, into, $"{source.Label} into {place}");
        change.Catalog = draft.Catalog;
        change.LinkedCategory = source.Category;
        change.LinkedProduct = source.Product;
        change.Changes.Add(CreateRow($"{place}: link", null, await DescribeLinkAsync(draft, source)));

        var permission = source.Category != null ? CatalogPermissions.CategoriesLink : CatalogPermissions.ProductsLink;
        change.Permissions.Add(CreateNeed(permission, (object)source.Category ?? source.Product,
            $"Your {permission} permission does not cover the catalog of {source.Label}."));

        draft.PlannedLinks[linkPlanner.GetLinkKey(into, source)] = true;

        return change;
    }

    // A link out of an own category of the virtual catalog, or out of its root: the linked object stays where it is. The
    // delete permission on the linked object, as the links API checks it.
    protected virtual async Task<bool> PlanRemoveLinkAsync(CatalogChangePlan plan, int number, RemoveLinkChange request)
    {
        var draft = plan.Draft;
        var from = await FindCategoryOrRootAsync(draft, request.From);
        var source = await linkPlanner.ResolveAsync(draft.User, request, draft.IsApprovedRun);
        var place = draftTree.Describe(draft, from);
        var key = linkPlanner.GetLinkKey(from, source);

        if (draft.PlannedLinks.TryGetValue(key, out var added) && added)
        {
            throw new McpException($"{source.Label} is linked into {place} by this call: leave it out of add_link instead.");
        }

        if (!await linkPlanner.IsLinkedAsync(draft, from, source))
        {
            throw new McpException($"It changes nothing: {source.Label} is not linked into {place}.");
        }

        var change = CreateChange(plan, number, CatalogChangeOperations.RemoveLink, from, $"{source.Label} out of {place}");
        change.Catalog = draft.Catalog;
        change.LinkedCategory = source.Category;
        change.LinkedProduct = source.Product;
        change.Changes.Add(CreateRow($"{place}: link", await DescribeLinkAsync(draft, source), "removed"));

        var permission = source.Category != null ? CatalogPermissions.CategoriesDelete : CatalogPermissions.ProductsDelete;
        change.Permissions.Add(CreateNeed(permission, (object)source.Category ?? source.Product,
            $"Removing a link needs {permission} on what it links, as the links API checks it: your permission does not cover the catalog of " +
            $"{source.Label}."));

        draft.PlannedLinks[key] = false;

        return true;
    }

    // "category 'Printers > Inkjet' of catalog 'MFD': 12 products". A product count shows only with catalog:products:read on
    // the linked category's catalog, as every product figure. The approved run's answer is kept for the requester, so it
    // counts nothing of other catalogs.
    protected virtual async Task<string> DescribeLinkAsync(CatalogDraft draft, CatalogLinkSource source)
    {
        if (source.Category == null || draft.IsApprovedRun || !await access.IsAllowedAsync(draft.User, source.Category, CatalogPermissions.ProductsRead))
        {
            return source.Label;
        }

        return $"{source.Label}: {Count(await linkPlanner.CountProductsAsync(source.Category), "product", "products")}";
    }

    // A category of the request: the one of that name under the same parent, or a new one.
    protected virtual async Task<CatalogDraftCategory> PlanSetupCategoryAsync(CatalogChangePlan plan, CatalogDraftCategory parent, CatalogSetupCategory request)
    {
        var name = RequireName(request?.Name, "A category needs a name.");
        var matches = (await draftTree.GetChildrenAsync(plan.Draft, parent)).Where(x => x.Category.Name.EqualsIgnoreCase(name)).ToList();

        if (matches.Count > 1)
        {
            throw new McpException($"{draftTree.Describe(plan.Draft, parent)} has {matches.Count} categories named '{name}', so setup_catalog " +
                "cannot tell which one is meant: rename one with apply_catalog_changes, giving its id.");
        }

        var match = matches.FirstOrDefault();

        if (match == null)
        {
            return await PlanNewCategoryAsync(plan, 0, parent, name);
        }

        if (match.IsLinked)
        {
            throw new McpException($"'{match.Path}' is linked into the catalog from another catalog: set up its categories in that catalog.");
        }

        // A category the request names twice is added once.
        if (!match.IsNew)
        {
            plan.UnchangedCategories++;
        }

        return match;
    }

    // A property of the request: left as it is when the category has it or inherits it, else added.
    protected virtual async Task<bool> PlanSetupPropertyAsync(CatalogChangePlan plan, CatalogDraftCategory node, CatalogSetupProperty request)
    {
        var name = RequireName(request?.Name, "A property needs a name.");
        var existing = (await draftTree.GetPropertiesAsync(node)).FirstOrDefault(x => x.Name.EqualsIgnoreCase(name));

        if (existing is { Id: null })
        {
            throw new McpException($"'{name}' is sent twice for {draftTree.Describe(plan.Draft, node)}.");
        }

        var owner = existing == null ? await draftTree.FindInheritedOwnerAsync(node, name) : node;

        if (owner == null)
        {
            await PlanNewPropertyAsync(plan, 0, node, request);

            return true;
        }

        existing ??= (await draftTree.GetPropertiesAsync(owner)).First(x => x.Name.EqualsIgnoreCase(name));

        // A property the request adds to a category above, sent again for this one, is no second property.
        if (existing.Id != null)
        {
            plan.UnchangedProperties++;
        }

        var warning = await GetDefinitionWarningAsync(plan.Draft, node, owner, existing, request);

        if (warning != null)
        {
            plan.Warnings.Add(warning);
        }

        return true;
    }

    protected virtual async Task<bool> PlanAddCategoryAsync(CatalogChangePlan plan, int number, AddCategoryChange request)
    {
        var parent = await FindCategoryOrRootAsync(plan.Draft, request.Parent);
        var name = RequireName(request.Name, "name is required: the new category's name.");

        await EnsureNameIsFreeAsync(plan.Draft, parent, name, except: null);
        await PlanNewCategoryAsync(plan, number, parent, name);

        return true;
    }

    protected virtual async Task<bool> PlanRenameCategoryAsync(CatalogChangePlan plan, int number, RenameCategoryChange request)
    {
        var node = await FindSavedCategoryAsync(plan.Draft, request.Category, "give its name in add_category");
        var name = RequireName(request.Name, "name is required: the category's new name.");
        var label = draftTree.Describe(plan.Draft, node);

        if (string.Equals(node.Category.Name, name, StringComparison.Ordinal))
        {
            throw new McpException($"It changes nothing: {label} is named so already.");
        }

        await EnsureNameIsFreeAsync(plan.Draft, node.Parent, name, except: node);

        var renamed = node.Category.CloneTyped();
        renamed.Name = name;
        await ValidateCategoryAsync(renamed);

        var change = CreateChange(plan, number, CatalogChangeOperations.RenameCategory, node, label);
        change.Name = name;
        change.Changes.Add(CreateRow($"{label}: name", node.Category.Name, name));
        change.Permissions.Add(CreateCategoryNeed(plan.Draft, CatalogPermissions.CategoriesUpdate, node.Category));

        node.Category.Name = name;

        return true;
    }

    protected virtual async Task<bool> PlanMoveCategoryAsync(CatalogChangePlan plan, int number, MoveCategoryChange request)
    {
        var node = await FindSavedCategoryAsync(plan.Draft, request.Category, "add it under its parent instead");
        var parent = await FindCategoryOrRootAsync(plan.Draft, request.Parent);
        var label = draftTree.Describe(plan.Draft, node);

        if (parent == node.Parent)
        {
            throw new McpException($"It changes nothing: {label} is under {DescribePlace(parent)} already.");
        }

        if (IsUnder(parent, node))
        {
            throw new McpException($"{label} cannot go under itself or one of its own subcategories.");
        }

        await EnsureNameIsFreeAsync(plan.Draft, parent, node.Category.Name, except: node);

        var change = CreateChange(plan, number, CatalogChangeOperations.MoveCategory, node, label);
        change.FromParent = node.Parent;
        change.ToParent = parent;
        change.Changes.Add(CreateRow($"{label}: parent", DescribePlace(node.Parent), DescribePlace(parent)));
        change.Permissions.Add(CreateCategoryNeed(plan.Draft, CatalogPermissions.CategoriesUpdate, node.Category));

        draftTree.Move(node, parent);

        return true;
    }

    protected virtual async Task<bool> PlanRemoveCategoryAsync(CatalogChangePlan plan, int number, RemoveCategoryChange request)
    {
        var node = await FindSavedCategoryAsync(plan.Draft, request.Category, "leave it out of add_category instead");
        var label = draftTree.Describe(plan.Draft, node);

        // Its figures are counted in the database, which does not have the changes planned under it.
        if (plan.Changes.Any(x => IsUnder(x.Category, node) || IsUnder(x.FromParent, node) || IsUnder(x.ToParent, node)))
        {
            throw new McpException($"An earlier change of this call works under {label}: send its removal in a call of its own.");
        }

        var loss = await removalCounter.CountCategoryRemovalAsync(node.Key);

        // A virtual catalog's own categories hold links, not products; products filed there through the API would be deleted.
        if (plan.Draft.Catalog.IsVirtual && loss.Products.Values.Concat(loss.Variations.Values).Sum() > 0)
        {
            throw new McpException($"Products are filed under {label} in the virtual catalog itself, which only the API allows: removing it would " +
                "delete them. A person moves them to a category of a physical catalog in the back office first.");
        }

        var warnings = await GetCategoryRemovalWarningsAsync(plan.Draft, label, loss);

        var change = CreateChange(plan, number, CatalogChangeOperations.RemoveCategory, node, label);
        change.Loss = loss;
        change.Warnings = warnings;
        change.Changes.Add(CreateRow(label, "exists", "removed"));
        change.Permissions.Add(CreateCategoryNeed(plan.Draft, CatalogPermissions.CategoriesDelete, node.Category));

        // The removal deletes every product filed under the categories, whatever its catalog, and REST checks only the
        // categories: each catalog's products need their delete permission.
        var productCatalogIds = loss.Products.Keys.Concat(loss.Variations.Keys).Distinct(StringComparer.OrdinalIgnoreCase).ToList();

        foreach (var catalogId in productCatalogIds)
        {
            change.Permissions.Add(CreateProductsDeleteNeed(plan.Draft, label, catalogId));
        }

        // It also deletes the links into the categories, which remove_link removes only with the delete permission on what a
        // link links: catalog:categories:delete on the catalog of each category linked in, catalog:products:delete on the
        // catalog of each product linked in. The category's own delete permission covers its own catalog's categories and
        // the links out of the categories; a catalog whose products need their delete permission above is not asked again.
        foreach (var catalogId in loss.LinksIn.Keys.Where(x => !x.EqualsIgnoreCase(plan.Draft.Catalog.Id)))
        {
            change.Permissions.Add(CreateLinkedCategoriesDeleteNeed(plan.Draft, label, catalogId));
        }

        foreach (var catalogId in loss.ProductLinks.Keys.Where(x => !productCatalogIds.ContainsIgnoreCase(x)))
        {
            change.Permissions.Add(CreateLinkedProductsDeleteNeed(plan.Draft, label, catalogId));
        }

        node.IsRemoved = true;

        return true;
    }

    protected virtual async Task<bool> PlanAddPropertyAsync(CatalogChangePlan plan, int number, AddPropertyChange request)
    {
        var owner = await FindCategoryOrRootAsync(plan.Draft, request.Category);
        var name = RequireName(request.Property?.Name, "property is required: { name, display_name?, type?, required?, multivalue?, values?, applies_to? }.");

        if ((await draftTree.GetPropertiesAsync(owner)).Any(x => x.Name.EqualsIgnoreCase(name)))
        {
            throw new McpException($"{draftTree.Describe(plan.Draft, owner)} already has a property named '{name}': change_property changes it.");
        }

        var inheritedFrom = await draftTree.FindInheritedOwnerAsync(owner, name);

        if (inheritedFrom != null)
        {
            throw new McpException($"{draftTree.Describe(plan.Draft, owner)} inherits a property named '{name}' from " +
                $"{draftTree.Describe(plan.Draft, inheritedFrom)}: a category has it once.");
        }

        await PlanNewPropertyAsync(plan, number, owner, request.Property);

        return true;
    }

    // The property's display name and whether it is required, and a dictionary's values. The draft's property changes only
    // when the whole change is accepted, so a refused change leaves the changes after it as they were sent.
    protected virtual async Task<bool> PlanChangePropertyAsync(CatalogChangePlan plan, int number, ChangePropertyChange request)
    {
        var (owner, property) = await FindPropertyAsync(plan.Draft, request.Category, request.Property);
        var label = $"property '{property.Name}' of {draftTree.Describe(plan.Draft, owner)}";
        var planned = property.CloneTyped();
        var change = AbstractTypeFactory<CatalogPlannedChange>.TryCreateInstance();
        change.Property = planned;

        if (request.DisplayName != null)
        {
            PlanDisplayName(plan.Draft, change, label, request.DisplayName);
        }

        if (request.Required.HasValue && request.Required.Value != planned.Required)
        {
            change.Changes.Add(CreateRow($"{label}: required", planned.Required, request.Required.Value));
            planned.Required = request.Required.Value;
            change.PropertyChanged = true;
        }

        if (request.AddValues != null || request.RemoveValues != null)
        {
            await PlanValueChangesAsync(plan.Draft, change, label, request);
        }

        if (change.Changes.Count == 0)
        {
            throw new McpException($"It changes nothing: {label} is so already.");
        }

        if (change.PropertyChanged)
        {
            await ValidatePropertyAsync(planned);
            change.Permissions.Add(CreatePropertyNeed(planned));
        }

        AddChange(plan, change, number, CatalogChangeOperations.ChangeProperty, owner, label);

        property.DisplayNames = planned.DisplayNames;
        property.Required = planned.Required;

        return true;
    }

    // The planned property's display name in the catalog's language, when the one sent differs from it.
    protected virtual void PlanDisplayName(CatalogDraft draft, CatalogPlannedChange change, string label, string displayName)
    {
        var planned = change.Property;
        var language = GetLanguage(draft);
        var from = GetDisplayName(planned, language);
        var to = displayName.Trim();

        if (!string.Equals(from ?? string.Empty, to, StringComparison.Ordinal))
        {
            SetDisplayName(planned, language, to);
            change.PropertyChanged = true;
            change.Changes.Add(CreateRow($"{label}: display_name", from, to.Length == 0 ? null : to));
        }
    }

    protected virtual async Task<bool> PlanRemovePropertyAsync(CatalogChangePlan plan, int number, RemovePropertyChange request)
    {
        var (owner, property) = await FindPropertyAsync(plan.Draft, request.Category, request.Property);
        var label = $"property '{property.Name}' of {draftTree.Describe(plan.Draft, owner)}";
        var warnings = await GetPropertyRemovalWarningsAsync(plan.Draft, property);

        var change = CreateChange(plan, number, CatalogChangeOperations.RemoveProperty, owner, label);
        change.Property = property;
        change.Warnings = warnings;
        change.Changes.Add(CreateRow(label, DescribeDefinition(property, []), "removed"));
        change.Permissions.Add(CreatePropertyNeed(property));

        (await draftTree.GetPropertiesAsync(owner)).Remove(property);

        return true;
    }

    // A new category: as REST's single save prepares one (its SEO record), active as the back office's template makes it,
    // with a code from its name as the catalog import gives one; checked as the save checks it.
    protected virtual async Task<CatalogDraftCategory> PlanNewCategoryAsync(CatalogChangePlan plan, int number, CatalogDraftCategory parent, string name)
    {
        if (parent.IsLinked)
        {
            throw new McpException($"'{parent.Path}' is linked into the catalog from another catalog: its subcategories belong to that catalog.");
        }

        var category = AbstractTypeFactory<Category>.TryCreateInstance();
        category.CatalogId = plan.Draft.Catalog.Id;
        category.ParentId = parent.IsRoot ? null : parent.Key;
        category.Name = name;
        category.Code = GetCode(name);
        category.IsActive = true;
        AbstractTypeFactory<CatalogSeoInfoDefaults>.TryCreateInstance().EnsureSeoInfo(category, plan.Draft.Catalog);

        await ValidateCategoryAsync(category);

        var node = draftTree.AddNew(plan.Draft, parent, category);
        var label = draftTree.Describe(plan.Draft, node);
        var change = CreateChange(plan, number, CatalogChangeOperations.AddCategory, node, label);
        change.Changes.Add(CreateRow(label, null, "added"));
        change.Permissions.Add(CreateCategoryNeed(plan.Draft, CatalogPermissions.CategoriesCreate, category));

        return node;
    }

    // A new property of a category or of the catalog, checked as the save (the property validator) and the back office
    // (the name check) check it, and against the properties the call adds elsewhere.
    protected virtual async Task PlanNewPropertyAsync(CatalogChangePlan plan, int number, CatalogDraftCategory owner, CatalogSetupProperty request)
    {
        if (owner.IsLinked)
        {
            throw new McpException($"'{owner.Path}' is linked into the catalog from another catalog: its properties belong to that catalog.");
        }

        var name = request.Name.Trim();
        var valueType = ParseValueType(request.Type);
        var target = ParseAppliesTo(request.AppliesTo);
        var values = ReadValues(request.Values, name);
        var clash = plan.Changes.FirstOrDefault(x => x.Operation == CatalogChangeOperations.AddProperty &&
            x.Property.Name.EqualsIgnoreCase(name) && x.Property.ValueType != valueType);

        if (clash != null)
        {
            throw new McpException($"This call also adds '{name}' to {draftTree.Describe(plan.Draft, clash.Category)} as " +
                $"{ToName(clash.Property.ValueType)}: a property name has one type in every catalog, as the search index keeps one type per name.");
        }

        var language = GetLanguage(plan.Draft);
        var property = AbstractTypeFactory<Property>.TryCreateInstance();
        property.Name = name;
        property.CatalogId = plan.Draft.Catalog.Id;
        property.CategoryId = owner.IsRoot ? null : owner.Key;
        property.Type = target;
        property.ValueType = valueType;
        property.Required = request.Required ?? false;
        property.Multivalue = request.Multivalue ?? false;
        property.Dictionary = values.Count > 0;
        property.IsNew = true;
        property.DisplayNames = [];
        SetDisplayName(property, language, request.DisplayName?.Trim());

        await ValidatePropertyAsync(property);
        await ValidatePropertyNameAsync(plan.Draft, owner, property);

        var label = $"property '{name}' of {draftTree.Describe(plan.Draft, owner)}";
        var change = CreateChange(plan, number, CatalogChangeOperations.AddProperty, owner, label);
        change.Property = property;
        change.AddedValues = values.Select((value, index) => CreateDictionaryItem(value, index, language)).ToList();
        change.Changes.Add(CreateRow(label, null, DescribeDefinition(property, values)));
        change.Permissions.Add(CreatePropertyNeed(property));

        if (change.AddedValues.Count > 0)
        {
            change.Permissions.Add(CreateValuesNeed(change.AddedValues));
        }

        (await draftTree.GetPropertiesAsync(owner)).Add(property);
    }

    // A dictionary property's values: named additions and removals, each checked against the values it has.
    protected virtual async Task PlanValueChangesAsync(CatalogDraft draft, CatalogPlannedChange change, string label, ChangePropertyChange request)
    {
        var property = change.Property;

        if (!property.Dictionary)
        {
            throw new McpException($"'{property.Name}' is not a dictionary property: it takes any value, so it has no values to add or remove.");
        }

        var existing = await GetDictionaryItemsAsync(property.Id);
        var added = ReadValues(request.AddValues, property.Name);
        var removed = ReadValues(request.RemoveValues, property.Name);
        var language = GetLanguage(draft);

        CheckAddedValues(property, existing, added, removed);

        var sortOrder = existing.Count == 0 ? 0 : existing.Max(x => x.SortOrder) + 1;
        change.AddedValues = added.Select((value, index) => CreateDictionaryItem(value, sortOrder + index, language)).ToList();
        change.RemovedValues = removed
            .Select(value => existing.FirstOrDefault(x => x.Alias.EqualsIgnoreCase(value)) ?? throw new McpException($"'{value}' is not a value of '{property.Name}'."))
            .ToList();

        if (change.AddedValues.Count > 0)
        {
            change.Changes.Add(CreateRow($"{label}: values", null, $"+ {ListValues(added)}"));
        }

        if (change.RemovedValues.Count > 0)
        {
            change.Changes.Add(CreateRow($"{label}: values", $"- {ListValues(change.RemovedValues.Select(x => x.Alias).ToList())}", null));

            var usage = await removalCounter.CountValueUsageAsync(change.RemovedValues.Select(x => x.Id).ToList());

            foreach (var item in change.RemovedValues.Where(x => CountOf(usage, x.Id) > 0))
            {
                change.Warnings.Add($"The value '{item.Alias}' goes from the {CountItems(usage[item.Id])} it is set on; it cannot be undone.");
            }
        }

        if (change.AddedValues.Count + change.RemovedValues.Count > 0)
        {
            change.Permissions.Add(CreateValuesNeed(change.AddedValues.Concat(change.RemovedValues).ToList()));
        }
    }

    // Each added value is new to the property, and not removed by the same change.
    protected virtual void CheckAddedValues(Property property, IList<PropertyDictionaryItem> existing, IList<string> added, IList<string> removed)
    {
        foreach (var value in added)
        {
            if (existing.Any(x => x.Alias.EqualsIgnoreCase(value)))
            {
                throw new McpException($"'{value}' is already a value of '{property.Name}'.");
            }

            if (removed.ContainsIgnoreCase(value))
            {
                throw new McpException($"'{value}' is both added and removed.");
            }
        }
    }

    // A property by its name: of the category named, or of the catalog itself, else of the one category of the catalog
    // that has it. A property this call adds is refused: its definition belongs in its add_property.
    protected virtual async Task<(CatalogDraftCategory Owner, Property Property)> FindPropertyAsync(CatalogDraft draft, string categoryPathOrId, string propertyName)
    {
        var name = RequireName(propertyName, "property is required: the property's name, as get_catalog_structure shows it.");

        if (!string.IsNullOrWhiteSpace(categoryPathOrId))
        {
            var owner = await FindCategoryAsync(draft, categoryPathOrId);
            var property = (await draftTree.GetPropertiesAsync(owner)).FirstOrDefault(x => x.Name.EqualsIgnoreCase(name));

            if (property == null)
            {
                var inheritedFrom = await draftTree.FindInheritedOwnerAsync(owner, name);

                throw new McpException(inheritedFrom == null
                    ? $"{draftTree.Describe(draft, owner)} has no property named '{name}'."
                    : $"{draftTree.Describe(draft, owner)} inherits '{name}' from {draftTree.Describe(draft, inheritedFrom)}: change it there.");
            }

            return (owner, EnsureSaved(property));
        }

        var catalogProperty = (await draftTree.GetPropertiesAsync(draft.Root)).FirstOrDefault(x => x.Name.EqualsIgnoreCase(name));

        if (catalogProperty != null)
        {
            return (draft.Root, EnsureSaved(catalogProperty));
        }

        var found = await FindInCategoriesAsync(draft, name);

        if (found.Count > 1)
        {
            throw new McpException($"'{name}' is a property of {found.Count} categories: {string.Join(", ", found.Select(x => $"'{x.Owner.Path}'"))}. " +
                "Give category to say whose.");
        }

        if (found.Count == 1)
        {
            return found[0];
        }

        if (draft.Categories.Values.Any(x => x.Properties?.Any(p => p.Id == null && p.Name.EqualsIgnoreCase(name)) == true))
        {
            throw new McpException(AddedByThisCall);
        }

        throw new McpException($"Catalog '{draft.Catalog.Name}' has no property named '{name}'. get_catalog_structure lists the properties.");
    }

    // The categories of the catalog's tree that have a saved property of the name, each with the draft's copy of it.
    protected virtual async Task<IList<(CatalogDraftCategory Owner, Property Property)>> FindInCategoriesAsync(CatalogDraft draft, string name)
    {
        var found = new List<(CatalogDraftCategory Owner, Property Property)>();

        foreach (var saved in (await propertyService.GetAllCatalogPropertiesAsync(draft.Catalog.Id))
            .Where(x => !string.IsNullOrEmpty(x.CategoryId) && x.Name.EqualsIgnoreCase(name)))
        {
            var owner = await draftTree.FindByIdAsync(draft, saved.CategoryId);
            var property = owner == null ? null : (await draftTree.GetPropertiesAsync(owner)).FirstOrDefault(x => x.Id.EqualsIgnoreCase(saved.Id));

            if (property != null)
            {
                found.Add((owner, property));
            }
        }

        return found;
    }

    // What the removal of a category deletes, as the user may see it: the catalog's own objects counted; another catalog's
    // products and links counted only when the user may read that catalog, else said once without a count. The approved
    // run's answer is kept for the requester, so it counts only the catalog's own.
    protected virtual async Task<IList<string>> GetCategoryRemovalWarningsAsync(CatalogDraft draft, string label, CategoryRemovalLoss loss)
    {
        var catalogId = draft.Catalog.Id;
        var parts = new List<string>();

        if (loss.CategoryIds.Count > 1)
        {
            parts.Add(Count(loss.CategoryIds.Count - 1, "subcategory", "subcategories"));
        }

        var products = CountOf(loss.Products, catalogId);
        var variations = CountOf(loss.Variations, catalogId);

        if (products + variations > 0)
        {
            parts.Add(variations == 0
                ? Count(products, "product", "products")
                : $"{Count(products, "product", "products")} with {Count(variations, "variation", "variations")}");
        }

        if (loss.Properties.Count > 0)
        {
            parts.Add($"{Count(loss.Properties.Count, "property", "properties")} defined on them " +
                $"({string.Join(", ", loss.Properties.Distinct(StringComparer.OrdinalIgnoreCase))})");
        }

        var warnings = new List<string>
        {
            parts.Count == 0 ? $"Removing {label} cannot be undone." : $"Removing {label} deletes {JoinWords(parts)}; it cannot be undone.",
        };

        var otherProducts = loss.Products.Keys.Concat(loss.Variations.Keys)
            .Where(x => !x.EqualsIgnoreCase(catalogId))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();

        if (!draft.IsApprovedRun)
        {
            warnings.AddRange(await GetLinkWarningsAsync(draft, otherProducts, loss));
        }
        else
        {
            if (otherProducts.Count > 0)
            {
                warnings.Add("It also deletes products of other catalogs filed under these categories.");
            }

            if (loss.LinksOut.Count + loss.LinksIn.Count + loss.ProductLinks.Count > 0)
            {
                warnings.Add("The links into and out of these categories go with them.");
            }
        }

        return warnings;
    }

    // The products of other catalogs filed under the removed categories, and the links into and out of them, each counted
    // and named with its catalog when the user may read that catalog; the rest said once, without a count.
    protected virtual async Task<IList<string>> GetLinkWarningsAsync(CatalogDraft draft, IList<string> otherProducts, CategoryRemovalLoss loss)
    {
        var catalogId = draft.Catalog.Id;
        var ids = otherProducts
            .Concat(loss.LinksOut.Keys).Concat(loss.LinksIn.Keys).Concat(loss.ProductLinks.Keys)
            .Where(x => !x.EqualsIgnoreCase(catalogId))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();
        var productsReadable = (await access.GetReadableCatalogIdsAsync(draft.User, ids, CatalogPermissions.ProductsRead)).Append(catalogId).ToList();
        var categoriesReadable = (await access.GetReadableCatalogIdsAsync(draft.User, ids, CatalogPermissions.CategoriesRead)).Append(catalogId).ToList();
        var names = ids.Count == 0
            ? new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
            : (await catalogService.GetNoCloneAsync(ids, CatalogResponseGroup.Info.ToString())).ToDictionary(x => x.Id, x => x.Name, StringComparer.OrdinalIgnoreCase);
        names[catalogId] = draft.Catalog.Name;

        var warnings = new List<string>();
        var leftOut = false;

        foreach (var id in otherProducts)
        {
            if (productsReadable.ContainsIgnoreCase(id))
            {
                var count = CountOf(loss.Products, id) + CountOf(loss.Variations, id);
                warnings.Add($"It also deletes {CountItems(count)} of catalog '{names.GetValueOrDefault(id, id)}' filed under these categories.");
            }
            else
            {
                leftOut = true;
            }
        }

        foreach (var (id, count) in loss.LinksOut)
        {
            if (categoriesReadable.ContainsIgnoreCase(id))
            {
                warnings.Add($"These categories are linked into catalog '{names.GetValueOrDefault(id, id)}' ({Count(count, "link", "links")}): the links go " +
                    "with them, and that catalog no longer shows them.");
            }
            else
            {
                leftOut = true;
            }
        }

        foreach (var (id, count) in loss.LinksIn)
        {
            if (categoriesReadable.ContainsIgnoreCase(id))
            {
                warnings.Add(DescribeLinksIn(names.GetValueOrDefault(id, id), count));
            }
            else
            {
                leftOut = true;
            }
        }

        foreach (var (id, count) in loss.ProductLinks)
        {
            if (productsReadable.ContainsIgnoreCase(id))
            {
                warnings.Add($"{Count(count, "product", "products")} of catalog '{names.GetValueOrDefault(id, id)}' linked into them " +
                    $"{(count == 1 ? "loses its link, and stays where it is filed" : "lose their links, and stay where they are filed")}.");
            }
            else
            {
                leftOut = true;
            }
        }

        if (leftOut)
        {
            warnings.Add("It also deletes products or links of catalogs you may not read: they are not counted here.");
        }

        return warnings;
    }

    // "2 categories of catalog 'Office' linked into them lose their links, and stay in their own catalog."
    protected virtual string DescribeLinksIn(string catalogName, int count)
    {
        var (lose, stay) = count == 1 ? ("loses its link", "stays in its") : ("lose their links", "stay in their");

        return $"{Count(count, "category", "categories")} of catalog '{catalogName}' linked into them {lose}, and {stay} own catalog.";
    }

    // What a property's removal deletes. The platform deletes the values by the property's name on every product of the
    // catalog, or every category, so the values of another property of that name there go too.
    protected virtual async Task<IList<string>> GetPropertyRemovalWarningsAsync(CatalogDraft draft, Property property)
    {
        var onItems = property.Type is PropertyType.Product or PropertyType.Variation;
        var warnings = new List<string> { await GetValuesRemovalWarningAsync(draft, property, onItems) };

        // Its dictionary values are deleted with it (the database cascades), and the values set from them.
        if (property.Dictionary)
        {
            var values = (await GetDictionaryItemsAsync(property.Id)).Count;

            if (values > 0)
            {
                warnings.Add($"Its {Count(values, "dictionary value", "dictionary values")} {(values == 1 ? "goes" : "go")} with it.");
            }
        }

        var owners = await GetSameNameOwnersAsync(draft, property, onItems);

        if (owners.Count > 0)
        {
            warnings.Add($"The platform deletes values by name in the whole catalog, so the '{property.Name}' properties of {JoinWords(owners)} " +
                "lose their values too.");
        }

        warnings.Add("It cannot be undone.");

        return warnings;
    }

    // What the removal does to the property's values: on the catalog's products and variations, counted in the search index;
    // on its categories, or on the catalog itself, said.
    protected virtual async Task<string> GetValuesRemovalWarningAsync(CatalogDraft draft, Property property, bool onItems)
    {
        if (!onItems)
        {
            return property.Type == PropertyType.Category ? "Its values on the catalog's categories go with it." : "Its value on the catalog goes with it.";
        }

        var count = await removalCounter.CountIndexedValuesAsync(draft.Catalog.Id, property);

        return count switch
        {
            null => "Its values on the catalog's products and variations go with it; the search index cannot count them here.",
            0L => "No product or variation of the catalog shows a value of it in the search index.",
            _ when property.ValueType == PropertyValueType.Boolean => $"{CountItems(count.Value)} of the catalog {(count == 1 ? "shows" : "show")} " +
                "true for it in the search index; its values go with it.",
            _ => $"{CountItems(count.Value)} of the catalog {(count == 1 ? "shows" : "show")} a value of it in the search index; " +
                $"{(count == 1 ? "its value goes" : "their values go")} with it.",
        };
    }

    // The other properties of the name that the platform's deletion by name reaches, each by where it is declared: on the
    // catalog's products and variations, or of the property's own type.
    protected virtual async Task<IList<string>> GetSameNameOwnersAsync(CatalogDraft draft, Property property, bool onItems)
    {
        var sameName = (await propertyService.GetAllCatalogPropertiesAsync(draft.Catalog.Id))
            .Where(x => !x.Id.EqualsIgnoreCase(property.Id) && x.Name.EqualsIgnoreCase(property.Name))
            .Where(x => onItems ? x.Type is PropertyType.Product or PropertyType.Variation : x.Type == property.Type)
            .ToList();
        var owners = new List<string>();

        foreach (var categoryId in sameName.Select(x => x.CategoryId))
        {
            var owner = string.IsNullOrEmpty(categoryId) ? draft.Root : await draftTree.FindByIdAsync(draft, categoryId);
            owners.Add(owner == null ? "another category of this catalog" : draftTree.Describe(draft, owner));
        }

        return owners;
    }

    // An existing property the request names with another definition: setup_catalog leaves it as it is, and says how it
    // differs.
    protected virtual async Task<string> GetDefinitionWarningAsync(CatalogDraft draft, CatalogDraftCategory node, CatalogDraftCategory owner, Property existing,
        CatalogSetupProperty request)
    {
        var language = GetLanguage(draft);
        var differences = new List<string>();
        differences.AddRange(GetFieldDifferences(existing, request));

        if (!string.IsNullOrWhiteSpace(request.DisplayName) && !string.Equals(GetDisplayName(existing, language), request.DisplayName.Trim(), StringComparison.Ordinal))
        {
            differences.Add($"display_name '{GetDisplayName(existing, language)}'");
        }

        differences.AddRange(await GetValueDifferencesAsync(existing, request));

        if (differences.Count == 0)
        {
            return null;
        }

        var where = owner == node
            ? $"Property '{existing.Name}' of {draftTree.Describe(draft, node)}"
            : $"Property '{existing.Name}', which {draftTree.Describe(draft, node)} inherits from {draftTree.Describe(draft, owner)},";

        return $"{where} exists with {JoinWords(differences)}; setup_catalog leaves it as it is. apply_catalog_changes change_property changes its " +
            "display name, required and values.";
    }

    // The request's type, applies_to, required and multivalue that differ from the existing property's, each by the value it
    // has.
    protected virtual IList<string> GetFieldDifferences(Property existing, CatalogSetupProperty request)
    {
        var differences = new List<string>();

        if (!string.IsNullOrWhiteSpace(request.Type) && ParseValueType(request.Type) != existing.ValueType)
        {
            differences.Add($"type {ToName(existing.ValueType)}");
        }

        if (!string.IsNullOrWhiteSpace(request.AppliesTo) && ParseAppliesTo(request.AppliesTo) != existing.Type)
        {
            differences.Add($"applies_to {ToName(existing.Type)}");
        }

        if (request.Required.HasValue && request.Required.Value != existing.Required)
        {
            differences.Add($"required {existing.Required.ToString().ToLowerInvariant()}");
        }

        if (request.Multivalue.HasValue && request.Multivalue.Value != existing.Multivalue)
        {
            differences.Add($"multivalue {existing.Multivalue.ToString().ToLowerInvariant()}");
        }

        return differences;
    }

    // How the request's dictionary values differ from the existing property's: it has no dictionary, or misses some of them.
    protected virtual async Task<IList<string>> GetValueDifferencesAsync(Property existing, CatalogSetupProperty request)
    {
        var values = ReadValues(request.Values, existing.Name);

        if (values.Count > 0 && !existing.Dictionary)
        {
            return ["no dictionary values"];
        }

        if (values.Count > 0 && existing.Id != null)
        {
            var items = await GetDictionaryItemsAsync(existing.Id);
            var missing = values.Where(x => !items.Any(item => item.Alias.EqualsIgnoreCase(x))).ToList();

            if (missing.Count > 0)
            {
                return [$"no values {ListValues(missing)}"];
            }
        }

        return [];
    }

    // The property's rules, as PropertyService checks them on save.
    protected virtual async Task ValidatePropertyAsync(Property property)
    {
        var result = await propertyValidator.ValidateAsync(property);

        if (!result.IsValid)
        {
            throw new McpException(string.Join(" ", result.Errors.Select(x => x.PropertyName switch
            {
                nameof(Property.Dictionary) => $"A {ToName(property.ValueType)} property cannot have dictionary values.",
                nameof(Property.Multivalue) => $"A {ToName(property.ValueType)} property cannot hold several values.",
                _ => x.ErrorMessage,
            }).Distinct()));
        }
    }

    // The back office's check of a new property's name (CategoryPropertyNameValidator), on the saved category the new
    // property goes under. Its refusals name the other property's category, which may be one of a catalog the user may
    // not read, so they are told without it.
    protected virtual async Task ValidatePropertyNameAsync(CatalogDraft draft, CatalogDraftCategory owner, Property property)
    {
        var saved = owner;

        while (saved is { IsNew: true })
        {
            saved = saved.Parent;
        }

        var request = AbstractTypeFactory<CategoryPropertyValidationRequest>.TryCreateInstance();
        request.PropertyName = property.Name;
        request.PropertyType = property.Type.ToString();
        request.PropertyValueType = property.ValueType;
        request.CatalogId = draft.Catalog.Id;
        request.CategoryId = saved == null || saved.IsRoot ? null : saved.Key;

        var result = await propertyNameValidator.ValidateAsync(request);

        if (result.Errors.Any(x => x.ErrorMessage == NameTypeClash))
        {
            throw new McpException($"A property named '{property.Name}' exists with another type, here or in another catalog: the search index keeps " +
                "one type per property name. Use another name, or that type.");
        }

        if (!result.IsValid)
        {
            throw new McpException($"{draftTree.Describe(draft, owner)} already has or inherits a property named '{property.Name}'.");
        }
    }

    // The category's fields, as CategoryService checks them on save.
    protected virtual async Task ValidateCategoryAsync(Category category)
    {
        var result = await new CategoryValidator().ValidateAsync(category);

        if (!result.IsValid)
        {
            throw new McpException(string.Join(" ", result.Errors.Select(x => x.ErrorMessage)));
        }
    }

    // A category of the catalog by its path or id, which the call may change: refused when it is not found, or linked from
    // another catalog.
    protected virtual async Task<CatalogDraftCategory> FindCategoryAsync(CatalogDraft draft, string pathOrId)
    {
        var node = await draftTree.FindAsync(draft, pathOrId)
            ?? throw new McpException($"Category '{pathOrId}' was not found in catalog '{draft.Catalog.Name}'. Give its path as get_catalog_structure " +
                "shows it, such as 'Printers > Laser', or its id.");

        if (node.IsLinked)
        {
            throw new McpException($"'{node.Path}' is linked into catalog '{draft.Catalog.Name}' from another catalog: change it in that catalog.");
        }

        return node;
    }

    // A category of the catalog by its path or id, as FindCategoryAsync finds it; left out, the catalog's root.
    private async Task<CatalogDraftCategory> FindCategoryOrRootAsync(CatalogDraft draft, string pathOrId)
    {
        return string.IsNullOrWhiteSpace(pathOrId) ? draft.Root : await FindCategoryAsync(draft, pathOrId);
    }

    // A saved category: one the call adds is refused, with what to do instead.
    protected virtual async Task<CatalogDraftCategory> FindSavedCategoryAsync(CatalogDraft draft, string pathOrId, string instead)
    {
        var node = await FindCategoryAsync(draft, RequireName(pathOrId, "category is required: its path, such as 'Printers > Laser', or its id."));

        if (node.IsNew)
        {
            throw new McpException($"{draftTree.Describe(draft, node)} is added by this call: {instead}.");
        }

        return node;
    }

    // Sibling names stay unique, ignoring case, so a path names one category.
    protected virtual async Task EnsureNameIsFreeAsync(CatalogDraft draft, CatalogDraftCategory parent, string name, CatalogDraftCategory except)
    {
        if ((await draftTree.GetChildrenAsync(draft, parent)).Any(x => x != except && x.Category.Name.EqualsIgnoreCase(name)))
        {
            throw new McpException($"{draftTree.Describe(draft, parent)} already has a category named '{name}'.");
        }
    }

    // The values of a dictionary property, all of them: the values of one property are few.
    protected virtual async Task<IList<PropertyDictionaryItem>> GetDictionaryItemsAsync(string propertyId)
    {
        var criteria = AbstractTypeFactory<PropertyDictionaryItemSearchCriteria>.TryCreateInstance();
        criteria.PropertyIds = [propertyId];

        return await dictionaryItemSearchService.SearchAllNoCloneAsync(criteria);
    }

    // A code from the category's name, as the catalog import gives one; 5 random characters, as the back office's
    // template, when the name gives none.
    protected virtual string GetCode(string name)
    {
        var slug = name.GenerateSlug();
        var code = string.IsNullOrEmpty(slug) ? Guid.NewGuid().ToString("N")[..5] : slug;

        return code.Length > MaxCodeLength ? code[..MaxCodeLength] : code;
    }

    protected virtual PropertyValueType ParseValueType(string type)
    {
        return NormalizeName(type) switch
        {
            "short_text" or "" => PropertyValueType.ShortText,
            "long_text" => PropertyValueType.LongText,
            "number" => PropertyValueType.Number,
            "integer" => PropertyValueType.Integer,
            "boolean" => PropertyValueType.Boolean,
            "date_time" => PropertyValueType.DateTime,
            _ => throw new McpException($"type '{type}' is not one the tools set up: short_text, long_text, number, integer, boolean or date_time. " +
                "Other types are set up in the back office."),
        };
    }

    protected virtual PropertyType ParseAppliesTo(string appliesTo)
    {
        return NormalizeName(appliesTo) switch
        {
            "product" or "" => PropertyType.Product,
            "variation" => PropertyType.Variation,
            _ => throw new McpException($"applies_to '{appliesTo}' is not product or variation."),
        };
    }

    // A type or applies_to name as the parsers match it: trimmed, in lower case, and empty when left out.
    protected static string NormalizeName(string name)
    {
        return name?.Trim().ToLowerInvariant() ?? string.Empty;
    }

    // Values as sent: trimmed, none empty, none twice ignoring case, none longer than the database keeps.
    protected virtual IList<string> ReadValues(IList<string> values, string propertyName)
    {
        var result = new List<string>();

        foreach (var value in (values ?? []).Select(x => x?.Trim()))
        {
            if (string.IsNullOrEmpty(value))
            {
                throw new McpException($"The values of '{propertyName}' have an empty one.");
            }

            if (value.Length > MaxTextLength)
            {
                throw new McpException($"A value of '{propertyName}' has {value.Length} characters; the catalog keeps at most {MaxTextLength}.");
            }

            if (result.ContainsIgnoreCase(value))
            {
                throw new McpException($"The values of '{propertyName}' have '{value}' twice.");
            }

            result.Add(value);
        }

        return result;
    }

    protected virtual PropertyDictionaryItem CreateDictionaryItem(string value, int sortOrder, string language)
    {
        var localizedValue = AbstractTypeFactory<PropertyDictionaryItemLocalizedValue>.TryCreateInstance();
        localizedValue.LanguageCode = language;
        localizedValue.Value = value;

        var item = AbstractTypeFactory<PropertyDictionaryItem>.TryCreateInstance();
        item.Alias = value;
        item.SortOrder = sortOrder;
        item.LocalizedValues = [localizedValue];

        return item;
    }

    protected virtual string GetLanguage(CatalogDraft draft)
    {
        return draft.Catalog.DefaultLanguage?.LanguageCode ?? draft.Catalog.Languages?.FirstOrDefault()?.LanguageCode;
    }

    protected virtual string GetDisplayName(Property property, string language)
    {
        return property.DisplayNames?.FirstOrDefault(x => x.LanguageCode.EqualsIgnoreCase(language))?.Name;
    }

    // The display name in the catalog's default language; an empty one removes it.
    protected virtual void SetDisplayName(Property property, string language, string name)
    {
        if (name?.Length > MaxTextLength)
        {
            throw new McpException($"The display name of '{property.Name}' has {name.Length} characters; the catalog keeps at most {MaxTextLength}.");
        }

        var displayNames = (property.DisplayNames ?? []).Where(x => !x.LanguageCode.EqualsIgnoreCase(language)).ToList();

        if (!string.IsNullOrEmpty(name))
        {
            var displayName = AbstractTypeFactory<PropertyDisplayName>.TryCreateInstance();
            displayName.LanguageCode = language;
            displayName.Name = name;
            displayNames.Add(displayName);
        }

        property.DisplayNames = displayNames;
    }

    // "short_text, product, required, values: Red, Blue".
    protected virtual string DescribeDefinition(Property property, IList<string> values)
    {
        var parts = new List<string> { ToName(property.ValueType), ToName(property.Type) };

        if (property.Required)
        {
            parts.Add("required");
        }

        if (property.Multivalue)
        {
            parts.Add("multivalue");
        }

        if (values.Count > 0)
        {
            parts.Add($"values: {ListValues(values)}");
        }
        else if (property.Dictionary)
        {
            parts.Add("dictionary");
        }

        return string.Join(", ", parts);
    }

    protected virtual string DescribePlace(CatalogDraftCategory parent)
    {
        return parent.IsRoot ? "the catalog's root" : $"'{parent.Path}'";
    }

    protected virtual CatalogPermissionNeed CreateCategoryNeed(CatalogDraft draft, string permission, Category category)
    {
        return CreateNeed(permission, category, $"Your {permission} permission does not cover catalog '{draft.Catalog.Name}'.");
    }

    // A placeholder product of the catalog, so the catalog handler checks the permission on that catalog.
    protected virtual CatalogPermissionNeed CreateProductsDeleteNeed(CatalogDraft draft, string label, string catalogId)
    {
        var product = AbstractTypeFactory<CatalogProduct>.TryCreateInstance();
        product.CatalogId = catalogId;

        return CreateNeed(CatalogPermissions.ProductsDelete, product, catalogId.EqualsIgnoreCase(draft.Catalog.Id)
            ? $"Your {CatalogPermissions.ProductsDelete} permission does not cover catalog '{draft.Catalog.Name}': removing {label} deletes the products " +
                "filed under it."
            : $"Removing {label} also deletes products of other catalogs filed under it, which your {CatalogPermissions.ProductsDelete} permission " +
                "does not cover.");
    }

    // A placeholder category of another catalog, whose categories are linked into a removed category: the removal deletes
    // their links, as remove_link does with catalog:categories:delete on the linked category. The refusal names no catalog,
    // which the user may not read.
    protected virtual CatalogPermissionNeed CreateLinkedCategoriesDeleteNeed(CatalogDraft draft, string label, string catalogId)
    {
        var category = AbstractTypeFactory<Category>.TryCreateInstance();
        category.CatalogId = catalogId;

        return CreateNeed(CatalogPermissions.CategoriesDelete, category,
            $"Removing {label} also removes the links of categories of other catalogs linked into it, which needs {CatalogPermissions.CategoriesDelete} " +
            "on those categories, as remove_link does: your permission does not cover them.");
    }

    // A placeholder product of the catalog whose products are linked into a removed category: the removal deletes their links,
    // as remove_link does with catalog:products:delete on the linked product.
    protected virtual CatalogPermissionNeed CreateLinkedProductsDeleteNeed(CatalogDraft draft, string label, string catalogId)
    {
        var product = AbstractTypeFactory<CatalogProduct>.TryCreateInstance();
        product.CatalogId = catalogId;

        return CreateNeed(CatalogPermissions.ProductsDelete, product, catalogId.EqualsIgnoreCase(draft.Catalog.Id)
            ? $"Your {CatalogPermissions.ProductsDelete} permission does not cover catalog '{draft.Catalog.Name}': removing {label} removes the links of " +
                "its products linked into it, which needs it, as remove_link does."
            : $"Removing {label} also removes the links of products of other catalogs linked into it, which needs {CatalogPermissions.ProductsDelete} " +
                "on those products, as remove_link does: your permission does not cover them.");
    }

    protected virtual CatalogPermissionNeed CreatePropertyNeed(Property property)
    {
        return CreateNeed(CatalogPermissions.CatalogMetadataPropertyEdit, property,
            $"Adding, changing or removing a property needs {CatalogPermissions.CatalogMetadataPropertyEdit}, granted for every catalog: it cannot be " +
            "limited to some catalogs.");
    }

    protected virtual CatalogPermissionNeed CreateValuesNeed(IList<PropertyDictionaryItem> items)
    {
        return CreateNeed(CatalogPermissions.CatalogDictionaryPropertyEdit, items,
            $"Dictionary values need {CatalogPermissions.CatalogDictionaryPropertyEdit}, granted for every catalog: it cannot be limited to some catalogs.");
    }

    protected virtual CatalogPermissionNeed CreateNeed(string permission, object resource, string refusal)
    {
        var need = AbstractTypeFactory<CatalogPermissionNeed>.TryCreateInstance();
        need.Permission = permission;
        need.Resource = resource;
        need.Refusal = refusal;

        return need;
    }

    protected virtual CatalogChangePlan CreatePlan(CatalogDraft draft)
    {
        var plan = AbstractTypeFactory<CatalogChangePlan>.TryCreateInstance();
        plan.Draft = draft;

        return plan;
    }

    // A planned change, added to the plan; label: what it works on, as answers name it.
    protected virtual CatalogPlannedChange CreateChange(CatalogChangePlan plan, int number, string operation, CatalogDraftCategory category, string label)
    {
        return AddChange(plan, AbstractTypeFactory<CatalogPlannedChange>.TryCreateInstance(), number, operation, category, label);
    }

    protected virtual CatalogPlannedChange AddChange(CatalogChangePlan plan, CatalogPlannedChange change, int number, string operation, CatalogDraftCategory category,
        string label)
    {
        change.Number = number;
        change.Operation = operation;
        change.Category = category;
        change.Label = number > 0 ? $"change {number} ({operation} {label})" : label;
        plan.Changes.Add(change);

        return change;
    }

    protected virtual McpFieldChange CreateRow(string field, object from, object to)
    {
        var row = AbstractTypeFactory<McpFieldChange>.TryCreateInstance();
        row.Field = field;
        row.From = from;
        row.To = to;

        return row;
    }

    // An error of a change refuses the call; the planning goes on, so the refusal names every error at once.
    protected virtual async Task<T> TryPlanAsync<T>(CatalogChangePlan plan, string label, Func<Task<T>> planAsync)
    {
        try
        {
            return await planAsync();
        }
        catch (McpException ex)
        {
            plan.Errors.Add($"{label}: {ex.Message}");

            return default;
        }
    }

    protected static string RequireName(string value, string error)
    {
        var name = value?.Trim();

        return string.IsNullOrEmpty(name) ? throw new McpException(error) : name;
    }

    protected static Property EnsureSaved(Property property)
    {
        return property.Id != null ? property : throw new McpException(AddedByThisCall);
    }

    protected static bool IsUnder(CatalogDraftCategory candidate, CatalogDraftCategory node)
    {
        for (var current = candidate; current != null; current = current.Parent)
        {
            if (current == node)
            {
                return true;
            }
        }

        return false;
    }

    protected static string JoinPath(string parentPath, string name)
    {
        return string.IsNullOrEmpty(parentPath) ? name?.Trim() : $"{parentPath}{CatalogTree.PathSeparator}{name?.Trim()}";
    }

    protected static string ToName(PropertyValueType valueType)
    {
        return JsonNamingPolicy.SnakeCaseLower.ConvertName(valueType.ToString());
    }

    protected static string ToName(PropertyType type)
    {
        return JsonNamingPolicy.SnakeCaseLower.ConvertName(type.ToString());
    }

    // Up to 30 values, else the first 20 and how many others (McpShortening).
    protected static string ListValues(IList<string> values)
    {
        var shown = McpShortening.ShortenList(values);

        return shown.Count == values.Count ? string.Join(", ", values) : $"{string.Join(", ", shown)} and {values.Count - shown.Count} more";
    }

    protected static string Count(int count, string one, string many)
    {
        return count == 1 ? $"1 {one}" : $"{count} {many}";
    }

    protected static int CountOf(IDictionary<string, int> counts, string key)
    {
        return counts.TryGetValue(key, out var count) ? count : 0;
    }

    protected static string CountItems(long count)
    {
        return count == 1 ? "1 product or variation" : $"{count} products and variations";
    }

    // "a, b and c".
    protected static string JoinWords(IList<string> words)
    {
        return words.Count <= 1 ? string.Join(string.Empty, words) : $"{string.Join(", ", words.Take(words.Count - 1))} and {words[^1]}";
    }
}
