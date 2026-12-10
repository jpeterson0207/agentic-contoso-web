#:project ..\src\Contoso.Web\Contoso.Web.csproj
#:property PublishAot=false

using System.Net;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Abstractions;
using Microsoft.AspNetCore.Mvc.ModelBinding;
using Microsoft.AspNetCore.Mvc.Razor;
using Microsoft.AspNetCore.Mvc.Rendering;
using Microsoft.AspNetCore.Mvc.ViewEngines;
using Microsoft.AspNetCore.Mvc.ViewFeatures;
using Microsoft.AspNetCore.Routing;
using Contoso.Web.Pages;
using Contoso.Web.Pages.Products;
using Contoso.Web.Services;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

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
    var catalogModel = new CatalogModel(client, NullLogger<CatalogModel>.Instance)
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

var builder = WebApplication.CreateBuilder(new WebApplicationOptions
{
    ApplicationName = typeof(DetailsModel).Assembly.GetName().Name,
    EnvironmentName = "Development"
});
builder.Logging.ClearProviders();
builder.Services.AddRazorPages();
var routes = new List<EndpointDataSource>();
builder.Services.AddSingleton<EndpointDataSource>(_ => new CompositeEndpointDataSource(routes));
await using var app = builder.Build();
app.MapRazorPages();
routes.AddRange(((IEndpointRouteBuilder)app).DataSources);

const string specLabel = "Feature <&>";
const string specValue = "First line\nSecond line <script>alert('fixture')</script>";
var validTechnical = JsonSerializer.Serialize(new
{
    items = Enumerable.Range(0, 2).Select(index => new
    {
        content = new { contentType = "productTechnicalDetail", properties = new { specLabel, specValue = $"{specValue} {index}" } },
        settings = (object?)null
    })
});
var technicalCases = new (string Label, string? Json, bool Valid)[]
{
    ("absent technical details", null, true),
    ("null technical details", "null", true),
    ("empty technical details", """{"items":[]}""", true),
    ("ordered duplicate labels and encoded multiline text", validTechnical, true),
    ("wrong technical details type", "[]", false),
    ("missing items", "{}", false),
    ("null items", """{"items":null}""", false),
    ("wrong items type", """{"items":{}}""", false),
    ("null item", """{"items":[null]}""", false),
    ("missing content", """{"items":[{}]}""", false),
    ("null content", """{"items":[{"content":null}]}""", false),
    ("null properties", """{"items":[{"content":{"contentType":"productTechnicalDetail","properties":null}}]}""", false),
    ("missing label", """{"items":[{"content":{"contentType":"productTechnicalDetail","properties":{"specValue":"value"}}}]}""", false),
    ("missing value", """{"items":[{"content":{"contentType":"productTechnicalDetail","properties":{"specLabel":"label"}}}]}""", false),
    ("null label", TechnicalJson(null, "value"), false),
    ("blank label", TechnicalJson("  ", "value"), false),
    ("null value", TechnicalJson("label", null), false),
    ("blank value", TechnicalJson("label", "\r\n"), false),
    ("numeric label", TechnicalJson(42, "value"), false),
    ("object value", TechnicalJson("label", new { html = "value" }), false),
    ("unexpected block", TechnicalJson("label", "value", "otherBlock"), false)
};

foreach (var test in technicalCases)
{
    var properties = new Dictionary<string, object?>
    {
        ["productName"] = name, ["sku"] = "FIXTURE", ["description"] = "Description <&>\nSecond line",
        ["price"] = 12.50m, ["category"] = "Fixture category",
        ["productImage"] = new { url = "/media/test.webp" }
    };
    if (test.Json is not null)
    {
        using var document = JsonDocument.Parse(test.Json);
        properties["technicalDetails"] = document.RootElement.Clone();
    }
    var product = new { id, contentType = "product", properties };
    using var http = new HttpClient(new FixtureHandler(request => new HttpResponseMessage(HttpStatusCode.OK)
    {
        Content = new StringContent(request.RequestUri!.AbsolutePath.EndsWith(id.ToString())
            ? JsonSerializer.Serialize(product)
            : JsonSerializer.Serialize(new { total = 20, items = new[] { product } }))
    })) { BaseAddress = new Uri("http://localhost:5000/") };
    var client = new CatalogClient(http);
    var detailModel = new DetailsModel(client, NullLogger<DetailsModel>.Instance)
    {
        PageContext = new PageContext { HttpContext = new DefaultHttpContext() }
    };
    await detailModel.OnGetAsync(id, CancellationToken.None);
    var html = await RenderDetailsAsync(detailModel, app.Services);
    if (test.Valid)
    {
        var page = await client.GetProductsAsync(2, CancellationToken.None);
        Check(page.Total == 20 && page.Items.Count == 1, $"{test.Label}: preserve pagination.");
        Check(detailModel.Response.StatusCode == 200 && !detailModel.CmsUnavailable,
            $"{test.Label}: valid optional technical details must not hide the product.");
        Check(html.Contains("data-product-tabs") && html.Contains("aria-controls=\"technical-details-panel\"")
            && html.Contains("aria-labelledby=\"technical-details-tab\""), $"{test.Label}: render linked tabs and panels.");
        Check(Regex.IsMatch(html, "<a(?=[^>]*class=\"back-link\")(?=[^>]*href=\"/products\")[^>]*>"),
            "Preserve the back-to-catalog link.");
        var panels = Regex.Matches(html, "<section[^>]*role=\"tabpanel\"[^>]*>");
        Check(panels.Count == 2 && panels.All(panel => !panel.Value.Contains("hidden")),
            "Both sections must remain readable before JavaScript enhancement.");
        Check(html.Contains(HtmlEncoder.Default.Encode(name))
            && html.Contains(HtmlEncoder.Default.Encode("Description <&>\nSecond line"))
            && html.Contains("http://localhost:5000/media/test.webp") && html.Contains("FIXTURE"),
            $"{test.Label}: preserve encoded product information and image.");
        if (test.Json == validTechnical)
        {
            var actual = page.Items[0].Properties.TechnicalDetails?.Items;
            Check(actual is { Count: 2 } && actual[0].Content.Properties.SpecLabel == specLabel
                && actual[1].Content.Properties.SpecValue == $"{specValue} 1", "Preserve ordered specification rows.");
            var specifications = Regex.Match(html, "<dl class=\"technical-specifications\">(.*?)</dl>", RegexOptions.Singleline);
            var rows = Regex.Matches(specifications.Groups[1].Value, @"<dt>(.*?)</dt>\s*<dd>(.*?)</dd>", RegexOptions.Singleline);
            Check(rows.Count == 2, "Render both rows even when their labels are identical.");
            for (var index = 0; index < rows.Count; index++)
            {
                Check(WebUtility.HtmlDecode(rows[index].Groups[1].Value) == specLabel
                    && WebUtility.HtmlDecode(rows[index].Groups[2].Value) == $"{specValue} {index}",
                    "Render encoded multiline labels and values in CMS order.");
            }
            Check(!html.Contains("<script>alert('fixture')</script>"), "Specification text must not become executable HTML.");
        }
        else
        {
            Check(html.Contains("Technical details are not available."), $"{test.Label}: render the agreed empty message.");
        }
    }
    else
    {
        await ExpectFailure<JsonException>(async () => { await client.GetProductsAsync(1, CancellationToken.None); });
        await ExpectFailure<JsonException>(async () => { await client.GetProductAsync(id, CancellationToken.None); });
        var catalogModel = new CatalogModel(client, NullLogger<CatalogModel>.Instance)
        {
            PageContext = new PageContext { HttpContext = new DefaultHttpContext() }
        };
        await catalogModel.OnGetAsync();
        Check(catalogModel.CmsUnavailable && catalogModel.Response.StatusCode == 503
            && detailModel.CmsUnavailable && detailModel.Response.StatusCode == 503,
            $"{test.Label}: invalid technical data must preserve HTTP 503 on both pages.");
        Check(html.Contains("This product is temporarily unavailable") && !html.Contains("data-product-tabs"),
            $"{test.Label}: render the existing unavailable state, not partial product content.");
    }
}

foreach (var status in new[] { HttpStatusCode.NotFound, HttpStatusCode.ServiceUnavailable })
{
    using var http = new HttpClient(new FixtureHandler(_ => new HttpResponseMessage(status)))
    {
        BaseAddress = new Uri("http://localhost:5000/")
    };
    var model = new DetailsModel(new CatalogClient(http), NullLogger<DetailsModel>.Instance)
    {
        PageContext = new PageContext { HttpContext = new DefaultHttpContext() }
    };
    await model.OnGetAsync(id, CancellationToken.None);
    var html = await RenderDetailsAsync(model, app.Services);
    Check(model.Response.StatusCode == (int)status && !html.Contains("data-product-tabs"),
        "Missing/unavailable products must keep their status and never render product tabs.");
}

var searchProducts = SearchProducts(25);
var searchRequests = 0;
using (var http = SearchHttp(searchProducts, _ => searchRequests++))
{
    var client = new CatalogClient(http);
    foreach (var (query, expectedId) in new[]
    {
        ("  nEeDlE <&>  ", searchProducts[12].Id),
        ("sku-14", searchProducts[13].Id),
        ("DESCRIPTION-ONLY", searchProducts[13].Id),
        ("category-only", searchProducts[14].Id)
    })
    {
        var model = CatalogPage(client);
        await model.OnGetAsync(q: query);
        Check(!model.CmsUnavailable && model.Products.Total == 1
            && model.Products.Items.Single().Id == expectedId, "Search every agreed field beyond the first CMS page.");
        Check(model.Query == query.Trim(), "Trim outer whitespace without changing the query.");
    }

    Check(searchRequests == 12, "Each search must traverse all three CMS pages.");
    var fullQuery = "SKU-";
    for (var pageNumber = 1; pageNumber <= 3; pageNumber++)
    {
        var model = CatalogPage(client);
        await model.OnGetAsync(pageNumber, q: fullQuery);
        Check(model.Products.Total == 25
            && model.Products.Items.Select(product => product.Id).SequenceEqual(
                searchProducts.Skip((pageNumber - 1) * 12).Take(12).Select(product => product.Id)),
            "Filter the whole catalog before paging; preserve CMS ordering and total matches.");
        var html = await RenderPageAsync(model, "/Pages/Products/Index.cshtml", app.Services);
        var links = Regex.Matches(html, "<a\\b[^>]*href=\"([^\"]*)\"[^>]*>");
        foreach (var link in links.Where(link => link.Value.Contains("rel=\"prev\"") || link.Value.Contains("rel=\"next\"")))
        {
            var href = WebUtility.HtmlDecode(link.Groups[1].Value);
            Check(href.StartsWith("/products?") && href.Contains("q=SKU-") && href.Contains("pageNumber="),
                "Result paging links must retain the query and catalog route.");
        }
        Check(html.Contains($"pageNumber={pageNumber}") && html.Contains("q=SKU-"),
            "Detail links must retain the current search page.");
        var form = Regex.Match(html, "<form\\b.*?</form>", RegexOptions.Singleline).Value;
        Check(form.Contains("action=\"/products\"") && form.Contains("method=\"get\"")
            && form.Contains("name=\"q\"") && !form.Contains("name=\"pageNumber\""),
            "Search must use GET and start new queries at page one.");
    }

    var missingModel = CatalogPage(client);
    await missingModel.OnGetAsync(q: "not-a-real-product-xyz");
    var missingHtml = await RenderPageAsync(missingModel, "/Pages/Products/Index.cshtml", app.Services);
    Check(missingModel.Response.StatusCode == 200 && !missingModel.CmsUnavailable
        && missingModel.Products.Total == 0 && missingHtml.Contains("No products found"),
        "A successful search with no matches must show a distinct HTTP 200 empty state.");
    var literalModel = CatalogPage(client);
    await literalModel.OnGetAsync(q: "Needle SKU");
    Check(literalModel.Products.Total == 0, "The whole query is a literal phrase, not split across fields.");
    foreach (var invalidPage in new[] { 0, 4, int.MaxValue })
    {
        var invalidModel = CatalogPage(client);
        Check(await invalidModel.OnGetAsync(invalidPage, q: fullQuery) is NotFoundResult,
            "Invalid or out-of-range search pages must return 404.");
    }

    var beforeBlank = searchRequests;
    var blankModel = CatalogPage(client);
    await blankModel.OnGetAsync(q: " \t ");
    Check(blankModel.Query == "" && blankModel.Products.Total == 25 && blankModel.Products.Items.Count == 12
        && searchRequests == beforeBlank + 1, "Blank search must retain normal one-page catalog fetching.");

    const string hostileQuery = "\"><script>alert('search')</script>&";
    var encodedModel = CatalogPage(client);
    await encodedModel.OnGetAsync(q: hostileQuery);
    var encodedHtml = await RenderPageAsync(encodedModel, "/Pages/Products/Index.cshtml", app.Services);
    Check(!encodedHtml.Contains(hostileQuery) && encodedHtml.Contains(HtmlEncoder.Default.Encode(hostileQuery)),
        "Query text must be encoded in both the form and results.");
}

var boundaryRequests = 0;
using (var http = SearchHttp(Array.Empty<Product>()))
{
    foreach (var query in new[] { "", "missing" })
    {
        var model = CatalogPage(new CatalogClient(http));
        await model.OnGetAsync(q: query);
        var html = await RenderPageAsync(model, "/Pages/Products/Index.cshtml", app.Services);
        Check(model.Response.StatusCode == 200 && !model.CmsUnavailable && model.Products.Total == 0
            && html.Contains(query.Length == 0 ? "No products yet" : "No products found"),
            "An actually empty published catalog must retain distinct browse/search empty states.");
    }
}

using (var http = SearchHttp(SearchProducts(240), _ => boundaryRequests++))
{
    var result = await new CatalogClient(http).SearchProductsAsync("SKU-", 20, CancellationToken.None);
    Check(boundaryRequests == 20 && result.Total == 240 && result.Items.Count == 12,
        "The inclusive 240-product / 20-request boundary must be fully searchable.");
}

foreach (var failure in new[] { "over-limit", "total-changed", "short-page", "duplicate", "http-error", "invalid-json" })
{
    var requests = 0;
    using var http = new HttpClient(new FixtureHandler(request =>
    {
        requests++;
        if (failure == "http-error")
        {
            return new HttpResponseMessage(HttpStatusCode.ServiceUnavailable);
        }
        if (failure == "invalid-json")
        {
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("{") };
        }
        var skip = int.Parse(Regex.Match(request.RequestUri!.Query, @"skip=(\d+)").Groups[1].Value);
        var total = failure == "over-limit" ? 241 : failure == "total-changed" && skip > 0 ? 24 : 25;
        var items = searchProducts.Skip(skip).Take(failure == "short-page" ? 11 : 12).ToList();
        if (failure == "duplicate" && skip > 0)
        {
            items[0] = searchProducts[0];
        }
        return CatalogResponse(new ProductPage(total, items));
    })) { BaseAddress = new Uri("http://localhost:5000/") };
    var model = CatalogPage(new CatalogClient(http));
    await model.OnGetAsync(q: "SKU-");
    var html = await RenderPageAsync(model, "/Pages/Products/Index.cshtml", app.Services);
    Check(model.CmsUnavailable && model.Response.StatusCode == 503
        && html.Contains("The catalog is temporarily unavailable")
        && !html.Contains("No products found") && !html.Contains("data-product-id="),
        $"{failure}: never return partial results or disguise a failed scan as an empty search.");
    Check(requests <= 2, $"{failure}: stop fetching as soon as the failure is detected.");
}

var slowHandler = new SlowFixtureHandler(SearchProducts(240));
using (var http = new HttpClient(slowHandler) { BaseAddress = new Uri("http://localhost:5000/") })
{
    var timer = System.Diagnostics.Stopwatch.StartNew();
    var model = CatalogPage(new CatalogClient(http));
    await model.OnGetAsync(q: "SKU-");
    Check(model.CmsUnavailable && model.Response.StatusCode == 503
        && timer.Elapsed >= TimeSpan.FromSeconds(9) && timer.Elapsed < TimeSpan.FromSeconds(15)
        && slowHandler.Requests is > 1 and < 20,
        "The ten-second overall search budget must cancel a multi-page scan, not reset per request.");
    using var cancellation = new CancellationTokenSource();
    cancellation.Cancel();
    await ExpectFailure<OperationCanceledException>(async () =>
        await CatalogPage(new CatalogClient(http)).OnGetAsync(cancellationToken: cancellation.Token, q: "SKU-"));
}

using (var http = new HttpClient(new FixtureHandler(_ =>
    new HttpResponseMessage(HttpStatusCode.OK)
    {
        Content = new StringContent(JsonSerializer.Serialize(searchProducts[12], new JsonSerializerOptions(JsonSerializerDefaults.Web)))
    })) { BaseAddress = new Uri("http://localhost:5000/") })
{
    var model = new DetailsModel(new CatalogClient(http), NullLogger<DetailsModel>.Instance)
    {
        PageContext = new PageContext { HttpContext = new DefaultHttpContext() }
    };
    await model.OnGetAsync(searchProducts[12].Id, CancellationToken.None, "SKU-", 2);
    var html = await RenderDetailsAsync(model, app.Services);
    var href = WebUtility.HtmlDecode(Regex.Match(html, "<a(?=[^>]*class=\"back-link\")[^>]*href=\"([^\"]*)\"").Groups[1].Value);
    Check(href.StartsWith("/products?") && href.Contains("q=SKU-") && href.Contains("pageNumber=2")
        && html.Contains("Back to search results"), "Details must restore the originating search and page.");
}

var landingModel = new IndexModel { PageContext = new PageContext { HttpContext = new DefaultHttpContext() } };
var landingHtml = await RenderPageAsync(landingModel, "/Pages/Index.cshtml", app.Services);
Check(landingHtml.Contains("Contoso Outdoors is a fictional outdoor-gear company.")
    && WebUtility.HtmlDecode(landingHtml).Contains("Online ordering isn't available.")
    && landingHtml.Contains("href=\"/products\"") && landingHtml.Contains("action=\"/products\"")
    && landingHtml.Contains("name=\"q\"") && !landingHtml.Contains("data-product-id="),
    "Landing page must render the agreed copy, catalog navigation and search without a CMS dependency.");

if (args is ["--cms-base-url", var cmsBaseUrl])
{
    using var http = new HttpClient { BaseAddress = new Uri(cmsBaseUrl.TrimEnd('/') + "/"), Timeout = TimeSpan.FromSeconds(5) };
    var client = new CatalogClient(http);
    var count = 0;
    var pageNumber = 1;
    ProductPage page;
    do
    {
        page = await client.GetProductsAsync(pageNumber++, CancellationToken.None);
        foreach (var product in page.Items)
        {
            var model = new DetailsModel(client, NullLogger<DetailsModel>.Instance)
            {
                PageContext = new PageContext { HttpContext = new DefaultHttpContext() }
            };
            await model.OnGetAsync(product.Id, CancellationToken.None);
            var html = await RenderDetailsAsync(model, app.Services);
            Check(model.Response.StatusCode == 200 && html.Contains("data-product-tabs")
                && html.Contains(HtmlEncoder.Default.Encode(product.Properties.ProductName)),
                $"Live published product {product.Id} must render with its existing information and tabs.");
            var specifications = Regex.Match(html, "<dl class=\"technical-specifications\">(.*?)</dl>", RegexOptions.Singleline);
            var rows = Regex.Matches(specifications.Groups[1].Value, @"<dt>(.*?)</dt>\s*<dd>(.*?)</dd>", RegexOptions.Singleline);
            var expected = model.Product?.Properties.TechnicalDetails?.Items ?? [];
            Check(rows.Count == expected.Count, "Live rendered specification count must match the published detail response.");
            for (var index = 0; index < rows.Count; index++)
            {
                Check(WebUtility.HtmlDecode(rows[index].Groups[1].Value) == expected[index].Content.Properties.SpecLabel
                    && WebUtility.HtmlDecode(rows[index].Groups[2].Value) == expected[index].Content.Properties.SpecValue,
                    "Live specification labels, values and order must match the published detail response.");
            }
            count++;
        }
    } while (count < page.Total && page.Items.Count > 0);
    Check(count == page.Total, "Live rendering must cover every published catalog page.");
    var published = new List<Product>();
    for (var number = 1; published.Count < page.Total; number++)
    {
        var catalogPage = await client.GetProductsAsync(number, CancellationToken.None);
        Check(catalogPage.Items.Count > 0, "Live search reference catalog must be complete.");
        published.AddRange(catalogPage.Items);
    }
    if (published.Count > CatalogClient.PageSize)
    {
        var target = published[^1];
        var found = await client.SearchProductsAsync(target.Properties.ProductName, 1, CancellationToken.None);
        Check(found.Items.Any(product => product.Id == target.Id),
            "Live search must find a published product beyond the first CMS page.");
    }
    var expectedMatches = published.Where(product => product.Properties.ProductName.Contains("CTSO-OUT", StringComparison.OrdinalIgnoreCase)
        || product.Properties.Sku.Contains("CTSO-OUT", StringComparison.OrdinalIgnoreCase)
        || product.Properties.Description?.Contains("CTSO-OUT", StringComparison.OrdinalIgnoreCase) == true
        || product.Properties.Category?.Contains("CTSO-OUT", StringComparison.OrdinalIgnoreCase) == true).ToList();
    var actualMatches = new List<Product>();
    for (var number = 1; number <= Math.Max(1, (int)Math.Ceiling(expectedMatches.Count / 12d)); number++)
    {
        var result = await client.SearchProductsAsync("CTSO-OUT", number, CancellationToken.None);
        Check(result.Total == expectedMatches.Count, "Live search count must match all published products.");
        actualMatches.AddRange(result.Items);
    }
    Check(actualMatches.Select(product => product.Id).SequenceEqual(expectedMatches.Select(product => product.Id)),
        "Live search pagination must match the complete published catalog in CMS order.");
    Console.WriteLine($"PASS: {count} published CMS products loaded and rendered with the compiled detail page in-process, without starting or restarting services.");
}

Console.WriteLine("PASS: optional images, URL handling, pagination and existing fields; technical details in list/detail responses, encoded Razor rendering, duplicate labels, missing data and invalid-data 503s; missing/unavailable product states. No service was started.");
Console.WriteLine("PASS: landing/catalog routes and forms; full-catalog four-field literal search, encoding, query paging/returns, blank/no matches/404s; 240-product boundary, incomplete/API-failed scans and ten-second budget.");

static CatalogModel CatalogPage(CatalogClient client) => new(client, NullLogger<CatalogModel>.Instance)
{
    PageContext = new PageContext { HttpContext = new DefaultHttpContext() }
};

static Product[] SearchProducts(int count) => Enumerable.Range(0, count).Select(index =>
    new Product(Guid.Parse($"00000000-0000-4000-8000-{index + 1:000000000000}"), "product",
        new ProductProperties(index == 12 ? "Needle <&>" : $"Fixture {index + 1:00}", $"SKU-{index + 1:00}",
            index == 13 ? "Description-only phrase" : "Common description", 12.50m,
            index == 14 ? "Category-only" : "Common category"))).ToArray();

static HttpClient SearchHttp(IReadOnlyList<Product> products, Action<HttpRequestMessage>? inspect = null) =>
    new(new FixtureHandler(request =>
    {
        Check(!request.Headers.Contains("Api-Key") && !request.Headers.Contains("Preview")
            && request.RequestUri!.AbsolutePath == "/umbraco/delivery/api/v2/content"
            && request.RequestUri.Query.Contains("filter=contentType:product")
            && request.RequestUri.Query.Contains("sort=name:asc")
            && request.RequestUri.Query.Contains("take=12"),
            "Search must reuse only the existing published product API contract without credentials or preview.");
        inspect?.Invoke(request);
        var skip = int.Parse(Regex.Match(request.RequestUri!.Query, @"skip=(\d+)").Groups[1].Value);
        return CatalogResponse(new ProductPage(products.Count, products.Skip(skip).Take(12).ToList()));
    })) { BaseAddress = new Uri("http://localhost:5000/") };

static HttpResponseMessage CatalogResponse(ProductPage page) => new(HttpStatusCode.OK)
{
    Content = new StringContent(JsonSerializer.Serialize(page, new JsonSerializerOptions(JsonSerializerDefaults.Web)))
};

static string TechnicalJson(object? label, object? value, string contentType = "productTechnicalDetail") =>
    JsonSerializer.Serialize(new
    {
        items = new[] { new { content = new { contentType, properties = new { specLabel = label, specValue = value } } } }
    });

static Task<string> RenderDetailsAsync(DetailsModel model, IServiceProvider services) =>
    RenderPageAsync(model, "/Pages/Products/Details.cshtml", services);

static async Task<string> RenderPageAsync<TModel>(TModel model, string path, IServiceProvider services) where TModel : PageModel
{
    using var scope = services.CreateScope();
    var http = model.HttpContext;
    http.RequestServices = scope.ServiceProvider;
    http.SetEndpoint(new Endpoint(null, EndpointMetadataCollection.Empty, "Fixture"));
    var factory = scope.ServiceProvider.GetRequiredService<IRazorPageFactoryProvider>()
        .CreateFactory(path);
    var page = factory.RazorPageFactory?.Invoke() as Page ?? throw new InvalidOperationException($"Compiled page not found: {path}.");
    using var writer = new StringWriter();
    var context = new ViewContext(new ActionContext(http, new RouteData(), new ActionDescriptor()),
        new FixtureView(), new ViewDataDictionary<TModel>(new EmptyModelMetadataProvider(), new ModelStateDictionary()) { Model = model },
        new TempDataDictionary(http, scope.ServiceProvider.GetRequiredService<ITempDataProvider>()), writer, new HtmlHelperOptions());
    page.ViewContext = context;
    model.PageContext.ViewData = context.ViewData;
    page.PageContext = model.PageContext;
    scope.ServiceProvider.GetRequiredService<IRazorPageActivator>().Activate(page, context);
    await page.ExecuteAsync();
    return writer.ToString();
}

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

sealed class SlowFixtureHandler(IReadOnlyList<Product> products) : HttpMessageHandler
{
    public int Requests { get; private set; }

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        Requests++;
        await Task.Delay(TimeSpan.FromMilliseconds(600), cancellationToken);
        var skip = int.Parse(Regex.Match(request.RequestUri!.Query, @"skip=(\d+)").Groups[1].Value);
        return new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent(JsonSerializer.Serialize(
                new ProductPage(products.Count, products.Skip(skip).Take(12).ToList()),
                new JsonSerializerOptions(JsonSerializerDefaults.Web)))
        };
    }
}

sealed class FixtureView : IView
{
    public string Path => "/Pages/Products/Details.cshtml";
    public Task RenderAsync(ViewContext context) => throw new NotSupportedException();
}
