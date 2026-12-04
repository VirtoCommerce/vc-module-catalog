using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using VirtoCommerce.MCP.Core.Models;

namespace VirtoCommerce.CatalogModule.Core.MCP.ProductSetup;

// A part that plans and applies its section of a product row, after the parts before it planned theirs.
public interface IProductSetupSection : IProductSetupPart
{
    // An unknown field refuses the row, and the refusal repeats the type's [Description], so the agent can write it.
    Type SectionType { get; }

    // One plan per row, in order, without side effects; a plan's error refuses its row only, and a row without this
    // part's section gets an empty plan.
    Task<IList<McpSetupPartPlan>> PlanAsync(ProductSetupContext context, IList<ProductSetupRow> rows);

    // Gets the rows without errors; it reads the data again and updates it in place, so applying twice changes nothing.
    Task ApplyAsync(ProductSetupContext context, IList<ProductSetupRow> rows);
}
