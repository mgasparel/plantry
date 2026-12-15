using System.IO.Compression;
using System.Net;
using System.Net.Http.Headers;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Plantry.Tests.Web.Api;

namespace Plantry.Tests.Web;

public sealed class SpaAssetTests(SpaAssetFixture fixture) : IClassFixture<SpaAssetFixture>
{
    [Theory]
    [InlineData("http", "js", "text/javascript", "gzip", "gzip")]
    [InlineData("http", "css", "text/css", "br", "br")]
    [InlineData("https", "js", "text/javascript", "gzip;q=0, br", "br")]
    [InlineData("https", "css", "text/css", "br;q=0, gzip", "gzip")]
    [InlineData("https", "js", "text/javascript", "br;q=0, *;q=1", "gzip")]
    [InlineData("https", "js", "text/javascript", "*;q=1, br;q=0", "gzip")]
    [InlineData("https", "js", "text/javascript", "gzip;q=0, *;q=1", "br")]
    public async Task Bundles_negotiate_lossless_compression(
        string scheme, string extension, string mime, string accept, string encoding)
    {
        using var client = fixture.CreateClient(scheme);
        client.DefaultRequestHeaders.AcceptEncoding.ParseAdd(accept);
        using var response = await client.GetAsync($"/spa/assets/app.{extension}");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(mime, response.Content.Headers.ContentType?.MediaType);
        Assert.Contains("Accept-Encoding", response.Headers.Vary);
        Assert.Equal(encoding, Assert.Single(response.Content.Headers.ContentEncoding));
        var bytes = await response.Content.ReadAsByteArrayAsync();
        Assert.True(bytes.Length < SpaAssetFixture.Bundle.Length);
        using var raw = new MemoryStream(bytes);
        using Stream decoded = encoding == "br"
            ? new BrotliStream(raw, CompressionMode.Decompress)
            : new GZipStream(raw, CompressionMode.Decompress);
        using var buffer = new MemoryStream();
        await decoded.CopyToAsync(buffer);
        Assert.Equal(SpaAssetFixture.Bundle, buffer.ToArray());
    }

    [Theory]
    [InlineData(null)]
    [InlineData("identity")]
    [InlineData("unsupported")]
    [InlineData("gzip;q=0, br;q=0")]
    [InlineData("br;q=0, gzip;q=0, *;q=1")]
    [InlineData("*;q=1, gzip;q=0, br;q=0")]
    public async Task Identity_also_varies_by_accept_encoding(string? encoding)
    {
        using var client = fixture.CreateClient();
        if (encoding != null)
            client.DefaultRequestHeaders.AcceptEncoding.ParseAdd(encoding);
        using var response = await client.GetAsync("/spa/assets/app.js");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Contains("Accept-Encoding", response.Headers.Vary);
        Assert.Empty(response.Content.Headers.ContentEncoding);
        Assert.Equal(SpaAssetFixture.Bundle, await response.Content.ReadAsByteArrayAsync());
    }

    [Theory]
    [InlineData("identity")]
    [InlineData("gzip")]
    [InlineData("br")]
    public async Task Matching_validator_revalidates_the_selected_representation(string encoding)
    {
        using var client = fixture.CreateClient();
        client.DefaultRequestHeaders.AcceptEncoding.ParseAdd(encoding);
        const string path = "/spa/assets/app.js";
        using var full = await client.GetAsync(path);
        var tag = Assert.IsType<EntityTagHeaderValue>(full.Headers.ETag);
        Assert.Equal(encoding != "identity", tag.IsWeak);
        using var conditional = new HttpRequestMessage(HttpMethod.Get, path);
        conditional.Headers.IfNoneMatch.Add(tag);
        using var cached = await client.SendAsync(conditional);
        Assert.Equal(HttpStatusCode.NotModified, cached.StatusCode);
        Assert.Equal(tag, cached.Headers.ETag);
        Assert.Contains("Accept-Encoding", cached.Headers.Vary);
        Assert.Empty(await cached.Content.ReadAsByteArrayAsync());
    }

    [Theory]
    [InlineData("identity", HttpStatusCode.PartialContent)]
    [InlineData("gzip", HttpStatusCode.OK)]
    [InlineData("br", HttpStatusCode.OK)]
    public async Task Only_identity_can_authorize_an_identity_range(string encoding, HttpStatusCode expected)
    {
        using var client = fixture.CreateClient();
        const string path = "/spa/assets/app.js";
        using var original = new HttpRequestMessage(HttpMethod.Get, path);
        original.Headers.AcceptEncoding.ParseAdd(encoding);
        using var full = await client.SendAsync(original);
        using var range = new HttpRequestMessage(HttpMethod.Get, path);
        range.Headers.Range = new RangeHeaderValue(2, 19);
        range.Headers.TryAddWithoutValidation("If-Range", full.Headers.ETag!.ToString());
        using var result = await client.SendAsync(range);
        Assert.Equal(expected, result.StatusCode);
        Assert.Empty(result.Content.Headers.ContentEncoding);
        Assert.Equal(expected == HttpStatusCode.OK ? SpaAssetFixture.Bundle : SpaAssetFixture.Bundle[2..20],
            await result.Content.ReadAsByteArrayAsync());
    }

    [Fact]
    public async Task Unconditional_range_returns_uncompressed_bytes()
    {
        using var client = fixture.CreateClient();
        using var range = new HttpRequestMessage(HttpMethod.Get, "/spa/assets/app.js");
        range.Headers.AcceptEncoding.ParseAdd("br, gzip");
        range.Headers.Range = new RangeHeaderValue(2, 19);
        using var partial = await client.SendAsync(range);
        Assert.Equal(HttpStatusCode.PartialContent, partial.StatusCode);
        Assert.Empty(partial.Content.Headers.ContentEncoding);
        Assert.Equal(SpaAssetFixture.Bundle[2..20], await partial.Content.ReadAsByteArrayAsync());
    }

    [Theory]
    [InlineData("/meal-plan", HttpStatusCode.OK)]
    [InlineData("/api/v1/auth/session", HttpStatusCode.OK)]
    [InlineData("/api/v1/shell/nav-status", HttpStatusCode.Unauthorized)]
    [InlineData("/unrelated.js", HttpStatusCode.OK)]
    [InlineData("/spa/assets/other.html", HttpStatusCode.OK)]
    [InlineData("/spa/assets/missing.js", HttpStatusCode.NotFound)]
    [InlineData("/app/assets/app.js", HttpStatusCode.NotFound)]
    [InlineData("/MealPlan", HttpStatusCode.Redirect)]
    public async Task Other_responses_are_uncompressed(string path, HttpStatusCode expected)
    {
        using var client = fixture.CreateClient();
        client.DefaultRequestHeaders.AcceptEncoding.ParseAdd("br, gzip");
        using var response = await client.GetAsync(path);
        Assert.Equal(expected, response.StatusCode);
        Assert.Empty(response.Content.Headers.ContentEncoding);
    }
}

// Exercise the real web pipeline without requiring a Vite build for the Web suite.
public sealed class SpaAssetFixture : IDisposable
{
    public static readonly byte[] Bundle = System.Text.Encoding.UTF8.GetBytes(
        string.Concat(Enumerable.Repeat("/* public SPA asset */\n", 128)));

    private readonly DirectoryInfo _root = Directory.CreateTempSubdirectory();
    private readonly ApiAnonymousFactory _factory = new();
    private readonly WebApplicationFactory<Program> _app;

    public SpaAssetFixture()
    {
        foreach (var path in new[] { "spa/index.html", "spa/assets/app.js", "spa/assets/app.css",
                                     "spa/assets/other.html", "unrelated.js", "app/assets/app.js" })
        {
            var file = Path.Combine(_root.FullName, path);
            Directory.CreateDirectory(Path.GetDirectoryName(file)!);
            File.WriteAllBytes(file, Bundle);
        }
        _app = _factory.WithWebHostBuilder(builder => builder.UseWebRoot(_root.FullName));
    }

    public HttpClient CreateClient(string scheme = "https") =>
        _app.CreateClient(new WebApplicationFactoryClientOptions
        {
            BaseAddress = new Uri($"{scheme}://localhost"),
            AllowAutoRedirect = false
        });

    public void Dispose()
    {
        _factory.Dispose();
        _root.Delete(recursive: true);
    }
}
