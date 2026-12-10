using System.Text;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;
using Microsoft.IdentityModel.Tokens;
using TheAuthFit.API.Data;
using TheAuthFit.API.Logging;
using TheAuthFit.API.Middleware;
using TheAuthFit.API.Services;

var builder = WebApplication.CreateBuilder(args);

// ---------- Database ----------
// UseSnakeCaseNamingConvention converts every C# PascalCase property/table name (Id,
// BasePrice, CreatedAt, ...) to the snake_case column/table names actually used in
// 001_init.sql (id, base_price, created_at, ...) - without this, EF Core queries would
// look for quoted "Id"/"BasePrice" columns and fail since Postgres treats quoted
// identifiers as case-sensitive and the schema only has lowercase columns.
builder.Services.AddDbContext<ApplicationDbContext>(opt =>
    opt.UseNpgsql(builder.Configuration.GetConnectionString("Default"))
       .UseSnakeCaseNamingConvention());

// Data Protection keys must survive a container restart/redeploy, or every wishlist share
// link (WishlistController) issued before the restart silently stops decrypting (404s on
// first use after). DataProtection:KeysPath MUST point at a Docker volume mounted into the
// api container in docker-compose.yml, not an ephemeral path that resets on redeploy.
builder.Services.AddDataProtection()
    .SetApplicationName("TheAuthFit")
    .PersistKeysToFileSystem(new DirectoryInfo(builder.Configuration["DataProtection:KeysPath"] ?? "/app/keys"));

// ---------- App services ----------
// In-process cache - used by ProductsController to avoid recomputing the catalogue-wide
// rating/bestseller aggregates (which scan ProductReviews / OrderItems) on every single
// product-list request.
builder.Services.AddMemoryCache();
builder.Services.AddHttpClient();
builder.Services.AddScoped<IOtpService, OtpService>();
builder.Services.AddScoped<INotificationService, NotificationService>();
builder.Services.AddScoped<IJwtService, JwtService>();
builder.Services.AddScoped<IPaymentService, RazorpayService>();
builder.Services.AddSingleton<IBankDetailsCipher, BankDetailsCipher>();
builder.Services.AddHttpClient("Shiprocket", client =>
{
    client.BaseAddress = new Uri("https://apiv2.shiprocket.in/v1/external/");
});
builder.Services.AddScoped<IShiprocketService, ShiprocketService>();
builder.Services.AddScoped<IPincodeLookupService, PincodeLookupService>();
builder.Services.AddScoped<IInvoiceService, InvoiceService>();
builder.Services.AddScoped<IDashboardPdfService, DashboardPdfService>();
// Storefront AI support chat widget - see ChatController / ClaudeChatService. No BaseAddress
// here (unlike the Shiprocket client) since Anthropic's full URL is built in the service itself.
builder.Services.AddHttpClient("Anthropic");
builder.Services.AddScoped<IClaudeChatService, ClaudeChatService>();
// Periodically emails logged-in shoppers who left items in their cart a while ago - see
// Services/AbandonedCartReminderService.cs. Runs inside the API process (no separate worker
// needed at this scale); a hosted service survives for the app's lifetime and is started
// automatically by the host, unlike a scoped/transient service.
builder.Services.AddHostedService<AbandonedCartReminderService>();
// Once-daily "these variants need restocking" email to the store's support inbox - see
// Services/LowStockDigestService.cs. Reuses the same StockQty<=ReorderLevel condition as
// AdminInventoryController's low-stock widget, so the email always agrees with the dashboard.
builder.Services.AddHostedService<LowStockDigestService>();

// ---------- Application-wide error logging ----------
// Needed so DatabaseLoggerProvider can stamp each log entry with the request path/method that
// triggered it - ASP.NET Core doesn't register this by default.
builder.Services.AddHttpContextAccessor();
// Registered as a singleton ILoggerProvider: it plugs into the SAME ILogger<T> every controller
// and service already uses, so every existing LogWarning/LogError/LogCritical call starts
// showing up in the app_error_logs table (and the admin "System logs" page) with no other
// code changes needed. See Logging/DatabaseLoggerProvider.cs.
builder.Services.AddSingleton<ILoggerProvider, DatabaseLoggerProvider>();

// QuestPDF (used by InvoiceService for the downloadable GST invoice) requires picking a
// license at startup - Community is free for this project's revenue scale. See
// https://www.questpdf.com/license/ if that ever changes.
QuestPDF.Settings.License = QuestPDF.Infrastructure.LicenseType.Community;

// ---------- Auth: two independent JWT schemes, customer vs admin ----------
// A customer token can never satisfy the "AdminOnly" policy and vice versa, because each
// scheme validates against its own issuer secret (Jwt:CustomerSecret / Jwt:AdminSecret).
builder.Services.AddAuthentication(options =>
{
    options.DefaultAuthenticateScheme = "Customer";
    options.DefaultChallengeScheme = "Customer";
})
.AddJwtBearer("Customer", options =>
{
    options.TokenValidationParameters = new TokenValidationParameters
    {
        ValidateIssuer = true,
        ValidIssuer = builder.Configuration["Jwt:Issuer"],
        ValidateAudience = true,
        ValidAudience = builder.Configuration["Jwt:Audience"],
        ValidateIssuerSigningKey = true,
        IssuerSigningKey = new SymmetricSecurityKey(Encoding.UTF8.GetBytes(builder.Configuration["Jwt:CustomerSecret"]!)),
        ValidateLifetime = true
    };
})
.AddJwtBearer("Admin", options =>
{
    options.TokenValidationParameters = new TokenValidationParameters
    {
        ValidateIssuer = true,
        ValidIssuer = builder.Configuration["Jwt:Issuer"],
        ValidateAudience = true,
        ValidAudience = builder.Configuration["Jwt:Audience"],
        ValidateIssuerSigningKey = true,
        IssuerSigningKey = new SymmetricSecurityKey(Encoding.UTF8.GetBytes(builder.Configuration["Jwt:AdminSecret"]!)),
        ValidateLifetime = true
    };
});

builder.Services.AddAuthorization(options =>
{
    options.AddPolicy("CustomerOnly", policy =>
        policy.AddAuthenticationSchemes("Customer").RequireClaim("scope", "customer"));
    options.AddPolicy("AdminOnly", policy =>
        policy.AddAuthenticationSchemes("Admin").RequireClaim("scope", "admin"));
    // Narrower than AdminOnly: catalog, coupons, referral payouts and stock adjustments
    // require SUPERADMIN or ADMIN - a SUPPORT-role admin can view those same screens (they
    // still pass AdminOnly) but every write action on them is rejected. See AdminUser.Role.
    options.AddPolicy("AdminManage", policy =>
        policy.AddAuthenticationSchemes("Admin").RequireClaim("scope", "admin")
            .RequireClaim(System.Security.Claims.ClaimTypes.Role, "SUPERADMIN", "ADMIN"));
});

// ---------- CORS: public storefront and admin panel kept as separate allowed origins ----------
builder.Services.AddCors(options =>
{
    options.AddPolicy("StorefrontAndAdmin", policy =>
    {
        var origins = builder.Configuration.GetSection("Cors:PublicOrigins").Get<string[]>() ?? Array.Empty<string>();
        policy.WithOrigins(origins).AllowAnyHeader().AllowAnyMethod();
    });
});

builder.Services.AddControllers();
builder.Services.AddEndpointsApiExplorer();
builder.Services.AddSwaggerGen();

var app = builder.Build();

// First in the pipeline so it wraps everything after it (auth, CORS, every controller action)
// and can catch anything unhandled from any of them - see Middleware/GlobalExceptionMiddleware.cs.
app.UseMiddleware<GlobalExceptionMiddleware>();

if (app.Environment.IsDevelopment())
{
    app.UseSwagger();
    app.UseSwaggerUI();
}

app.UseHttpsRedirection();
app.UseStaticFiles(); // serves wwwroot/uploads/products/* - see AdminUploadsController
app.UseCors("StorefrontAndAdmin");
app.UseAuthentication();
app.UseAuthorization();
app.MapControllers();

app.Run();
