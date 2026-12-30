using System.Text.Json;
using ArchSimulator.Ai;
using ArchSimulator.Ai.Documents;
using ArchSimulator.Ai.Local;
using ArchSimulator.Core.Abstractions;
using ArchSimulator.Core.Cost;
using ArchSimulator.Core.Model;
using ArchSimulator.Core.Rules;

namespace ArchSimulator.Web;

public static class Api
{
    public static RouteGroupBuilder MapArchApi(this IEndpointRouteBuilder app, bool local)
    {
        var api = app.MapGroup("/api").DisableAntiforgery();
        api.AddEndpointFilter(
            async (ctx, next) =>
            {
                var rq = ctx.HttpContext.Request;
                if (!SameOrigin(rq))
                    return Results.Problem("Petición de otro origen.", statusCode: 403);
                ctx.HttpContext.Response.Headers.CacheControl = "no-store";
                try
                {
                    return await next(ctx);
                }
                catch (UserFacingException e)
                {
                    return Results.Problem(e.Message, statusCode: 422);
                }
                catch (JsonException)
                {
                    return Results.Problem("El contenido enviado no es válido.", statusCode: 400);
                }
                catch (OperationCanceledException) when (ctx.HttpContext.RequestAborted.IsCancellationRequested)
                {
                    return Results.StatusCode(499);
                }
            }
        );

        api.MapGet("/projects", async (IProjectStore s, CancellationToken ct) => Json(await s.ListAsync(ct)));
        api.MapGet("/projects/{id}", async (string id, IProjectStore s, CancellationToken ct) =>
            await s.LoadAsync(id, ct) is { } a ? Json(a) : Results.NotFound()
        );
        api.MapPut("/projects/{id}", async (string id, HttpRequest rq, IProjectStore s, CancellationToken ct) =>
        {
            await s.SaveAsync(await Arch(id, rq, ct), ct);
            return Results.NoContent();
        });
        api.MapDelete("/projects/{id}", async (string id, IProjectStore s, CancellationToken ct) =>
        {
            await s.DeleteAsync(id, ct);
            return Results.NoContent();
        });
        api.MapGet("/drafts", async (IProjectStore s, CancellationToken ct) => Json(await s.ListDraftsAsync(ct)));
        api.MapGet("/drafts/{id}", async (string id, IProjectStore s, CancellationToken ct) =>
            await s.LoadDraftAsync(id, ct) is { } a ? Json(a) : Results.NotFound()
        );
        api.MapPut("/drafts/{id}", async (string id, HttpRequest rq, IProjectStore s, CancellationToken ct) =>
        {
            await s.SaveDraftAsync(await Arch(id, rq, ct), ct);
            return Results.NoContent();
        });
        api.MapDelete("/drafts/{id}", async (string id, IProjectStore s, CancellationToken ct) =>
        {
            await s.DeleteDraftAsync(id, ct);
            return Results.NoContent();
        });
        api.MapGet("/rules", async (IProjectStore s, CancellationToken ct) => Json(await s.LoadRulesAsync(ct)));
        api.MapPut("/rules", async (HttpRequest rq, IProjectStore s, CancellationToken ct) =>
        {
            var yaml = JsonSerializer.Deserialize<string>(await Text(rq, 400_000, ct)) ?? "";
            if (CustomRules.Parse(yaml).Errors is { Count: > 0 } e)
                throw new UserFacingException(e[0]);
            await s.SaveRulesAsync(yaml, ct);
            return Results.NoContent();
        });

        api.MapGet("/ai/providers", async (IAiGateway ai, CancellationToken ct) => Json(await ai.ProvidersAsync(ct)));
        api.MapGet("/ai/settings", async (IAiGateway ai, CancellationToken ct) => Json(await ai.GetSettingsAsync(ct)));
        api.MapPut("/ai/settings", async (AiSettings v, IAiGateway ai, CancellationToken ct) =>
        {
            await ai.SaveSettingsAsync(v, ct);
            return Results.NoContent();
        });
        api.MapPost("/ai/extract", async (string name, HttpRequest rq, IAiGateway ai, CancellationToken ct) =>
            Json(await ai.ExtractAsync(name, await Bytes(rq, DocumentReader.MaxBytes, ct), ct))
        );
        api.MapPost("/ai/propose", async (HttpRequest rq, IAiGateway ai, CancellationToken ct) =>
            Json(await ai.ProposeAsync(Read<ProposeRequest>(await Text(rq, 10_000_000, ct)), ct))
        );
        api.MapPost("/ai/advise", async (HttpRequest rq, IAiGateway ai, CancellationToken ct) =>
            Json(await ai.AdviseAsync(Read<AdviceRequest>(await Text(rq, 10_000_000, ct)), ct))
        );
        api.MapPost("/prices", async (HttpRequest rq, ICostEstimator c, CancellationToken ct) =>
            Json(await c.PricesAsync(Read<List<PriceQuery>>(await Text(rq, 100_000, ct)), ct))
        );
        // Lanzar programas y guardar datos en el equipo solo tiene sentido en local.
        if (local)
        {
            api.MapGet("/catalog", async (ICatalogUpdater u, CancellationToken ct) => Json(await u.LoadAsync(ct)));
            api.MapPost("/catalog/check", async (string? region, ICatalogUpdater u, CancellationToken ct) => Json(await u.CheckAsync(region, ct)));
            api.MapPost("/catalog/apply", async (string id, ICatalogUpdater u, CancellationToken ct) => Json(await u.ApplyAsync(id, ct)));
            api.MapPost("/catalog/reset", async (ICatalogUpdater u, CancellationToken ct) =>
            {
                await u.ResetAsync(ct);
                return Results.NoContent();
            });
            api.MapGet("/iac/tools", async (IIacRunner r, CancellationToken ct) => Json(await r.ToolsAsync(ct)));
            api.MapGet("/iac/target", async (string resourceGroup, IIacRunner r, CancellationToken ct) => Json(await r.TargetAsync(resourceGroup, ct)));
            api.MapPost("/iac/compile", async (HttpRequest rq, IIacRunner r, CancellationToken ct) =>
                Json(await r.CompileAsync(Read<IacCompileRequest>(await Text(rq, 10_000_000, ct)), ct))
            );
            api.MapPost("/iac/preview", async (HttpRequest rq, IIacRunner r, CancellationToken ct) =>
                Json(await r.PreviewAsync(Read<IacPreviewRequest>(await Text(rq, 10_000_000, ct)), ct))
            );
        }
        return api;
    }

    private static async Task<Architecture> Arch(string id, HttpRequest rq, CancellationToken ct)
    {
        var a = ArchJson.Deserialize(await Text(rq, 10_000_000, ct));
        return a.Id == id ? a : throw new UserFacingException("El identificador no coincide.");
    }

    private static bool SameOrigin(HttpRequest rq)
    {
        if (rq.Headers["X-ArchSimulator"] != "1")
            return false;
        if (rq.Headers.Origin is { Count: > 0 } o && !string.Equals(o.ToString(), $"{rq.Scheme}://{rq.Host}", StringComparison.OrdinalIgnoreCase))
            return false;
        return rq.Headers["Sec-Fetch-Site"].ToString() is "" or "same-origin" or "none";
    }

    private static IResult Json<T>(T v) => Results.Json(v, ArchJson.Options);

    private static T Read<T>(string json) => JsonSerializer.Deserialize<T>(json, ArchJson.Options) ?? throw new JsonException();

    private static async Task<string> Text(HttpRequest rq, int max, CancellationToken ct) => System.Text.Encoding.UTF8.GetString(await Bytes(rq, max, ct));

    private static async Task<byte[]> Bytes(HttpRequest rq, int max, CancellationToken ct)
    {
        using var ms = new MemoryStream();
        var buffer = new byte[81920];
        for (int n; (n = await rq.Body.ReadAsync(buffer, ct)) > 0; )
        {
            if (ms.Length + n > max)
                throw new UserFacingException("El contenido enviado es demasiado grande.");
            ms.Write(buffer, 0, n);
        }
        return ms.ToArray();
    }
}
