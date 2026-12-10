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
    $pageNumber = 1
    $cardCount = 0
    do {
        $skip = ($pageNumber - 1) * 12
        $catalog = Invoke-RestMethod "$($CmsBaseUrl.TrimEnd('/'))/umbraco/delivery/api/v2/content?filter=contentType:product&sort=name:asc&skip=$skip&take=12"
        $page = Invoke-WebRequest "$($WebBaseUrl.TrimEnd('/'))/?pageNumber=$pageNumber" -SkipHttpErrorCheck
        Assert-Website ($page.StatusCode -eq 200) "Catalog page $pageNumber returned $($page.StatusCode), expected 200."
        $cards = [regex]::Matches($page.Content, '(?s)<article\b[^>]*data-product-id="([^"]+)"[^>]*>.*?</article>')
        Assert-Website ($cards.Count -eq @($catalog.items).Count) "Website cards do not match CMS page $pageNumber."
        $cardCount += $cards.Count
        for ($index = 0; $index -lt $cards.Count; $index++) {
            $product = $catalog.items[$index]
            Assert-Website ($cards[$index].Groups[1].Value -eq [string] $product.id) "Catalog page $pageNumber order differs from the CMS."
            Assert-ProductImage $cards[$index].Value $product
            $detail = Invoke-WebRequest "$($WebBaseUrl.TrimEnd('/'))/products/$($product.id)" -SkipHttpErrorCheck
            Assert-Website ($detail.StatusCode -eq 200) "Product $($product.id) returned $($detail.StatusCode)."
            $text = [Net.WebUtility]::HtmlDecode($detail.Content)
            Assert-Website ($text.Contains($product.properties.productName) -and $text.Contains($product.properties.sku)) "Product $($product.id) details differ from the CMS."
            Assert-ProductImage $detail.Content $product
            $publishedDetail = Invoke-RestMethod "$($CmsBaseUrl.TrimEnd('/'))/umbraco/delivery/api/v2/content/item/$($product.id)"
            Assert-ProductTabs $detail.Content $publishedDetail
        }
        Assert-Website (-not $page.Content.Contains([string] $DraftId)) 'Draft leaked into the website catalog.'
        $pageCount = [Math]::Max(1, [Math]::Ceiling($catalog.total / 12))
        $previous = [regex]::Match($page.Content, '<a\b(?=[^>]*\brel="prev")[^>]*\bhref="([^"]*)"')
        $next = [regex]::Match($page.Content, '<a\b(?=[^>]*\brel="next")[^>]*\bhref="([^"]*)"')
        Assert-Website ($previous.Success -eq ($pageNumber -gt 1)) 'Previous-page navigation is incorrect.'
        Assert-Website ($next.Success -eq ($pageNumber -lt $pageCount)) 'Next-page navigation is incorrect.'
        if ($previous.Success) {
            Assert-Website ($previous.Groups[1].Value -match "\?pageNumber=$($pageNumber - 1)$") 'Previous-page link has the wrong target.'
        }
        if ($next.Success) {
            Assert-Website ($next.Groups[1].Value -match "\?pageNumber=$($pageNumber + 1)$") 'Next-page link has the wrong target.'
        }
        $pageNumber++
    } while ($pageNumber -le $pageCount)
    foreach ($invalidPage in @(0, ($pageCount + 1))) {
        $invalid = Invoke-WebRequest "$($WebBaseUrl.TrimEnd('/'))/?pageNumber=$invalidPage" -SkipHttpErrorCheck
        Assert-Website ($invalid.StatusCode -eq 404) "Invalid catalog page $invalidPage must return 404."
    }
    $cmsDraft = Invoke-WebRequest "$($CmsBaseUrl.TrimEnd('/'))/umbraco/delivery/api/v2/content/item/$DraftId" -SkipHttpErrorCheck
    Assert-Website ($cmsDraft.StatusCode -eq 404) 'Draft fixture is no longer unpublished in the CMS.'
    $draft = Invoke-WebRequest "$($WebBaseUrl.TrimEnd('/'))/products/$DraftId" -SkipHttpErrorCheck
    Assert-Website ($draft.StatusCode -eq 404 -and $draft.Content.Contains('Product not found')) 'Website must not display a draft product.'
    $missing = Invoke-WebRequest "$($WebBaseUrl.TrimEnd('/'))/products/99999999-9999-4999-8999-999999999999" -SkipHttpErrorCheck
    Assert-Website ($missing.StatusCode -eq 404 -and $missing.Content.Contains('Product not found')) 'Missing product must display a friendly 404.'
    Write-Host "PASS: $cardCount CMS products rendered with matching images, descriptions and technical-details panels across $pageCount catalog pages; pagination, draft and missing-product 404s verified."
    exit 0
}
catch {
    Write-Error "Website smoke check failed: $($_.Exception.Message)" -ErrorAction Continue
    exit 1
}
