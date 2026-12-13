import { useEffect, useState } from 'react';
import { Link, NavLink, Outlet, useLocation } from 'react-router-dom';
import { useQuery } from '@tanstack/react-query';
import { shellApi } from '../api/client';
import { useAuth } from '../auth/AuthContext';
import styles from './AppShell.module.css';

interface NavEntry {
  to: string;
  label: string;
  showBadge?: boolean;
}

const COOK_PLAN_LINKS: NavEntry[] = [
  { to: '/today', label: 'Today' },
  { to: '/recipes', label: 'Recipes' },
  { to: '/meal-plan', label: 'Meal Plan' },
];

const SHOP_LINKS: NavEntry[] = [
  { to: '/shopping', label: 'Shop' },
  { to: '/deals', label: 'Deals' },
  { to: '/intake/upload', label: 'Scan Receipt' },
];

const MANAGE_LINKS: NavEntry[] = [
  { to: '/pantry', label: 'Pantry' },
  { to: '/pantry/take-stock', label: 'Take Stock' },
  { to: '/catalog', label: 'Catalog' },
  { to: '/tidy-up', label: 'Tidy Up', showBadge: true },
];

export function AppShell() {
  const { session, logout } = useAuth();
  const location = useLocation();
  const [addOpen, setAddOpen] = useState(false);
  const [moreOpen, setMoreOpen] = useState(false);

  const navStatusQuery = useQuery({
    queryKey: ['shell', 'nav-status'],
    queryFn: shellApi.getNavStatus,
    enabled: Boolean(session?.authenticated),
    staleTime: 60_000,
  });

  const tidyUpCount = Number(navStatusQuery.data?.tidyUpCount ?? 0);

  useEffect(() => {
    function onKeyDown(e: KeyboardEvent) {
      if (e.key === 'Escape') {
        setAddOpen(false);
        setMoreOpen(false);
      }
    }
    window.addEventListener('keydown', onKeyDown);
    return () => window.removeEventListener('keydown', onKeyDown);
  }, []);

  async function handleSignOut() {
    setMoreOpen(false);
    await logout();
  }

  function renderNavItem(entry: NavEntry, onNavigate?: () => void) {
    const isExactPantry = entry.to === '/pantry';
    return (
      <li key={entry.to}>
        <NavLink
          to={entry.to}
          end={isExactPantry}
          onClick={onNavigate}
          className={({ isActive }) =>
            `${styles.navLink} ${isActive ? styles.navLinkActive : ''}`
          }
        >
          <span>{entry.label}</span>
          {entry.showBadge && tidyUpCount > 0 ? (
            <span className={styles.badge} data-testid="tidyup-badge">
              {tidyUpCount}
            </span>
          ) : null}
        </NavLink>
      </li>
    );
  }

  const pageLabel =
    [
      ...COOK_PLAN_LINKS, ...SHOP_LINKS, ...MANAGE_LINKS,
      { to: '/settings', label: 'Settings' },
      { to: '/intake/manual', label: 'Enter a purchase' },
      { to: '/intake/history', label: 'Intake history' },
      { to: '/intake/review', label: 'Review receipt' },
      { to: '/intake/session', label: 'Intake session' },
      { to: '/intake/done', label: 'Receipt added' },
    ].find(
      (item) => location.pathname === item.to || location.pathname.startsWith(`${item.to}/`),
    )?.label ?? 'Plantry';

  return (
    <div className={styles.shell}>
      <nav className={styles.sidebar} aria-label="Main navigation">
        <Link to="/today" className={styles.brand}>
          Plantry
        </Link>

        <ul className={styles.band} role="list">
          <li className={styles.bandLabel}>Cook &amp; Plan</li>
          {COOK_PLAN_LINKS.map((item) => renderNavItem(item))}
        </ul>

        <ul className={styles.band} role="list">
          <li className={styles.bandLabel}>Shop</li>
          {SHOP_LINKS.map((item) => renderNavItem(item))}
        </ul>

        <ul className={styles.band} role="list">
          <li className={styles.bandLabel}>Manage</li>
          {MANAGE_LINKS.map((item) => renderNavItem(item))}
        </ul>

        <div className={styles.footer}>
          {session?.isDevelopment ? (
            <>
              <a href="/Dev" className={styles.navLink}>
                Components (Legacy Dev)
              </a>
              <a href="/Import" className={styles.navLink}>
                Grocy Import (Legacy)
              </a>
            </>
          ) : null}
          <NavLink
            to="/settings"
            className={({ isActive }) =>
              `${styles.navLink} ${isActive ? styles.navLinkActive : ''}`
            }
          >
            Settings
          </NavLink>
          <button type="button" className={styles.navLink} onClick={handleSignOut}>
            Sign Out
          </button>
        </div>
      </nav>

      <div className={styles.contentColumn}>
        <header className={styles.topbar}>
          <span className={styles.topbarTitle}>{pageLabel}</span>
          {session?.household?.name ? (
            <span className={styles.householdPill}>{session.household.name}</span>
          ) : null}
        </header>

        <main id="main-content" className={styles.main}>
          <Outlet />
        </main>
      </div>

      <nav className={styles.bottomNav} aria-label="Mobile navigation">
        <NavLink
          to="/today"
          className={({ isActive }) =>
            `${styles.bottomItem} ${isActive ? styles.bottomItemActive : ''}`
          }
        >
          Today
        </NavLink>
        <NavLink
          to="/recipes"
          className={({ isActive }) =>
            `${styles.bottomItem} ${isActive ? styles.bottomItemActive : ''}`
          }
        >
          Recipes
        </NavLink>
        <button
          type="button"
          className={styles.bottomItem}
          aria-haspopup="dialog"
          onClick={() => setAddOpen(true)}
        >
          Add
        </button>
        <NavLink
          to="/shopping"
          className={({ isActive }) =>
            `${styles.bottomItem} ${isActive ? styles.bottomItemActive : ''}`
          }
        >
          Shop
        </NavLink>
        <button
          type="button"
          className={styles.bottomItem}
          aria-haspopup="dialog"
          onClick={() => setMoreOpen(true)}
        >
          More
          {tidyUpCount > 0 ? <span className={styles.dot} aria-label={`${tidyUpCount} tidy up items`} /> : null}
        </button>
      </nav>

      {addOpen ? (
        <div
          className={styles.sheetBackdrop}
          role="dialog"
          aria-modal="true"
          aria-label="Add"
          onClick={() => setAddOpen(false)}
        >
          <div className={styles.sheetPanel} onClick={(e) => e.stopPropagation()}>
            <div className={styles.sheetHeader}>
              <h2 className={styles.sheetTitle}>Add</h2>
              <button
                type="button"
                className={styles.sheetClose}
                aria-label="Close"
                onClick={() => setAddOpen(false)}
              >
                &times;
              </button>
            </div>
            <Link
              to="/intake/upload"
              className={styles.quickAddOption}
              onClick={() => setAddOpen(false)}
            >
              <span className={styles.quickAddLabel}>Scan receipt</span>
              <span className={styles.quickAddSub}>Import items from a receipt photo</span>
            </Link>
            <Link
              to="/intake/manual"
              className={styles.quickAddOption}
              onClick={() => setAddOpen(false)}
            >
              <span className={styles.quickAddLabel}>Enter a purchase</span>
              <span className={styles.quickAddSub}>Type what you bought, no receipt needed</span>
            </Link>
            <Link
              to="/pantry/take-stock"
              className={styles.quickAddOption}
              onClick={() => setAddOpen(false)}
            >
              <span className={styles.quickAddLabel}>Count stock</span>
              <span className={styles.quickAddSub}>Walk a location and record what is on hand</span>
            </Link>
          </div>
        </div>
      ) : null}

      {moreOpen ? (
        <div
          className={styles.sheetBackdrop}
          role="dialog"
          aria-modal="true"
          aria-label="More"
          onClick={() => setMoreOpen(false)}
        >
          <div className={styles.sheetPanel} onClick={(e) => e.stopPropagation()}>
            <div className={styles.sheetHeader}>
              <h2 className={styles.sheetTitle}>More</h2>
              <button
                type="button"
                className={styles.sheetClose}
                aria-label="Close"
                onClick={() => setMoreOpen(false)}
              >
                &times;
              </button>
            </div>
            <ul className={styles.band} role="list">
              <li className={styles.bandLabel}>Cook &amp; Plan</li>
              {renderNavItem({ to: '/meal-plan', label: 'Meal Plan' }, () => setMoreOpen(false))}
            </ul>
            <ul className={styles.band} role="list">
              <li className={styles.bandLabel}>Shop</li>
              {renderNavItem({ to: '/deals', label: 'Deals' }, () => setMoreOpen(false))}
              {renderNavItem({ to: '/intake/upload', label: 'Scan Receipt' }, () => setMoreOpen(false))}
            </ul>
            <ul className={styles.band} role="list">
              <li className={styles.bandLabel}>Manage</li>
              {MANAGE_LINKS.map((item) => renderNavItem(item, () => setMoreOpen(false)))}
            </ul>
            <ul className={styles.band} role="list">
              <li className={styles.bandLabel}>Account</li>
              {renderNavItem({ to: '/settings', label: 'Settings' }, () => setMoreOpen(false))}
              <li>
                <button type="button" className={styles.navLink} onClick={handleSignOut}>
                  Sign Out
                </button>
              </li>
            </ul>
          </div>
        </div>
      ) : null}
    </div>
  );
}
