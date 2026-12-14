import { useEffect, useState, type FormEvent } from 'react';
import { Link, Navigate, useLocation } from 'react-router-dom';
import { ApiError } from '../api/client';
import { useAuth } from '../auth/AuthContext';
import styles from './AuthLayout.module.css';

export function localReturnPath(value: string | null) {
  if (!value?.startsWith('/') || /^\/[/\\]/.test(value) || /[\x00-\x1f]/.test(value)) return '/today';
  const url = new URL(value, window.location.origin);
  if (url.origin !== window.location.origin || /^\/\/|^\/(?:account\/|app\/)?login\/?$/i.test(url.pathname)) {
    return '/today';
  }
  return url.pathname + url.search + url.hash;
}

export function LoginPage() {
  const { session, login } = useAuth();
  const location = useLocation();
  const params = new URLSearchParams(location.search);
  const bookmark = params.get('ReturnUrl') ?? params.get('returnUrl');
  const guarded = (location.state as { from?: string } | null)?.from;
  const from = localReturnPath(guarded ?? bookmark);
  // Legacy bookmarks can use server-side aliases. Let the host resolve those after login.
  const reload = !guarded && bookmark !== null;
  useEffect(() => {
    if (session?.authenticated && reload) window.location.replace(from);
  }, [session?.authenticated, reload, from]);

  const [email, setEmail] = useState('');
  const [password, setPassword] = useState('');
  const [rememberMe, setRememberMe] = useState(false);
  const [error, setError] = useState<string | null>(null);
  const [submitting, setSubmitting] = useState(false);

  if (session?.authenticated) {
    return reload ? null : <Navigate to={from} replace />;
  }

  async function handleSubmit(e: FormEvent) {
    e.preventDefault();
    setError(null);
    setSubmitting(true);
    try {
      await login({ email, password, rememberMe });
    } catch (err) {
      setError(err instanceof ApiError ? err.message : 'Unable to sign in. Please try again.');
    } finally {
      setSubmitting(false);
    }
  }

  return (
    <div className={styles.page}>
      <div className={styles.card}>
        <div className={styles.wordmark}>Plantry</div>
        <div>
          <h1 className={styles.title}>Sign in</h1>
          <p className={styles.subtitle}>Welcome back to your household kitchen.</p>
        </div>

        {error ? (
          <div className={styles.errorBanner} role="alert">
            {error}
          </div>
        ) : null}

        <form className={styles.form} onSubmit={handleSubmit}>
          <label className={styles.field}>
            <span className={styles.label}>Email</span>
            <input
              type="email"
              className={styles.input}
              value={email}
              onChange={(e) => setEmail(e.target.value)}
              autoComplete="email"
              required
            />
          </label>

          <label className={styles.field}>
            <span className={styles.label}>Password</span>
            <input
              type="password"
              className={styles.input}
              value={password}
              onChange={(e) => setPassword(e.target.value)}
              autoComplete="current-password"
              required
            />
          </label>

          <label className={styles.checkboxRow}>
            <input
              type="checkbox"
              checked={rememberMe}
              onChange={(e) => setRememberMe(e.target.checked)}
            />
            <span>Remember me</span>
          </label>

          <button type="submit" className={styles.primaryBtn} disabled={submitting}>
            {submitting ? 'Signing in…' : 'Sign in'}
          </button>
        </form>

        <div className={styles.footerLinks}>
          <Link to="/register">Create a household</Link>
          <Link to="/privacy">Privacy</Link>
        </div>
      </div>
    </div>
  );
}
