using System.Text.Json.Serialization;
using System.Threading.RateLimiting;
using OrderAssistant.Api.Ai;
using OrderAssistant.Api.Data;
using OrderAssistant.Api.Data.Postgres;
using OrderAssistant.Api.Endpoints;
using OrderAssistant.Api.Reconciliation;
using OrderAssistant.Api.Tools;

var builder = WebApplication.CreateBuilder(args);

builder.Services.ConfigureHttpJsonOptions(o => o.SerializerOptions.Converters.Add(new JsonStringEnumConverter()));
builder.Services.AddProblemDetails();
builder.Services.AddSingleton(TimeProvider.System);
builder.Services.AddOrderStore(builder.Configuration);
builder.Services.AddSingleton<Reconciler>();
builder.Services.AddSingleton<OrderTools>();
builder.Services.Configure<ClaudeOptions>(builder.Configuration.GetSection("Claude"));
builder.Services.AddSingleton<IChatModel, ClaudeChatModel>();
builder.Services.AddScoped<AssistantService>();

// Every chat request costs money, so limit it per client IP.
var chatPerMinute = builder.Configuration.GetValue("RateLimit:ChatPerMinute", 10);
// Optional cap on chat questions per day across all visitors, to bound API spend on a public demo. 0 = off.
var chatPerDay = builder.Configuration.GetValue("RateLimit:ChatPerDay", 0);
builder.Services.AddRateLimiter(o =>
{
    o.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
    if (chatPerDay > 0)
        o.GlobalLimiter = PartitionedRateLimiter.Create<HttpContext, string>(http =>
            http.Request.Path.StartsWithSegments("/api/chat")
                ? RateLimitPartition.GetFixedWindowLimiter("chat-daily",
                    _ => new FixedWindowRateLimiterOptions { PermitLimit = chatPerDay, Window = TimeSpan.FromDays(1) })
                : RateLimitPartition.GetNoLimiter("other"));
    o.AddPolicy(Endpoints.ChatRateLimit, http => RateLimitPartition.GetFixedWindowLimiter(
        http.Connection.RemoteIpAddress?.ToString() ?? "unknown",
        _ => new FixedWindowRateLimiterOptions { PermitLimit = chatPerMinute, Window = TimeSpan.FromMinutes(1) }));
    o.OnRejected = (ctx, ct) => new ValueTask(ctx.HttpContext.Response.WriteAsJsonAsync(
        new { error = "Too many questions right now. Please wait a moment and try again." }, ct));
});

const string DevCors = "dev";
builder.Services.AddCors(o => o.AddPolicy(DevCors, p =>
    p.WithOrigins("http://localhost:5173").AllowAnyHeader().AllowAnyMethod()));

var app = builder.Build();

await app.PrepareDatabaseAsync();

if (app.Environment.IsDevelopment()) app.UseCors(DevCors);
else app.UseExceptionHandler();

app.UseRateLimiter();

// In production the React app is built into wwwroot and served from the same site.
app.UseDefaultFiles();
app.UseStaticFiles();

app.MapOrderEndpoints();
app.MapChatEndpoints();
app.MapGet("/api/health", () => Results.Ok(new { status = "ok" }));
app.MapFallbackToFile("index.html");

app.Run();

public partial class Program;
