using System.Reflection;
using System.Runtime.CompilerServices;
using System.Xml.Linq;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using NetArchTest.Rules;

namespace Plantry.Tests.Architecture;

/// <summary>
/// ADR-026 allows references between features. Inspect the actual assemblies, including
/// Web, independently of which ones the test runner has loaded or how types are named.
/// </summary>
public sealed class BoundaryTests
{
    private static readonly string[] Forbidden = ["Microsoft.EntityFrameworkCore", "Microsoft.AspNetCore", "Microsoft.Extensions.Identity", "Npgsql"];

    private static bool IsInfrastructure(string name) =>
        name.EndsWith(".Infrastructure", StringComparison.Ordinal);

    private static bool IsForbidden(string name) =>
        Forbidden.Any(prefix => name == prefix || name.StartsWith(prefix + ".", StringComparison.Ordinal))
        || IsInfrastructure(name) || name == "Plantry.Web";

    [Fact]
    public void Core_has_no_persistence_or_transport_dependencies()
    {
        Assert.NotEmpty(ArchitectureProjects.Core);
        foreach (var project in ArchitectureProjects.Core)
        {
            var assembly = Assembly.Load(project);
            var references = assembly.GetReferencedAssemblies().Select(a => a.Name!);
            var file = Path.Combine(ArchitectureProjects.Root, "src", project, project + ".csproj");
            var declared = XDocument.Load(file).Descendants()
                .Where(e => e.Name.LocalName is "PackageReference" or "FrameworkReference" or "ProjectReference")
                .Select(e => ((string?)e.Attribute("Include") ?? "").Replace('\\', '/').Split('/').Last())
                .Select(name => name.Replace(".csproj", ""));

            // Only the legacy SharedKernel owns the RLS interceptor. This exception must
            // disappear with that assembly, never follow the interceptor into Core.
            var shared = project == "Plantry.SharedKernel";
            var violations = references.Concat(declared).Where(IsForbidden)
                .Where(name => !shared || name is not ("Microsoft.EntityFrameworkCore.Relational" or "Microsoft.EntityFrameworkCore"))
                .ToArray();
            Assert.True(violations.Length == 0, $"{project} references: {string.Join(", ", violations)}");

            Assert.Empty(ForbiddenTypeDependencies(assembly));
        }
    }

    // Namespace and assembly names can differ. In particular, ASP.NET Core Identity
    // types come from Microsoft.Extensions.Identity.* assemblies.
    private static IEnumerable<string> ForbiddenTypeDependencies(Assembly assembly)
    {
        var result = Types.InAssembly(assembly).Should().NotHaveDependencyOnAny(Forbidden).GetResult();
        return (result.FailingTypeNames ?? []).Where(name =>
            assembly.GetName().Name != "Plantry.SharedKernel"
            || name != "Plantry.SharedKernel.Tenancy.HouseholdRlsConnectionInterceptor");
    }

    [Fact]
    public void IdentityUser_subclass_is_rejected_even_when_assembly_name_differs() =>
        Assert.Contains(typeof(IdentityUserProbe).FullName!, ForbiddenTypeDependencies(typeof(IdentityUserProbe).Assembly));

    [Fact]
    public void Domain_entities_have_no_public_mutation_setters()
    {
        var domain = ArchitectureProjects.Core.SelectMany(name => Assembly.Load(name).GetTypes())
            .Where(t => t.Namespace?.Split('.').Contains("Domain") == true).ToArray();
        Assert.NotEmpty(domain);
        var violations = domain.SelectMany(t => t.GetProperties(BindingFlags.Instance | BindingFlags.Public | BindingFlags.DeclaredOnly))
            .Where(HasPublicSetter)
            .Select(p => $"{p.DeclaringType}.{p.Name}").ToArray();
        Assert.True(violations.Length == 0, string.Join(Environment.NewLine, violations));
    }

    private static bool HasPublicSetter(PropertyInfo property) =>
        property.SetMethod is { IsPublic: true } setter
        && !setter.ReturnParameter.GetRequiredCustomModifiers().Contains(typeof(IsExternalInit));

    [Fact]
    public void Only_infrastructure_defines_contexts_migrations_and_snapshots()
    {
        Assert.Contains("Plantry.Web", ArchitectureProjects.All);
        var types = ArchitectureProjects.All.SelectMany(name => Assembly.Load(name).GetTypes()).ToArray();
        Assert.Contains(types, t => t.IsSubclassOf(typeof(DbContext)));
        var misplaced = types.Where(t => t.IsSubclassOf(typeof(DbContext))
                                     || t.IsSubclassOf(typeof(Migration))
                                     || t.IsSubclassOf(typeof(ModelSnapshot)))
            .Where(t => !IsInfrastructure(t.Assembly.GetName().Name!))
            .Select(t => t.AssemblyQualifiedName).ToArray();
        Assert.True(misplaced.Length == 0, string.Join(Environment.NewLine, misplaced));
    }

    [Theory]
    [InlineData("Plantry.Infrastructure", true)]
    [InlineData("Plantry.Pantry.Infrastructure", true)]
    [InlineData("Microsoft.EntityFrameworkCore.Relational", true)]
    [InlineData("Microsoft.AspNetCore.App", true)]
    [InlineData("Microsoft.Extensions.Identity.Stores", true)]
    [InlineData("Microsoft.Extensions.Identity.Core", true)]
    [InlineData("Npgsql", true)]
    [InlineData("Plantry.Pantry", false)]
    [InlineData("Plantry.Recipes", false)]
    public void Core_dependency_policy(string name, bool forbidden) =>
        Assert.Equal(forbidden, IsForbidden(name));

    private sealed class Sample
    {
        public int Mutable { get; set; }
        public int Immutable { get; init; }
        public int Guarded { get; private set; }
    }

    [Fact]
    public void Initialization_and_guarded_mutations_are_allowed() =>
        Assert.Equal(nameof(Sample.Mutable), Assert.Single(typeof(Sample).GetProperties(), HasPublicSetter).Name);
}

internal static class ArchitectureProjects
{
    internal static string Root { get; } = RepoRoot();

    internal static string[] All { get; } = Directory.EnumerateDirectories(Path.Combine(Root, "src"), "Plantry.*")
        .Where(dir => File.Exists(Path.Combine(dir, Path.GetFileName(dir) + ".csproj")))
        .Select(dir => Path.GetFileName(dir))
        .Where(name => name is not ("Plantry.AppHost" or "Plantry.Migrator" or "Plantry.ServiceDefaults" or "Plantry.Migration.Grocy"))
        .ToArray();

    internal static IEnumerable<string> Core => All.Where(name =>
        !name.EndsWith(".Infrastructure", StringComparison.Ordinal)
        && name is not ("Plantry.Web" or "Plantry.Composition"));

    private static string RepoRoot()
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

internal sealed class IdentityUserProbe : Microsoft.AspNetCore.Identity.IdentityUser;
