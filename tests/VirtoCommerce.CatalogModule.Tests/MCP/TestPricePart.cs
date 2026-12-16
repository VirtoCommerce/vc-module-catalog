using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using VirtoCommerce.CatalogModule.Core.MCP.ProductSetup;
using VirtoCommerce.MCP.Core.Models;

namespace VirtoCommerce.CatalogModule.Tests.MCP;

// Another module's part of a product row, as Pricing's will be: its section is read into its type, planned after Catalog's
// part and applied after Catalog's save; its module's permission counts only when granted globally.
public class TestPricePart : IProductSetupSection
{
    public const string PartName = "price";

    // The rows applied, by SKU, with the product's id at that time: a new product is saved before this part applies.
    public static List<(string Sku, string ProductId)> Applied { get; } = [];

    // The SKUs of the rows the part planned.
    public static List<string> Planned { get; } = [];

    public string Name => PartName;

    public string Title => "Price";

    public McpSetupPermissions Permissions { get; } = new() { Read = "pricing:read", Update = "pricing:update", Create = "pricing:update" };

    public Type SectionType => typeof(TestPriceSection);

    public Task<IList<McpSetupPartPlan>> PlanAsync(ProductSetupContext context, IList<ProductSetupRow> rows)
    {
        Planned.AddRange(rows.Select(x => x.Sku));
        IList<McpSetupPartPlan> plans = rows.Select(row =>
        {
            var plan = new McpSetupPartPlan();
            if (row.GetSection(Name) is TestPriceSection section)
            {
                plan.AddChange("price.list", null, section.List);
            }

            return plan;
        }).ToList();

        return Task.FromResult(plans);
    }

    public Task ApplyAsync(ProductSetupContext context, IList<ProductSetupRow> rows)
    {
        Applied.AddRange(rows.Select(x => (x.Sku, x.Product.Id)));
        return Task.CompletedTask;
    }
}
