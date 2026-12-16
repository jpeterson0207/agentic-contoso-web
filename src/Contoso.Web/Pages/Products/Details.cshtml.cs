using System.Text.Json;
using Contoso.Web.Services;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;

namespace Contoso.Web.Pages.Products;

[ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
public class DetailsModel(CatalogClient catalog, ILogger<DetailsModel> logger) : PageModel
{
    public Product? Product { get; private set; }
    public bool CmsUnavailable { get; private set; }
    public string? Query { get; private set; }
    public int? CatalogPageNumber { get; private set; }

    public async Task OnGetAsync(Guid id, CancellationToken cancellationToken, string? q = null, int? pageNumber = null)
    {
        Query = string.IsNullOrWhiteSpace(q) ? null : q.Trim();
        CatalogPageNumber = pageNumber is >= 1 and <= int.MaxValue / CatalogClient.PageSize ? pageNumber : null;
        try
        {
            Product = await catalog.GetProductAsync(id, cancellationToken);
            if (Product is null)
            {
                Response.StatusCode = StatusCodes.Status404NotFound;
            }
        }
        catch (Exception exception) when (exception is HttpRequestException or JsonException
            || exception is OperationCanceledException && !cancellationToken.IsCancellationRequested)
        {
            logger.LogWarning(exception, "Could not load product {ProductId} from the CMS.", id);
            CmsUnavailable = true;
            Response.StatusCode = StatusCodes.Status503ServiceUnavailable;
        }
    }
}
