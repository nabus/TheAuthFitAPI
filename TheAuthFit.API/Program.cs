using System.Text;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.EntityFrameworkCore;
using Microsoft.IdentityModel.Tokens;
using TheAuthFit.API.Data;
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

// ---------- App services ----------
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
