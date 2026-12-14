using Plantry.Identity.Services;
using Plantry.Pantry.Services;
using Microsoft.Extensions.DependencyInjection;
using Plantry.Core;
using Plantry.Pantry.Application;
using Plantry.Planning.Application;
using Plantry.Planning.Infrastructure;

namespace Plantry.Tests.Architecture;

public sealed class CoreRegistrationLifetimeTests
{
    [Fact]
    public void Household_services_and_caches_are_scoped()
    {
        var services = new ServiceCollection().AddCoreServices().AddPlanningReaders();
        Assert.All(services, d => Assert.Equal(ServiceLifetime.Scoped, d.Lifetime));
        Type[] required = [typeof(IMealPlanCatalogProductReader), typeof(UnitCodesAccessor),
            typeof(DisplayCurrencyAccessor), typeof(HouseholdExpiryDefaultsAccessor)];
        foreach (var type in required)
            Assert.Single(services, d => d.ServiceType == type);
    }
}
