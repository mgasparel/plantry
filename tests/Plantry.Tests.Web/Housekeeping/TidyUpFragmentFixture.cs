using Plantry.Infrastructure.Housekeeping;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Plantry.SharedKernel;
using Plantry.Tests.Web.Infrastructure;
using Plantry.Housekeeping.Domain;
using Plantry.Web.Housekeeping;

namespace Plantry.Tests.Web.Housekeeping;

public sealed class TidyUpFragmentFactory : WebApplicationFactory<Program>
{
    public static readonly DetectorId TestDetectorId = new("test-oob-detector");
    public static readonly Guid SubjectId = Guid.Parse("55555555-0000-0000-0000-500000000001");
    public const string FactsFingerprint = "fp-v1";

    public static Finding TestFinding => new(
        TestDetectorId,
        SubjectId,
        "Test Widget",
        "3 units affected",
        "Might quietly annoy you later.",
        "/Catalog",
        "Fix in Catalog",
        FactsFingerprint);

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseEnvironment("Testing");
        builder.ConfigureTestServices(services =>
        {
            services.AddAuthentication(opts =>
                {
                    opts.DefaultScheme = TestAuthHandler.SchemeName;
                    opts.DefaultAuthenticateScheme = TestAuthHandler.SchemeName;
                    opts.DefaultChallengeScheme = TestAuthHandler.SchemeName;
                })
                .AddScheme<AuthenticationSchemeOptions, TestAuthHandler>(TestAuthHandler.SchemeName, _ => { });

            services.RemoveAll<IDismissalRepository>();
            services.AddSingleton<IDismissalRepository>(new FakeDismissalRepository());

            // Drop the real detector catalogue (StockUnitUnconvertibleDetector, RecipeConversionGapDetector
            // — both need Postgres-backed readers) and register exactly one fake so GetTidyUpPageQuery's
            // IEnumerable<IProblemDetector> resolves to a single, controlled finding.
            services.RemoveAll<IProblemDetector>();
            services.AddSingleton<IProblemDetector>(new FakeProblemDetector(TestFinding));
        });
    }

    /// <summary>Creates an authenticated HTTP client for the given household.</summary>
    public HttpClient CreateAuthClient(Guid householdId)
    {
        var client = CreateClient();
        client.DefaultRequestHeaders.Add(TestAuthHandler.HouseholdHeader, householdId.ToString());
        return client;
    }
}

public sealed class FakeProblemDetector(Finding finding) : IProblemDetector
{
    public DetectorId Id => finding.DetectorId;
    public Severity Severity => Severity.Advisory;
    public string GroupTitle => "Test Findings";
    public string GroupConsequence => "Test consequence copy.";
    public string IconName => "i-scale";

    public Task<IReadOnlyList<Finding>> DetectAsync(CancellationToken ct = default) =>
        Task.FromResult<IReadOnlyList<Finding>>([finding]);
}

public sealed class FakeDismissalRepository : IDismissalRepository
{
    private readonly List<Dismissal> _items = [];

    public Task<IReadOnlyList<Dismissal>> ListForHouseholdAsync(
        HouseholdId householdId, CancellationToken ct = default) =>
        Task.FromResult<IReadOnlyList<Dismissal>>(
            _items.Where(d => d.HouseholdId == householdId).ToList());

    public Task<Dismissal?> FindAsync(
        HouseholdId householdId, DetectorId detectorId, Guid subjectId, CancellationToken ct = default) =>
        Task.FromResult(_items.FirstOrDefault(
            d => d.HouseholdId == householdId && d.DetectorId == detectorId && d.SubjectId == subjectId));

    public Task AddAsync(Dismissal dismissal, CancellationToken ct = default)
    {
        _items.Add(dismissal);
        return Task.CompletedTask;
    }

    public Task RemoveAsync(Dismissal dismissal, CancellationToken ct = default)
    {
        _items.Remove(dismissal);
        return Task.CompletedTask;
    }

    public Task SaveChangesAsync(CancellationToken ct = default) => Task.CompletedTask;
}
