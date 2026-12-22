using MasterData.Infrastructure;

namespace MasterData.Api;

/// <summary>Exige X-Api-Key en los endpoints de personas y empresas y guarda el ApiKeyInfo validado
/// en HttpContext.Items para el rate limiter y el metering. Swagger/health/admin quedan fuera.</summary>
public sealed class ApiKeyMiddleware(RequestDelegate next)
{
    public const string ItemKey = "ApiKeyInfo";

    public async Task Invoke(HttpContext ctx, ApiKeyService apiKeys)
    {
        var path = ctx.Request.Path.Value ?? "";
        if (!path.StartsWith("/api/v1/personas", StringComparison.OrdinalIgnoreCase) &&
            !path.StartsWith("/api/v1/empresas", StringComparison.OrdinalIgnoreCase))
        {
            await next(ctx);
            return;
        }

        var presented = ctx.Request.Headers["X-Api-Key"].FirstOrDefault();
        var info = await apiKeys.ValidarAsync(presented, ctx.RequestAborted);
        if (info is null)
        {
            ctx.Response.StatusCode = StatusCodes.Status401Unauthorized;
            await ctx.Response.WriteAsJsonAsync(new { error = "API key ausente o invalida" });
            return;
        }

        ctx.Items[ItemKey] = info;
        await next(ctx);
    }
}
