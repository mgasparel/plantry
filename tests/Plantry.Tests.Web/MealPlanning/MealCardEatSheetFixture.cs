using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Plantry.Identity.Infrastructure;
using Plantry.Planning.Application;
using Plantry.Planning.Domain;
using Plantry.SharedKernel;
using Plantry.SharedKernel.Domain;
using Plantry.Tests.Web.Infrastructure;
using Plantry.Tests.Web.MealPlanning;
using Plantry.Web.MealPlanning;
using Xunit;

namespace Plantry.Tests.Web.MealPlanning;

internal sealed class SingleProductStockReader(Guid productId, decimal onHand, Guid unitId) : IMealPlanStockReader
{
    public Task<MealPlanProductStock?> FindStockAsync(Guid pid, CancellationToken ct = default) =>
        Task.FromResult<MealPlanProductStock?>(
            pid == productId ? new MealPlanProductStock(pid, onHand, unitId, null) : null);
}
