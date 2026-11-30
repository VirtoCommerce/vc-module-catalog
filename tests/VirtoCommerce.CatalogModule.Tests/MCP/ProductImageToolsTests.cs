using System;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Threading.Tasks;
using VirtoCommerce.CatalogModule.Data.MCP.ProductSetup;
using VirtoCommerce.CatalogModule.MCP.Services;
using VirtoCommerce.MCP.Testing;
using Xunit;
using static VirtoCommerce.CatalogModule.Tests.MCP.CatalogToolsTestContext;
using static VirtoCommerce.CatalogModule.Tests.MCP.CatalogToolsTestData;

namespace VirtoCommerce.CatalogModule.Tests.MCP;

// upload_product_image over the test data's stores and an asset store in memory, as a user who may upload assets and read
// the store X only.
[Trait("Category", "Unit")]
public class ProductImageToolsTests
{
    private const string Tool = "upload_product_image";

    private static readonly byte[] _jpeg = [0xFF, 0xD8, 0xFF, 0xE0, 1, 2, 3];
    private static readonly byte[] _png = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 1, 2, 3];

    [Fact]
    public async Task AnImageUploader_SeesOnlyTheUploadTool()
    {
        // Arrange
        await using var harness = CreateHarness(new CatalogToolsTestData());

        // Act
        var uploader = harness.GetVisibleToolNames(ImageUploaderOf(StoreX));
        var builder = harness.GetVisibleToolNames(CatalogBuilder());
        var assetsOnly = harness.GetVisibleToolNames(McpTestUser.WithPermissions("asset-creator", "platform:asset:create"));

        // Assert
        Assert.Equal([Tool], uploader);
        Assert.DoesNotContain(Tool, builder);
        Assert.Empty(assetsOnly);
    }

    // The type comes from the first bytes, and the name's extension must be one of that type's.
    [Theory]
    [InlineData("JPEG", "tee.jpg", "JPEG")]
    [InlineData("JPEG", "tee.JPEG", "JPEG")]
    [InlineData("PNG", "tee.png", "PNG")]
    [InlineData("GIF87a", "tee.gif", "GIF")]
    [InlineData("GIF89a", "tee.gif", "GIF")]
    [InlineData("WebP", "tee.webp", "WebP")]
    public async Task UploadProductImage_EachTypeByItsFirstBytes_IsKeptUnderTheStoreAndTheSku(string kind, string fileName, string type)
    {
        // Arrange
        var data = new CatalogToolsTestData();
        await using var harness = CreateHarness(data);
        var image = ImageOf(kind);

        // Act
        var result = await UploadAsync(harness, StoreX, "TS-1", fileName, image);

        // Assert
        var json = result.EnsureSucceeded().Json;
        var path = $"catalog/uploads/{StoreX}/TS-1/{fileName}";
        Assert.Equal("added", GetText(json, "outcome"));
        Assert.Equal(type, GetText(json, "type"));
        Assert.Equal(path, GetText(json, "asset_path"));
        Assert.Equal(image.Length, json.GetProperty("size_bytes").GetInt64());
        Assert.Equal(image, data.Assets.Files[path]);
        Assert.Equal($"Uploaded '{fileName}' ({type}, {image.Length} bytes) for SKU 'TS-1' in store '{StoreX}'.", GetText(json, "summary"));
        Assert.Equal($"Name '{fileName}' in the images of the product row for SKU 'TS-1' when save_products saves it in store '{StoreX}': it " +
            "links the images in the order named, the first one the main image.", GetText(json, "next_step"));
        Assert.False(json.TryGetProperty("note", out _));
    }

    [Fact]
    public async Task UploadProductImage_AnImageNamedAsAnotherType_IsRefused()
    {
        // Arrange
        var data = new CatalogToolsTestData();
        await using var harness = CreateHarness(data);

        // Act
        var result = await UploadAsync(harness, StoreX, "TS-1", "tee.jpg", _png);

        // Assert
        Assert.False(result.Succeeded);
        Assert.Contains("'tee.jpg' holds a PNG image by its first bytes: name it .png.", result.Error);
        Assert.Empty(data.Assets.Writes);
    }

    // SVG can carry scripts: refused by its name, and by its content under another name.
    [Fact]
    public async Task UploadProductImage_AnSvgOrAnyOtherContent_IsRefused()
    {
        // Arrange
        var data = new CatalogToolsTestData();
        await using var harness = CreateHarness(data);
        var svg = Encoding.UTF8.GetBytes("<svg xmlns=\"http://www.w3.org/2000/svg\"><script>alert(1)</script></svg>");

        // Act
        var named = await UploadAsync(harness, StoreX, "TS-1", "logo.svg", svg);
        var renamed = await UploadAsync(harness, StoreX, "TS-1", "logo.png", svg);

        // Assert
        Assert.Contains("SVG images are not taken: an SVG file can carry scripts.", named.Error);
        Assert.Contains("'logo.png' is not a JPEG, PNG, GIF or WebP image by its first bytes; only these types are taken.", renamed.Error);
        Assert.Empty(data.Assets.Writes);
    }

    [Fact]
    public async Task UploadProductImage_AnImageOf10MB_IsKept_ALargerOneIsRefused()
    {
        // Arrange
        var data = new CatalogToolsTestData();
        await using var harness = CreateHarness(data);
        var atTheLimit = new byte[ProductImageUploads.MaxImageBytes];
        _jpeg.CopyTo(atTheLimit, 0);
        var aboveIt = new byte[ProductImageUploads.MaxImageBytes + 1];
        _jpeg.CopyTo(aboveIt, 0);

        // Act
        var kept = await UploadAsync(harness, StoreX, "TS-1", "large.jpg", atTheLimit);
        var refused = await UploadAsync(harness, StoreX, "TS-1", "larger.jpg", aboveIt);

        // Assert
        Assert.Equal("added", GetText(kept.EnsureSucceeded().Json, "outcome"));
        Assert.Contains("The image has 10,485,761 bytes (10 MB); upload_product_image takes at most 10,485,760 (10 MB).", refused.Error);
        Assert.Equal([$"catalog/uploads/{StoreX}/TS-1/large.jpg"], data.Assets.Writes);
    }

    // A name keeps Latin letters, digits, '-', '_' and '.'; a path's folders are dropped; at most 200 characters.
    [Theory]
    [InlineData("Tee Black (front).JPG", "Tee-Black-front.JPG")]
    [InlineData("C:\\photos\\tee.jpg", "tee.jpg")]
    [InlineData("photos/2026/tee_front.v2.jpeg", "tee_front.v2.jpeg")]
    [InlineData("..tee..jpg", "tee.jpg")]
    public async Task UploadProductImage_ANameWithOtherCharacters_IsKeptCleaned(string fileName, string kept)
    {
        // Arrange
        var data = new CatalogToolsTestData();
        await using var harness = CreateHarness(data);

        // Act
        var result = await UploadAsync(harness, StoreX, "TS-1", fileName, _jpeg);

        // Assert
        var json = result.EnsureSucceeded().Json;
        Assert.Equal(kept, GetText(json, "file_name"));
        Assert.Equal($"Kept as '{kept}': a name keeps Latin letters, digits, '-', '_' and '.'.", GetText(json, "note"));
        Assert.True(data.Assets.Files.ContainsKey($"catalog/uploads/{StoreX}/TS-1/{kept}"));
    }

    [Fact]
    public async Task UploadProductImage_ALongName_IsCutTo200Characters()
    {
        // Arrange
        await using var harness = CreateHarness(new CatalogToolsTestData());

        // Act
        var result = await UploadAsync(harness, StoreX, "TS-1", $"{new string('a', 250)}.jpg", _jpeg);

        // Assert
        Assert.Equal($"{new string('a', 196)}.jpg", GetText(result.EnsureSucceeded().Json, "file_name"));
    }

    [Theory]
    [InlineData("футболка.jpg", "file_name 'футболка.jpg' has no Latin letter or digit before its extension")]
    [InlineData(".jpg", "file_name '.jpg' has no Latin letter or digit before its extension")]
    [InlineData(null, "file_name is required: the name to keep the image under")]
    public async Task UploadProductImage_ANameThatKeepsNothing_IsRefused(string fileName, string error)
    {
        // Arrange
        var data = new CatalogToolsTestData();
        await using var harness = CreateHarness(data);

        // Act
        var result = await UploadAsync(harness, StoreX, "TS-1", fileName, _jpeg);

        // Assert
        Assert.Contains(error, result.Error);
        Assert.Empty(data.Assets.Writes);
    }

    // The same name again: the same content is left as it is; another content, of the same size here, replaces the file.
    [Fact]
    public async Task UploadProductImage_TheSameNameAgain_ChangesNothingOrReplacesTheFile()
    {
        // Arrange
        var data = new CatalogToolsTestData();
        await using var harness = CreateHarness(data);
        byte[] changed = [0xFF, 0xD8, 0xFF, 0xE0, 9, 9, 9];

        // Act
        var first = await UploadAsync(harness, StoreX, "TS-1", "tee.jpg", _jpeg);
        var same = await UploadAsync(harness, StoreX, "TS-1", "tee.jpg", _jpeg);
        var other = await UploadAsync(harness, StoreX, "TS-1", "tee.jpg", changed);

        // Assert
        var path = $"catalog/uploads/{StoreX}/TS-1/tee.jpg";
        Assert.Equal("added", GetText(first.EnsureSucceeded().Json, "outcome"));
        Assert.Equal("unchanged", GetText(same.EnsureSucceeded().Json, "outcome"));
        Assert.Equal($"'tee.jpg' of SKU 'TS-1' in store '{StoreX}' already has this content: nothing changed.", GetText(same.Json, "summary"));
        Assert.Equal("replaced", GetText(other.EnsureSucceeded().Json, "outcome"));
        Assert.Equal($"Replaced 'tee.jpg' of SKU 'TS-1' in store '{StoreX}' with the image sent (JPEG, 7 bytes).", GetText(other.Json, "summary"));
        Assert.Equal([path, path], data.Assets.Writes);
        Assert.Equal(changed, data.Assets.Files[path]);
    }

    // A SKU may hold '/', '.' and other characters: its folder writes them as ~ and their bytes, so the file stays under its
    // store and its SKU.
    [Theory]
    [InlineData("../store-y/x", "~2E.~2Fstore-y~2Fx")]
    [InlineData("TS 1/ü", "TS~201~2F~C3~BC")]
    [InlineData("TS.1.", "TS.1~2E")]
    public async Task UploadProductImage_ASkuWithOtherCharacters_StaysInItsOwnFolder(string sku, string folder)
    {
        // Arrange
        var data = new CatalogToolsTestData();
        await using var harness = CreateHarness(data);

        // Act
        var result = await UploadAsync(harness, StoreX, sku, "tee.jpg", _jpeg);

        // Assert
        var path = $"catalog/uploads/{StoreX}/{folder}/tee.jpg";
        Assert.Equal(path, GetText(result.EnsureSucceeded().Json, "asset_path"));
        Assert.Equal([path], data.Assets.Writes);
    }

    // A store id is written as a SKU is, and '~', which starts every written character, is written too: two values never
    // share a folder.
    [Fact]
    public void GetAssetPath_WritesTheOtherCharactersOfTheStoreAndTheSku()
    {
        // Arrange
        var paths = new ProductImagePaths();

        // Act
        var slashes = paths.GetAssetPath("store/1", "a/b", "tee.jpg");
        var tildes = paths.GetAssetPath("store~2F1", "a~2Fb", "tee.jpg");

        // Assert
        Assert.Equal("catalog/uploads/store~2F1/a~2Fb/tee.jpg", slashes);
        Assert.Equal("catalog/uploads/store~7E2F1/a~7E2Fb/tee.jpg", tildes);
    }

    // The check of a product's save: an image of a SKU no product may have could never be linked.
    [Theory]
    [InlineData("TS$1", "SKU 'TS$1' is not one a product may have: product code contains illegal chars")]
    [InlineData("TS~1", "SKU 'TS~1' is not one a product may have: product code contains illegal chars")]
    [InlineData(" ", "sku is required")]
    public async Task UploadProductImage_ASkuNoProductMayHave_IsRefused(string sku, string error)
    {
        // Arrange
        var data = new CatalogToolsTestData();
        await using var harness = CreateHarness(data);

        // Act
        var result = await UploadAsync(harness, StoreX, sku, "tee.jpg", _jpeg);

        // Assert
        Assert.Contains(error, result.Error);
        Assert.Empty(data.Assets.Writes);
    }

    [Fact]
    public async Task UploadProductImage_ASkuLongerThanAProductCode_IsRefused()
    {
        // Arrange
        await using var harness = CreateHarness(new CatalogToolsTestData());

        // Act
        var result = await UploadAsync(harness, StoreX, new string('A', 65), "tee.jpg", _jpeg);

        // Assert
        Assert.Contains("is not one a product may have: The length of 'Code' must be 64 characters or fewer. You entered 65 characters.", result.Error);
    }

    [Fact]
    public async Task UploadProductImage_ForAStoreTheUserMayNotRead_IsRefused()
    {
        // Arrange
        var data = new CatalogToolsTestData();
        await using var harness = CreateHarness(data);

        // Act
        var result = await UploadAsync(harness, StoreY, "TS-1", "tee.jpg", _jpeg);

        // Assert
        Assert.False(result.Succeeded);
        Assert.Contains($"Your store:read permission does not cover store '{StoreY}'.", result.Error);
        Assert.Empty(data.Assets.Writes);
    }

    [Fact]
    public async Task UploadProductImage_WithoutAssetCreate_IsNotAvailable()
    {
        // Arrange
        var data = new CatalogToolsTestData();
        await using var harness = CreateHarness(data);
        var storeReader = McpTestUser.WithPermissions("store-reader", "store:read");

        // Act
        var result = await CallAsync(harness, storeReader, Tool, new { store_id = StoreX, sku = "TS-1", file_name = "tee.jpg", image = Convert.ToBase64String(_jpeg) });

        // Assert
        Assert.Equal(McpToolCallOutcome.NotAvailable, result.Outcome);
        Assert.Empty(data.Assets.Writes);
    }

    // image_file is for the client's hook, which replaces it with the file's bytes: reaching the server, it means no hook.
    [Fact]
    public async Task UploadProductImage_AnImageFileThatReachesTheServer_IsRefused()
    {
        // Arrange
        var data = new CatalogToolsTestData();
        await using var harness = CreateHarness(data);

        // Act
        var result = await CallAsync(harness, ImageUploaderOf(StoreX), Tool, new { store_id = StoreX, sku = "TS-1", image_file = "C:\\photos\\tee.jpg" });

        // Assert
        Assert.Contains("image_file reached the server, so the client's hook that sends the file is not installed: install it (Catalog's README), " +
            "or send the image's bytes in base64 as image.", result.Error);
        Assert.Empty(data.Assets.Writes);
    }

    // No image, and an image of no bytes.
    [Fact]
    public async Task UploadProductImage_AnEmptyImage_IsRefused()
    {
        // Arrange
        var data = new CatalogToolsTestData();
        await using var harness = CreateHarness(data);

        // Act
        var none = await CallAsync(harness, ImageUploaderOf(StoreX), Tool, new { store_id = StoreX, sku = "TS-1", file_name = "tee.jpg" });
        var noBytes = await CallAsync(harness, ImageUploaderOf(StoreX), Tool, new { store_id = StoreX, sku = "TS-1", file_name = "tee.jpg", image = "" });

        // Assert
        Assert.Contains("image is empty:", none.Error);
        Assert.Contains("image is empty:", noBytes.Error);
        Assert.Empty(data.Assets.Writes);
    }

    // image is a byte[] argument: the SDK reads it from base64 before the tool runs, so a value that is not base64 fails
    // there (the MCP module answers it as an unexpected error) and nothing is written.
    [Fact]
    public async Task UploadProductImage_AnImageThatIsNotBase64_FailsBeforeTheTool()
    {
        // Arrange
        var data = new CatalogToolsTestData();
        await using var harness = CreateHarness(data);

        // Act
        Task Call() => CallAsync(harness, ImageUploaderOf(StoreX), Tool, new { store_id = StoreX, sku = "TS-1", file_name = "tee.jpg", image = "not base64!" });

        // Assert
        await Assert.ThrowsAsync<JsonException>(Call);
        Assert.Empty(data.Assets.Writes);
    }

    // The platform's lists of file extensions still decide: the asset store checks them when it writes.
    [Fact]
    public async Task UploadProductImage_AnExtensionThePlatformRefuses_IsRefusedWithItsReason()
    {
        // Arrange
        var data = new CatalogToolsTestData();
        data.Assets.RefusedExtensions.Add(".webp");
        await using var harness = CreateHarness(data);

        // Act
        var result = await UploadAsync(harness, StoreX, "TS-1", "tee.webp", ImageOf("WebP"));

        // Assert
        Assert.Contains("The asset store refused the file: File extension .webp is not allowed. Please contact administrator.", result.Error);
        Assert.Empty(data.Assets.Files);
    }

    private static Task<McpToolCallResult> UploadAsync(McpToolHarness harness, string storeId, string sku, string fileName, byte[] image)
    {
        return CallAsync(harness, ImageUploaderOf(StoreX), Tool, new { store_id = storeId, sku, file_name = fileName, image = Convert.ToBase64String(image) });
    }

    private static byte[] ImageOf(string kind)
    {
        return kind switch
        {
            "JPEG" => _jpeg,
            "PNG" => _png,
            "GIF87a" or "GIF89a" => [.. Encoding.ASCII.GetBytes(kind), 1, 0, 1, 0],
            "WebP" => [.. Encoding.ASCII.GetBytes("RIFF"), 4, 0, 0, 0, .. Encoding.ASCII.GetBytes("WEBP"), .. Encoding.ASCII.GetBytes("VP8 ")],
            _ => throw new ArgumentOutOfRangeException(nameof(kind)),
        };
    }

    private static string GetText(JsonElement json, string name)
    {
        return json.GetProperty(name).GetString();
    }
}
