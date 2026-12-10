#Requires -Version 7.0
[CmdletBinding()]
param(
    [string] $WebBaseUrl = 'http://localhost:5100',
    [string] $CmsBaseUrl = 'http://localhost:5000',
    [guid] $DraftId = 'dddddddd-dddd-4ddd-8ddd-dddddddddddd'
)

$ErrorActionPreference = 'Stop'

function Assert-Website([bool] $Condition, [string] $Message) {
    if (-not $Condition) { throw $Message }
}

function Get-QueryValue([string] $Url, [string] $Name) {
    $uri = [uri]::new([uri] "$($WebBaseUrl.TrimEnd('/'))/", [Net.WebUtility]::HtmlDecode($Url))
    $match = [regex]::Match($uri.Query, "(?:[?&])$Name=([^&]*)")
    return [uri]::UnescapeDataString($match.Groups[1].Value.Replace('+', ' '))
}

function Assert-ProductImage([string] $Html, $Product) {
    $images = [regex]::Matches($Html, '<img\b[^>]*>')
    $url = [string] $Product.properties.productImage.url
    if ([string]::IsNullOrWhiteSpace($url)) {
        Assert-Website ($images.Count -eq 0) "Product $($Product.id) should omit its missing image."
        return
    }

    Assert-Website ($images.Count -eq 1) "Product $($Product.id) must render exactly one image."
    $src = [regex]::Match($images[0].Value, '\bsrc="([^"]*)"')
    $alt = [regex]::Match($images[0].Value, '\balt="([^"]*)"')
    $expectedUrl = [uri]::new([uri] "$($CmsBaseUrl.TrimEnd('/'))/", $url).AbsoluteUri
    Assert-Website ($src.Success -and [Net.WebUtility]::HtmlDecode($src.Groups[1].Value) -ceq $expectedUrl) "Product $($Product.id) image URL differs from the CMS."
    Assert-Website ($alt.Success -and [Net.WebUtility]::HtmlDecode($alt.Groups[1].Value) -ceq $Product.properties.productName) "Product $($Product.id) image alt text must match its product name."
}

function Assert-ProductTabs([string] $Html, $Product) {
    foreach ($name in @('description', 'technical-details')) {
        Assert-Website ($Html.Contains("id=`"$name-tab`"") -and $Html.Contains("aria-controls=`"$name-panel`"")) "Missing $name tab relationship."
        Assert-Website ($Html.Contains("id=`"$name-panel`"") -and $Html.Contains("aria-labelledby=`"$name-tab`"")) "Missing $name panel relationship."
    }
    $description = [regex]::Match($Html, '(?s)<p class="lede product-description">(.*?)</p>')
    Assert-Website ($description.Success -and [Net.WebUtility]::HtmlDecode($description.Groups[1].Value) -ceq [string] $Product.properties.description) 'Description differs from the published detail response.'
    $specifications = [regex]::Match($Html, '(?s)<dl class="technical-specifications">(.*?)</dl>')
    $rows = [regex]::Matches($specifications.Groups[1].Value, '(?s)<dt>(.*?)</dt>\s*<dd>(.*?)</dd>')
    $expected = @($Product.properties.technicalDetails.items | Where-Object { $null -ne $_ })
    Assert-Website ($rows.Count -eq $expected.Count) "Product $($Product.id) specification count differs from the CMS."
    if ($expected.Count -eq 0) {
        Assert-Website ($Html.Contains('Technical details are not available.')) 'Missing technical details must show the agreed message.'
    }
    for ($index = 0; $index -lt $expected.Count; $index++) {
        $properties = $expected[$index].content.properties
        Assert-Website ([Net.WebUtility]::HtmlDecode($rows[$index].Groups[1].Value) -ceq $properties.specLabel) 'Specification label/order differs from the CMS.'
        Assert-Website ([Net.WebUtility]::HtmlDecode($rows[$index].Groups[2].Value) -ceq $properties.specValue) 'Specification value/order differs from the CMS.'
    }
}

try {
    $landing = Invoke-WebRequest "$($WebBaseUrl.TrimEnd('/'))/" -SkipHttpErrorCheck
    Assert-Website ($landing.StatusCode -eq 200) 'Landing page must return 200.'
    Assert-Website ($landing.Content.Contains('Contoso Outdoors is a fictional outdoor-gear company.')) 'Landing page must show the agreed company overview.'
    Assert-Website ($landing.Content.Contains('href="/products"')) 'Landing page must link to the catalog.'
    Assert-Website ($landing.Content -match '<form\b(?=[^>]*method="get")(?=[^>]*action="/products")') 'Landing page must offer GET product search.'
    Assert-Website ($landing.Content.Contains('name="q"') -and $landing.Content.Contains('for="product-query"')) 'Search must have a labeled query field.'
    Assert-Website (-not $landing.Content.Contains('data-product-id=')) 'Catalog cards now belong on the catalog route, not the landing page.'
    $publishedProducts = [Collections.Generic.List[object]]::new()
    $pageNumber = 1
    $cardCount = 0
    do {
        $skip = ($pageNumber - 1) * 12
        $catalog = Invoke-RestMethod "$($CmsBaseUrl.TrimEnd('/'))/umbraco/delivery/api/v2/content?filter=contentType:product&sort=name:asc&skip=$skip&take=12"
        $page = Invoke-WebRequest "$($WebBaseUrl.TrimEnd('/'))/products?pageNumber=$pageNumber" -SkipHttpErrorCheck
        Assert-Website ($page.StatusCode -eq 200) "Catalog page $pageNumber returned $($page.StatusCode), expected 200."
        $cards = [regex]::Matches($page.Content, '(?s)<article\b[^>]*data-product-id="([^"]+)"[^>]*>.*?</article>')
        Assert-Website ($cards.Count -eq @($catalog.items).Count) "Website cards do not match CMS page $pageNumber."
        $cardCount += $cards.Count
        for ($index = 0; $index -lt $cards.Count; $index++) {
            $product = $catalog.items[$index]
            $publishedProducts.Add($product)
            Assert-Website ($cards[$index].Groups[1].Value -eq [string] $product.id) "Catalog page $pageNumber order differs from the CMS."
            Assert-ProductImage $cards[$index].Value $product
            $detail = Invoke-WebRequest "$($WebBaseUrl.TrimEnd('/'))/products/$($product.id)" -SkipHttpErrorCheck
            Assert-Website ($detail.StatusCode -eq 200) "Product $($product.id) returned $($detail.StatusCode)."
            $text = [Net.WebUtility]::HtmlDecode($detail.Content)
            Assert-Website ($text.Contains($product.properties.productName) -and $text.Contains($product.properties.sku)) "Product $($product.id) details differ from the CMS."
            Assert-ProductImage $detail.Content $product
            $publishedDetail = Invoke-RestMethod "$($CmsBaseUrl.TrimEnd('/'))/umbraco/delivery/api/v2/content/item/$($product.id)"
            Assert-ProductTabs $detail.Content $publishedDetail
            Assert-Website ($detail.Content -match '<a\b(?=[^>]*class="back-link")(?=[^>]*href="/products")') 'Direct product details must return to the catalog.'
        }
        Assert-Website (-not $page.Content.Contains([string] $DraftId)) 'Draft leaked into the website catalog.'
        $pageCount = [Math]::Max(1, [Math]::Ceiling($catalog.total / 12))
        $previous = [regex]::Match($page.Content, '<a\b(?=[^>]*\brel="prev")[^>]*\bhref="([^"]*)"')
        $next = [regex]::Match($page.Content, '<a\b(?=[^>]*\brel="next")[^>]*\bhref="([^"]*)"')
        Assert-Website ($previous.Success -eq ($pageNumber -gt 1)) 'Previous-page navigation is incorrect.'
        Assert-Website ($next.Success -eq ($pageNumber -lt $pageCount)) 'Next-page navigation is incorrect.'
        if ($previous.Success) {
            Assert-Website ($previous.Groups[1].Value -match "^/products\?pageNumber=$($pageNumber - 1)$") 'Previous-page link has the wrong target.'
        }
        if ($next.Success) {
            Assert-Website ($next.Groups[1].Value -match "^/products\?pageNumber=$($pageNumber + 1)$") 'Next-page link has the wrong target.'
        }
        $pageNumber++
    } while ($pageNumber -le $pageCount)
    foreach ($invalidPage in @(0, ($pageCount + 1))) {
        $invalid = Invoke-WebRequest "$($WebBaseUrl.TrimEnd('/'))/products?pageNumber=$invalidPage" -SkipHttpErrorCheck
        Assert-Website ($invalid.StatusCode -eq 404) "Invalid catalog page $invalidPage must return 404."
    }
    $cmsDraft = Invoke-WebRequest "$($CmsBaseUrl.TrimEnd('/'))/umbraco/delivery/api/v2/content/item/$DraftId" -SkipHttpErrorCheck
    Assert-Website ($cmsDraft.StatusCode -eq 404) 'Draft fixture is no longer unpublished in the CMS.'
    $draft = Invoke-WebRequest "$($WebBaseUrl.TrimEnd('/'))/products/$DraftId" -SkipHttpErrorCheck
    Assert-Website ($draft.StatusCode -eq 404 -and $draft.Content.Contains('Product not found')) 'Website must not display a draft product.'
    $missing = Invoke-WebRequest "$($WebBaseUrl.TrimEnd('/'))/products/99999999-9999-4999-8999-999999999999" -SkipHttpErrorCheck
    Assert-Website ($missing.StatusCode -eq 404 -and $missing.Content.Contains('Product not found')) 'Missing product must display a friendly 404.'
    $queries = @('not-a-real-product-xyz', '"><script>alert(''search'')</script>&')
    if ($publishedProducts.Count -gt 0) {
        $last = $publishedProducts[$publishedProducts.Count - 1].properties
        $queries += @($last.productName, $last.sku, $last.description, $last.category, 'CTSO-OUT')
    }
    foreach ($query in $queries | Where-Object { -not [string]::IsNullOrWhiteSpace($_) } | Select-Object -Unique) {
        $expected = @($publishedProducts | Where-Object {
            $properties = $_.properties
            @($properties.productName, $properties.sku, $properties.description, $properties.category).Where({
                $null -ne $_ -and $_.Contains($query, [StringComparison]::OrdinalIgnoreCase)
            }).Count -gt 0
        })
        $queryPages = [Math]::Max(1, [Math]::Ceiling($expected.Count / 12))
        for ($number = 1; $number -le $queryPages; $number++) {
            $search = Invoke-WebRequest "$($WebBaseUrl.TrimEnd('/'))/products?q=$([uri]::EscapeDataString($query))&pageNumber=$number" -SkipHttpErrorCheck
            Assert-Website ($search.StatusCode -eq 200) "Search page $number must return 200."
            $cards = [regex]::Matches($search.Content, '(?s)<article\b[^>]*data-product-id="([^"]+)"[^>]*>.*?</article>')
            $expectedPage = @($expected | Select-Object -Skip (($number - 1) * 12) -First 12)
            Assert-Website ($cards.Count -eq $expectedPage.Count) 'Search must match products across every published CMS page.'
            for ($index = 0; $index -lt $cards.Count; $index++) {
                Assert-Website ($cards[$index].Groups[1].Value -eq [string] $expectedPage[$index].id) 'Search order/content differs from the full published catalog.'
                Assert-ProductImage $cards[$index].Value $expectedPage[$index]
            }
            if ($expected.Count -eq 0) {
                Assert-Website ($search.Content.Contains('No products found')) 'A successful zero-result search needs a distinct message.'
            }
            else {
                Assert-Website ($search.Content.Contains("$($expected.Count) $(if ($expected.Count -eq 1) { 'product' } else { 'products' })")) 'Search must show the total matching count.'
            }
            $previous = [regex]::Match($search.Content, '<a\b(?=[^>]*\brel="prev")[^>]*\bhref="([^"]*)"')
            $next = [regex]::Match($search.Content, '<a\b(?=[^>]*\brel="next")[^>]*\bhref="([^"]*)"')
            Assert-Website ($previous.Success -eq ($number -gt 1)) 'Search previous navigation is incorrect.'
            Assert-Website ($next.Success -eq ($number -lt $queryPages)) 'Search next navigation is incorrect.'
            foreach ($link in @($previous, $next) | Where-Object Success) {
                Assert-Website ((Get-QueryValue $link.Groups[1].Value 'q') -ceq $query) 'Paging must preserve the complete search query.'
            }
            if ($previous.Success) {
                Assert-Website ((Get-QueryValue $previous.Groups[1].Value 'pageNumber') -eq [string] ($number - 1)) 'Search previous link has the wrong page.'
            }
            if ($next.Success) {
                Assert-Website ((Get-QueryValue $next.Groups[1].Value 'pageNumber') -eq [string] ($number + 1)) 'Search next link has the wrong page.'
            }
            if ($cards.Count -gt 0) {
                $detailLink = [regex]::Match($cards[0].Value, '<a\b[^>]*href="([^"]*)"')
                $target = [uri]::new([uri] "$($WebBaseUrl.TrimEnd('/'))/", [Net.WebUtility]::HtmlDecode($detailLink.Groups[1].Value))
                $detail = Invoke-WebRequest $target -SkipHttpErrorCheck
                Assert-Website ($detail.StatusCode -eq 200) 'Search result detail must remain available.'
                $back = [regex]::Match($detail.Content, '<a\b(?=[^>]*class="back-link")[^>]*href="([^"]*)"')
                Assert-Website ($back.Success -and (Get-QueryValue $back.Groups[1].Value 'q') -ceq $query -and (Get-QueryValue $back.Groups[1].Value 'pageNumber') -eq [string] $number) 'Detail return navigation must restore the search and page.'
            }
            Assert-Website (-not $search.Content.Contains([string] $DraftId)) 'Draft leaked into website search.'
            Assert-Website (-not $search.Content.Contains('<script>alert(''search'')</script>')) 'Search query must never render as executable markup.'
        }
        $invalidSearch = Invoke-WebRequest "$($WebBaseUrl.TrimEnd('/'))/products?q=$([uri]::EscapeDataString($query))&pageNumber=$($queryPages + 1)" -SkipHttpErrorCheck
        Assert-Website ($invalidSearch.StatusCode -eq 404) 'Out-of-range search pages must return 404.'
    }
    $blank = Invoke-WebRequest "$($WebBaseUrl.TrimEnd('/'))/products?q=%20%20" -SkipHttpErrorCheck
    $blankCards = [regex]::Matches($blank.Content, 'data-product-id="([^"]+)"')
    Assert-Website ($blank.StatusCode -eq 200 -and $blankCards.Count -eq [Math]::Min(12, $cardCount)) 'Whitespace search must show the normal first catalog page.'
    Write-Host "PASS: landing/navigation/search; $cardCount CMS products with matching images, descriptions and technical-details panels across $pageCount catalog pages; query paging/returns, draft and missing-product 404s verified."
    exit 0
}
catch {
    Write-Error "Website smoke check failed: $($_.Exception.Message)" -ErrorAction Continue
    exit 1
}
