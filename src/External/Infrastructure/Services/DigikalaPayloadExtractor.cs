using System.Globalization;
using System.Net;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Application.DTOs;

namespace Infrastructure.Services;

/// <summary>
/// Extracts and normalizes Digikala product payloads from Digikala v2 API JSON,
/// Next.js __NEXT_DATA__ HTML scripts, JSON-LD Product schemas, and scraper worker responses.
/// </summary>
internal static class DigikalaPayloadExtractor
{
    private static readonly Regex NextDataScriptRegex = new(
        @"<script\b(?=[^>]*\bid\s*=\s*(?:""__NEXT_DATA__""|'__NEXT_DATA__'|__NEXT_DATA__))[^>]*>(?<json>.*?)</script>",
        RegexOptions.IgnoreCase | RegexOptions.Singleline | RegexOptions.Compiled);

    private static readonly Regex JsonLdScriptRegex = new(
        @"<script\b(?=[^>]*\btype\s*=\s*(?:""application/ld\+json""|'application/ld\+json'|application/ld\+json))[^>]*>(?<json>.*?)</script>",
        RegexOptions.IgnoreCase | RegexOptions.Singleline | RegexOptions.Compiled);

    private static readonly Regex AppJsonScriptRegex = new(
        @"<script\b(?=[^>]*\btype\s*=\s*(?:""application/json""|'application/json'|application/json))[^>]*>(?<json>.*?)</script>",
        RegexOptions.IgnoreCase | RegexOptions.Singleline | RegexOptions.Compiled);

    private static readonly Regex NextFlightPushRegex = new(
        @"__next_f\.push\(\s*\[\s*\d+\s*,\s*(?<str>""(?:[^""\\]+|\\.)*"")\s*\]\s*\)",
        RegexOptions.Singleline | RegexOptions.Compiled);

    private static readonly Regex FlightMarkerRegex = new(
        @"""(?<key>data|product)""\s*:\s*\{",
        RegexOptions.Compiled);

    private static readonly Regex HtmlTitleRegex = new(
        @"<title[^>]*>(?<title>.*?)</title>",
        RegexOptions.IgnoreCase | RegexOptions.Singleline | RegexOptions.Compiled);

    private static readonly Regex HtmlImgSrcRegex = new(
        @"<img\b[^>]*\bsrc\s*=\s*(?:""(?<src>[^""]+)""|'(?<src>[^']+)')",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    private static readonly Regex DimensionsTripletRegex = new(
        @"(?<d1>\d+(?:\.\d+)?)\s*[×xX*]\s*(?<d2>\d+(?:\.\d+)?)(?:\s*[×xX*]\s*(?<d3>\d+(?:\.\d+)?))?",
        RegexOptions.Compiled);

    private static readonly Regex FirstDecimalRegex = new(
        @"(?<num>\d+(?:\.\d+)?)",
        RegexOptions.Compiled);

    public static bool HasDigikalaProductNode(JsonElement root)
    {
        return root.ValueKind == JsonValueKind.Object &&
               root.TryGetProperty("data", out var data) &&
               data.ValueKind == JsonValueKind.Object &&
               data.TryGetProperty("product", out var product) &&
               product.ValueKind == JsonValueKind.Object &&
               (product.TryGetProperty("id", out _) ||
                product.TryGetProperty("title_fa", out _) ||
                product.TryGetProperty("title_en", out _));
    }

    public static bool TryExtractFromHtml(
        string html,
        string? externalProductId,
        string? externalVariantId,
        out string fetchStrategy,
        out JsonElement normalizedRawPayload,
        out NormalizedImportedProductDto normalizedProduct)
    {
        fetchStrategy = string.Empty;
        normalizedRawPayload = default;
        normalizedProduct = null!;

        if (string.IsNullOrWhiteSpace(html))
            return false;

        // 1. Prefer Next.js SSR __NEXT_DATA__
        foreach (Match match in NextDataScriptRegex.Matches(html))
        {
            var rawJson = match.Groups["json"].Value.Trim();
            if (!TryParseScriptJson(rawJson, out var nextDataDoc))
                continue;

            using (nextDataDoc)
            {
                if (TryBuildDigikalaPayloadFromNextData(
                        nextDataDoc.RootElement,
                        out var wrappedPayload))
                {
                    normalizedRawPayload = wrappedPayload;
                    normalizedProduct = ExtractFromDigikalaJson(
                        normalizedRawPayload,
                        externalProductId,
                        externalVariantId);
                    fetchStrategy = "digikala-html-next-data";
                    return true;
                }
            }
        }

        // 2. Check Next.js App Router RSC Flight chunks (self.__next_f.push([1, "..."]))
        if (TryExtractFromNextFlightScripts(html, out var flightPayload))
        {
            normalizedRawPayload = flightPayload;
            normalizedProduct = ExtractFromDigikalaJson(
                normalizedRawPayload,
                externalProductId,
                externalVariantId);
            fetchStrategy = "digikala-html-next-flight";
            return true;
        }

        // 3. Check any other embedded <script type="application/json"> hydration payload
        foreach (Match match in AppJsonScriptRegex.Matches(html))
        {
            var rawJson = match.Groups["json"].Value.Trim();
            if (!TryParseScriptJson(rawJson, out var appJsonDoc))
                continue;

            using (appJsonDoc)
            {
                if (TryBuildDigikalaPayloadFromNextData(
                        appJsonDoc.RootElement,
                        out var wrappedPayload))
                {
                    normalizedRawPayload = wrappedPayload;
                    normalizedProduct = ExtractFromDigikalaJson(
                        normalizedRawPayload,
                        externalProductId,
                        externalVariantId);
                    fetchStrategy = "digikala-html-next-data";
                    return true;
                }
            }
        }

        // 4. Fallback to Schema.org JSON-LD (@type: Product)
        JsonElement? productLd = null;
        JsonElement? breadcrumbLd = null;
        var parsedLdDocs = new List<JsonDocument>();

        try
        {
            foreach (Match match in JsonLdScriptRegex.Matches(html))
            {
                var rawJson = match.Groups["json"].Value.Trim();
                if (!TryParseScriptJson(rawJson, out var ldDoc))
                    continue;

                parsedLdDocs.Add(ldDoc);
                FindJsonLdEntities(ldDoc.RootElement, ref productLd, ref breadcrumbLd);
            }

            if (productLd.HasValue)
            {
                normalizedRawPayload = BuildDigikalaPayloadFromJsonLd(
                    productLd.Value,
                    breadcrumbLd,
                    externalProductId);
                normalizedProduct = ExtractFromDigikalaJson(
                    normalizedRawPayload,
                    externalProductId,
                    externalVariantId);
                fetchStrategy = "digikala-html-json-ld";
                return true;
            }
        }
        finally
        {
            foreach (var doc in parsedLdDocs)
                doc.Dispose();
        }

        return false;
    }

    public static string ClassifyHtmlDiagnostic(string? html)
    {
        if (string.IsNullOrWhiteSpace(html))
            return "empty HTML response";

        var titleMatch = HtmlTitleRegex.Match(html);
        var title = titleMatch.Success
            ? Regex.Replace(WebUtility.HtmlDecode(titleMatch.Groups["title"].Value), @"\s+", " ").Trim()
            : string.Empty;
        if (title.Length > 80)
            title = title[..80];

        var titleSuffix = string.IsNullOrWhiteSpace(title) ? string.Empty : $" (title=\"{title}\")";

        if (html.Contains("arvancloud", StringComparison.OrdinalIgnoreCase) ||
            html.Contains("_arvan", StringComparison.OrdinalIgnoreCase) ||
            html.Contains("arvan", StringComparison.OrdinalIgnoreCase))
        {
            return $"arvancloud WAF/JS challenge{titleSuffix}";
        }

        if (html.Contains("cf-browser-verification", StringComparison.OrdinalIgnoreCase) ||
            html.Contains("__cf_chl", StringComparison.OrdinalIgnoreCase) ||
            html.Contains("Just a moment", StringComparison.OrdinalIgnoreCase))
        {
            return $"cloudflare JS challenge{titleSuffix}";
        }

        if (html.Contains("captcha", StringComparison.OrdinalIgnoreCase) ||
            html.Contains("g-recaptcha", StringComparison.OrdinalIgnoreCase) ||
            html.Contains("hcaptcha", StringComparison.OrdinalIgnoreCase))
        {
            return $"captcha challenge{titleSuffix}";
        }

        if (html.Contains("__next_f", StringComparison.Ordinal))
            return $"Next.js RSC page without product payload{titleSuffix}";

        if (html.Length < 4096)
            return $"minimal HTML shell ({html.Length} bytes){titleSuffix}";

        return $"HTML lacked __NEXT_DATA__, __next_f product, and JSON-LD Product{titleSuffix}";
    }

    private static bool TryExtractFromNextFlightScripts(string html, out JsonElement wrappedPayload)
    {
        wrappedPayload = default;
        var matches = NextFlightPushRegex.Matches(html);
        if (matches.Count == 0)
            return false;

        var flightBuilder = new System.Text.StringBuilder();
        foreach (Match match in matches)
        {
            var stringLiteral = match.Groups["str"].Value;
            try
            {
                var decoded = JsonSerializer.Deserialize<string>(stringLiteral);
                if (!string.IsNullOrEmpty(decoded))
                    flightBuilder.Append(decoded);
            }
            catch (JsonException)
            {
                // Ignore malformed flight string chunk
            }
        }

        var flightText = flightBuilder.ToString();
        if (string.IsNullOrWhiteSpace(flightText))
            return false;

        // Scan for "data": { ... } or "product": { ... } blocks in the unescaped Flight stream
        foreach (Match markerMatch in FlightMarkerRegex.Matches(flightText))
        {
            var key = markerMatch.Groups["key"].Value;
            var braceStart = markerMatch.Index + markerMatch.Length - 1;
            if (!TryExtractBalancedJsonObject(flightText, braceStart, out var candidate))
                continue;

            if (key == "data")
            {
                if (candidate.TryGetProperty("product", out var innerProd) &&
                    LooksLikeDigikalaProductObject(innerProd))
                {
                    wrappedPayload = WrapProductElement(innerProd, candidate);
                    return true;
                }
            }
            else if (LooksLikeDigikalaProductObject(candidate))
            {
                wrappedPayload = WrapProductElement(candidate, null);
                return true;
            }
        }

        return false;
    }

    private static bool TryExtractBalancedJsonObject(string text, int openBraceIndex, out JsonElement parsedObject)
    {
        parsedObject = default;
        if (openBraceIndex < 0 || openBraceIndex >= text.Length || text[openBraceIndex] != '{')
            return false;

        var depth = 0;
        var inString = false;
        var escaped = false;
        var maxScanEnd = Math.Min(text.Length, openBraceIndex + 2 * 1024 * 1024);

        for (var i = openBraceIndex; i < maxScanEnd; i++)
        {
            var ch = text[i];
            if (inString)
            {
                if (escaped)
                {
                    escaped = false;
                }
                else if (ch == '\\')
                {
                    escaped = true;
                }
                else if (ch == '"')
                {
                    inString = false;
                }
                continue;
            }

            if (ch == '"')
            {
                inString = true;
            }
            else if (ch == '{')
            {
                depth++;
            }
            else if (ch == '}')
            {
                depth--;
                if (depth == 0)
                {
                    var slice = text.Substring(openBraceIndex, i - openBraceIndex + 1);
                    try
                    {
                        using var doc = JsonDocument.Parse(slice);
                        if (doc.RootElement.ValueKind == JsonValueKind.Object)
                        {
                            parsedObject = doc.RootElement.Clone();
                            return true;
                        }
                    }
                    catch (JsonException)
                    {
                        return false;
                    }

                    return false;
                }
            }
        }

        return false;
    }

    public static NormalizedImportedProductDto? ExtractFromWorkerOrDigikalaJson(
        JsonElement root,
        string? externalProductId,
        string? externalVariantId)
    {
        if (HasDigikalaProductNode(root))
            return ExtractFromDigikalaJson(root, externalProductId, externalVariantId);

        if (root.ValueKind == JsonValueKind.Object)
        {
            if (root.TryGetProperty("product", out var productObj) && productObj.ValueKind == JsonValueKind.Object)
            {
                if (LooksLikeDigikalaProductObject(productObj))
                {
                    var wrapped = WrapProductElement(productObj, null);
                    return ExtractFromDigikalaJson(wrapped, externalProductId, externalVariantId);
                }

                return ExtractFromNormalizedObject(productObj, externalProductId, externalVariantId);
            }

            if (root.TryGetProperty("normalized", out var normalizedObj) && normalizedObj.ValueKind == JsonValueKind.Object)
                return ExtractFromNormalizedObject(normalizedObj, externalProductId, externalVariantId);

            if (root.TryGetProperty("data", out var dataObj) && dataObj.ValueKind == JsonValueKind.Object)
            {
                if (LooksLikeDigikalaProductObject(dataObj))
                {
                    var wrapped = WrapProductElement(dataObj, null);
                    return ExtractFromDigikalaJson(wrapped, externalProductId, externalVariantId);
                }

                return ExtractFromNormalizedObject(dataObj, externalProductId, externalVariantId);
            }

            if (LooksLikeDigikalaProductObject(root))
            {
                var wrapped = WrapProductElement(root, null);
                return ExtractFromDigikalaJson(wrapped, externalProductId, externalVariantId);
            }

            return ExtractFromNormalizedObject(root, externalProductId, externalVariantId);
        }

        return null;
    }

    public static NormalizedImportedProductDto ExtractFromDigikalaJson(
        JsonElement root,
        string? externalProductId,
        string? externalVariantId)
    {
        var dataObj = root.TryGetProperty("data", out var d) && d.ValueKind == JsonValueKind.Object
            ? d
            : root;
        var product = dataObj.TryGetProperty("product", out var p) && p.ValueKind == JsonValueKind.Object
            ? p
            : dataObj;

        var resolvedProductId = GetStringOrNumber(product, "id") ?? externalProductId;
        var titleFa = GetString(product, "title_fa") ?? GetString(product, "title");
        var titleEn = GetString(product, "title_en");

        var brand = ExtractDigikalaBrand(product);
        var category = ExtractDigikalaCategory(product);
        var breadcrumbs = ExtractDigikalaBreadcrumbs(product, dataObj);

        var defaultVariantId = product.TryGetProperty("default_variant", out var defaultVarEl) &&
                               defaultVarEl.ValueKind == JsonValueKind.Object
            ? GetStringOrNumber(defaultVarEl, "id")
            : null;

        var variants = ExtractDigikalaVariants(product, defaultVariantId, externalVariantId);
        var selectedVariant = ResolveSelectedVariant(variants, externalVariantId);

        var specifications = ExtractDigikalaSpecifications(product);
        var (description, shortReview, expertReviews, reviewImageUrls) = ExtractDigikalaReviews(product, dataObj);
        var dimensions = ExtractDigikalaDimensions(product, specifications);
        var (mainImage, galleryImages) = ExtractDigikalaImages(product);

        return new NormalizedImportedProductDto
        {
            ExternalProductId = resolvedProductId,
            SelectedVariantId = selectedVariant?.Id ?? externalVariantId,
            TitleFa = titleFa,
            TitleEn = titleEn,
            Brand = brand,
            Category = category,
            Breadcrumbs = breadcrumbs,
            Variants = variants,
            SelectedVariant = selectedVariant,
            Specifications = specifications,
            Description = description,
            ShortReview = shortReview,
            ExpertReviews = expertReviews,
            Dimensions = dimensions,
            MainImageUrl = mainImage,
            GalleryImages = galleryImages,
            ReviewImageUrls = reviewImageUrls
        };
    }

    public static NormalizedImportedProductDto? ApplySelectedVariant(
        NormalizedImportedProductDto? normalized,
        string? externalVariantId)
    {
        if (normalized is null)
            return null;

        if (normalized.Variants.Count == 0)
            return normalized with { SelectedVariantId = externalVariantId };

        var updatedVariants = normalized.Variants
            .Select(v => v with
            {
                IsSelected = !string.IsNullOrWhiteSpace(externalVariantId) &&
                             string.Equals(v.Id, externalVariantId, StringComparison.Ordinal)
            })
            .ToArray();

        var selectedVariant = ResolveSelectedVariant(updatedVariants, externalVariantId);
        return normalized with
        {
            Variants = updatedVariants,
            SelectedVariant = selectedVariant,
            SelectedVariantId = selectedVariant?.Id ?? externalVariantId
        };
    }

    public static string CleanDigikalaImageUrl(string? rawUrl)
    {
        if (string.IsNullOrWhiteSpace(rawUrl))
            return string.Empty;

        var trimmed = rawUrl.Trim();
        if (!Uri.TryCreate(trimmed, UriKind.Absolute, out var uri))
            return trimmed;

        if (!SafeExternalHttpClient.IsDigikalaHost(uri.DnsSafeHost) || string.IsNullOrEmpty(uri.Query))
            return trimmed;

        var query = uri.Query.TrimStart('?');
        var keptParams = new List<string>();
        var removedOss = false;

        foreach (var segment in query.Split('&', StringSplitOptions.RemoveEmptyEntries))
        {
            var kv = segment.Split('=', 2);
            var key = Uri.UnescapeDataString(kv[0]);
            if (string.Equals(key, "x-oss-process", StringComparison.OrdinalIgnoreCase))
            {
                removedOss = true;
                continue;
            }

            keptParams.Add(segment);
        }

        if (!removedOss)
            return trimmed;

        var builder = new UriBuilder(uri)
        {
            Query = keptParams.Count > 0 ? string.Join("&", keptParams) : string.Empty
        };

        if ((builder.Scheme == "http" && builder.Port == 80) ||
            (builder.Scheme == "https" && builder.Port == 443))
        {
            builder.Port = -1;
        }

        return builder.Uri.AbsoluteUri;
    }

    private static bool TryParseScriptJson(string rawJson, out JsonDocument doc)
    {
        doc = null!;
        if (string.IsNullOrWhiteSpace(rawJson))
            return false;

        try
        {
            doc = JsonDocument.Parse(rawJson);
            return true;
        }
        catch (JsonException)
        {
            if (rawJson.Contains("&quot;", StringComparison.OrdinalIgnoreCase))
            {
                try
                {
                    doc = JsonDocument.Parse(WebUtility.HtmlDecode(rawJson));
                    return true;
                }
                catch (JsonException)
                {
                    return false;
                }
            }

            return false;
        }
    }

    private static bool TryBuildDigikalaPayloadFromNextData(
        JsonElement nextRoot,
        out JsonElement wrappedPayload)
    {
        wrappedPayload = default;
        if (nextRoot.ValueKind != JsonValueKind.Object)
            return false;

        if (HasDigikalaProductNode(nextRoot))
        {
            wrappedPayload = nextRoot.Clone();
            return true;
        }

        if (TryFindDigikalaProductInNextData(nextRoot, out var productEl, out var parentDataEl))
        {
            wrappedPayload = WrapProductElement(productEl, parentDataEl);
            return true;
        }

        return false;
    }

    private static bool TryFindDigikalaProductInNextData(
        JsonElement nextRoot,
        out JsonElement productElement,
        out JsonElement? parentDataElement)
    {
        productElement = default;
        parentDataElement = null;

        if (nextRoot.TryGetProperty("props", out var props) &&
            props.ValueKind == JsonValueKind.Object &&
            props.TryGetProperty("pageProps", out var pageProps) &&
            pageProps.ValueKind == JsonValueKind.Object)
        {
            if (pageProps.TryGetProperty("data", out var pageData) &&
                pageData.ValueKind == JsonValueKind.Object &&
                pageData.TryGetProperty("product", out var dataProd) &&
                dataProd.ValueKind == JsonValueKind.Object)
            {
                productElement = dataProd;
                parentDataElement = pageData;
                return true;
            }

            if (pageProps.TryGetProperty("product", out var directProd) &&
                directProd.ValueKind == JsonValueKind.Object)
            {
                productElement = directProd;
                parentDataElement = pageProps;
                return true;
            }

            foreach (var containerName in new[] { "initialState", "ssrData", "initialData" })
            {
                if (pageProps.TryGetProperty(containerName, out var container) &&
                    container.ValueKind == JsonValueKind.Object &&
                    container.TryGetProperty("product", out var nestedProd) &&
                    nestedProd.ValueKind == JsonValueKind.Object)
                {
                    productElement = nestedProd;
                    parentDataElement = container;
                    return true;
                }
            }

            if (pageProps.TryGetProperty("dehydratedState", out var dehydrated) &&
                dehydrated.ValueKind == JsonValueKind.Object &&
                dehydrated.TryGetProperty("queries", out var queries) &&
                queries.ValueKind == JsonValueKind.Array)
            {
                foreach (var query in queries.EnumerateArray())
                {
                    if (!query.TryGetProperty("state", out var state) || state.ValueKind != JsonValueKind.Object)
                        continue;
                    if (!state.TryGetProperty("data", out var queryData) || queryData.ValueKind != JsonValueKind.Object)
                        continue;

                    if (queryData.TryGetProperty("product", out var qProd) && qProd.ValueKind == JsonValueKind.Object)
                    {
                        productElement = qProd;
                        parentDataElement = queryData;
                        return true;
                    }

                    if (queryData.TryGetProperty("data", out var innerData) &&
                        innerData.ValueKind == JsonValueKind.Object &&
                        innerData.TryGetProperty("product", out var innerProd) &&
                        innerProd.ValueKind == JsonValueKind.Object)
                    {
                        productElement = innerProd;
                        parentDataElement = innerData;
                        return true;
                    }

                    if (LooksLikeDigikalaProductObject(queryData))
                    {
                        productElement = queryData;
                        parentDataElement = pageProps;
                        return true;
                    }
                }
            }
        }

        if (TryFindProductRecursive(nextRoot, depth: 0, out productElement, out parentDataElement))
            return true;

        return false;
    }

    private static bool TryFindProductRecursive(
        JsonElement current,
        int depth,
        out JsonElement productElement,
        out JsonElement? parentDataElement)
    {
        productElement = default;
        parentDataElement = null;

        if (depth > 8)
            return false;

        if (current.ValueKind == JsonValueKind.Object)
        {
            if (current.TryGetProperty("product", out var prod) &&
                prod.ValueKind == JsonValueKind.Object &&
                LooksLikeDigikalaProductObject(prod))
            {
                productElement = prod;
                parentDataElement = current;
                return true;
            }

            foreach (var prop in current.EnumerateObject())
            {
                if (prop.Value.ValueKind is JsonValueKind.Object or JsonValueKind.Array &&
                    TryFindProductRecursive(prop.Value, depth + 1, out productElement, out parentDataElement))
                {
                    return true;
                }
            }
        }
        else if (current.ValueKind == JsonValueKind.Array)
        {
            foreach (var item in current.EnumerateArray())
            {
                if (item.ValueKind is JsonValueKind.Object or JsonValueKind.Array &&
                    TryFindProductRecursive(item, depth + 1, out productElement, out parentDataElement))
                {
                    return true;
                }
            }
        }

        return false;
    }

    private static bool LooksLikeDigikalaProductObject(JsonElement obj)
    {
        if (obj.ValueKind != JsonValueKind.Object)
            return false;

        var hasTitle = obj.TryGetProperty("title_fa", out _) || obj.TryGetProperty("title_en", out _);
        var hasProductShape = obj.TryGetProperty("images", out _) ||
                              obj.TryGetProperty("variants", out _) ||
                              obj.TryGetProperty("default_variant", out _) ||
                              obj.TryGetProperty("specifications", out _);
        return hasTitle && (obj.TryGetProperty("id", out _) || hasProductShape);
    }

    private static JsonElement WrapProductElement(JsonElement productEl, JsonElement? parentDataEl)
    {
        var dataNode = new JsonObject
        {
            ["product"] = JsonNode.Parse(productEl.GetRawText())
        };

        if (parentDataEl is { ValueKind: JsonValueKind.Object } parent)
        {
            foreach (var key in new[] { "seo", "intrack", "breadcrumb" })
            {
                if (parent.TryGetProperty(key, out var extra))
                    dataNode[key] = JsonNode.Parse(extra.GetRawText());
            }
        }

        var envelope = new JsonObject
        {
            ["status"] = 200,
            ["data"] = dataNode
        };

        using var doc = JsonDocument.Parse(envelope.ToJsonString());
        return doc.RootElement.Clone();
    }

    private static void FindJsonLdEntities(
        JsonElement element,
        ref JsonElement? productLd,
        ref JsonElement? breadcrumbLd)
    {
        if (element.ValueKind == JsonValueKind.Array)
        {
            foreach (var item in element.EnumerateArray())
                FindJsonLdEntities(item, ref productLd, ref breadcrumbLd);
            return;
        }

        if (element.ValueKind != JsonValueKind.Object)
            return;

        if (IsJsonLdType(element, "Product") && productLd is null)
            productLd = element.Clone();
        else if (IsJsonLdType(element, "BreadcrumbList") && breadcrumbLd is null)
            breadcrumbLd = element.Clone();

        if (element.TryGetProperty("@graph", out var graph) && graph.ValueKind == JsonValueKind.Array)
        {
            foreach (var item in graph.EnumerateArray())
                FindJsonLdEntities(item, ref productLd, ref breadcrumbLd);
        }
    }

    private static bool IsJsonLdType(JsonElement element, string expectedType)
    {
        if (!element.TryGetProperty("@type", out var typeProp))
            return false;

        if (typeProp.ValueKind == JsonValueKind.String)
            return string.Equals(typeProp.GetString(), expectedType, StringComparison.OrdinalIgnoreCase);

        if (typeProp.ValueKind == JsonValueKind.Array)
        {
            foreach (var item in typeProp.EnumerateArray())
            {
                if (item.ValueKind == JsonValueKind.String &&
                    string.Equals(item.GetString(), expectedType, StringComparison.OrdinalIgnoreCase))
                {
                    return true;
                }
            }
        }

        return false;
    }

    private static JsonElement BuildDigikalaPayloadFromJsonLd(
        JsonElement productLd,
        JsonElement? breadcrumbLd,
        string? externalProductId)
    {
        var productNode = new JsonObject();

        var skuOrId = GetStringOrNumber(productLd, "sku") ??
                      GetStringOrNumber(productLd, "productID") ??
                      externalProductId;
        if (long.TryParse(skuOrId, NumberStyles.Integer, CultureInfo.InvariantCulture, out var numericId))
            productNode["id"] = numericId;
        else if (!string.IsNullOrWhiteSpace(skuOrId))
            productNode["id"] = skuOrId;

        var name = GetString(productLd, "name");
        var altName = GetString(productLd, "alternateName");
        if (!string.IsNullOrWhiteSpace(name))
            productNode["title_fa"] = name;
        if (!string.IsNullOrWhiteSpace(altName))
            productNode["title_en"] = altName;

        // Brand
        if (productLd.TryGetProperty("brand", out var brandEl))
        {
            var brandObj = new JsonObject();
            if (brandEl.ValueKind == JsonValueKind.String)
            {
                brandObj["title_fa"] = brandEl.GetString();
            }
            else if (brandEl.ValueKind == JsonValueKind.Object)
            {
                var bName = GetString(brandEl, "name");
                if (!string.IsNullOrWhiteSpace(bName))
                {
                    brandObj["title_fa"] = bName;
                    brandObj["title_en"] = bName;
                }

                var bLogo = ExtractJsonLdImageSingle(brandEl, "logo");
                if (!string.IsNullOrWhiteSpace(bLogo))
                {
                    brandObj["logo"] = new JsonObject
                    {
                        ["url"] = new JsonArray(bLogo)
                    };
                }
            }

            if (brandObj.Count > 0)
                productNode["brand"] = brandObj;
        }

        // Category & Breadcrumbs
        var categoryName = GetString(productLd, "category");
        var breadcrumbItems = new JsonArray();
        if (breadcrumbLd is { ValueKind: JsonValueKind.Object } bc &&
            bc.TryGetProperty("itemListElement", out var listEl) &&
            listEl.ValueKind == JsonValueKind.Array)
        {
            foreach (var item in listEl.EnumerateArray())
            {
                var itemTitle = GetString(item, "name");
                string? itemUrl = null;
                if (item.TryGetProperty("item", out var itemTarget))
                {
                    if (itemTarget.ValueKind == JsonValueKind.String)
                    {
                        itemUrl = itemTarget.GetString();
                    }
                    else if (itemTarget.ValueKind == JsonValueKind.Object)
                    {
                        itemTitle ??= GetString(itemTarget, "name");
                        itemUrl = GetString(itemTarget, "@id") ?? GetString(itemTarget, "url");
                    }
                }

                if (!string.IsNullOrWhiteSpace(itemTitle))
                {
                    breadcrumbItems.Add(new JsonObject
                    {
                        ["title"] = itemTitle,
                        ["url"] = new JsonObject { ["uri"] = itemUrl }
                    });
                    categoryName ??= itemTitle;
                }
            }
        }

        if (breadcrumbItems.Count > 0)
        {
            productNode["breadcrumb"] = breadcrumbItems;
            var lastTitle = breadcrumbItems[^1]?["title"]?.GetValue<string>();
            if (!string.IsNullOrWhiteSpace(lastTitle))
                categoryName = lastTitle;
        }

        if (!string.IsNullOrWhiteSpace(categoryName))
        {
            productNode["category"] = new JsonObject
            {
                ["title_fa"] = categoryName
            };
        }

        // Images
        var ldImages = ExtractJsonLdImageList(productLd, "image");
        if (ldImages.Count > 0)
        {
            var listNode = new JsonArray();
            foreach (var img in ldImages)
                listNode.Add(new JsonObject { ["url"] = new JsonArray(img) });

            productNode["images"] = new JsonObject
            {
                ["main"] = new JsonObject { ["url"] = new JsonArray(ldImages[0]) },
                ["list"] = listNode
            };
        }

        // Description
        var desc = GetString(productLd, "description");
        if (!string.IsNullOrWhiteSpace(desc))
        {
            productNode["review"] = new JsonObject { ["description"] = desc };
        }

        // Offers -> Variants
        var variantsNode = BuildVariantsFromJsonLdOffers(productLd, skuOrId);
        if (variantsNode.Count > 0)
        {
            productNode["variants"] = variantsNode;
            productNode["default_variant"] = variantsNode[0]!.DeepClone();
        }

        // AdditionalProperty -> Specifications
        if (productLd.TryGetProperty("additionalProperty", out var addProps) &&
            addProps.ValueKind == JsonValueKind.Array)
        {
            var attrs = new JsonArray();
            foreach (var prop in addProps.EnumerateArray())
            {
                var pName = GetString(prop, "name");
                var pVal = GetStringOrNumber(prop, "value");
                if (!string.IsNullOrWhiteSpace(pName) && !string.IsNullOrWhiteSpace(pVal))
                {
                    attrs.Add(new JsonObject
                    {
                        ["title"] = pName,
                        ["values"] = new JsonArray(pVal)
                    });
                }
            }

            if (attrs.Count > 0)
            {
                productNode["specifications"] = new JsonArray
                {
                    new JsonObject
                    {
                        ["title"] = "مشخصات",
                        ["attributes"] = attrs
                    }
                };
            }
        }

        // Dimensions
        var dimNode = new JsonObject();
        TrySetQuantitativeDimension(productLd, "depth", dimNode, "length", "dimension_unit");
        TrySetQuantitativeDimension(productLd, "width", dimNode, "width", "dimension_unit");
        TrySetQuantitativeDimension(productLd, "height", dimNode, "height", "dimension_unit");
        TrySetQuantitativeDimension(productLd, "weight", dimNode, "weight", "weight_unit");
        if (dimNode.Count > 0)
            productNode["dimensions"] = dimNode;

        var rootNode = new JsonObject
        {
            ["status"] = 200,
            ["data"] = new JsonObject
            {
                ["product"] = productNode
            },
            ["jsonLd"] = JsonNode.Parse(productLd.GetRawText())
        };

        using var doc = JsonDocument.Parse(rootNode.ToJsonString());
        return doc.RootElement.Clone();
    }

    private static JsonArray BuildVariantsFromJsonLdOffers(JsonElement productLd, string? fallbackId)
    {
        var variants = new JsonArray();
        if (!productLd.TryGetProperty("offers", out var offersEl))
            return variants;

        if (offersEl.ValueKind == JsonValueKind.Array)
        {
            var idx = 0;
            foreach (var offer in offersEl.EnumerateArray())
            {
                AddJsonLdOfferAsVariant(offer, fallbackId, ++idx, variants);
            }
        }
        else if (offersEl.ValueKind == JsonValueKind.Object)
        {
            if (offersEl.TryGetProperty("offers", out var nestedOffers) && nestedOffers.ValueKind == JsonValueKind.Array)
            {
                var idx = 0;
                foreach (var offer in nestedOffers.EnumerateArray())
                    AddJsonLdOfferAsVariant(offer, fallbackId, ++idx, variants);
            }
            else
            {
                AddJsonLdOfferAsVariant(offersEl, fallbackId, 1, variants);
            }
        }

        return variants;
    }

    private static void AddJsonLdOfferAsVariant(
        JsonElement offer,
        string? fallbackId,
        int index,
        JsonArray variants)
    {
        var price = GetDecimal(offer, "price") ?? GetDecimal(offer, "lowPrice");
        var highPrice = GetDecimal(offer, "highPrice");
        var currency = GetString(offer, "priceCurrency");
        var availability = GetString(offer, "availability");
        var offerSku = GetStringOrNumber(offer, "sku") ?? fallbackId ?? index.ToString(CultureInfo.InvariantCulture);

        var status = !string.IsNullOrWhiteSpace(availability) &&
                     availability.Contains("OutOfStock", StringComparison.OrdinalIgnoreCase)
            ? "out_of_stock"
            : "marketable";

        string? sellerName = null;
        if (offer.TryGetProperty("seller", out var sellerEl))
            sellerName = sellerEl.ValueKind == JsonValueKind.String ? sellerEl.GetString() : GetString(sellerEl, "name");

        var variantObj = new JsonObject
        {
            ["id"] = long.TryParse(offerSku, NumberStyles.Integer, CultureInfo.InvariantCulture, out var vid)
                ? vid
                : offerSku,
            ["status"] = status
        };

        if (!string.IsNullOrWhiteSpace(sellerName))
            variantObj["seller"] = new JsonObject { ["title"] = sellerName };

        var priceObj = new JsonObject();
        if (price.HasValue)
            priceObj["selling_price"] = price.Value;
        if (highPrice.HasValue)
            priceObj["rrp_price"] = highPrice.Value;
        else if (price.HasValue)
            priceObj["rrp_price"] = price.Value;
        if (!string.IsNullOrWhiteSpace(currency))
            priceObj["currency"] = currency;

        if (priceObj.Count > 0)
            variantObj["price"] = priceObj;

        variants.Add(variantObj);
    }

    private static void TrySetQuantitativeDimension(
        JsonElement productLd,
        string sourceKey,
        JsonObject dimNode,
        string targetKey,
        string unitTargetKey)
    {
        if (!productLd.TryGetProperty(sourceKey, out var el))
            return;

        if (el.ValueKind == JsonValueKind.Number && el.TryGetDecimal(out var num))
        {
            dimNode[targetKey] = num;
            return;
        }

        if (el.ValueKind == JsonValueKind.Object)
        {
            var val = GetDecimal(el, "value");
            if (val.HasValue)
                dimNode[targetKey] = val.Value;
            var unit = GetString(el, "unitText") ?? GetString(el, "unitCode");
            if (!string.IsNullOrWhiteSpace(unit) && dimNode[unitTargetKey] is null)
                dimNode[unitTargetKey] = unit;
        }
    }

    private static string? ExtractJsonLdImageSingle(JsonElement parent, string key)
    {
        var list = ExtractJsonLdImageList(parent, key);
        return list.Count > 0 ? list[0] : null;
    }

    private static List<string> ExtractJsonLdImageList(JsonElement parent, string key)
    {
        var results = new List<string>();
        if (!parent.TryGetProperty(key, out var el))
            return results;

        void AddIfValid(string? raw)
        {
            var cleaned = CleanDigikalaImageUrl(raw);
            if (!string.IsNullOrWhiteSpace(cleaned) && !results.Contains(cleaned, StringComparer.OrdinalIgnoreCase))
                results.Add(cleaned);
        }

        switch (el.ValueKind)
        {
            case JsonValueKind.String:
                AddIfValid(el.GetString());
                break;
            case JsonValueKind.Object:
                AddIfValid(GetString(el, "url") ?? GetString(el, "contentUrl"));
                break;
            case JsonValueKind.Array:
                foreach (var item in el.EnumerateArray())
                {
                    if (item.ValueKind == JsonValueKind.String)
                        AddIfValid(item.GetString());
                    else if (item.ValueKind == JsonValueKind.Object)
                        AddIfValid(GetString(item, "url") ?? GetString(item, "contentUrl"));
                }
                break;
        }

        return results;
    }

    private static ImportedBrandDto? ExtractDigikalaBrand(JsonElement product)
    {
        if (!product.TryGetProperty("brand", out var brandEl) || brandEl.ValueKind != JsonValueKind.Object)
            return null;

        var titleFa = GetString(brandEl, "title_fa");
        var titleEn = GetString(brandEl, "title_en");
        var name = titleFa ?? titleEn ?? GetString(brandEl, "title") ?? GetString(brandEl, "name");
        var logoUrl = CleanDigikalaImageUrl(ExtractDigikalaImageHolderUrl(brandEl, "logo"));

        return new ImportedBrandDto
        {
            Id = GetStringOrNumber(brandEl, "id"),
            Code = GetString(brandEl, "code"),
            TitleFa = titleFa,
            TitleEn = titleEn,
            Name = name,
            LogoUrl = string.IsNullOrWhiteSpace(logoUrl) ? null : logoUrl
        };
    }

    private static ImportedCategoryDto? ExtractDigikalaCategory(JsonElement product)
    {
        if (!product.TryGetProperty("category", out var catEl) || catEl.ValueKind != JsonValueKind.Object)
            return null;

        var titleFa = GetString(catEl, "title_fa");
        var titleEn = GetString(catEl, "title_en");
        var title = titleFa ?? titleEn ?? GetString(catEl, "title");

        return new ImportedCategoryDto
        {
            Id = GetStringOrNumber(catEl, "id"),
            Code = GetString(catEl, "code"),
            TitleFa = titleFa,
            TitleEn = titleEn,
            Title = title
        };
    }

    private static IReadOnlyList<ImportedBreadcrumbDto> ExtractDigikalaBreadcrumbs(JsonElement product, JsonElement dataObj)
    {
        var list = new List<ImportedBreadcrumbDto>();

        JsonElement bcArray = default;
        var hasArray =
            (product.TryGetProperty("breadcrumb", out bcArray) && bcArray.ValueKind == JsonValueKind.Array) ||
            (dataObj.TryGetProperty("breadcrumb", out bcArray) && bcArray.ValueKind == JsonValueKind.Array);

        if (!hasArray)
            return list;

        foreach (var item in bcArray.EnumerateArray())
        {
            if (item.ValueKind != JsonValueKind.Object)
                continue;

            var title = GetString(item, "title") ?? GetString(item, "title_fa");
            if (string.IsNullOrWhiteSpace(title))
                continue;

            string? url = null;
            if (item.TryGetProperty("url", out var urlEl))
            {
                url = urlEl.ValueKind == JsonValueKind.String
                    ? urlEl.GetString()
                    : GetString(urlEl, "uri") ?? GetString(urlEl, "url");
            }

            list.Add(new ImportedBreadcrumbDto
            {
                Title = title,
                Url = url
            });
        }

        return list;
    }

    private static IReadOnlyList<ImportedVariantDto> ExtractDigikalaVariants(
        JsonElement product,
        string? defaultVariantId,
        string? externalVariantId)
    {
        var list = new List<ImportedVariantDto>();
        var seenIds = new HashSet<string>(StringComparer.Ordinal);

        void TryAddVariant(JsonElement vEl)
        {
            if (vEl.ValueKind != JsonValueKind.Object)
                return;

            var id = GetStringOrNumber(vEl, "id");
            if (string.IsNullOrWhiteSpace(id) || !seenIds.Add(id))
                return;

            string? colorTitle = null;
            string? colorHex = null;
            if (vEl.TryGetProperty("color", out var colorEl) && colorEl.ValueKind == JsonValueKind.Object)
            {
                colorTitle = GetString(colorEl, "title") ?? GetString(colorEl, "title_fa");
                colorHex = GetString(colorEl, "hex_code");
            }

            string? sizeTitle = null;
            if (vEl.TryGetProperty("size", out var sizeEl) && sizeEl.ValueKind == JsonValueKind.Object)
            {
                sizeTitle = GetString(sizeEl, "title") ?? GetString(sizeEl, "title_fa");
            }

            string? warranty = null;
            if (vEl.TryGetProperty("warranty", out var warrantyEl) && warrantyEl.ValueKind == JsonValueKind.Object)
            {
                warranty = GetString(warrantyEl, "title_fa") ?? GetString(warrantyEl, "title");
            }

            string? sellerName = null;
            if (vEl.TryGetProperty("seller", out var sellerEl) && sellerEl.ValueKind == JsonValueKind.Object)
            {
                sellerName = GetString(sellerEl, "title") ?? GetString(sellerEl, "name");
            }

            decimal? sellingPrice = null;
            decimal? rrpPrice = null;
            int? discountPercent = null;
            string? currency = null;
            if (vEl.TryGetProperty("price", out var priceEl) && priceEl.ValueKind == JsonValueKind.Object)
            {
                sellingPrice = GetDecimal(priceEl, "selling_price");
                rrpPrice = GetDecimal(priceEl, "rrp_price");
                discountPercent = GetInt32(priceEl, "discount_percent");
                currency = GetString(priceEl, "currency");
            }

            list.Add(new ImportedVariantDto
            {
                Id = id,
                ColorTitle = colorTitle,
                ColorHex = colorHex,
                SizeTitle = sizeTitle,
                Warranty = warranty,
                SellerName = sellerName,
                Status = GetString(vEl, "status"),
                SellingPrice = sellingPrice,
                RrpPrice = rrpPrice,
                DiscountPercent = discountPercent,
                PriceCurrency = currency ?? (sellingPrice.HasValue ? "IRR" : null),
                IsDefault = string.Equals(id, defaultVariantId, StringComparison.Ordinal),
                IsSelected = !string.IsNullOrWhiteSpace(externalVariantId) &&
                             string.Equals(id, externalVariantId, StringComparison.Ordinal)
            });
        }

        if (product.TryGetProperty("variants", out var variantsEl) && variantsEl.ValueKind == JsonValueKind.Array)
        {
            foreach (var v in variantsEl.EnumerateArray())
                TryAddVariant(v);
        }

        if (product.TryGetProperty("default_variant", out var defaultVarEl) && defaultVarEl.ValueKind == JsonValueKind.Object)
            TryAddVariant(defaultVarEl);

        return list;
    }

    private static ImportedVariantDto? ResolveSelectedVariant(
        IReadOnlyList<ImportedVariantDto> variants,
        string? externalVariantId)
    {
        if (variants.Count == 0)
            return null;

        if (!string.IsNullOrWhiteSpace(externalVariantId))
        {
            var exact = variants.FirstOrDefault(v =>
                string.Equals(v.Id, externalVariantId, StringComparison.Ordinal));
            if (exact is not null)
                return exact;
        }

        return variants.FirstOrDefault(v => v.IsDefault) ?? variants[0];
    }

    private static IReadOnlyList<ImportedSpecificationGroupDto> ExtractDigikalaSpecifications(JsonElement product)
    {
        var groups = new List<ImportedSpecificationGroupDto>();

        if (product.TryGetProperty("specifications", out var specsEl) && specsEl.ValueKind == JsonValueKind.Array)
        {
            foreach (var groupEl in specsEl.EnumerateArray())
            {
                if (groupEl.ValueKind != JsonValueKind.Object)
                    continue;

                var groupTitle = GetString(groupEl, "title") ?? "مشخصات";
                var items = new List<ImportedSpecificationItemDto>();

                if (groupEl.TryGetProperty("attributes", out var attrsEl) && attrsEl.ValueKind == JsonValueKind.Array)
                {
                    foreach (var attrEl in attrsEl.EnumerateArray())
                    {
                        var attrTitle = GetString(attrEl, "title");
                        if (string.IsNullOrWhiteSpace(attrTitle))
                            continue;

                        var values = ExtractStringArrayOrSingle(attrEl, "values", "value");
                        if (values.Count > 0)
                        {
                            items.Add(new ImportedSpecificationItemDto
                            {
                                Title = attrTitle,
                                Values = values
                            });
                        }
                    }
                }

                if (items.Count > 0)
                {
                    groups.Add(new ImportedSpecificationGroupDto
                    {
                        Title = groupTitle,
                        Attributes = items
                    });
                }
            }
        }

        if (groups.Count == 0 &&
            product.TryGetProperty("review", out var reviewEl) &&
            reviewEl.ValueKind == JsonValueKind.Object &&
            reviewEl.TryGetProperty("attributes", out var reviewAttrs) &&
            reviewAttrs.ValueKind == JsonValueKind.Array)
        {
            var items = new List<ImportedSpecificationItemDto>();
            foreach (var attrEl in reviewAttrs.EnumerateArray())
            {
                var attrTitle = GetString(attrEl, "title");
                var values = ExtractStringArrayOrSingle(attrEl, "values", "value");
                if (!string.IsNullOrWhiteSpace(attrTitle) && values.Count > 0)
                {
                    items.Add(new ImportedSpecificationItemDto
                    {
                        Title = attrTitle,
                        Values = values
                    });
                }
            }

            if (items.Count > 0)
            {
                groups.Add(new ImportedSpecificationGroupDto
                {
                    Title = "مشخصات کلیدی",
                    Attributes = items
                });
            }
        }

        return groups;
    }

    private static (
        string? Description,
        string? ShortReview,
        ImportedExpertReviewsDto? ExpertReviews,
        IReadOnlyList<string> ReviewImageUrls)
        ExtractDigikalaReviews(JsonElement product, JsonElement dataObj)
    {
        var hasReview = product.TryGetProperty("review", out var reviewEl) && reviewEl.ValueKind == JsonValueKind.Object;
        var hasExpert = product.TryGetProperty("expert_reviews", out var expertEl) && expertEl.ValueKind == JsonValueKind.Object;

        var description = FirstNonEmpty(
            hasReview ? GetString(reviewEl, "description") : null,
            hasExpert ? GetString(expertEl, "description") : null,
            GetString(product, "description"),
            dataObj.TryGetProperty("seo", out var seoEl) && seoEl.ValueKind == JsonValueKind.Object
                ? GetString(seoEl, "description")
                : null);

        var shortReview = FirstNonEmpty(
            hasExpert ? GetString(expertEl, "short_review") : null,
            hasReview ? GetString(reviewEl, "short_review") : null);

        var advantages = new List<string>();
        var disadvantages = new List<string>();

        if (hasExpert && expertEl.TryGetProperty("technical_properties", out var techProps) && techProps.ValueKind == JsonValueKind.Object)
        {
            advantages.AddRange(ExtractStringArrayOrSingle(techProps, "advantages", null));
            disadvantages.AddRange(ExtractStringArrayOrSingle(techProps, "disadvantages", null));
        }

        if (product.TryGetProperty("pros_and_cons", out var prosCons) && prosCons.ValueKind == JsonValueKind.Object)
        {
            if (advantages.Count == 0)
                advantages.AddRange(ExtractStringArrayOrSingle(prosCons, "advantages", null));
            if (disadvantages.Count == 0)
                disadvantages.AddRange(ExtractStringArrayOrSingle(prosCons, "disadvantages", null));
        }

        var sections = new List<ImportedReviewSectionDto>();
        var allReviewImages = new List<string>();

        void CollectSectionsFrom(JsonElement sourceObj)
        {
            if (!sourceObj.TryGetProperty("review_sections", out var sectionsArray) ||
                sectionsArray.ValueKind != JsonValueKind.Array)
            {
                return;
            }

            foreach (var secEl in sectionsArray.EnumerateArray())
            {
                if (secEl.ValueKind != JsonValueKind.Object)
                    continue;

                var sectionTitle = GetString(secEl, "title");
                if (secEl.TryGetProperty("sections", out var nested) && nested.ValueKind == JsonValueKind.Array)
                {
                    foreach (var sub in nested.EnumerateArray())
                    {
                        var dto = ParseSingleReviewSection(sub, sectionTitle, allReviewImages);
                        if (dto is not null)
                            sections.Add(dto);
                    }
                }
                else
                {
                    var dto = ParseSingleReviewSection(secEl, sectionTitle, allReviewImages);
                    if (dto is not null)
                        sections.Add(dto);
                }
            }
        }

        if (hasExpert)
            CollectSectionsFrom(expertEl);
        if (sections.Count == 0 && hasReview)
            CollectSectionsFrom(reviewEl);

        ImportedExpertReviewsDto? expertReviews = null;
        if (!string.IsNullOrWhiteSpace(description) ||
            !string.IsNullOrWhiteSpace(shortReview) ||
            advantages.Count > 0 ||
            disadvantages.Count > 0 ||
            sections.Count > 0)
        {
            expertReviews = new ImportedExpertReviewsDto
            {
                Description = description,
                ShortReview = shortReview,
                Advantages = advantages,
                Disadvantages = disadvantages,
                Sections = sections
            };
        }

        return (description, shortReview, expertReviews, allReviewImages);
    }

    private static ImportedReviewSectionDto? ParseSingleReviewSection(
        JsonElement secEl,
        string? fallbackTitle,
        List<string> allReviewImages)
    {
        if (secEl.ValueKind != JsonValueKind.Object)
            return null;

        var title = GetString(secEl, "title") ?? fallbackTitle;
        var template = GetString(secEl, "template");
        var text = GetString(secEl, "text");
        var images = new List<string>();

        var directImg = CleanDigikalaImageUrl(ExtractDigikalaImageHolderUrl(secEl, "image"));
        if (!string.IsNullOrWhiteSpace(directImg))
            AddUniqueUrl(images, directImg);

        if (!string.IsNullOrWhiteSpace(text))
        {
            foreach (Match imgMatch in HtmlImgSrcRegex.Matches(text))
            {
                var src = CleanDigikalaImageUrl(imgMatch.Groups["src"].Value);
                if (!string.IsNullOrWhiteSpace(src))
                    AddUniqueUrl(images, src);
            }
        }

        foreach (var img in images)
            AddUniqueUrl(allReviewImages, img);

        if (string.IsNullOrWhiteSpace(title) && string.IsNullOrWhiteSpace(text) && images.Count == 0)
            return null;

        return new ImportedReviewSectionDto
        {
            Title = title,
            Template = template,
            Text = text,
            ImageUrls = images
        };
    }

    private static ImportedDimensionsDto? ExtractDigikalaDimensions(
        JsonElement product,
        IReadOnlyList<ImportedSpecificationGroupDto> specifications)
    {
        decimal? length = null;
        decimal? width = null;
        decimal? height = null;
        decimal? weight = null;
        string? dimensionUnit = null;
        string? weightUnit = null;
        string? rawDimensionsText = null;
        string? rawWeightText = null;

        if (product.TryGetProperty("dimensions", out var dimEl) && dimEl.ValueKind == JsonValueKind.Object)
        {
            length = GetDecimal(dimEl, "length");
            width = GetDecimal(dimEl, "width");
            height = GetDecimal(dimEl, "height");
            weight = GetDecimal(dimEl, "weight");
            dimensionUnit = GetString(dimEl, "dimension_unit") ?? GetString(dimEl, "unit");
            weightUnit = GetString(dimEl, "weight_unit");
        }

        foreach (var group in specifications)
        {
            foreach (var attr in group.Attributes)
            {
                var joined = string.Join(" ", attr.Values).Trim();
                if (string.IsNullOrWhiteSpace(joined))
                    continue;

                var normalizedTitle = NormalizePersianDigits(attr.Title).Trim();
                var normalizedVal = NormalizePersianDigits(joined);

                if (normalizedTitle.Contains("ابعاد", StringComparison.Ordinal) ||
                    normalizedTitle.Contains("dimension", StringComparison.OrdinalIgnoreCase))
                {
                    rawDimensionsText ??= joined;
                    var m = DimensionsTripletRegex.Match(normalizedVal);
                    if (m.Success)
                    {
                        length ??= ParseInvariantDecimal(m.Groups["d1"].Value);
                        width ??= ParseInvariantDecimal(m.Groups["d2"].Value);
                        if (m.Groups["d3"].Success)
                            height ??= ParseInvariantDecimal(m.Groups["d3"].Value);
                    }

                    dimensionUnit ??= DetectDimensionUnit(normalizedVal) ?? DetectDimensionUnit(normalizedTitle);
                }
                else if (normalizedTitle.Contains("وزن", StringComparison.Ordinal) ||
                         normalizedTitle.Contains("weight", StringComparison.OrdinalIgnoreCase))
                {
                    rawWeightText ??= joined;
                    var m = FirstDecimalRegex.Match(normalizedVal);
                    if (m.Success)
                        weight ??= ParseInvariantDecimal(m.Groups["num"].Value);
                    weightUnit ??= DetectWeightUnit(normalizedVal) ?? DetectWeightUnit(normalizedTitle);
                }
                else if (normalizedTitle is "طول" or "length" && length is null)
                {
                    var m = FirstDecimalRegex.Match(normalizedVal);
                    if (m.Success)
                        length = ParseInvariantDecimal(m.Groups["num"].Value);
                    dimensionUnit ??= DetectDimensionUnit(normalizedVal) ?? DetectDimensionUnit(normalizedTitle);
                }
                else if (normalizedTitle is "عرض" or "width" && width is null)
                {
                    var m = FirstDecimalRegex.Match(normalizedVal);
                    if (m.Success)
                        width = ParseInvariantDecimal(m.Groups["num"].Value);
                    dimensionUnit ??= DetectDimensionUnit(normalizedVal) ?? DetectDimensionUnit(normalizedTitle);
                }
                else if (normalizedTitle is "ارتفاع" or "ضخامت" or "height" && height is null)
                {
                    var m = FirstDecimalRegex.Match(normalizedVal);
                    if (m.Success)
                        height = ParseInvariantDecimal(m.Groups["num"].Value);
                    dimensionUnit ??= DetectDimensionUnit(normalizedVal) ?? DetectDimensionUnit(normalizedTitle);
                }
            }
        }

        if (!length.HasValue && !width.HasValue && !height.HasValue && !weight.HasValue &&
            string.IsNullOrWhiteSpace(rawDimensionsText) && string.IsNullOrWhiteSpace(rawWeightText))
        {
            return null;
        }

        return new ImportedDimensionsDto
        {
            Length = length,
            Width = width,
            Height = height,
            Weight = weight,
            DimensionUnit = dimensionUnit,
            WeightUnit = weightUnit,
            RawDimensionsText = rawDimensionsText,
            RawWeightText = rawWeightText
        };
    }

    private static (string? MainImage, IReadOnlyList<string> GalleryImages) ExtractDigikalaImages(JsonElement product)
    {
        var gallery = new List<string>();
        string? mainImage = null;

        if (!product.TryGetProperty("images", out var imagesEl) || imagesEl.ValueKind != JsonValueKind.Object)
            return (null, gallery);

        var rawMain = ExtractDigikalaImageHolderUrl(imagesEl, "main");
        var cleanedMain = CleanDigikalaImageUrl(rawMain);
        if (!string.IsNullOrWhiteSpace(cleanedMain))
        {
            mainImage = cleanedMain;
            AddUniqueUrl(gallery, cleanedMain);
        }

        if (imagesEl.TryGetProperty("list", out var listEl) && listEl.ValueKind == JsonValueKind.Array)
        {
            foreach (var item in listEl.EnumerateArray())
            {
                var itemUrl = CleanDigikalaImageUrl(ExtractImageUrlFromNode(item));
                if (!string.IsNullOrWhiteSpace(itemUrl))
                    AddUniqueUrl(gallery, itemUrl);
            }
        }

        mainImage ??= gallery.FirstOrDefault();
        return (mainImage, gallery);
    }

    private static NormalizedImportedProductDto ExtractFromNormalizedObject(
        JsonElement obj,
        string? externalProductId,
        string? externalVariantId)
    {
        var id = GetStringOrNumber(obj, "externalProductId") ?? GetStringOrNumber(obj, "id") ?? externalProductId;
        var titleFa = FirstNonEmpty(GetString(obj, "titleFa"), GetString(obj, "title_fa"), GetString(obj, "title"), GetString(obj, "name"));
        var titleEn = FirstNonEmpty(GetString(obj, "titleEn"), GetString(obj, "title_en"));

        ImportedBrandDto? brand = null;
        if (obj.TryGetProperty("brand", out var brandEl))
        {
            if (brandEl.ValueKind == JsonValueKind.String)
            {
                var bName = brandEl.GetString();
                brand = new ImportedBrandDto { Name = bName, TitleFa = bName };
            }
            else if (brandEl.ValueKind == JsonValueKind.Object)
            {
                var bFa = GetString(brandEl, "titleFa") ?? GetString(brandEl, "title_fa");
                var bEn = GetString(brandEl, "titleEn") ?? GetString(brandEl, "title_en");
                var bName = GetString(brandEl, "name") ?? bFa ?? bEn;
                var bLogo = CleanDigikalaImageUrl(
                    GetString(brandEl, "logoUrl") ??
                    GetString(brandEl, "logo_url") ??
                    ExtractDigikalaImageHolderUrl(brandEl, "logo"));
                brand = new ImportedBrandDto
                {
                    Id = GetStringOrNumber(brandEl, "id"),
                    Code = GetString(brandEl, "code"),
                    TitleFa = bFa,
                    TitleEn = bEn,
                    Name = bName,
                    LogoUrl = string.IsNullOrWhiteSpace(bLogo) ? null : bLogo
                };
            }
        }

        ImportedCategoryDto? category = null;
        if (obj.TryGetProperty("category", out var catEl))
        {
            if (catEl.ValueKind == JsonValueKind.String)
            {
                var cName = catEl.GetString();
                category = new ImportedCategoryDto { Title = cName, TitleFa = cName };
            }
            else if (catEl.ValueKind == JsonValueKind.Object)
            {
                var cFa = GetString(catEl, "titleFa") ?? GetString(catEl, "title_fa");
                var cEn = GetString(catEl, "titleEn") ?? GetString(catEl, "title_en");
                category = new ImportedCategoryDto
                {
                    Id = GetStringOrNumber(catEl, "id"),
                    Code = GetString(catEl, "code"),
                    TitleFa = cFa,
                    TitleEn = cEn,
                    Title = GetString(catEl, "title") ?? GetString(catEl, "name") ?? cFa ?? cEn
                };
            }
        }

        var breadcrumbs = new List<ImportedBreadcrumbDto>();
        if (obj.TryGetProperty("breadcrumbs", out var bcEl) && bcEl.ValueKind == JsonValueKind.Array)
        {
            foreach (var item in bcEl.EnumerateArray())
            {
                if (item.ValueKind == JsonValueKind.String && !string.IsNullOrWhiteSpace(item.GetString()))
                {
                    breadcrumbs.Add(new ImportedBreadcrumbDto { Title = item.GetString()! });
                }
                else if (item.ValueKind == JsonValueKind.Object)
                {
                    var t = GetString(item, "title") ?? GetString(item, "name");
                    if (!string.IsNullOrWhiteSpace(t))
                        breadcrumbs.Add(new ImportedBreadcrumbDto { Title = t, Url = GetString(item, "url") });
                }
            }
        }

        var variants = new List<ImportedVariantDto>();
        if (obj.TryGetProperty("variants", out var variantsEl) && variantsEl.ValueKind == JsonValueKind.Array)
        {
            var idx = 0;
            foreach (var v in variantsEl.EnumerateArray())
            {
                if (v.ValueKind != JsonValueKind.Object)
                    continue;

                var vId = GetStringOrNumber(v, "id") ?? GetStringOrNumber(v, "variantId") ?? (++idx).ToString(CultureInfo.InvariantCulture);
                variants.Add(new ImportedVariantDto
                {
                    Id = vId,
                    ColorTitle = GetString(v, "colorTitle") ?? GetString(v, "color"),
                    ColorHex = GetString(v, "colorHex"),
                    SizeTitle = GetString(v, "sizeTitle") ?? GetString(v, "size"),
                    Warranty = GetString(v, "warranty"),
                    SellerName = GetString(v, "sellerName") ?? GetString(v, "seller"),
                    Status = GetString(v, "status"),
                    SellingPrice = GetDecimal(v, "sellingPrice") ?? GetDecimal(v, "price"),
                    RrpPrice = GetDecimal(v, "rrpPrice") ?? GetDecimal(v, "originalPrice"),
                    DiscountPercent = GetInt32(v, "discountPercent"),
                    PriceCurrency = GetString(v, "priceCurrency") ?? GetString(v, "currency"),
                    IsDefault = GetBool(v, "isDefault") ?? false,
                    IsSelected = !string.IsNullOrWhiteSpace(externalVariantId) &&
                                 string.Equals(vId, externalVariantId, StringComparison.Ordinal)
                });
            }
        }

        var selectedVariant = ResolveSelectedVariant(variants, externalVariantId);

        var specifications = new List<ImportedSpecificationGroupDto>();
        if (obj.TryGetProperty("specifications", out var specsEl) && specsEl.ValueKind == JsonValueKind.Array)
        {
            foreach (var g in specsEl.EnumerateArray())
            {
                if (g.ValueKind != JsonValueKind.Object)
                    continue;

                var gTitle = GetString(g, "title") ?? "مشخصات";
                var attrs = new List<ImportedSpecificationItemDto>();
                if (g.TryGetProperty("attributes", out var aEl) && aEl.ValueKind == JsonValueKind.Array)
                {
                    foreach (var a in aEl.EnumerateArray())
                    {
                        var aTitle = GetString(a, "title") ?? GetString(a, "name");
                        var vals = ExtractStringArrayOrSingle(a, "values", "value");
                        if (!string.IsNullOrWhiteSpace(aTitle) && vals.Count > 0)
                            attrs.Add(new ImportedSpecificationItemDto { Title = aTitle, Values = vals });
                    }
                }
                else
                {
                    var directVals = ExtractStringArrayOrSingle(g, "values", "value");
                    if (directVals.Count > 0)
                        attrs.Add(new ImportedSpecificationItemDto { Title = gTitle, Values = directVals });
                }

                if (attrs.Count > 0)
                    specifications.Add(new ImportedSpecificationGroupDto { Title = gTitle, Attributes = attrs });
            }
        }

        var description = GetString(obj, "description");
        var shortReview = GetString(obj, "shortReview");

        ImportedExpertReviewsDto? expertReviews = null;
        if (obj.TryGetProperty("expertReviews", out var expEl) && expEl.ValueKind == JsonValueKind.Object)
        {
            var expDesc = GetString(expEl, "description") ?? description;
            var expShort = GetString(expEl, "shortReview") ?? shortReview;
            var adv = ExtractStringArrayOrSingle(expEl, "advantages", null);
            var dis = ExtractStringArrayOrSingle(expEl, "disadvantages", null);
            var secs = new List<ImportedReviewSectionDto>();
            if (expEl.TryGetProperty("sections", out var secsEl) && secsEl.ValueKind == JsonValueKind.Array)
            {
                foreach (var s in secsEl.EnumerateArray())
                {
                    var imgs = ExtractStringArrayOrSingle(s, "imageUrls", "imageUrl")
                        .Select(CleanDigikalaImageUrl)
                        .Where(u => !string.IsNullOrWhiteSpace(u))
                        .ToArray();
                    secs.Add(new ImportedReviewSectionDto
                    {
                        Title = GetString(s, "title"),
                        Template = GetString(s, "template"),
                        Text = GetString(s, "text"),
                        ImageUrls = imgs
                    });
                }
            }

            expertReviews = new ImportedExpertReviewsDto
            {
                Description = expDesc,
                ShortReview = expShort,
                Advantages = adv,
                Disadvantages = dis,
                Sections = secs
            };
        }

        ImportedDimensionsDto? dimensions = null;
        if (obj.TryGetProperty("dimensions", out var dimEl) && dimEl.ValueKind == JsonValueKind.Object)
        {
            dimensions = new ImportedDimensionsDto
            {
                Length = GetDecimal(dimEl, "length"),
                Width = GetDecimal(dimEl, "width"),
                Height = GetDecimal(dimEl, "height"),
                Weight = GetDecimal(dimEl, "weight"),
                DimensionUnit = GetString(dimEl, "dimensionUnit") ?? GetString(dimEl, "unit"),
                WeightUnit = GetString(dimEl, "weightUnit"),
                RawDimensionsText = GetString(dimEl, "rawDimensionsText"),
                RawWeightText = GetString(dimEl, "rawWeightText")
            };
        }

        var gallery = new List<string>();
        foreach (var rawImg in ExtractStringArrayOrSingle(obj, "galleryImages", null)
                     .Concat(ExtractStringArrayOrSingle(obj, "images", null)))
        {
            var cleaned = CleanDigikalaImageUrl(rawImg);
            if (!string.IsNullOrWhiteSpace(cleaned))
                AddUniqueUrl(gallery, cleaned);
        }

        var mainImg = CleanDigikalaImageUrl(GetString(obj, "mainImageUrl") ?? GetString(obj, "image"));
        if (!string.IsNullOrWhiteSpace(mainImg) && !gallery.Contains(mainImg, StringComparer.OrdinalIgnoreCase))
            gallery.Insert(0, mainImg);

        mainImg = string.IsNullOrWhiteSpace(mainImg) ? gallery.FirstOrDefault() : mainImg;

        var reviewImgs = expertReviews?.Sections
            .SelectMany(s => s.ImageUrls)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray() ?? Array.Empty<string>();

        return new NormalizedImportedProductDto
        {
            ExternalProductId = id,
            SelectedVariantId = selectedVariant?.Id ?? externalVariantId,
            TitleFa = titleFa,
            TitleEn = titleEn,
            Brand = brand,
            Category = category,
            Breadcrumbs = breadcrumbs,
            Variants = variants,
            SelectedVariant = selectedVariant,
            Specifications = specifications,
            Description = description,
            ShortReview = shortReview,
            ExpertReviews = expertReviews,
            Dimensions = dimensions,
            MainImageUrl = mainImg,
            GalleryImages = gallery,
            ReviewImageUrls = reviewImgs
        };
    }

    private static string? ExtractDigikalaImageHolderUrl(JsonElement parent, string propertyName)
    {
        if (!parent.TryGetProperty(propertyName, out var el))
            return null;

        return ExtractImageUrlFromNode(el);
    }

    private static string? ExtractImageUrlFromNode(JsonElement el)
    {
        if (el.ValueKind == JsonValueKind.String)
            return el.GetString();

        if (el.ValueKind != JsonValueKind.Object)
            return null;

        foreach (var key in new[] { "url", "webp_url" })
        {
            if (el.TryGetProperty(key, out var urlProp))
            {
                if (urlProp.ValueKind == JsonValueKind.String)
                    return urlProp.GetString();

                if (urlProp.ValueKind == JsonValueKind.Array)
                {
                    foreach (var item in urlProp.EnumerateArray())
                    {
                        if (item.ValueKind == JsonValueKind.String && !string.IsNullOrWhiteSpace(item.GetString()))
                            return item.GetString();
                    }
                }
            }
        }

        return null;
    }

    private static List<string> ExtractStringArrayOrSingle(JsonElement obj, string arrayKey, string? fallbackSingleKey)
    {
        var results = new List<string>();
        if (obj.TryGetProperty(arrayKey, out var el))
        {
            if (el.ValueKind == JsonValueKind.Array)
            {
                foreach (var item in el.EnumerateArray())
                {
                    var text = ElementToString(item);
                    if (!string.IsNullOrWhiteSpace(text))
                        results.Add(text);
                }
            }
            else
            {
                var single = ElementToString(el);
                if (!string.IsNullOrWhiteSpace(single))
                    results.Add(single);
            }
        }
        else if (!string.IsNullOrWhiteSpace(fallbackSingleKey) && obj.TryGetProperty(fallbackSingleKey, out var fallbackEl))
        {
            var single = ElementToString(fallbackEl);
            if (!string.IsNullOrWhiteSpace(single))
                results.Add(single);
        }

        return results;
    }

    private static void AddUniqueUrl(List<string> list, string url)
    {
        if (!list.Contains(url, StringComparer.OrdinalIgnoreCase))
            list.Add(url);
    }

    private static string? GetString(JsonElement obj, string key)
    {
        if (!obj.TryGetProperty(key, out var el) || el.ValueKind != JsonValueKind.String)
            return null;

        var s = el.GetString();
        return string.IsNullOrWhiteSpace(s) ? null : s.Trim();
    }

    private static string? GetStringOrNumber(JsonElement obj, string key)
    {
        if (!obj.TryGetProperty(key, out var el))
            return null;

        return ElementToString(el);
    }

    private static string? ElementToString(JsonElement el) =>
        el.ValueKind switch
        {
            JsonValueKind.String => string.IsNullOrWhiteSpace(el.GetString()) ? null : el.GetString()!.Trim(),
            JsonValueKind.Number => el.GetRawText(),
            JsonValueKind.True => "true",
            JsonValueKind.False => "false",
            _ => null
        };

    private static decimal? GetDecimal(JsonElement obj, string key)
    {
        if (!obj.TryGetProperty(key, out var el))
            return null;

        if (el.ValueKind == JsonValueKind.Number && el.TryGetDecimal(out var dec))
            return dec;

        if (el.ValueKind == JsonValueKind.String)
            return ParseInvariantDecimal(NormalizePersianDigits(el.GetString() ?? string.Empty));

        return null;
    }

    private static int? GetInt32(JsonElement obj, string key)
    {
        if (!obj.TryGetProperty(key, out var el))
            return null;

        if (el.ValueKind == JsonValueKind.Number && el.TryGetInt32(out var val))
            return val;

        if (el.ValueKind == JsonValueKind.String &&
            int.TryParse(NormalizePersianDigits(el.GetString() ?? string.Empty), NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsed))
        {
            return parsed;
        }

        return null;
    }

    private static bool? GetBool(JsonElement obj, string key)
    {
        if (!obj.TryGetProperty(key, out var el))
            return null;

        return el.ValueKind switch
        {
            JsonValueKind.True => true,
            JsonValueKind.False => false,
            _ => null
        };
    }

    private static string? FirstNonEmpty(params string?[] candidates)
    {
        foreach (var candidate in candidates)
        {
            if (!string.IsNullOrWhiteSpace(candidate))
                return candidate.Trim();
        }

        return null;
    }

    private static string NormalizePersianDigits(string input)
    {
        if (string.IsNullOrEmpty(input))
            return string.Empty;

        var chars = input.ToCharArray();
        for (var i = 0; i < chars.Length; i++)
        {
            chars[i] = chars[i] switch
            {
                >= '۰' and <= '۹' => (char)('0' + (chars[i] - '۰')),
                >= '٠' and <= '٩' => (char)('0' + (chars[i] - '٠')),
                '٫' => '.',
                _ => chars[i]
            };
        }

        return new string(chars);
    }

    private static decimal? ParseInvariantDecimal(string text) =>
        decimal.TryParse(text, NumberStyles.Number, CultureInfo.InvariantCulture, out var value)
            ? value
            : null;

    private static string? DetectDimensionUnit(string text)
    {
        if (text.Contains("میلی", StringComparison.Ordinal) || Regex.IsMatch(text, @"\bmm\b", RegexOptions.IgnoreCase))
            return "mm";
        if (text.Contains("سانتی", StringComparison.Ordinal) || Regex.IsMatch(text, @"\bcm\b", RegexOptions.IgnoreCase))
            return "cm";
        if (text.Contains("متر", StringComparison.Ordinal) || Regex.IsMatch(text, @"\bm\b", RegexOptions.IgnoreCase))
            return "m";
        return null;
    }

    private static string? DetectWeightUnit(string text)
    {
        if (text.Contains("کیلوگرم", StringComparison.Ordinal) || Regex.IsMatch(text, @"\bkg\b", RegexOptions.IgnoreCase))
            return "kg";
        if (text.Contains("گرم", StringComparison.Ordinal) || Regex.IsMatch(text, @"\bg\b", RegexOptions.IgnoreCase))
            return "g";
        return null;
    }
}
