using Plantry.Identity.Services;
using Plantry.Intake.Services;
using Plantry.Market.Services;
using Plantry.Pantry.Services;
using Plantry.Planning.Services;
using Plantry.Recipes.Services;
using Microsoft.Extensions.DependencyInjection;
using Plantry.Pantry.Application;
using Plantry.Market.Application;
using Plantry.Intake.Application;
using Plantry.Planning.Application;
using Plantry.Recipes.Application;

namespace Plantry.Core;

/// <summary>Application services share one household and request cache per scope.</summary>
public static class CoreServiceCollectionExtensions
{
    public static IServiceCollection AddCoreServices(this IServiceCollection services)
    {
        services.AddScoped<ITakeStockReader, TakeStockReaderAdapter>();
        services.AddScoped<ITakeStockCatalogWriter, TakeStockCatalogWriterAdapter>();
        services.AddScoped<HouseholdExpiryDefaultsAccessor>();
        services.AddScoped<IHouseholdExpiryDefaultsReader>(sp => sp.GetRequiredService<HouseholdExpiryDefaultsAccessor>());
        services.AddScoped<UnitCodesAccessor>();
        services.AddScoped<DisplayCurrencyAccessor>();
        services.AddScoped<IUnitPriceCalculator, UnitPriceCalculator>();
        services.AddScoped<ICatalogStoreReader, CatalogStoreReader>();
        services.AddScoped<ICatalogStoreWriter, CatalogStoreWriter>();
        services.AddScoped<Plantry.Market.Application.ICatalogProductReader, DealCatalogProductReader>();
        services.AddScoped<DealShoppingListWriter>();
        services.AddScoped<ITagReader, TagReader>();
        services.AddScoped<Plantry.Identity.Application.IHouseholdMemberReader, HouseholdMemberReader>();
        services.AddScoped<IMealPlanStockReader, MealPlanStockReader>();
        services.AddScoped<IMealPlanExpiringStockReader, MealPlanExpiringStockReader>();
        services.AddScoped<IMealPlanCookStatusReader, MealPlanCookStatusReader>();
        services.AddScoped<IMealPlanEatWriter, MealPlanEatWriter>();
        services.AddScoped<IShoppingCatalogReader, ShoppingCatalogReader>();
        services.AddScoped<IShoppingPantryReader, ShoppingPantryReader>();
        services.AddScoped<IShoppingDealAttributionReader, ShoppingDealAttributionReader>();
        services.AddScoped<IShoppingDealReader, ShoppingDealReader>();
        services.AddScoped<IShoppingPriceReader, ShoppingPriceReader>();
        services.AddScoped<Plantry.Recipes.Application.ICatalogProductReader, RecipeCatalogProductReader>();
        services.AddScoped<ICatalogWriter, CatalogWriter>();
        services.AddScoped<IUnitConverter, ProductUnitConverter>();
        services.AddScoped<IQuantityFormatter, RecipeQuantityFormatter>();
        services.AddScoped<IInventoryStockReader, InventoryStockReader>();
        services.AddScoped<IInventoryConsumer, InventoryConsumer>();
        services.AddScoped<IInventoryProducer, InventoryProducer>();
        services.AddScoped<IPriceReader, RecipePriceReader>();
        services.AddScoped<PriceHistoryReader>();
        services.AddScoped<IShoppingListWriter, ShoppingListWriter>();
        services.AddScoped<ICreateProductPort, IntakeCreateProductService>();
        services.AddScoped<IAddStockPort, IntakeAddStockService>();
        services.AddScoped<IRecordPricePort, IntakeRecordPriceService>();
        services.AddScoped<IEnsurePurchaseStorePort, IntakeEnsurePurchaseStoreService>();
        services.AddScoped<ISeedConversionPort, IntakeSeedConversionService>();
        services.AddScoped<IAmendStockPort, IntakeAmendStockService>();
        services.AddScoped<IAmendPricePort, IntakeAmendPriceService>();
        services.AddScoped<StockProvenanceReader>();
        services.AddScoped<AmendableLineReader>();

        return services;
    }
}
