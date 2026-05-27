using CampusHub.ConfigCenter.Configuration;
using CampusHub.ConfigCenter.Middleware;
using CampusHub.ConfigCenter.Models;
using Microsoft.Extensions.Configuration;

var builder = WebApplication.CreateBuilder(args);

// ─── Clear defaults and rebuild configuration in explicit priority order ───────
// Later sources override earlier ones on key conflict.
// Priority (low → high):
//   1. appsettings.json
//   2. appsettings.Development.json
//   3. portal.xml
//   4. notifications.ini
//   5. customsettings.txt  (custom provider)
//   6. in-memory collection
//   7. environment variables
//   8. command-line arguments
builder.Configuration.Sources.Clear();

builder.Configuration
    .AddJsonFile("appsettings.json", optional: false, reloadOnChange: true)
    .AddJsonFile($"appsettings.{builder.Environment.EnvironmentName}.json", optional: true, reloadOnChange: true)
    .AddXmlFile("portal.xml", optional: false, reloadOnChange: true)
    .AddIniFile("notifications.ini", optional: false, reloadOnChange: true)
    .AddTextFile("customsettings.txt")
    .AddInMemoryCollection(new Dictionary<string, string?>
    {
        ["Notifications:Sender"] = "memory-sender@campushub.edu",
        ["Notifications:Channel"] = "in-memory",
        ["InMemory:Source"] = "AddInMemoryCollection",
        ["InMemory:Priority"] = "high - overrides INI"
    })
    .AddEnvironmentVariables()
    .AddCommandLine(args);

// ─── Register IOptions ─────────────────────────────────────────────────────────
builder.Services.Configure<PortalOptions>(
    builder.Configuration.GetSection("Portal"));

builder.Services.Configure<NotificationOptions>(
    builder.Configuration.GetSection("Notifications"));

var app = builder.Build();

// ─── Middleware ────────────────────────────────────────────────────────────────
app.UseMiddleware<PortalHeaderMiddleware>();

// ─── Routes ───────────────────────────────────────────────────────────────────

app.MapGet("/", () => Results.Content("""
    <!DOCTYPE html>
    <html>
    <head><title>CampusHub.ConfigCenter</title>
    <style>
    body{font-family:sans-serif;max-width:820px;margin:40px auto;padding:0 20px}
    h1{color:#2c3e50}h2{color:#34495e}
    a{display:block;margin:6px 0;color:#2980b9;text-decoration:none}
    a:hover{text-decoration:underline}
    .desc{color:#666;font-size:.9em;margin-left:8px}
    .note{background:#f0f7fb;border-left:4px solid #2980b9;padding:10px 16px;margin:16px 0}
    </style>
    </head>
    <body>
    <h1>CampusHub.ConfigCenter</h1>
    <p>Учебный сервис диагностики конфигурации внутреннего портала колледжа.</p>
    <div class="note">
    Заголовки ответа <b>X-Portal-Title</b> и <b>X-Portal-Semester</b> добавляются
    middleware <code>PortalHeaderMiddleware</code> на каждый запрос.
    </div>
    <h2>Обязательные маршруты:</h2>
    <a href="/config/raw">/config/raw<span class="desc">— значения через IConfiguration (индексатор)</span></a>
    <a href="/config/section/portal">/config/section/portal<span class="desc">— секция Portal через GetSection()</span></a>
    <a href="/config/tree">/config/tree<span class="desc">— рекурсивная структура секции Portal (GetChildren)</span></a>
    <a href="/config/connection">/config/connection<span class="desc">— строка подключения DefaultConnection</span></a>
    <a href="/config/providers">/config/providers<span class="desc">— список провайдеров IConfigurationRoot</span></a>
    <a href="/config/custom">/config/custom<span class="desc">— данные из собственного TextConfigurationProvider</span></a>
    <a href="/config/bind">/config/bind<span class="desc">— проекция Portal на PortalOptions через Get&lt;T&gt;()</span></a>
    <a href="/config/options">/config/options<span class="desc">— значения из IOptions&lt;PortalOptions&gt; и IOptions&lt;NotificationOptions&gt;</span></a>
    <a href="/config/effective">/config/effective<span class="desc">— итоговые значения конфликтующих ключей + объяснение приоритета</span></a>
    </body></html>
    """, "text/html"));

// ─── /config/raw ──────────────────────────────────────────────────────────────
app.MapGet("/config/raw", (IConfiguration config) =>
{
    return Results.Ok(new
    {
        PortalTitle = config["Portal:Title"],
        PortalSupportEmail = config["Portal:SupportEmail"],
        NotificationsSender = config["Notifications:Sender"],
        NotificationsChannel = config["Notifications:Channel"],
        FeatureFlagsEnableDarkMode = config["FeatureFlags:EnableDarkMode"],
        CustomAppName = config["Custom:AppName"],
        InMemorySource = config["InMemory:Source"]
    });
});

// ─── /config/section/portal ───────────────────────────────────────────────────
app.MapGet("/config/section/portal", (IConfiguration config) =>
{
    var section = config.GetSection("Portal");
    var result = new Dictionary<string, string?>();

    foreach (var child in section.GetChildren())
    {
        result[child.Key] = child.Value is not null
            ? child.Value
            : $"[object/array with {child.GetChildren().Count()} children]";
    }

    return Results.Ok(new { Section = "Portal", Values = result });
});

// ─── /config/tree ─────────────────────────────────────────────────────────────
app.MapGet("/config/tree", (IConfiguration config, string? section) =>
{
    var sectionName = section ?? "Portal";
    var root = config.GetSection(sectionName);

    static Dictionary<string, object?> BuildTree(IConfigurationSection sec)
    {
        var dict = new Dictionary<string, object?>();
        var children = sec.GetChildren().ToList();

        if (!children.Any())
        {
            dict["_value"] = sec.Value;
            return dict;
        }

        foreach (var child in children)
        {
            var subChildren = child.GetChildren().ToList();
            dict[child.Key] = subChildren.Any() ? BuildTree(child) : (object?)child.Value;
        }
        return dict;
    }

    return Results.Ok(new { Section = sectionName, Tree = BuildTree(root) });
});

// ─── /config/connection ───────────────────────────────────────────────────────
app.MapGet("/config/connection", (IConfiguration config) =>
{
    var cs = config.GetConnectionString("DefaultConnection");
    return Results.Ok(new { ConnectionName = "DefaultConnection", ConnectionString = cs });
});

// ─── /config/providers ────────────────────────────────────────────────────────
app.MapGet("/config/providers", (IConfiguration config) =>
{
    if (config is not IConfigurationRoot root)
        return Results.Problem("IConfiguration is not IConfigurationRoot");

    var providers = root.Providers
        .Select((p, i) => new
        {
            Order = i + 1,
            ProviderType = p.GetType().Name,
            FullType = p.GetType().FullName
        })
        .ToList();

    return Results.Ok(new { TotalProviders = providers.Count, Providers = providers });
});

// ─── /config/custom ───────────────────────────────────────────────────────────
app.MapGet("/config/custom", (IConfiguration config) =>
{
    var section = config.GetSection("Custom");
    var values = new Dictionary<string, string?>();
    foreach (var child in section.GetChildren())
        values[child.Key] = child.Value;

    return Results.Ok(new
    {
        Source = "customsettings.txt via TextConfigurationProvider",
        Format = "Alternating lines: key on odd line, value on even line",
        Values = values
    });
});

// ─── /config/bind ─────────────────────────────────────────────────────────────
app.MapGet("/config/bind", (IConfiguration config) =>
{
    var bound = config.GetSection("Portal").Get<PortalOptions>();
    return Results.Ok(new
    {
        Method = "IConfiguration.GetSection(\"Portal\").Get<PortalOptions>()",
        Note = "PortalOptions contains nested AdminOptions and List<string> Modules",
        Result = bound
    });
});

// ─── /config/options ──────────────────────────────────────────────────────────
app.MapGet("/config/options",
    (Microsoft.Extensions.Options.IOptions<PortalOptions> portalOpts,
     Microsoft.Extensions.Options.IOptions<NotificationOptions> notifOpts) =>
    Results.Ok(new
    {
        PortalOptions = portalOpts.Value,
        NotificationOptions = notifOpts.Value
    }));

// ─── /config/effective ────────────────────────────────────────────────────────
app.MapGet("/config/effective", (IConfiguration config) =>
    Results.Ok(new
    {
        Environment = app.Environment.EnvironmentName,
        ConflictingKeys = new[]
        {
            new
            {
                Key = "Portal:Title",
                FinalValue = config["Portal:Title"],
                Sources = new[]
                {
                    "appsettings.json          → \"CampusHub Portal (Base)\"",
                    "appsettings.Development.json → \"CampusHub Portal (Development Override)\"",
                    "notifications.ini         → \"CampusHub Portal (INI)\"",
                    "commandLineArgs           → \"CampusHub Portal (CommandLine)\" (if passed)"
                },
                Winner = "notifications.ini (no CLI args at runtime) or commandLineArgs when provided — last source wins"
            },
            new
            {
                Key = "Portal:SupportEmail",
                FinalValue = config["Portal:SupportEmail"],
                Sources = new[]
                {
                    "appsettings.json          → \"support-base@campushub.edu\"",
                    "appsettings.Development.json → \"dev-support@campushub.edu\"",
                    "ENV Portal__SupportEmail  → \"env-support@campushub.edu\""
                },
                Winner = "Environment variable Portal__SupportEmail — env vars override JSON files"
            },
            new
            {
                Key = "Notifications:Sender",
                FinalValue = config["Notifications:Sender"],
                Sources = new[]
                {
                    "notifications.ini         → \"notifications-ini@campushub.edu\"",
                    "in-memory collection      → \"memory-sender@campushub.edu\"",
                    "ENV Notifications__Sender → \"env-sender@campushub.edu\""
                },
                Winner = "Environment variable Notifications__Sender — env vars override in-memory and INI"
            }
        },
        PriorityOrder = new[]
        {
            "1. appsettings.json (lowest priority)",
            "2. appsettings.Development.json",
            "3. portal.xml",
            "4. notifications.ini",
            "5. customsettings.txt (custom TextConfigurationProvider)",
            "6. in-memory collection (AddInMemoryCollection)",
            "7. environment variables (AddEnvironmentVariables)",
            "8. command-line arguments (highest priority)"
        }
    }));

app.Run();
