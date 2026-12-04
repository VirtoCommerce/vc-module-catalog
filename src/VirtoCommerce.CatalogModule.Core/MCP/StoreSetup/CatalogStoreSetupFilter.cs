using System.Collections.Generic;
using System.ComponentModel;

namespace VirtoCommerce.CatalogModule.Core.MCP.StoreSetup;

// One filter of the storefront's filter sidebar in Catalog's filtering section of a store's setup:
// { "property": "Brand" }, { "property": "Screen size", "type": "range", "bounds": [24, 27, 32] } or
// { "type": "price_range", "currency": "USD", "bounds": [50, 100, 250] }. The descriptions become the JSON schema that
// get_store_setup_options shows.
public class CatalogStoreSetupFilter
{
    public const string ValueType = "value";
    public const string RangeType = "range";
    public const string PriceRangeType = "price_range";

    [Description("value (the default): the property's values, each with the count of products that have it. range: the " +
        "values of a number, integer or measure property in ranges between the bounds. price_range: the prices in a " +
        "currency of the store, in ranges between the bounds.")]
    public string Type { get; set; }

    [Description("For value and range: the name of a property that applies to products or variations, declared on the " +
        "store's catalog or on any of its categories (get_catalog_structure lists them, with their types). A value filter " +
        "also takes the search index's own fields: __outline and __outline_named (the products' categories) or __path " +
        "(their category paths).")]
    public string Property { get; set; }

    [Description("For value: only these values are shown; left out, every value.")]
    public IList<string> Values { get; set; }

    [Description("For value: how many values are shown at most; 0 shows every value. Left out: the platform's default " +
        "(the setting Catalog.Search.DefaultAggregationSize, 25 unless changed), or 0 for the index's own fields.")]
    public int? Size { get; set; }

    [Description("For range and price_range: the bounds between the ranges, ascending: [50, 100, 250] makes under 50, " +
        "50-100, 100-250 and over 250. A measure property's bounds are in the measure's default unit, or the unit the back " +
        "office set for the filter; the preview names it.")]
    public IList<decimal> Bounds { get; set; }

    [Description("For price_range: a currency of the store, such as USD.")]
    public string Currency { get; set; }
}
