using Exam.Models;
using Exam.Middlewares;
using Exam.MyContext;
using Exam.Services;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;

var builder = WebApplication.CreateBuilder(args);
builder.Host.UseWindowsService();

// Enable Sentry Monitoring & Error/Performance Tracking
builder.WebHost.UseSentry(options =>
{
    options.Dsn = builder.Configuration["Sentry:Dsn"];
    options.Environment = builder.Environment.EnvironmentName; // "Production" or "Development"
    options.TracesSampleRate = 1.0; // 100% of HTTP transactions for Performance Tracing
    options.ProfilesSampleRate = 1.0; // Captures profiling details for slow requests
    options.SendDefaultPii = true;
    options.MaxRequestBodySize = Sentry.Extensibility.RequestSize.Always;
    options.Debug = builder.Environment.IsDevelopment(); // Enable verbose logs only in Dev
});

// Add services to the container.
PdfSharpCore.Fonts.GlobalFontSettings.FontResolver = new Exam.Services.FileFontResolver();
builder.Services.AddControllersWithViews();
var connection = builder.Configuration.GetConnectionString("DefaultConnection");

builder.Services.AddDbContext<ApplicationContext>(option =>
{
   option.UseSqlServer(connection, sqlOptions =>
       sqlOptions.EnableRetryOnFailure(
           maxRetryCount: 5,
           maxRetryDelay: TimeSpan.FromSeconds(10),
           errorNumbersToAdd: null));
});
// إضافة الهوية مع الإعدادات الخاصة بك
builder.Services.AddIdentity<ApplicationUser, IdentityRole>(options =>
{
    options.Password.RequireDigit = false;
    options.Password.RequiredLength = 4;
    options.Password.RequireNonAlphanumeric = false;
    options.Password.RequireUppercase = false;
    options.Password.RequireLowercase = false;
    options.Password.RequiredUniqueChars = 1;

    options.User.AllowedUserNameCharacters = null;
     

    options.User.RequireUniqueEmail = false;

    // إعدادات القفل (Lockout)
    options.Lockout.DefaultLockoutTimeSpan = TimeSpan.FromMinutes(5);
    options.Lockout.MaxFailedAccessAttempts = 5;
    options.Lockout.AllowedForNewUsers = true;
})
.AddEntityFrameworkStores<ApplicationContext>() // ربط بقاعدة البيانات
.AddDefaultTokenProviders(); // مهم جداً لاستعادة الباسورد والتوكنز
builder.Services.AddTransient<IAuthService, AuthService>();
// email sender
builder.Services.AddSingleton<Exam.Services.IEmailSender, Exam.Services.SmtpEmailSender>();
// RabbitMQ Asynchronous Email Infrastructure
builder.Services.AddSingleton<Exam.Services.RabbitMQ.IRabbitMqEmailProducer, Exam.Services.RabbitMQ.RabbitMqEmailProducer>();
builder.Services.AddHostedService<Exam.Services.RabbitMQ.RabbitMqEmailConsumer>();
// exam service
builder.Services.AddScoped<IExamService, ExamService>();
// home cms service
builder.Services.AddScoped<IHomeCmsService, HomeCmsService>();
builder.Services.AddSingleton<ISidebarMenuService, SidebarMenuService>();
// SignalR
builder.Services.AddSignalR();
builder.Services.AddHttpClient();
builder.Services.AddScoped<Exam.Services.IN8nService, Exam.Services.N8nService>();

// configuration cookies 
builder.Services.ConfigureApplicationCookie(options =>
{
    options.Cookie.Name = "ExamSystemCookie"; 
    options.ExpireTimeSpan = TimeSpan.FromDays(20); 
    options.SlidingExpiration = true; 
    options.LoginPath = "/Auth/Login";
    options.AccessDeniedPath = "/Auth/AccessDenied";
    options.Events.OnRedirectToLogin = ctx =>
    {
        if (ctx.Request.Path.StartsWithSegments("/api") || 
            ctx.Request.Path.StartsWithSegments("/Notification") ||
            ctx.Request.Headers["X-Requested-With"] == "XMLHttpRequest" ||
            ctx.Request.Headers["Accept"].ToString().Contains("application/json"))
        {
            ctx.Response.StatusCode = Microsoft.AspNetCore.Http.StatusCodes.Status401Unauthorized;
            ctx.Response.ContentType = "application/json";
            return ctx.Response.WriteAsJsonAsync(new { success = false, message = "انتهت الجلسة أو غير مصرح، يرجى تسجيل الدخول مجدداً." });
        }
        ctx.Response.Redirect(ctx.RedirectUri);
        return Task.CompletedTask;
    };
});

var app = builder.Build();

// Run database schema updates cleanly through ExamService & HomeCmsService
using (var scope = app.Services.CreateScope())
{
    var examService = scope.ServiceProvider.GetRequiredService<IExamService>();
    await examService.EnsureDatabaseSchemaUpdatedAsync(scope.ServiceProvider);

    var cmsService = scope.ServiceProvider.GetRequiredService<IHomeCmsService>();
    await cmsService.EnsureTablesCreatedAsync();
}

// Global exception middleware
app.UseMiddleware<ExceptionMiddleware>();

if (!app.Environment.IsDevelopment())
{
    // The default HSTS value is 30 days. You may want to change this for production scenarios, see https://aka.ms/aspnetcore-hsts.
    app.UseHsts();
}
var staticContentTypeProvider = new Microsoft.AspNetCore.StaticFiles.FileExtensionContentTypeProvider();
staticContentTypeProvider.Mappings[".webp"] = "image/webp";
staticContentTypeProvider.Mappings[".avif"] = "image/avif";
staticContentTypeProvider.Mappings[".jfif"] = "image/jpeg";
app.UseStaticFiles(new StaticFileOptions
{
    ContentTypeProvider = staticContentTypeProvider
});

app.MapGet("/uploads/home/{fileName}", async (string fileName, IHomeCmsService cms) =>
{
    var safeName = Path.GetFileName(fileName);
    var found = await cms.TryGetDbStoredImageByUrlAsync($"/uploads/home/{safeName}");
    if (found.HasValue && found.Value.Bytes != null)
    {
        return Results.File(found.Value.Bytes, found.Value.ContentType);
    }
    return Results.NotFound();
});
// Https redirection disabled to allow both HTTP (8090) and HTTPS (7085) simultaneously
app.UseRouting();
app.UseSentryTracing();

app.UseAuthentication();
app.UseAuthorization();

// map SignalR hubs
app.MapHub<Exam.Hubs.ImportHub>("/importHub");
app.MapHub<Exam.Hubs.NotificationHub>("/notificationHub");
app.MapStaticAssets();

app.MapControllerRoute(
    name: "default",
    pattern: "{controller=Home}/{action=Index}/{id?}")
    .WithStaticAssets();


app.Run();
