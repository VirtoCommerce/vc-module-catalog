using System.ComponentModel;
using System.Threading.Tasks;
using ModelContextProtocol;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;
using VirtoCommerce.CatalogModule.MCP.Models;
using VirtoCommerce.CatalogModule.MCP.Services;
using VirtoCommerce.MCP.Core;
using VirtoCommerce.MCP.Core.Attributes;
using VirtoCommerce.Platform.Core;
using StorePermissions = VirtoCommerce.StoreModule.Core.ModuleConstants.Security.Permissions;

namespace VirtoCommerce.CatalogModule.MCP.Tools;

// Product images, uploaded one by one before save_products links them to their products. An upload keeps a file and changes
// no product, so it needs no approval: an approval per image would mean hundreds of them for one catalog. The products
// change only through save_products, which is approved.
[McpServerToolType]
[McpScope(McpScopes.Admin)]
public class ProductImageTools(CatalogAccess access, ProductImageUploads uploads)
{
    [McpServerTool(Name = "upload_product_image", ReadOnly = false, Destructive = true, Idempotent = true)]
    [McpPermission(PlatformConstants.Security.Permissions.AssetCreate, StorePermissions.Read)]
    [Description("Upload one product image to the asset store, for a SKU of a store, before save_products links it. JPEG, PNG, GIF or " +
        "WebP, at most 10 MB, by the file's first bytes; SVG is refused. The image is kept under the store and the SKU by its file_name, " +
        "whose characters other than Latin letters, digits, '-', '_' and '.' are replaced; the same name again replaces the file, and " +
        "the same file changes nothing. It changes no product and needs no approval: save_products links the files a product row names " +
        "in images, in that order, the first one the main image. The SKU need not exist yet. With the client's hook installed (Catalog's " +
        "README), give the image's local path as image_file; otherwise send its bytes in base64 as image.")]
    public async Task<ProductImageUpload> UploadProductImage(
        RequestContext<CallToolRequestParams> context,
        [Description("Store id, as get_catalog_overview lists it: save_products of this store links the image.")] string store_id,
        [Description("SKU of the product or variation the image is for.")] string sku,
        [Description("The image's file name, such as tee-black-front.jpg; its extension names its type. With image_file, the file's " +
            "own name when left out.")] string file_name = null,
        [Description("The image's bytes in base64. Left out when image_file is given.")] byte[] image = null,
        [Description("The image's path on the user's computer, for the client's hook, which reads the file and sends its bytes as " +
            "image. Without the hook, send image instead.")] string image_file = null)
    {
        var store = await access.GetReadableStoreAsync(context.User, store_id);

        if (image_file != null)
        {
            throw new McpException("image_file reached the server, so the client's hook that sends the file is not installed: install it " +
                "(Catalog's README), or send the image's bytes in base64 as image.");
        }

        var upload = await uploads.UploadAsync(store.Id, sku, file_name, image);
        var size = ProductImageUploads.FormatSize(upload.SizeBytes);

        upload.Summary = upload.Outcome switch
        {
            ProductImageUploadOutcomes.Unchanged => $"'{upload.FileName}' of SKU '{upload.Sku}' in store '{upload.StoreId}' already has " +
                "this content: nothing changed.",
            ProductImageUploadOutcomes.Replaced => $"Replaced '{upload.FileName}' of SKU '{upload.Sku}' in store '{upload.StoreId}' with the " +
                $"image sent ({upload.Type}, {size}).",
            _ => $"Uploaded '{upload.FileName}' ({upload.Type}, {size}) for SKU '{upload.Sku}' in store '{upload.StoreId}'.",
        };

        if (upload.FileName != file_name)
        {
            upload.Note = $"Kept as '{upload.FileName}': a name keeps Latin letters, digits, '-', '_' and '.'.";
        }

        upload.NextStep = $"Name '{upload.FileName}' in the images of the product row for SKU '{upload.Sku}' when save_products saves it " +
            $"in store '{upload.StoreId}': it links the images in the order named, the first one the main image.";

        return upload;
    }
}
