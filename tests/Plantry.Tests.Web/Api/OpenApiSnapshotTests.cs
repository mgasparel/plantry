using System.Net;
using System.Text.Encodings.Web;
using System.Text.Json;
using Xunit;

namespace Plantry.Tests.Web.Api;

/// <summary>
/// Enforces ADR-025 C# ↔ OpenAPI contract stability: the compiled <c>/openapi/v1.json</c>
/// document served by <c>Plantry.Web</c> must match the checked-in snapshot
/// <c>src/Plantry.Web.Client/openapi-v1.json</c> that feeds <c>openapi-typescript</c>.
/// Run with <c>UPDATE_OPENAPI_SNAPSHOT=1</c> after intentionally adding/changing an endpoint.
/// </summary>
public sealed class OpenApiSnapshotTests : IClassFixture<ApiAnonymousFactory>
{
    private static readonly JsonSerializerOptions PrettyOptions = new()
    {
        WriteIndented = true,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    private readonly ApiAnonymousFactory _factory;

    public OpenApiSnapshotTests(ApiAnonymousFactory factory) => _factory = factory;

    [Fact]
    public async Task OpenApi_v1_schema_matches_committed_client_snapshot()
    {
        using var client = _factory.CreateClient();

        var resp = await client.GetAsync("/openapi/v1.json");
        Assert.Equal(HttpStatusCode.OK, resp.StatusCode);

        var raw = await resp.Content.ReadAsStringAsync();
        using var parsed = JsonDocument.Parse(raw);
        var formatted = JsonSerializer.Serialize(parsed.RootElement, PrettyOptions).Replace("\r\n", "\n") + "\n";

        var snapshotPath = Path.Combine(LocateRepoRoot(), "src", "Plantry.Web.Client", "openapi-v1.json");

        if (Environment.GetEnvironmentVariable("UPDATE_OPENAPI_SNAPSHOT") == "1")
        {
            Directory.CreateDirectory(Path.GetDirectoryName(snapshotPath)!);
            await File.WriteAllTextAsync(snapshotPath, formatted);
        }

        Assert.True(
            File.Exists(snapshotPath),
            $"Missing OpenAPI snapshot at {snapshotPath}. Run with UPDATE_OPENAPI_SNAPSHOT=1 to generate it.");

        var committed = (await File.ReadAllTextAsync(snapshotPath)).Replace("\r\n", "\n");
        Assert.Equal(committed, formatted);
    }

    private static string LocateRepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null)
        {
            if (File.Exists(Path.Combine(dir.FullName, "Plantry.sln")))
                return dir.FullName;
            dir = dir.Parent;
        }
        throw new InvalidOperationException("Could not locate repo root (Plantry.sln).");
    }
}
