namespace VirtoCommerce.CatalogModule.MCP.Models;

public static class ProductActions
{
    public const string Delete = "delete";
    public const string TakeOffSale = "take_off_sale";
    public const string PutOnSale = "put_on_sale";

    // Inactive: not listed, and the cart refuses it.
    public const string Hidden = "hidden";

    // Listed, but customers cannot buy it.
    public const string NotBuyable = "not_buyable";
}
