using Microsoft.AspNetCore.ResponseCompression;
using Microsoft.Net.Http.Headers;

namespace Plantry.Web;

internal static class SpaBundles
{
    public static void UseSpaBundles(this WebApplication app)
    {
        var compression = app.Services.GetRequiredService<IResponseCompressionProvider>();

        // The branch terminates on a missing file. No downstream API, authentication
        // or fallback response can inherit compression.
        app.MapWhen(context =>
            (HttpMethods.IsGet(context.Request.Method) || HttpMethods.IsHead(context.Request.Method)) &&
            context.Request.Path.StartsWithSegments("/spa/assets") &&
            Path.GetExtension(context.Request.Path.Value) is ".js" or ".css", bundles =>
        {
            bundles.Use((context, next) =>
            {
                ExpandWildcard(context.Request);
                NormalizeIfNoneMatch(context.Request);
                return next(context);
            });
            bundles.UseResponseCompression();
            bundles.UseStaticFiles(new StaticFileOptions
            {
                OnPrepareResponse = file =>
                {
                    var response = file.Context.Response;
                    response.Headers.Append(HeaderNames.Vary, HeaderNames.AcceptEncoding);

                    // Static files validate the original bytes. Weak tags permit revalidation
                    // across equivalent encodings but cannot authorize an identity byte range.
                    if (response.StatusCode is StatusCodes.Status200OK or StatusCodes.Status304NotModified &&
                        compression.GetCompressionProvider(file.Context) is not null &&
                        response.GetTypedHeaders().ETag is { } tag)
                        response.GetTypedHeaders().ETag = new EntityTagHeaderValue(tag.Tag, isWeak: true);
                }
            });
        });
    }

    private static void NormalizeIfNoneMatch(HttpRequest request)
    {
        // If-None-Match requires weak comparison on GET/HEAD, but StaticFileMiddleware
        // compares strongly. Strip the prefix only here, never for If-Match or If-Range.
        var headers = request.GetTypedHeaders();
        var tags = headers.IfNoneMatch;
        if (tags.Any(tag => tag.IsWeak))
            headers.IfNoneMatch = tags.Select(tag => tag.IsWeak
                ? new EntityTagHeaderValue(tag.Tag)
                : tag).ToList();
    }

    private static void ExpandWildcard(HttpRequest request)
    {
        // The framework adds all providers for '*' even when a coding explicitly has q=0.
        // Expand only unlisted codings, then let it negotiate the resulting preferences.
        var headers = request.GetTypedHeaders();
        var accepted = headers.AcceptEncoding;
        var wildcard = accepted.FirstOrDefault(item => item.Value == "*");
        if (wildcard is null)
            return;

        var explicitCodings = accepted.Where(item => item.Value != "*").ToList();
        foreach (var coding in new[] { "br", "gzip" })
        {
            if (!explicitCodings.Any(item => item.Value.Equals(coding, StringComparison.OrdinalIgnoreCase)))
                explicitCodings.Add(new StringWithQualityHeaderValue(coding, wildcard.Quality ?? 1));
        }
        headers.AcceptEncoding = explicitCodings;
    }
}
