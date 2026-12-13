import { RecipesPage, RecipeDetailPage } from './pages/recipes/RecipePages';
import { RecipeEditorPage } from './pages/recipes/RecipeEditorPage';
import { RecipeCookPage } from './pages/recipes/RecipeCookPage';
import { BrowserRouter, Navigate, Route, Routes, useLocation } from 'react-router-dom';
import { IntakeUploadPage } from './pages/intake/IntakeUploadPage';
import { IntakeManualPage } from './pages/intake/IntakeManualPage';
import { IntakeHistoryPage, IntakeSessionPage, IntakeDonePage } from './pages/intake/IntakeHistory';
import { IntakeReviewPage } from './pages/intake/IntakeReviewPage';
import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import { AuthProvider, useAuth } from './auth/AuthContext';
import { AppShell } from './components/AppShell';
import { ToastProvider } from './components/ui/ToastContext';
import { AccessDeniedPage } from './pages/AccessDeniedPage';
import { JoinPage } from './pages/JoinPage';
import { LoginPage } from './pages/LoginPage';
import { MigratingPlaceholderPage } from './pages/MigratingPlaceholderPage';
import { PrivacyPage } from './pages/PrivacyPage';
import { RegisterPage } from './pages/RegisterPage';
import { TidyUpPage } from './pages/tidy-up/TidyUpPage';
import { TodayPage } from './pages/today/TodayPage';
import { PantryPage } from './pages/pantry/PantryPage';
import { PantryProductDetailPage } from './pages/pantry/PantryProductDetailPage';
import { ShoppingPage } from './pages/shopping/ShoppingPage';
import { DealsPage } from './pages/deals/DealsPage';
import { DealReviewPage } from './pages/deals/DealReviewPage';
import { TakeStockIndexPage } from './pages/take-stock/TakeStockIndexPage';
import { TakeStockWalkPage } from './pages/take-stock/TakeStockWalkPage';
import { TakeStockNoLocationPage } from './pages/take-stock/TakeStockNoLocationPage';
import { CatalogHubPage } from './pages/catalog/CatalogHubPage';
import { UnitsPage } from './pages/catalog/UnitsPage';
import { CategoriesPage } from './pages/catalog/CategoriesPage';
import { LocationsPage } from './pages/catalog/LocationsPage';
import { ProductCreatePage } from './pages/catalog/ProductCreatePage';
import { ProductDetailPage } from './pages/catalog/ProductDetailPage';
import { SettingsHubPage } from './pages/settings/SettingsHubPage';
import { MembersSettingsPage } from './pages/settings/MembersSettingsPage';
import { CurrencySettingsPage } from './pages/settings/CurrencySettingsPage';
import { TagsSettingsPage } from './pages/settings/TagsSettingsPage';
import { MealSlotsSettingsPage } from './pages/settings/MealSlotsSettingsPage';
import { PreferencesSettingsPage } from './pages/settings/PreferencesSettingsPage';
import { MealPlanningSettingsPage } from './pages/settings/MealPlanningSettingsPage';
import { PantrySettingsPage } from './pages/settings/PantrySettingsPage';
import { ExpirySettingsPage } from './pages/settings/ExpirySettingsPage';
import { AiSettingsPage } from './pages/settings/AiSettingsPage';
import { StoresSettingsPage } from './pages/settings/StoresSettingsPage';

const queryClient = new QueryClient({
  defaultOptions: {
    queries: {
      refetchOnWindowFocus: false,
    },
  },
});

function RequireAuth({ children }: { children: React.ReactNode }) {
  const { session, isLoading } = useAuth();
  const location = useLocation();

  if (isLoading) {
    return null;
  }

  if (!session?.authenticated) {
    return <Navigate to="/login" state={{ from: location.pathname + location.search }} replace />;
  }

  return <>{children}</>;
}

export function AppRoutes() {
  return (
    <Routes>
      <Route path="/login" element={<LoginPage />} />
      <Route path="/register" element={<RegisterPage />} />
      <Route path="/join" element={<JoinPage />} />
      <Route path="/access-denied" element={<AccessDeniedPage />} />
      <Route path="/privacy" element={<PrivacyPage />} />

      <Route
        element={
          <RequireAuth>
            <AppShell />
          </RequireAuth>
        }
      >
        <Route path="/" element={<Navigate to="/today" replace />} />
        {/* Slice 3: Today */}
        <Route path="/today" element={<TodayPage />} />
        <Route path="/recipes" element={<RecipesPage />} />
        <Route path="/recipes/new" element={<RecipeEditorPage />} />
        <Route path="/recipes/:id" element={<RecipeDetailPage />} />
        <Route path="/recipes/:id/edit" element={<RecipeEditorPage />} />
        <Route path="/recipes/:id/cook" element={<RecipeCookPage />} />
        <Route
          path="/meal-plan/*"
          element={<MigratingPlaceholderPage title="Meal Plan" sliceLabel="Slice 8" legacyHref="/MealPlan" />}
        />
        {/* Slice 4: Shopping & Deals */}
        <Route path="/shopping" element={<ShoppingPage />} />
        <Route path="/deals" element={<DealsPage />} />
        <Route path="/deals/review" element={<DealReviewPage />} />
        <Route path="/intake" element={<Navigate to="/intake/upload" replace />} />
        <Route path="/intake/upload" element={<IntakeUploadPage />} />
        <Route path="/intake/manual" element={<IntakeManualPage />} />
        <Route path="/intake/history" element={<IntakeHistoryPage />} />
        <Route path="/intake/session/:sessionId" element={<IntakeSessionPage />} />
        <Route path="/intake/done/:sessionId" element={<IntakeDonePage />} />
        <Route path="/intake/review/:sessionId" element={<IntakeReviewPage />} />
        {/* Slice 5: Take Stock */}
        <Route path="/pantry/take-stock" element={<TakeStockIndexPage />} />
        <Route path="/pantry/take-stock/no-location" element={<TakeStockNoLocationPage />} />
        <Route path="/pantry/take-stock/walk/:locationId" element={<TakeStockWalkPage />} />
        <Route path="/pantry/take-stock/:locationId" element={<TakeStockWalkPage />} />
        {/* Slice 3: Pantry */}
        <Route path="/pantry" element={<PantryPage />} />
        <Route path="/pantry/products/detail/:id" element={<PantryProductDetailPage />} />
        <Route path="/pantry/products/:id" element={<PantryProductDetailPage />} />

        {/* Slice 2: Tidy Up */}
        <Route path="/tidy-up" element={<TidyUpPage />} />

        {/* Slice 2: Catalog */}
        <Route path="/catalog" element={<CatalogHubPage />} />
        <Route path="/catalog/units" element={<UnitsPage />} />
        <Route path="/catalog/categories" element={<CategoriesPage />} />
        <Route path="/catalog/locations" element={<LocationsPage />} />
        <Route path="/catalog/products" element={<Navigate to="/pantry" replace />} />
        <Route path="/catalog/products/create" element={<ProductCreatePage />} />
        <Route path="/catalog/products/:id" element={<ProductDetailPage />} />

        {/* Slice 2: Settings */}
        <Route path="/settings" element={<SettingsHubPage />} />
        <Route path="/settings/members" element={<MembersSettingsPage />} />
        <Route path="/settings/currency" element={<CurrencySettingsPage />} />
        <Route path="/settings/tags" element={<TagsSettingsPage />} />
        <Route path="/settings/meal-slots" element={<MealSlotsSettingsPage />} />
        <Route path="/settings/preferences" element={<PreferencesSettingsPage />} />
        <Route path="/settings/meal-planning" element={<MealPlanningSettingsPage />} />
        <Route path="/settings/pantry" element={<PantrySettingsPage />} />
        <Route path="/settings/expiry" element={<ExpirySettingsPage />} />
        <Route path="/settings/ai" element={<AiSettingsPage />} />
        <Route path="/settings/stores" element={<StoresSettingsPage />} />
        <Route path="/settings/stores-and-deals" element={<StoresSettingsPage />} />

        <Route path="*" element={<Navigate to="/today" replace />} />
      </Route>
    </Routes>
  );
}

export function App() {
  return (
    <QueryClientProvider client={queryClient}>
      <ToastProvider>
        <BrowserRouter basename="/app">
          <AuthProvider>
            <AppRoutes />
          </AuthProvider>
        </BrowserRouter>
      </ToastProvider>
    </QueryClientProvider>
  );
}
