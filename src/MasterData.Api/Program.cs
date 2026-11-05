using System.Threading.RateLimiting;
using Dapper;
using MasterData.Api;
using MasterData.Infrastructure;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.OpenApi.Models;

var builder = WebApplication.CreateBuilder(args);

builder.Services.AddControllers();
builder.Services.AddInfrastructure(builder.Configuration);

builder.Services.AddEndpointsApiExplorer();
builder.Services.AddSwaggerGen(o =>
{
    o.SwaggerDoc("v1", new OpenApiInfo { Title = "Master Data API", Version = "v1" });
    o.AddSecurityDefinition("ApiKey", new OpenApiSecurityScheme
    {
        Name = "X-Api-Key", In = ParameterLocation.Header, Type = SecuritySchemeType.ApiKey,
        Description = "API key del cliente."
    });
    o.AddSecurityRequirement(new OpenApiSecurityRequirement
    {
        [new OpenApiSecurityScheme { Reference = new OpenApiReference { Type = ReferenceType.SecurityScheme, Id = "ApiKey" } }] = Array.Empty<string>()
    });
});

// Rate limiting por API key (plan). ponytail: ventana fija en memoria; para multi-instancia
// cambiar a un store distribuido (Redis) sin tocar el resto.
builder.Services.AddRateLimiter(o =>
{
    o.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
    o.GlobalLimiter = PartitionedRateLimiter.Create<HttpContext, int>(ctx =>
    {
        if (ctx.Items[ApiKeyMiddleware.ItemKey] is ApiKeyInfo info)
            return RateLimitPartition.GetFixedWindowLimiter(info.Id, _ => new FixedWindowRateLimiterOptions
            {
                PermitLimit = info.LimiteDiario,
                Window = TimeSpan.FromDays(1),
                QueueLimit = 0
            });
        return RateLimitPartition.GetNoLimiter(0); // sin key (swagger/health/admin) no se limita aqui
    });
});

var app = builder.Build();

if (app.Environment.IsDevelopment())
{
    app.UseSwagger();
    app.UseSwaggerUI();
}

app.UseHttpsRedirection();

// Readiness: verifica la conexion a BD. Sin retry para fallar rapido (es un probe, no una consulta de negocio).
app.MapGet("/health", async (SqlConnectionFactory factory, CancellationToken ct) =>
{
    try
    {
        await using var cn = factory.Create(retry: false);
        await cn.ExecuteScalarAsync(new CommandDefinition("SELECT 1", cancellationToken: ct));
        return Results.Ok(new { status = "ok" });
    }
    catch
    {
        return Results.Json(new { status = "degraded" }, statusCode: StatusCodes.Status503ServiceUnavailable);
    }
});

app.UseMiddleware<ApiKeyMiddleware>();  // valida la key y puebla ApiKeyInfo antes del rate limiter
app.UseRateLimiter();
app.MapControllers();

app.Run();

public partial class Program { } // para pruebas de integracion si se requieren
