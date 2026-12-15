namespace FamilyDocs.Api.Security;

/// <summary>
/// Marks an endpoint the document server calls. It doesn't go through Cloudflare
/// Access, so the endpoint has to check its own signature.
/// </summary>
public sealed class SkipAccessCheck;

/// <summary>Lets a request through only when it carries a good Cloudflare Access token.</summary>
public sealed class AccessMiddleware(
    RequestDelegate next, CloudflareAccessOptions options, AccessTokenValidator validator)
{
    public const string TokenHeader = "Cf-Access-Jwt-Assertion";

    public async Task InvokeAsync(HttpContext context)
    {
        if (context.GetEndpoint()?.Metadata.GetMetadata<SkipAccessCheck>() is not null)
        {
            await next(context);
            return;
        }

        if (!options.IsConfigured)
        {
            // Local use only. Anything that came through Cloudflare is refused, so a
            // tunnel pointed here before the settings are filled in gets nothing.
            var headers = context.Request.Headers;
            if (headers.ContainsKey("Cf-Ray") || headers.ContainsKey("Cf-Connecting-IP")
                || headers.ContainsKey(TokenHeader))
            {
                context.Response.StatusCode = StatusCodes.Status403Forbidden;
                return;
            }
            await next(context);
            return;
        }

        var user = await validator.ValidateAsync(
            context.Request.Headers[TokenHeader].ToString(), context.RequestAborted);
        if (user is null)
        {
            context.Response.StatusCode = StatusCodes.Status401Unauthorized;
            return;
        }

        context.User = user;
        await next(context);
    }
}
