using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using VirtoCommerce.MCP.Core.Models;

namespace VirtoCommerce.CatalogModule.Core.MCP.ProductSetup;

// A part that takes its section of a product row, such as Pricing's "price": it plans what the section changes and
// applies it. The rows reach it as the tools resolved them (the product found by its SKU, or a new one in its category),
// and as the parts before it planned them.
public interface IProductSetupSection : IProductSetupPart
{
    // The type a row's section of this part is read into; a field it does not have refuses the row. Its [Description] names
    // the section's shape, which the refusal of a section that cannot be read repeats, so the agent can write it.
    Type SectionType { get; }

    // One plan per row, in the rows' order, without side effects: what the row's section would change. A plan's error
    // refuses its row only. A row without a section of this part gets an empty plan.
    Task<IList<McpSetupPartPlan>> PlanAsync(ProductSetupContext context, IList<ProductSetupRow> rows);

    // Applies the planned rows, which have no errors. It reads the current data again and updates it in place, so the same
    // rows applied again change nothing.
    Task ApplyAsync(ProductSetupContext context, IList<ProductSetupRow> rows);
}
