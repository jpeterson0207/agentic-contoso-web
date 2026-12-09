#:project ..\src\Contoso.Web\Contoso.Web.csproj
#:property PublishAot=false

using System.Net;
using System.Text.Json;
using Contoso.Web.Pages;
using Contoso.Web.Pages.Products;
using Contoso.Web.Services;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.Extensions.Logging.Abstractions;

var id = Guid.NewGuid();
const string name = "Fixture \"product\" <&>";
var cases = new (string Label, object? Image, bool IncludeImage, string? Expected)[]
{
    ("CMS-relative", new { url = "/media/test.webp" }, true, "http://localhost:5000/media/test.webp"),
    ("absolute", new { url = "https://images.example.test/test.webp?a=1&b=2" }, true, "https://images.example.test/test.webp?a=1&b=2"),
    ("absent", null, false, null),
    ("null image", null, true, null),
    ("null URL", new { url = (string?)null }, true, null),
    ("blank URL", new { url = "  " }, true, null)
};

foreach (var test in cases)
{
    var properties = new Dictionary<string, object?>
    {
        ["productName"] = name, ["sku"] = "FIXTURE", ["description"] = "Fixture description",
        ["price"] = 12.50m, ["category"] = "Fixture category"
    };
    if (test.IncludeImage)
    {
        properties["productImage"] = test.Image;
    }
    var product = new { id, contentType = "product", properties };
    using var http = new HttpClient(new FixtureHandler(request =>
    {
        var isDetail = request.RequestUri!.AbsolutePath.EndsWith(id.ToString());
        if (!isDetail)
        {
            Check(request.RequestUri.Query.Contains("skip=12") && request.RequestUri.Query.Contains("take=12"),
                "Pagination query must remain unchanged.");
        }
        return new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent(isDetail
                ? JsonSerializer.Serialize(product)
                : JsonSerializer.Serialize(new { total = 20, items = new[] { product } }))
        };
    })) { BaseAddress = new Uri("http://localhost:5000/") };
    var client = new CatalogClient(http);
    var page = await client.GetProductsAsync(2, CancellationToken.None);
    var detail = await client.GetProductAsync(id, CancellationToken.None);
    Check(page.Total == 20 && page.Items.Count == 1, $"{test.Label}: preserve the catalog envelope.");
    foreach (var actual in new[] { page.Items[0], detail })
    {
        Check(actual is not null && actual.ImageUrl == test.Expected, $"{test.Label}: image URL mismatch.");
        Check(actual!.Id == id && actual.ContentType == "product"
            && actual.Properties.ProductName == name && actual.Properties.Sku == "FIXTURE"
            && actual.Properties.Description == "Fixture description" && actual.Properties.Price == 12.50m
            && actual.Properties.Category == "Fixture category", $"{test.Label}: existing product fields changed.");
    }
}

foreach (var url in new[] { "javascript:alert(1)", "data:image/png;base64,AAAA", "https://user:password@example.test/image.webp" })
{
    var product = new
    {
        id, contentType = "product",
        properties = new { productName = name, sku = "FIXTURE", price = 1, productImage = new { url } }
    };
    using var http = new HttpClient(new FixtureHandler(request => new HttpResponseMessage(HttpStatusCode.OK)
    {
        Content = new StringContent(request.RequestUri!.AbsolutePath.EndsWith(id.ToString())
            ? JsonSerializer.Serialize(product)
            : JsonSerializer.Serialize(new { total = 1, items = new[] { product } }))
    })) { BaseAddress = new Uri("http://localhost:5000/") };
    var client = new CatalogClient(http);
    await ExpectFailure<JsonException>(async () => { await client.GetProductsAsync(1, CancellationToken.None); });
    await ExpectFailure<JsonException>(async () => { await client.GetProductAsync(id, CancellationToken.None); });
    var catalogModel = new IndexModel(client, NullLogger<IndexModel>.Instance)
    {
        PageContext = new PageContext { HttpContext = new DefaultHttpContext() }
    };
    await catalogModel.OnGetAsync();
    Check(catalogModel.CmsUnavailable && catalogModel.Response.StatusCode == 503,
        "An invalid CMS image URL must use the catalog's existing unavailable behavior.");
    var detailModel = new DetailsModel(client, NullLogger<DetailsModel>.Instance)
    {
        PageContext = new PageContext { HttpContext = new DefaultHttpContext() }
    };
    await detailModel.OnGetAsync(id, CancellationToken.None);
    Check(detailModel.CmsUnavailable && detailModel.Response.StatusCode == 503,
        "An invalid CMS image URL must use the detail page's existing unavailable behavior.");
}

Console.WriteLine("PASS: optional images in list/detail responses, CMS-relative and absolute URLs, unsafe URL rejection with HTTP 503, pagination queries, and existing product fields.");

static void Check(bool condition, string message)
{
    if (!condition)
    {
        throw new InvalidOperationException(message);
    }
}

static async Task ExpectFailure<T>(Func<Task> action) where T : Exception
{
    try
    {
        await action();
    }
    catch (T)
    {
        return;
    }
    throw new InvalidOperationException($"Expected {typeof(T).Name}.");
}

sealed class FixtureHandler(Func<HttpRequestMessage, HttpResponseMessage> respond) : HttpMessageHandler
{
    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        => Task.FromResult(respond(request));
}
