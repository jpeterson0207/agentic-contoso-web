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
        Check(Regex.IsMatch(html, "<a(?=[^>]*class=\"back-link\")(?=[^>]*href=\"/\")[^>]*>"),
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
        var catalogModel = new IndexModel(client, NullLogger<IndexModel>.Instance)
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
    Console.WriteLine($"PASS: {count} published CMS products loaded and rendered with the compiled detail page in-process, without starting or restarting services.");
}

Console.WriteLine("PASS: optional images, URL handling, pagination and existing fields; technical details in list/detail responses, encoded Razor rendering, duplicate labels, missing data and invalid-data 503s; missing/unavailable product states. No service was started.");

static string TechnicalJson(object? label, object? value, string contentType = "productTechnicalDetail") =>
    JsonSerializer.Serialize(new
    {
        items = new[] { new { content = new { contentType, properties = new { specLabel = label, specValue = value } } } }
    });

static async Task<string> RenderDetailsAsync(DetailsModel model, IServiceProvider services)
{
    using var scope = services.CreateScope();
    var http = model.HttpContext;
    http.RequestServices = scope.ServiceProvider;
    http.SetEndpoint(new Endpoint(null, EndpointMetadataCollection.Empty, "Fixture"));
    var factory = scope.ServiceProvider.GetRequiredService<IRazorPageFactoryProvider>()
        .CreateFactory("/Pages/Products/Details.cshtml");
    var page = factory.RazorPageFactory?.Invoke() as Page ?? throw new InvalidOperationException("Compiled detail page not found.");
    using var writer = new StringWriter();
    var context = new ViewContext(new ActionContext(http, new RouteData(), new ActionDescriptor()),
        new FixtureView(), new ViewDataDictionary<DetailsModel>(new EmptyModelMetadataProvider(), new ModelStateDictionary()) { Model = model },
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

sealed class FixtureView : IView
{
    public string Path => "/Pages/Products/Details.cshtml";
    public Task RenderAsync(ViewContext context) => throw new NotSupportedException();
}
