
var builder = WebApplication.CreateBuilder(args);

var keysDirectory = new DirectoryInfo(Path.Combine(builder.Environment.ContentRootPath, "App_Data", "Keys"));
builder.Services.AddDataProtection()
    .PersistKeysToFileSystem(keysDirectory);
builder.Services.AddProblemDetails();

// Add services to the container.
builder.Services.AddApplicationServices(builder.Configuration);

builder.Services
    .AddControllers()
    .ConfigureApiBehaviorOptions(options =>
    {
        options.InvalidModelStateResponseFactory = context =>
        {
            var errors = context.ModelState
                .Where(entry => entry.Value?.Errors.Count > 0)
                .ToDictionary(
                    entry => entry.Key,
                    entry => entry.Value!.Errors
                        .Select(error => string.IsNullOrWhiteSpace(error.ErrorMessage)
                            ? "The input was not valid."
                            : error.ErrorMessage)
                        .ToArray());

            var response = new ApiErrorResponse
            {
                StatusCode = StatusCodes.Status400BadRequest,
                ErrorCode = ErrorCodes.ValidationFailed,
                Message = "The request contains validation errors.",
                Details = "One or more request fields failed validation.",
                TraceId = context.HttpContext.TraceIdentifier,
                Path = context.HttpContext.Request.Path,
                Errors = errors
            };

            return new BadRequestObjectResult(response);
        };
    })
    .AddJsonOptions(options =>
    {
        options.JsonSerializerOptions.PropertyNamingPolicy = JsonNamingPolicy.CamelCase;
        options.JsonSerializerOptions.Converters.Add(new System.Text.Json.Serialization.JsonStringEnumConverter());
        options.JsonSerializerOptions.Converters.Add(new NullableDateTimeJsonConverter());
    });

builder.Services.AddRouting(options =>
{
    options.LowercaseUrls = true;
    options.LowercaseQueryStrings = false;
});

builder.Services.AddMemoryCache();

builder.Services.AddResponseCompression(options =>
{
    options.EnableForHttps = true;
    options.Providers.Add<Microsoft.AspNetCore.ResponseCompression.BrotliCompressionProvider>();
    options.Providers.Add<Microsoft.AspNetCore.ResponseCompression.GzipCompressionProvider>();
    options.MimeTypes = Microsoft.AspNetCore.ResponseCompression.ResponseCompressionDefaults.MimeTypes.Concat(new[]
    {
        "application/json",
        "application/problem+json",
        "image/svg+xml"
    });
});

builder.Services.Configure<Microsoft.AspNetCore.ResponseCompression.BrotliCompressionProviderOptions>(options =>
{
    options.Level = System.IO.Compression.CompressionLevel.Fastest;
});

builder.Services.Configure<Microsoft.AspNetCore.ResponseCompression.GzipCompressionProviderOptions>(options =>
{
    options.Level = System.IO.Compression.CompressionLevel.Fastest;
});

// Per-IP / per-session sliding-window rate limiter protecting non-blocking activity batch ingestion
builder.Services.AddRateLimiter(options =>
{
    options.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
    options.OnRejected = async (context, cancellationToken) =>
    {
        context.HttpContext.Response.StatusCode = StatusCodes.Status429TooManyRequests;
        context.HttpContext.Response.Headers.RetryAfter = "60";
        context.HttpContext.Response.ContentType = "application/json";

        var isProductImportEndpoint = context.HttpContext.Request.Path.StartsWithSegments(
            "/api/product/import-from-url",
            StringComparison.OrdinalIgnoreCase) ||
            context.HttpContext.Request.Path.StartsWithSegments(
            "/api/products/import-from-url",
            StringComparison.OrdinalIgnoreCase);

        var response = new ApiErrorResponse
        {
            StatusCode = StatusCodes.Status429TooManyRequests,
            ErrorCode = ErrorCodes.BadRequest,
            Message = isProductImportEndpoint
                ? "تعداد درخواست‌های واکشی محصول از لینک بیش از حد مجاز است (حداکثر ۱۵ درخواست در دقیقه). لطفاً کمی صبر کرده و دوباره تلاش نمایید."
                : "Too many activity batch requests. Please retry shortly.",
            TraceId = context.HttpContext.TraceIdentifier,
            Path = context.HttpContext.Request.Path
        };

        await context.HttpContext.Response.WriteAsync(
            JsonSerializer.Serialize(response, new JsonSerializerOptions(JsonSerializerDefaults.Web)),
            cancellationToken);
    };

    options.AddPolicy("ActivityBatchPolicy", httpContext =>
    {
        var remoteIp = Application.Common.ClientIpResolver.Resolve(httpContext) ?? "unknown";
        var sessionHeader = httpContext.Request.Headers["X-Activity-Session"].FirstOrDefault();
        var partitionKey = string.IsNullOrWhiteSpace(sessionHeader)
            ? remoteIp
            : $"{remoteIp}:{sessionHeader}";

        return System.Threading.RateLimiting.RateLimitPartition.GetSlidingWindowLimiter(
            partitionKey,
            _ => new System.Threading.RateLimiting.SlidingWindowRateLimiterOptions
            {
                PermitLimit = builder.Configuration.GetValue<int?>("ActivityTracking:RateLimitPerMinute") ?? 30,
                Window = TimeSpan.FromMinutes(1),
                SegmentsPerWindow = 6,
                QueueProcessingOrder = System.Threading.RateLimiting.QueueProcessingOrder.OldestFirst,
                QueueLimit = 0,
                AutoReplenishment = true
            });
    });

    options.AddPolicy("ProductUrlImportPolicy", httpContext =>
    {
        var userId = httpContext.User?.FindFirst(System.Security.Claims.ClaimTypes.NameIdentifier)?.Value
                     ?? httpContext.User?.FindFirst("sub")?.Value;
        var partitionKey = !string.IsNullOrWhiteSpace(userId)
            ? $"user:{userId.Trim()}"
            : $"ip:{httpContext.Connection.RemoteIpAddress?.ToString() ?? "unknown"}";

        return System.Threading.RateLimiting.RateLimitPartition.GetSlidingWindowLimiter(
            partitionKey,
            _ => new System.Threading.RateLimiting.SlidingWindowRateLimiterOptions
            {
                PermitLimit = builder.Configuration.GetValue<int?>("CatalogImport:RateLimitPerMinute") ?? 15,
                Window = TimeSpan.FromMinutes(1),
                SegmentsPerWindow = 6,
                QueueProcessingOrder = System.Threading.RateLimiting.QueueProcessingOrder.OldestFirst,
                QueueLimit = 0,
                AutoReplenishment = true
            });
    });

    options.AddPolicy("DiscountCalculatePolicy", httpContext =>
    {
        var userId = httpContext.User?.FindFirst(System.Security.Claims.ClaimTypes.NameIdentifier)?.Value
                     ?? httpContext.User?.FindFirst("sub")?.Value;
        var partitionKey = !string.IsNullOrWhiteSpace(userId)
            ? $"user:{userId.Trim()}"
            : $"ip:{httpContext.Connection.RemoteIpAddress?.ToString() ?? "unknown"}";

        return System.Threading.RateLimiting.RateLimitPartition.GetSlidingWindowLimiter(
            partitionKey,
            _ => new System.Threading.RateLimiting.SlidingWindowRateLimiterOptions
            {
                PermitLimit = builder.Configuration.GetValue<int?>("Promotions:CalculateRateLimitPerMinute") ?? 30,
                Window = TimeSpan.FromMinutes(1),
                SegmentsPerWindow = 6,
                QueueProcessingOrder = System.Threading.RateLimiting.QueueProcessingOrder.OldestFirst,
                QueueLimit = 0,
                AutoReplenishment = true
            });
    });
});

// Add CORS configuration supporting both bazarazad.shop and bzarazad.shop domains
builder.Services.AddCors(options =>
{
    options.AddPolicy("AllowSpecificOrigins", policy =>
    {
        policy.WithOrigins(
                "https://bazarazad.shop",
                "https://www.bazarazad.shop",
                "https://api.bazarazad.shop",
                "https://admin.bazarazad.shop",
                "https://panel.bazarazad.shop",
                "http://localhost:8080",
                "http://localhost:8081"
            )
            .AllowAnyMethod()
            .AllowAnyHeader()
            .WithExposedHeaders("Server-Timing", "ETag")
            .AllowCredentials();
    });
});

builder.Services.Configure<ForwardedHeadersOptions>(options =>
{
    options.ForwardedHeaders =
        ForwardedHeaders.XForwardedFor |
        ForwardedHeaders.XForwardedProto;
    options.ForwardLimit = builder.Configuration.GetValue<int?>("Networking:ForwardLimit") ?? 2;

    var configuredProxies = builder.Configuration.GetSection("Networking:KnownProxies").Get<string[]>() ?? Array.Empty<string>();
    var configuredNetworks = builder.Configuration.GetSection("Networking:KnownNetworks").Get<string[]>() ?? Array.Empty<string>();
    var trustReverseProxyHeaders = builder.Configuration.GetValue<bool?>("Networking:TrustReverseProxyHeaders") ?? true;

    var hasExplicitRules = false;
    foreach (var proxyEntry in configuredProxies)
    {
        foreach (var token in proxyEntry.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            if (Application.Common.ClientIpResolver.TryParseIp(token, out var proxyIp))
            {
                options.KnownProxies.Add(proxyIp);
                hasExplicitRules = true;
            }
        }
    }

    foreach (var networkEntry in configuredNetworks)
    {
        foreach (var token in networkEntry.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            if (System.Net.IPNetwork.TryParse(token, out var ipNetwork))
            {
                options.KnownIPNetworks.Add(ipNetwork);
                hasExplicitRules = true;
            }
        }
    }

    if (trustReverseProxyHeaders && !hasExplicitRules)
    {
        // Clear default loopback-only restrictions inside Docker/Nginx/ArvanCloud/Cloudflare container deployments.
        options.KnownProxies.Clear();
        options.KnownIPNetworks.Clear();
    }
    else if (!options.KnownProxies.Contains(IPAddress.Loopback))
    {
        options.KnownProxies.Add(IPAddress.Loopback);
    }
});

var jwtKey = builder.Configuration["Jwt:Key"];
var jwtKeyBytes = string.IsNullOrEmpty(jwtKey) ? Array.Empty<byte>() : Encoding.UTF8.GetBytes(jwtKey);
if (builder.Environment.IsProduction() && jwtKeyBytes.Length < 32)
{
    throw new InvalidOperationException(
        "CRITICAL SECURITY CONFIGURATION ERROR: Jwt__Key must be configured and at least 32 UTF-8 bytes long in Production.");
}
if (jwtKeyBytes.Length == 0)
{
    throw new InvalidOperationException(
        "Jwt:Key is not configured. Set the Jwt__Key environment variable (or dotnet user-secrets for local development).");
}

builder.Services.Configure<JwtSettings>(builder.Configuration.GetSection("Jwt"));
builder.Services.AddScoped<JwtHelper>();

builder.Services.AddAuthentication(JwtBearerDefaults.AuthenticationScheme)
    .AddJwtBearer(options =>
    {
        options.Events = new JwtBearerEvents
        {
            OnChallenge = context =>
            {
                context.HandleResponse();
                context.Response.StatusCode = StatusCodes.Status401Unauthorized;
                context.Response.ContentType = "application/json";

                var response = new ApiErrorResponse
                {
                    StatusCode = StatusCodes.Status401Unauthorized,
                    ErrorCode = ErrorCodes.Unauthorized,
                    Message = "Authentication is required to access this resource.",
                    Details = context.ErrorDescription,
                    TraceId = context.HttpContext.TraceIdentifier,
                    Path = context.HttpContext.Request.Path
                };

                return context.Response.WriteAsync(JsonSerializer.Serialize(response, new JsonSerializerOptions(JsonSerializerDefaults.Web)));
            },
            OnForbidden = context =>
            {
                context.Response.StatusCode = StatusCodes.Status403Forbidden;
                context.Response.ContentType = "application/json";

                var response = new ApiErrorResponse
                {
                    StatusCode = StatusCodes.Status403Forbidden,
                    ErrorCode = ErrorCodes.Forbidden,
                    Message = "You do not have permission to access this resource.",
                    TraceId = context.HttpContext.TraceIdentifier,
                    Path = context.HttpContext.Request.Path
                };

                return context.Response.WriteAsync(JsonSerializer.Serialize(response, new JsonSerializerOptions(JsonSerializerDefaults.Web)));
            }
        };
        options.TokenValidationParameters = new TokenValidationParameters
        {
            ValidateIssuer = true,
            ValidateAudience = true,
            ValidateLifetime = true,
            ValidateIssuerSigningKey = true,
            ValidIssuer = builder.Configuration["Jwt:Issuer"],
            ValidAudience = builder.Configuration["Jwt:Audience"],
            IssuerSigningKey = new SymmetricSecurityKey(jwtKeyBytes)
        };
    });

builder.Services.AddHttpContextAccessor();
builder.Services.AddScoped<ICurrentUserService, CurrentUserService>();
builder.Services.AddScoped<AuditInterceptor>();
builder.Services.AddScoped<Presentation.Services.ImageService>();

builder.Services.AddEndpointsApiExplorer();
builder.Services.AddHealthChecks()
    .AddCheck(
        "live",
        () => Microsoft.Extensions.Diagnostics.HealthChecks.HealthCheckResult.Healthy("ok"),
        tags: new[] { "live" })
    .AddCheck<Presentation.HealthChecks.SqlReadinessHealthCheck>(
        "sql_server",
        tags: new[] { "ready" },
        timeout: TimeSpan.FromSeconds(2))
    .AddCheck<Presentation.HealthChecks.RedisReadinessHealthCheck>(
        "redis",
        tags: new[] { "ready" },
        timeout: TimeSpan.FromSeconds(2));

builder.Services.AddSwaggerGen(c =>
{
    c.SwaggerDoc("v1", new OpenApiInfo { Title = "My API", Version = "v1" });
    c.AddSecurityDefinition("Bearer", new OpenApiSecurityScheme
    {
        Description = "JWT Authorization header using the Bearer scheme. Example: \"Authorization: Bearer {token}\"",
        Name = "Authorization",
        In = ParameterLocation.Header,
        Type = SecuritySchemeType.ApiKey,
        Scheme = "Bearer",
        BearerFormat = "JWT"  // Optional, but good for clarity
    });
});

var app = builder.Build();

// Configure the HTTP request pipeline.
app.UseForwardedHeaders();

if (builder.Configuration.GetValue<bool>("Networking:UseHttpsRedirection", false))
{
    app.UseHttpsRedirection();
}

app.UseDbServerTiming();
app.UseCors("AllowSpecificOrigins");
app.UseGlobalExceptionHandling();

if (app.Environment.IsDevelopment() || builder.Configuration.GetValue<bool>("Swagger:Enabled", false))
{
    app.UseSwagger();
    app.UseSwaggerUI(c =>
    {
        c.SwaggerEndpoint("/swagger/v1/swagger.json", "My API V1");
        c.RoutePrefix = string.Empty; // Serve Swagger UI at the root (optional)
    });
}

app.UseResponseCompression();

var webRootPath = Path.GetFullPath(string.IsNullOrWhiteSpace(app.Environment.WebRootPath)
    ? Path.Combine(app.Environment.ContentRootPath, "wwwroot")
    : app.Environment.WebRootPath);

var startupImageDirectories = new[]
{
    Path.Combine(webRootPath, "images"),
    Path.Combine(webRootPath, "images", "products"),
    Path.Combine(webRootPath, "images", "products", "introduction"),
    Path.Combine(webRootPath, "images", "banners"),
    Path.Combine(webRootPath, "images", "categories"),
    Path.Combine(webRootPath, "images", "brands")
};

foreach (var imageDirectory in startupImageDirectories)
{
    Directory.CreateDirectory(imageDirectory);
}

app.Logger.LogInformation("Static files WebRootPath initialized at {WebRootPath}", webRootPath);

var contentTypeProvider = new Microsoft.AspNetCore.StaticFiles.FileExtensionContentTypeProvider();
contentTypeProvider.Mappings[".webp"] = "image/webp";
contentTypeProvider.Mappings[".avif"] = "image/avif";
contentTypeProvider.Mappings[".jfif"] = "image/jpeg";
contentTypeProvider.Mappings[".heic"] = "image/heic";
contentTypeProvider.Mappings[".heif"] = "image/heif";
contentTypeProvider.Mappings[".svg"] = "image/svg+xml";

Action<Microsoft.AspNetCore.StaticFiles.StaticFileResponseContext> prepareImageCacheHeaders = ctx =>
{
    var path = ctx.Context.Request.Path;
    if (path.StartsWithSegments("/images", StringComparison.OrdinalIgnoreCase) ||
        path.StartsWithSegments("/uploads", StringComparison.OrdinalIgnoreCase))
    {
        ctx.Context.Response.Headers.CacheControl = "public, max-age=31536000, immutable";
    }
};

app.UseStaticFiles(new StaticFileOptions
{
    FileProvider = new Microsoft.Extensions.FileProviders.PhysicalFileProvider(webRootPath),
    ContentTypeProvider = contentTypeProvider,
    OnPrepareResponse = prepareImageCacheHeaders
});

var legacyImagesPath = Path.GetFullPath(Path.Combine(app.Environment.ContentRootPath, "images"));
var webRootImagesPath = Path.GetFullPath(Path.Combine(webRootPath, "images"));
var pathComparison = OperatingSystem.IsWindows()
    ? StringComparison.OrdinalIgnoreCase
    : StringComparison.Ordinal;

if (Directory.Exists(legacyImagesPath) &&
    !string.Equals(legacyImagesPath, webRootImagesPath, pathComparison))
{
    app.Logger.LogInformation(
        "Mounting legacy static images fallback directory at {LegacyImagesPath}",
        legacyImagesPath);

    app.UseStaticFiles(new StaticFileOptions
    {
        FileProvider = new Microsoft.Extensions.FileProviders.PhysicalFileProvider(legacyImagesPath),
        RequestPath = "/images",
        ContentTypeProvider = contentTypeProvider,
        OnPrepareResponse = prepareImageCacheHeaders
    });
}

app.UseStatusCodePages(async statusCodeContext =>
{
    var httpContext = statusCodeContext.HttpContext;

    if (httpContext.Response.HasStarted || httpContext.Response.ContentLength.HasValue)
    {
        return;
    }

    var statusCode = httpContext.Response.StatusCode;
    var response = new ApiErrorResponse
    {
        StatusCode = statusCode,
        ErrorCode = statusCode switch
        {
            StatusCodes.Status401Unauthorized => ErrorCodes.Unauthorized,
            StatusCodes.Status403Forbidden => ErrorCodes.Forbidden,
            StatusCodes.Status404NotFound => ErrorCodes.NotFound,
            _ => ErrorCodes.BadRequest
        },
        Message = statusCode switch
        {
            StatusCodes.Status401Unauthorized => "Authentication is required to access this resource.",
            StatusCodes.Status403Forbidden => "You do not have permission to access this resource.",
            StatusCodes.Status404NotFound => "The requested endpoint was not found.",
            _ => "The request could not be processed."
        },
        TraceId = httpContext.TraceIdentifier,
        Path = httpContext.Request.Path
    };

    httpContext.Response.ContentType = "application/json";
    await httpContext.Response.WriteAsync(JsonSerializer.Serialize(response, new JsonSerializerOptions(JsonSerializerDefaults.Web)));
});

// Startup seeding runs once via DatabaseSeederHostedService (including roles, admin user, finance defaults, banner placements, and categories).
app.UseRouting();
app.UseAuthentication();
app.UseRateLimiter();
app.UseAuthorization();
app.MapHealthChecks("/health/live", new Microsoft.AspNetCore.Diagnostics.HealthChecks.HealthCheckOptions
{
    Predicate = check => check.Tags.Contains("live")
}).AllowAnonymous();
app.MapHealthChecks("/health/ready", new Microsoft.AspNetCore.Diagnostics.HealthChecks.HealthCheckOptions
{
    Predicate = check => check.Tags.Contains("ready"),
    ResponseWriter = Presentation.HealthChecks.HealthCheckResponseWriter.WriteReadyJsonAsync
}).AllowAnonymous();
app.MapControllers();

//app.UseEndpoints(endpoints => endpoints.MapControllers());

app.Run();

public partial class Program { }
