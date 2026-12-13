import { BrowserRouter, Navigate, Route, Routes, useLocation } from 'react-router-dom';
import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import { AuthProvider, useAuth } from './auth/AuthContext';
import { AppShell } from './components/AppShell';
import { AccessDeniedPage } from './pages/AccessDeniedPage';
import { JoinPage } from './pages/JoinPage';
import { LoginPage } from './pages/LoginPage';
import { MigratingPlaceholderPage } from './pages/MigratingPlaceholderPage';
import { PrivacyPage } from './pages/PrivacyPage';
import { RegisterPage } from './pages/RegisterPage';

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
        <Route
          path="/today"
          element={<MigratingPlaceholderPage title="Today" sliceLabel="Slice 3" legacyHref="/Today" />}
        />
        <Route
          path="/recipes/*"
          element={<MigratingPlaceholderPage title="Recipes" sliceLabel="Slice 7" legacyHref="/Recipes" />}
        />
        <Route
          path="/meal-plan/*"
          element={<MigratingPlaceholderPage title="Meal Plan" sliceLabel="Slice 8" legacyHref="/MealPlan" />}
        />
        <Route
          path="/shopping/*"
          element={<MigratingPlaceholderPage title="Shopping" sliceLabel="Slice 4" legacyHref="/Shopping" />}
        />
        <Route
          path="/deals/*"
          element={<MigratingPlaceholderPage title="Deals" sliceLabel="Slice 4" legacyHref="/Deals" />}
        />
        <Route
          path="/intake/manual"
          element={
            <MigratingPlaceholderPage
              title="Enter a purchase"
              sliceLabel="Slice 6"
              legacyHref="/Intake/Manual"
            />
          }
        />
        <Route
          path="/intake/*"
          element={<MigratingPlaceholderPage title="Intake" sliceLabel="Slice 6" legacyHref="/Intake/Upload" />}
        />
        <Route
          path="/pantry/take-stock/*"
          element={
            <MigratingPlaceholderPage
              title="Take Stock"
              sliceLabel="Slice 5"
              legacyHref="/pantry/take-stock"
            />
          }
        />
        <Route
          path="/pantry/*"
          element={<MigratingPlaceholderPage title="Pantry" sliceLabel="Slice 3" legacyHref="/Pantry" />}
        />
        <Route
          path="/catalog/*"
          element={<MigratingPlaceholderPage title="Catalog" sliceLabel="Slice 2" legacyHref="/Catalog" />}
        />
        <Route
          path="/tidy-up/*"
          element={<MigratingPlaceholderPage title="Tidy Up" sliceLabel="Slice 2" legacyHref="/TidyUp" />}
        />
        <Route
          path="/settings/*"
          element={<MigratingPlaceholderPage title="Settings" sliceLabel="Slice 2" legacyHref="/Settings" />}
        />
        <Route path="*" element={<Navigate to="/today" replace />} />
      </Route>
    </Routes>
  );
}

export function App() {
  return (
    <QueryClientProvider client={queryClient}>
      <BrowserRouter basename="/app">
        <AuthProvider>
          <AppRoutes />
        </AuthProvider>
      </BrowserRouter>
    </QueryClientProvider>
  );
}
