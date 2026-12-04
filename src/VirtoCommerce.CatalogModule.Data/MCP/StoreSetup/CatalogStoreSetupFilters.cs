using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using VirtoCommerce.CatalogModule.Core;
using VirtoCommerce.CatalogModule.Core.MCP.StoreSetup;
using VirtoCommerce.CatalogModule.Core.Model;
using VirtoCommerce.CatalogModule.Core.Search;
using VirtoCommerce.CatalogModule.Core.Services;
using VirtoCommerce.CatalogModule.Data.Search.BrowseFilters;
using VirtoCommerce.Platform.Core.Common;
using VirtoCommerce.Platform.Core.Settings;
using VirtoCommerce.StoreModule.Core.Model;
using CatalogPermissions = VirtoCommerce.CatalogModule.Core.ModuleConstants.Security.Permissions;

namespace VirtoCommerce.CatalogModule.Data.MCP.StoreSetup;

// The storefront's filters in Catalog's filtering part of a store's setup (CatalogStoreSetupFiltersPart). The section's
// complete list is checked against the store's catalog and currencies, converted to the saved filters as the back office
// converts its rows (BrowseFilterConverter), and saved as the back office saves them (IBrowseFilterService), so the
// storefront shows them at once. The filters the conversion adds per language of the store, for a property in several
// languages, are left out of what an agent sees, and made again when the list is saved.
public class CatalogStoreSetupFilters(
    IPropertyService propertyService,
    IBrowseFilterService browseFilterService,
    IMeasureService measureService,
    ISettingsManager settingsManager)
{
    // The row of the filters before and after the change.
    public const string FiltersField = "filters";

    // How many of the catalog's properties a refusal names.
    public const int MaxListedProperties = 50;

    // The store's filters as the section takes them, in their order; null when none were ever saved.
    public virtual async Task<IList<CatalogStoreSetupFilter>> GetStateAsync(Store store)
    {
        ArgumentNullException.ThrowIfNull(store);

        var filters = await browseFilterService.GetStoreAggregationsAsync(store.Id);

        return filters == null ? null : Describe(filters, await GetPropertiesAsync(store.Catalog));
    }

    // Plans the section's list for the store as the call leaves it and the catalog whose properties the filters name, none
    // for a catalog the call creates, which has no property yet: the store's languages make the filters per language, and
    // its currencies the price ranges. Each filter is checked, every refusal is listed, and a list the store has already
    // plans no change. The plan reads the store's filters, so it needs the back office's permission to read them; the
    // part names the permission to change them.
    public virtual async Task PlanAsync(CatalogStoreSetupFiltersPlan plan, Store store, string catalogId, IList<CatalogStoreSetupFilter> filters)
    {
        ArgumentNullException.ThrowIfNull(plan);
        ArgumentNullException.ThrowIfNull(store);
        ArgumentNullException.ThrowIfNull(filters);

        plan.RequirePermission(CatalogPermissions.CatalogBrowseFiltersRead);

        var current = await browseFilterService.GetStoreAggregationsAsync(store.Id) ?? [];
        var properties = await GetPropertiesAsync(catalogId);
        var errors = new List<string>();
        var rows = new List<(string Path, AggregationProperty Row)>();

        for (var i = 0; i < filters.Count; i++)
        {
            var path = $"filters[{i}]";
            var row = await CreateRowAsync(errors, store, properties, current, filters[i], path);

            if (row == null)
            {
                continue;
            }

            var same = rows.FirstOrDefault(x => x.Row.Name.EqualsIgnoreCase(row.Name));

            if (same.Row != null)
            {
                errors.Add($"{path}: '{row.Name}' is {same.Path} already. Each property and each currency has one filter.");
                continue;
            }

            rows.Add((path, row));
        }

        if (errors.Count > 0)
        {
            plan.Errors.AddRange(errors);
            return;
        }

        var defaultSize = await settingsManager.GetValueAsync<int>(ModuleConstants.Settings.Search.DefaultAggregationSize);
        var planned = GetConverter().ToFilters(rows.Select(x => x.Row), properties, store.Languages, defaultSize);
        var before = Describe(current, properties);
        var after = Describe(planned, properties);

        if (AreSame(before, after))
        {
            return;
        }

        plan.Filters = planned;
        plan.AddChange(FiltersField, before, after);
        await AddUnitWarningsAsync(plan, rows.Select(x => x.Row).ToList());
    }

    // Saves the planned filters as the back office saves them: into the store's settings, through the store service.
    public virtual Task SaveAsync(string storeId, IList<IBrowseFilter> filters)
    {
        return browseFilterService.SaveStoreAggregationsAsync(storeId, filters);
    }

    // A filter as the back office's row, or null with the refusal.
    protected virtual async Task<AggregationProperty> CreateRowAsync(IList<string> errors, Store store, IList<Property> properties,
        IList<IBrowseFilter> current, CatalogStoreSetupFilter filter, string path)
    {
        if (filter == null)
        {
            errors.Add($"{path}: a filter is an object, such as {{ \"property\": \"Brand\" }}.");
            return null;
        }

        var type = filter.Type?.Trim();

        if (string.IsNullOrEmpty(type) || type.EqualsIgnoreCase(CatalogStoreSetupFilter.ValueType))
        {
            return await CreateValueRowAsync(errors, properties, current, filter, path);
        }

        if (type.EqualsIgnoreCase(CatalogStoreSetupFilter.RangeType))
        {
            return await CreateRangeRowAsync(errors, properties, current, filter, path);
        }

        if (type.EqualsIgnoreCase(CatalogStoreSetupFilter.PriceRangeType))
        {
            return CreatePriceRangeRow(errors, store, filter, path);
        }

        errors.Add($"{path}: type '{filter.Type}' is not value, range or price_range.");
        return null;
    }

    // A value filter on a product or variation property, or on one of the index's own fields, which list every value
    // unless a size is sent.
    protected virtual async Task<AggregationProperty> CreateValueRowAsync(IList<string> errors, IList<Property> properties,
        IList<IBrowseFilter> current, CatalogStoreSetupFilter filter, string path)
    {
        if (!CheckValueFilter(errors, filter, path))
        {
            return null;
        }

        var name = filter.Property?.Trim();
        var indexKey = GetConverter().GetIndexKeys().FirstOrDefault(x => x.EqualsIgnoreCase(name));
        var property = indexKey == null ? FindProperty(errors, properties, name, path) : null;

        if (indexKey == null && property == null)
        {
            return null;
        }

        var row = GetCurrentRow(current, indexKey ?? property.Name, BrowseFilterConverter.AttributeType);
        SetValues(row, filter, isIndexField: indexKey != null);

        if (property != null)
        {
            await SetMeasureAsync(row, property);
        }

        return row;
    }

    // The fields a value filter takes: property, values and size; no empty value, and no size below 0.
    protected virtual bool CheckValueFilter(IList<string> errors, CatalogStoreSetupFilter filter, string path)
    {
        if (filter.Bounds != null || filter.Currency != null)
        {
            errors.Add($"{path}: a value filter takes property, values and size; bounds are for range and price_range, currency for price_range.");
            return false;
        }

        if (filter.Size < 0)
        {
            errors.Add($"{path}: size is 0 or more.");
            return false;
        }

        if (filter.Values?.Any(string.IsNullOrWhiteSpace) == true)
        {
            errors.Add($"{path}: values holds an empty value.");
            return false;
        }

        return true;
    }

    // A value filter's values and size. Left out: the default size, which the conversion sets, or every value of an index
    // field, as the back office offers it.
    protected virtual void SetValues(AggregationProperty row, CatalogStoreSetupFilter filter, bool isIndexField)
    {
        row.Values = filter.Values?.Count > 0 ? filter.Values.Select(x => x.Trim()).ToList() : null;
        row.Size = filter.Size ?? (isIndexField ? 0 : null);
    }

    // A range filter on a number, integer or measure property.
    protected virtual async Task<AggregationProperty> CreateRangeRowAsync(IList<string> errors, IList<Property> properties,
        IList<IBrowseFilter> current, CatalogStoreSetupFilter filter, string path)
    {
        if (filter.Values != null || filter.Size != null || filter.Currency != null)
        {
            errors.Add($"{path}: a range filter takes property and bounds; values and size are for value filters, currency for price_range.");
            return null;
        }

        var property = FindProperty(errors, properties, filter.Property?.Trim(), path);

        if (property == null)
        {
            return null;
        }

        if (property.ValueType is not (PropertyValueType.Number or PropertyValueType.Integer or PropertyValueType.Measure))
        {
            errors.Add($"{path}: a range needs a number, integer or measure property, and '{property.Name}' holds {property.ValueType}. A value filter lists its values.");
            return null;
        }

        if (!CheckBounds(errors, filter.Bounds, path, allowNegative: true))
        {
            return null;
        }

        var row = GetCurrentRow(current, property.Name, BrowseFilterConverter.RangeType);
        row.Values = FormatBounds(filter.Bounds);
        await SetMeasureAsync(row, property);

        return row;
    }

    // A price range in a currency of the store, spelled as the store spells it.
    protected virtual AggregationProperty CreatePriceRangeRow(IList<string> errors, Store store, CatalogStoreSetupFilter filter, string path)
    {
        if (filter.Property != null || filter.Values != null || filter.Size != null)
        {
            errors.Add($"{path}: a price range takes currency and bounds; property is for value and range filters, values and size for value filters.");
            return null;
        }

        var currencies = store.Currencies ?? [];
        var currency = currencies.FirstOrDefault(x => x.EqualsIgnoreCase(filter.Currency?.Trim()));

        if (currency == null)
        {
            errors.Add($"{path}: a price range needs a currency of the store: {(currencies.Count > 0 ? string.Join(", ", currencies) : "the store has none")}.");
            return null;
        }

        if (!CheckBounds(errors, filter.Bounds, path, allowNegative: false))
        {
            return null;
        }

        var row = AbstractTypeFactory<AggregationProperty>.TryCreateInstance();
        row.IsSelected = true;
        row.Type = BrowseFilterConverter.PriceRangeType;
        row.Name = GetConverter().GetPriceRowName(currency);
        row.Currency = currency;
        row.Values = FormatBounds(filter.Bounds);

        return row;
    }

    // A property of the catalog that applies to products or variations, by its name, whatever its case, or null with the
    // refusal, which names the catalog's properties a filter can name. Where a property is declared, on the catalog or on
    // one of its categories, does not matter: its type says what it applies to. A property that applies to categories or
    // to the catalog has its values on them, and products inherit no values from them, so the product index has none.
    protected virtual Property FindProperty(IList<string> errors, IList<Property> properties, string name, string path)
    {
        if (string.IsNullOrEmpty(name))
        {
            errors.Add($"{path}: a value or range filter needs property.");
            return null;
        }

        var named = properties.Where(x => x.Name.EqualsIgnoreCase(name)).ToList();
        var property = named.FirstOrDefault(IsProductProperty);

        if (property != null)
        {
            return property;
        }

        if (named.Count > 0)
        {
            var (target, holder) = named[0].Type == PropertyType.Catalog ? ("catalogs", "the catalog") : ("categories", "categories");
            errors.Add($"{path}: '{named[0].Name}' applies to {target} (property type {named[0].Type}): its values are set on {holder}, " +
                "and products don't inherit them, so the filter would show nothing. Name a property that applies to products or " +
                "variations; one declared on a category counts.");
            return null;
        }

        var names = properties.Where(IsProductProperty).Select(x => x.Name).Distinct(StringComparer.OrdinalIgnoreCase).Order(StringComparer.OrdinalIgnoreCase).ToList();
        var list = names.Count switch
        {
            0 => "It has none.",
            <= MaxListedProperties => $"Its properties: {string.Join(", ", names)}.",
            _ => $"Its properties: {string.Join(", ", names.Take(MaxListedProperties))} and {names.Count - MaxListedProperties} more.",
        };
        errors.Add($"{path}: '{name}' is not a product or variation property of the store's catalog. {list}");

        return null;
    }

    // Bounds for ranges: at least one, ascending, each once; a price is never below 0.
    protected virtual bool CheckBounds(IList<string> errors, IList<decimal> bounds, string path, bool allowNegative)
    {
        if (bounds == null || bounds.Count == 0)
        {
            errors.Add($"{path}: a range needs bounds, at least one.");
            return false;
        }

        if (!allowNegative && bounds.Any(x => x < 0))
        {
            errors.Add($"{path}: a price bound is 0 or more.");
            return false;
        }

        if (bounds.Zip(bounds.Skip(1)).Any(x => x.First >= x.Second))
        {
            var sorted = bounds.Distinct().Order().Select(FormatBound);
            errors.Add($"{path}: bounds ascend, each once: {string.Join(", ", sorted)}.");
            return false;
        }

        return true;
    }

    // The row of the store's filter of the same name and kind, so the settings the section does not carry stay: how a
    // value filter sorts its values, a measure's unit, the index field. A filter the store does not have gets a new row.
    protected virtual AggregationProperty GetCurrentRow(IList<IBrowseFilter> current, string name, string type)
    {
        var converter = GetConverter();
        var row = current
            .Select(converter.ToRow)
            .Where(x => x != null)
            .FirstOrDefault(x => x.Type == type && x.Name.EqualsIgnoreCase(name));

        if (row == null)
        {
            row = AbstractTypeFactory<AggregationProperty>.TryCreateInstance();
            row.IsSelected = true;
            row.Type = type;
        }

        row.Name = name;

        return row;
    }

    // A measure property's filter counts in the measure's default unit, as the back office sets it, unless the filter has
    // a unit already. The index holds the default unit's values under the property's name.
    protected virtual async Task SetMeasureAsync(AggregationProperty row, Property property)
    {
        if (property.ValueType != PropertyValueType.Measure || string.IsNullOrEmpty(property.MeasureId) || !string.IsNullOrEmpty(row.UnitOfMeasureId))
        {
            return;
        }

        var unit = (await measureService.GetNoCloneAsync(property.MeasureId))?.Units?.FirstOrDefault(x => x.IsDefault);

        row.MeasureId = property.MeasureId;
        row.UnitOfMeasureId = unit?.Id;
        row.IndexFieldName = property.Name;
    }

    // The unit of each range on a measure property, so the approver reads the bounds right.
    protected virtual async Task AddUnitWarningsAsync(CatalogStoreSetupFiltersPlan plan, IList<AggregationProperty> rows)
    {
        foreach (var row in rows.Where(x => x.Type == BrowseFilterConverter.RangeType && !string.IsNullOrEmpty(x.UnitOfMeasureId)))
        {
            var unit = (await measureService.GetNoCloneAsync(row.MeasureId))?.Units?.FirstOrDefault(x => x.Id == row.UnitOfMeasureId);

            if (unit != null)
            {
                plan.Warnings.Add($"The bounds of '{row.Name}' are in {unit.Name} ({unit.Code}).");
            }
        }
    }

    // The filters as the section takes them, in their order, without the filters per language. A filter the converter
    // makes no row of, of a kind it does not know, is left out, as the back office's API leaves it out.
    protected virtual IList<CatalogStoreSetupFilter> Describe(IList<IBrowseFilter> filters, IList<Property> properties)
    {
        var converter = GetConverter();

        return filters
            .Where(x => !IsLanguageFilter(x, filters, properties))
            .Select(converter.ToRow)
            .Where(x => x != null)
            .Select(ToSectionFilter)
            .ToList();
    }

    // A filter the conversion adds per language for a property in several languages without a dictionary: named
    // "{property}_{language}" beside the property's own filter. Any language counts, as the store's languages may have
    // changed since the filters were saved; a property of that name has a filter of its own.
    protected virtual bool IsLanguageFilter(IBrowseFilter filter, IList<IBrowseFilter> filters, IList<Property> properties)
    {
        if (properties.Any(x => x.Name.EqualsIgnoreCase(filter.Key)))
        {
            return false;
        }

        return filters.Any(x =>
            filter.Key.StartsWith($"{x.Key}_", StringComparison.OrdinalIgnoreCase) &&
            properties.FirstOrDefault(p => p.Name.EqualsIgnoreCase(x.Key)) is { Multilanguage: true, Dictionary: false });
    }

    protected virtual CatalogStoreSetupFilter ToSectionFilter(AggregationProperty row)
    {
        var filter = AbstractTypeFactory<CatalogStoreSetupFilter>.TryCreateInstance();

        switch (row.Type)
        {
            case BrowseFilterConverter.AttributeType:
                filter.Type = CatalogStoreSetupFilter.ValueType;
                filter.Property = row.Name;
                filter.Values = row.Values?.Count > 0 ? row.Values.ToList() : null;
                filter.Size = row.Size;
                break;
            case BrowseFilterConverter.RangeType:
                filter.Type = CatalogStoreSetupFilter.RangeType;
                filter.Property = row.Name;
                filter.Bounds = ParseBounds(row.Values);
                break;
            default:
                filter.Type = CatalogStoreSetupFilter.PriceRangeType;
                filter.Currency = row.Currency;
                filter.Bounds = ParseBounds(row.Values);
                break;
        }

        return filter;
    }

    // Two lists are the same when every filter is, in the same order.
    protected virtual bool AreSame(IList<CatalogStoreSetupFilter> before, IList<CatalogStoreSetupFilter> after)
    {
        return JsonSerializer.Serialize(before) == JsonSerializer.Serialize(after);
    }

    // The catalog's properties; none without a catalog id.
    protected virtual async Task<IList<Property>> GetPropertiesAsync(string catalogId)
    {
        return string.IsNullOrEmpty(catalogId) ? [] : (await propertyService.GetAllCatalogPropertiesAsync(catalogId))?.ToList() ?? [];
    }

    protected virtual BrowseFilterConverter GetConverter()
    {
        return AbstractTypeFactory<BrowseFilterConverter>.TryCreateInstance();
    }

    // A bound as the saved filters hold it: invariant, without trailing zeros, so 10.0 is saved as 10.
    protected virtual string FormatBound(decimal bound)
    {
        return bound.ToString("G29", CultureInfo.InvariantCulture);
    }

    protected virtual IList<string> FormatBounds(IList<decimal> bounds)
    {
        return bounds.Select(FormatBound).ToList();
    }

    // The bounds without trailing zeros, as FormatBound writes them: with an exponent below 0.0001 (5E-05).
    protected virtual IList<decimal> ParseBounds(IList<string> bounds)
    {
        return bounds?.Select(x => decimal.Parse(FormatBound(decimal.Parse(x, NumberStyles.Float, CultureInfo.InvariantCulture)), NumberStyles.Float, CultureInfo.InvariantCulture)).ToList();
    }

    private static bool IsProductProperty(Property property)
    {
        return property.Type is PropertyType.Product or PropertyType.Variation;
    }
}
