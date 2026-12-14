using Plantry.Pantry.Domain;
using Plantry.SharedKernel;
using Plantry.Web.Api;

namespace Plantry.Tests.Unit.Catalog.Application;

public sealed class CategorySortTests
{
    [Theory]
    [InlineData("name", "Alpha", "Zeta")]
    [InlineData("name-desc", "Zeta", "Alpha")]
    public void Api_sorts_categories_by_name_without_changing_manual_order(
        string sort, string first, string last)
    {
        var repository = CreateRepository();
        var categories = CatalogEndpoints.ApplyCategorySort(repository.Items, sort);
        Assert.Equal(first, categories[0].Name);
        Assert.Equal(last, categories[1].Name);
        Assert.Equal(0, repository.Items.Single(c => c.Name == "Zeta").SortOrder);
        Assert.Equal(10, repository.Items.Single(c => c.Name == "Alpha").SortOrder);
    }

    [Fact]
    public void IsSortedRequest_accepts_canonical_and_descending_query_forms()
    {
        Assert.All(new[] { "name", "name-desc", "expiry", "expiry-desc" },
            sort => Assert.True(CatalogEndpoints.IsSortedCategoryRequest(sort)));
        Assert.False(CatalogEndpoints.IsSortedCategoryRequest(null));
        Assert.False(CatalogEndpoints.IsSortedCategoryRequest("manual"));
    }

    private static FakeCategoryRepository CreateRepository()
    {
        var household = HouseholdId.New();
        var repository = new FakeCategoryRepository();
        repository.Items.Add(Category.Create(household, "Zeta", sortOrder: 0));
        repository.Items.Add(Category.Create(household, "Alpha", sortOrder: 10));
        return repository;
    }
}
