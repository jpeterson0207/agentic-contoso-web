#Requires -Version 7.0
[CmdletBinding()]
param(
    [string] $WebBaseUrl = 'http://localhost:5100',
    [string] $CmsBaseUrl = 'http://localhost:5000',
    [guid] $DraftId = 'dddddddd-dddd-4ddd-8ddd-dddddddddddd',
    [switch] $ImageFixturesOnly
)

$ErrorActionPreference = 'Stop'

function Assert-Website([bool] $Condition, [string] $Message) {
    if (-not $Condition) { throw $Message }
}

function Get-SearchMatches($Products, [string] $Query) {
    $term = $Query.Trim()
    $Products | Where-Object {
        $properties = $_.properties
        @($properties.productName, $properties.sku, $properties.description, $properties.category) |
            Where-Object { $null -ne $_ -and $_.IndexOf($term, [StringComparison]::OrdinalIgnoreCase) -ge 0 } |
            Select-Object -First 1
    }
}

function Get-WebsiteLink([string] $Markup, [string] $Marker) {
    $anchor = [regex]::Matches($Markup, '<a\b[^>]*>') |
        Where-Object { $_.Value.Contains($Marker) } | Select-Object -First 1
    Assert-Website ($null -ne $anchor) "Missing navigation link: $Marker."
    return [Net.WebUtility]::HtmlDecode([regex]::Match($anchor.Value, '\bhref="([^"]*)"').Groups[1].Value)
}

function Assert-Search($Products, [string] $Query, [int] $PageNumber = 1) {
    $matches = @(Get-SearchMatches $Products $Query)
    $expected = @($matches | Select-Object -Skip (($PageNumber - 1) * 12) -First 12)
    $encoded = [uri]::EscapeDataString($Query)
    $response = Invoke-WebRequest "$($WebBaseUrl.TrimEnd('/'))/catalog?q=$encoded&pageNumber=$PageNumber" -SkipHttpErrorCheck
    Assert-Website ($response.StatusCode -eq 200) "Search returned $($response.StatusCode), expected 200."
    $ids = @([regex]::Matches($response.Content, 'data-product-id="([0-9a-f-]+)"') | ForEach-Object { $_.Groups[1].Value })
    Assert-Website (($ids -join ',') -ceq (($expected | ForEach-Object { [string] $_.id }) -join ',')) 'Search results or order differ from all published CMS products.'
    $inputValue = [regex]::Match($response.Content, 'name="q"[^>]*value="([^"]*)"').Groups[1].Value
    Assert-Website ([Net.WebUtility]::HtmlDecode($inputValue) -ceq $Query.Trim()) 'Search form must retain the trimmed query.'
    if ($matches.Count -eq 0) {
        Assert-Website ($response.Content.Contains('No products found') -and -not $response.Content.Contains('No products yet')) 'No matches must be distinct from an empty catalog.'
    } else {
        Assert-Website ($response.Content -match "<p>$($matches.Count) products?</p>") 'Search total must count all matches, not just the visible page.'
    }
    return $response
}

function Assert-ProductImage($Product, [string] $Markup, [bool] $IsDetail) {
    $areas = [regex]::Matches($Markup, '(?s)<div class="product-image">(?<content>.*?)</div>')
    Assert-Website ($areas.Count -eq 1) "Expected one image area for $($Product.id)."
    $images = [regex]::Matches($areas[0].Groups['content'].Value, '<img\b[^>]*>')
    if ([string]::IsNullOrWhiteSpace($Product.properties.productImage.url)) {
        Assert-Website ($images.Count -eq 0 -and $areas[0].Value.Contains('Image unavailable')) 'Missing image must have a text fallback without an img request.'
        return
    }

    Assert-Website ($images.Count -eq 1) "Expected one primary image for $($Product.id)."
    $source = [regex]::Match($images[0].Value, '\bsrc="([^"]*)"').Groups[1].Value
    $alt = [regex]::Match($images[0].Value, '\balt="([^"]*)"')
    $expected = [uri]::new([uri] "$($CmsBaseUrl.TrimEnd('/'))/", [string] $Product.properties.productImage.url)
    Assert-Website ([Net.WebUtility]::HtmlDecode($source) -eq $expected.AbsoluteUri) 'Image URL must resolve against the CMS address.'
    $expectedAlt = if ($IsDetail) { [string] $Product.properties.productName } else { '' }
    Assert-Website ($alt.Success -and [Net.WebUtility]::HtmlDecode($alt.Groups[1].Value) -ceq $expectedAlt) 'Image alternative text does not follow the contextual policy.'
    Assert-Website ($images[0].Value.Contains('onerror=') -and $areas[0].Value.Contains('<span hidden>Image unavailable</span>')) 'Images must provide a load-failure fallback.'
}

function Assert-ProductTechnicalDetails($Product, [string] $Markup) {
    $descriptionPanel = [regex]::Match($Markup, '(?s)<section\b[^>]*id="product-description-panel"[^>]*>(.*?)</section>')
    $technicalPanel = [regex]::Match($Markup, '(?s)<section\b[^>]*id="product-technical-details-panel"[^>]*>(.*?)</section>')
    Assert-Website ($descriptionPanel.Success -and $technicalPanel.Success) 'Expected separate description and technical-details sections.'
    $description = if ([string]::IsNullOrWhiteSpace($Product.properties.description)) {
        'Description is not available for this product.'
    } else { [string] $Product.properties.description }
    Assert-Website ([Net.WebUtility]::HtmlDecode($descriptionPanel.Value).Contains($description)) 'Description differs from the CMS.'
    $expectedRows = @($Product.properties.technicalDetails.items | ForEach-Object {
        $_.content.properties
    } | Where-Object {
        -not [string]::IsNullOrWhiteSpace($_.specLabel) -and -not [string]::IsNullOrWhiteSpace($_.specValue)
    })
    $rows = [regex]::Matches($technicalPanel.Value, '(?s)<div class="technical-detail-row">\s*<dt>(.*?)</dt>\s*<dd>(.*?)</dd>\s*</div>')
    Assert-Website ($rows.Count -eq $expectedRows.Count) 'Technical-detail row count differs from the CMS.'
    for ($index = 0; $index -lt $expectedRows.Count; $index++) {
        Assert-Website ([Net.WebUtility]::HtmlDecode($rows[$index].Groups[1].Value) -ceq $expectedRows[$index].specLabel) 'Technical-detail label or order differs from the CMS.'
        Assert-Website ([Net.WebUtility]::HtmlDecode($rows[$index].Groups[2].Value) -ceq $expectedRows[$index].specValue) 'Technical-detail value or order differs from the CMS.'
    }
    if ($expectedRows.Count -eq 0) {
        Assert-Website ($technicalPanel.Value.Contains('Technical details are not available for this product.')) 'Missing technical details must have the agreed fallback.'
    }
}

try {
    if ($ImageFixturesOnly) {
        dotnet run --file (Join-Path $PSScriptRoot 'Test-ProductImages.cs') --configuration Release
        exit $LASTEXITCODE
    }

    $home = Invoke-WebRequest $WebBaseUrl -SkipHttpErrorCheck
    Assert-Website ($home.StatusCode -eq 200 -and $home.Content.Contains('Contoso Outdoors is a fictional outdoor-gear company. Explore our sample catalog of camping and hiking equipment.')) 'Home must show the approved company overview.'
    Assert-Website ($home.Content.Contains('href="/catalog"') -and $home.Content.Contains('action="/catalog"') -and $home.Content.Contains('role="search"')) 'Landing page must link to the catalog and submit product searches there.'
    Assert-Website (-not $home.Content.Contains('data-product-id=')) 'Home must be a landing page, not the catalog.'
    $catalog = Invoke-RestMethod "$($CmsBaseUrl.TrimEnd('/'))/umbraco/delivery/api/v2/content?filter=contentType:product&sort=name:asc&take=12"
    $catalogUrl = "$($WebBaseUrl.TrimEnd('/'))/catalog"
    $page = Invoke-WebRequest $catalogUrl -SkipHttpErrorCheck
    Assert-Website ($page.StatusCode -eq 200) "Catalog page returned $($page.StatusCode), expected 200."
    $cardCount = [regex]::Matches($page.Content, 'data-product-id="[0-9a-f-]+"').Count
    Assert-Website ($cardCount -eq @($catalog.items).Count) 'Website cards do not match the first CMS page.'
    foreach ($product in $catalog.items) {
        Assert-Website ($page.Content.Contains([string] $product.id)) "Missing catalog item $($product.id)."
        $card = [regex]::Match($page.Content, "(?s)<article\b[^>]*data-product-id=`"$($product.id)`"[^>]*>.*?</article>")
        Assert-ProductImage $product $card.Value $false
        $detail = Invoke-WebRequest "$($WebBaseUrl.TrimEnd('/'))/products/$($product.id)" -SkipHttpErrorCheck
        Assert-Website ($detail.StatusCode -eq 200) "Product $($product.id) returned $($detail.StatusCode)."
        $text = [Net.WebUtility]::HtmlDecode($detail.Content)
        Assert-Website ($text.Contains($product.properties.productName) -and $text.Contains($product.properties.sku)) "Product $($product.id) details differ from the CMS."
        $cmsDetail = Invoke-RestMethod "$($CmsBaseUrl.TrimEnd('/'))/umbraco/delivery/api/v2/content/item/$($product.id)"
        Assert-ProductImage $cmsDetail $detail.Content $true
        Assert-ProductTechnicalDetails $cmsDetail $detail.Content
    }
    if ($catalog.total -gt 12) {
        $secondCatalog = Invoke-RestMethod "$($CmsBaseUrl.TrimEnd('/'))/umbraco/delivery/api/v2/content?filter=contentType:product&sort=name:asc&skip=12&take=12"
        $secondPage = Invoke-WebRequest "${catalogUrl}?pageNumber=2" -SkipHttpErrorCheck
        Assert-Website ($secondPage.StatusCode -eq 200 -and $page.Content.Contains('rel="next"') -and $secondPage.Content.Contains('rel="prev"')) 'Pagination navigation changed.'
        Assert-Website ([regex]::Matches($secondPage.Content, 'data-product-id="[0-9a-f-]+"').Count -eq @($secondCatalog.items).Count) 'Second-page product count differs from the CMS.'
        foreach ($product in $secondCatalog.items) {
            $card = [regex]::Match($secondPage.Content, "(?s)<article\b[^>]*data-product-id=`"$($product.id)`"[^>]*>.*?</article>")
            Assert-ProductImage $product $card.Value $false
        }
    }
    Assert-Website ($catalog.total -le 120) 'Live search checks require a sample catalog of at most 120 products.'
    $allProducts = @($catalog.items)
    for ($skip = 12; $skip -lt $catalog.total; $skip += 12) {
        $batch = if ($skip -eq 12) { $secondCatalog } else {
            Invoke-RestMethod "$($CmsBaseUrl.TrimEnd('/'))/umbraco/delivery/api/v2/content?filter=contentType:product&sort=name:asc&skip=$skip&take=12"
        }
        Assert-Website ($batch.total -eq $catalog.total -and @($batch.items).Count -eq [Math]::Min(12, $catalog.total - $skip)) 'CMS changed during smoke-check data collection.'
        $allProducts += @($batch.items)
    }
    Assert-Website ($allProducts.Count -eq $catalog.total -and $catalog.total -le 120) 'Live search checks require a complete sample catalog of at most 120 products.'
    Assert-Website ($allProducts.Count -gt 12) 'A published product beyond page one is required to verify catalog-wide search.'
    $beyondFirstPage = $allProducts[12]
    $null = Assert-Search $allProducts ("  " + $beyondFirstPage.properties.productName.ToUpperInvariant() + "  ")
    $null = Assert-Search $allProducts $beyondFirstPage.properties.sku
    $null = Assert-Search $allProducts $beyondFirstPage.properties.category
    $null = Assert-Search $allProducts $beyondFirstPage.properties.description
    Assert-Website (@(Get-SearchMatches $allProducts 'a').Count -gt 12) "Sample data needs more than 12 matches for 'a' to verify search pagination."
    $searchFirst = Assert-Search $allProducts 'a'
    $searchSecond = Assert-Search $allProducts 'a' 2
    Assert-Website ($searchFirst.Content.Contains('rel="next"') -and $searchSecond.Content.Contains('rel="prev"')) 'Search must retain pagination.'
    $next = Get-WebsiteLink $searchFirst.Content 'rel="next"'
    Assert-Website ($next -match '[?&]q=a(?:&|$)' -and $next -match '[?&]pageNumber=2(?:&|$)') 'Search pagination must retain q and pageNumber.'
    $detailLink = Get-WebsiteLink $searchSecond.Content 'class="details-link"'
    Assert-Website ($detailLink -match '[?&]q=a(?:&|$)' -and $detailLink -match '[?&]pageNumber=2(?:&|$)') 'Product links must retain search context.'
    $searchDetail = Invoke-WebRequest "$($WebBaseUrl.TrimEnd('/'))$detailLink" -SkipHttpErrorCheck
    $back = Get-WebsiteLink $searchDetail.Content 'class="back-link"'
    Assert-Website ($searchDetail.StatusCode -eq 200 -and $back -match '^/catalog\?' -and $back -match '[?&]q=a(?:&|$)' -and $back -match '[?&]pageNumber=2(?:&|$)') 'Details must return to the same search page.'
    $blank = Invoke-WebRequest "${catalogUrl}?q=%20%20" -SkipHttpErrorCheck
    Assert-Website ($blank.StatusCode -eq 200 -and [regex]::Matches($blank.Content, 'data-product-id="[0-9a-f-]+"').Count -eq $cardCount -and -not $blank.Content.Contains('Clear search')) 'Whitespace search must browse the unfiltered catalog.'
    $null = Assert-Search $allProducts ([guid]::NewGuid().ToString())
    foreach ($suffix in @('?pageNumber=0', '?pageNumber=invalid', '?q=a&pageNumber=2147483647', '?q=a&pageNumber=999')) {
        $invalid = Invoke-WebRequest "$catalogUrl$suffix" -SkipHttpErrorCheck
        Assert-Website ($invalid.StatusCode -eq 404) "Invalid catalog/search page $suffix must return 404."
    }
    $cmsDraft = Invoke-WebRequest "$($CmsBaseUrl.TrimEnd('/'))/umbraco/delivery/api/v2/content/item/$DraftId" -SkipHttpErrorCheck
    Assert-Website ($cmsDraft.StatusCode -eq 404) 'Draft fixture is no longer unpublished in the CMS.'
    $draft = Invoke-WebRequest "$($WebBaseUrl.TrimEnd('/'))/products/$DraftId" -SkipHttpErrorCheck
    Assert-Website ($draft.StatusCode -eq 404 -and $draft.Content.Contains('Product not found')) 'Website must not display a draft product.'
    Assert-Website (-not $page.Content.Contains([string] $DraftId)) 'Draft leaked into the website catalog.'
    Assert-Website (-not $searchFirst.Content.Contains([string] $DraftId) -and -not $searchSecond.Content.Contains([string] $DraftId)) 'Draft leaked into website search.'
    $missing = Invoke-WebRequest "$($WebBaseUrl.TrimEnd('/'))/products/99999999-9999-4999-8999-999999999999" -SkipHttpErrorCheck
    Assert-Website ($missing.StatusCode -eq 404 -and $missing.Content.Contains('Product not found')) 'Missing product must display a friendly 404.'
    Write-Host "PASS: landing/navigation, all-published-product search and return context; $cardCount CMS products rendered with matching descriptions, technical details and primary images; catalog/search pagination preserved; draft, missing and invalid pages return 404."
    exit 0
}
catch {
    Write-Error "Website smoke check failed: $($_.Exception.Message)" -ErrorAction Continue
    exit 1
}
