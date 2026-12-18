// ======================================================================
// קובץ: Program.cs
// נקודת הכניסה של האפליקציה.
// רושם את השירותים (DI): Oracle, Identity, Session, שירותי העגלה/הזמנות/AI,
// יוצר את מסד הנתונים וממלא אותו, ובונה את שרשרת ה-middleware שכל בקשה עוברת.
// ======================================================================

using System.Globalization;
using AIShop.Data;
using AIShop.Models;
using AIShop.Services;
using AIShop.Services.Ai;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Localization;
using Microsoft.EntityFrameworkCore;
using Oracle.EntityFrameworkCore;                 // OracleSQLCompatibility enum lives in one of these two
using Oracle.EntityFrameworkCore.Infrastructure;

var builder = WebApplication.CreateBuilder(args);

// ---------- Database: Oracle via EF Core ----------
var connectionString = builder.Configuration.GetConnectionString("Oracle")
    ?? throw new InvalidOperationException("Connection string 'Oracle' not found.");
var oracleVersion = builder.Configuration.GetValue("Oracle:CompatibilityVersion", 21);

builder.Services.AddDbContext<AppDbContext>(options =>
    options.UseOracle(connectionString, o => o.UseOracleSQLCompatibility(oracleVersion switch
    {
        19 => OracleSQLCompatibility.DatabaseVersion19,
        23 => OracleSQLCompatibility.DatabaseVersion23,
        _ => OracleSQLCompatibility.DatabaseVersion21,
    })));

// ---------- Authentication / roles (ASP.NET Core Identity, cookie based) ----------
builder.Services.AddIdentity<ApplicationUser, IdentityRole>(o =>
    {
        o.Password.RequiredLength = 8;
        o.Password.RequireDigit = true;
        o.Password.RequireUppercase = true;
        o.Password.RequireNonAlphanumeric = false;
        o.User.RequireUniqueEmail = true;
        o.Lockout.MaxFailedAccessAttempts = 5;
    })
    .AddEntityFrameworkStores<AppDbContext>()
    .AddDefaultTokenProviders();

builder.Services.ConfigureApplicationCookie(o =>
{
    o.LoginPath = "/Account/Login";
    o.LogoutPath = "/Account/Logout";
    o.AccessDeniedPath = "/Account/AccessDenied";
    o.Cookie.Name = "AIShop.Auth";
    o.Cookie.HttpOnly = true;
    o.Cookie.SecurePolicy = CookieSecurePolicy.Always;
    o.SlidingExpiration = true;
    o.ExpireTimeSpan = TimeSpan.FromHours(8);
});

// ---------- Session (guest cart + AI chat history) ----------
builder.Services.AddDistributedMemoryCache();
builder.Services.AddSession(o =>
{
    o.Cookie.Name = "AIShop.Session";
    o.Cookie.HttpOnly = true;
    o.Cookie.IsEssential = true;
    o.Cookie.SecurePolicy = CookieSecurePolicy.Always;
    o.IdleTimeout = TimeSpan.FromMinutes(60);
});

builder.Services.AddControllersWithViews();
// AJAX/JSON requests send the anti-forgery token in this header.
builder.Services.AddAntiforgery(o => o.HeaderName = "RequestVerificationToken");
builder.Services.AddHttpContextAccessor();

// ---------- App services ----------
builder.Services.AddScoped<CartService>();
builder.Services.AddScoped<OrderService>();
builder.Services.AddSingleton<PaymentSimulator>();

// ---------- AI (server-side only; the key never reaches the browser) ----------
builder.Services.Configure<AiOptions>(builder.Configuration.GetSection("Ai"));
builder.Services.AddSingleton<AiDemoState>();
builder.Services.AddHttpClient<AiChatClient>();
builder.Services.AddScoped<ShoppingAssistant>();

var app = builder.Build();

// Prices are shown in USD with "." as the decimal separator regardless of the machine's locale.
var culture = new CultureInfo("en-US");
app.UseRequestLocalization(new RequestLocalizationOptions
{
    DefaultRequestCulture = new RequestCulture(culture),
    SupportedCultures = new[] { culture },
    SupportedUICultures = new[] { culture },
});

// ---------- Create schema + seed data ----------
using (var scope = app.Services.CreateScope())
{
    var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
    if (db.Database.GetMigrations().Any())
        db.Database.Migrate();      // preferred: dotnet ef migrations add InitialCreate
    else
        db.Database.EnsureCreated(); // fallback when no migrations were generated yet
    await SeedData.InitializeAsync(scope.ServiceProvider, app.Environment.ContentRootPath);
}

if (!app.Environment.IsDevelopment())
{
    app.UseExceptionHandler("/Home/Error");
    app.UseHsts();
}

app.UseHttpsRedirection();
app.UseStatusCodePagesWithReExecute("/Home/Status/{0}");
app.UseStaticFiles();
app.UseRouting();
app.UseSession();
app.UseAuthentication();
app.UseAuthorization();

app.MapControllerRoute(name: "default", pattern: "{controller=Home}/{action=Index}/{id?}");

app.Run();
