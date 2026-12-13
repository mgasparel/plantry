import { useState, type FormEvent } from 'react';
import { Link, Navigate, useNavigate } from 'react-router-dom';
import { ApiError } from '../api/client';
import { useAuth } from '../auth/AuthContext';
import styles from './AuthLayout.module.css';

export function RegisterPage() {
  const { session, register } = useAuth();
  const navigate = useNavigate();

  const [householdName, setHouseholdName] = useState('');
  const [displayName, setDisplayName] = useState('');
  const [email, setEmail] = useState('');
  const [password, setPassword] = useState('');
  const [error, setError] = useState<string | null>(null);
  const [submitting, setSubmitting] = useState(false);

  if (session?.authenticated) {
    return <Navigate to="/today" replace />;
  }

  async function handleSubmit(e: FormEvent) {
    e.preventDefault();
    setError(null);
    setSubmitting(true);
    try {
      await register({ householdName, displayName, email, password });
      navigate('/today', { replace: true });
    } catch (err) {
      if (err instanceof ApiError) {
        const fieldMsg = err.errors
          ? Object.values(err.errors).flat().join(' ')
          : undefined;
        setError(fieldMsg || err.message);
      } else {
        setError('Unable to create your household. Please try again.');
      }
    } finally {
      setSubmitting(false);
    }
  }

  return (
    <div className={styles.page}>
      <div className={styles.card}>
        <div className={styles.wordmark}>Plantry</div>
        <div>
          <h1 className={styles.title}>Create a household</h1>
          <p className={styles.subtitle}>Set up your shared pantry, recipes, and meal plan.</p>
        </div>

        {error ? (
          <div className={styles.errorBanner} role="alert">
            {error}
          </div>
        ) : null}

        <form className={styles.form} onSubmit={handleSubmit}>
          <label className={styles.field}>
            <span className={styles.label}>Household name</span>
            <input
              type="text"
              className={styles.input}
              value={householdName}
              onChange={(e) => setHouseholdName(e.target.value)}
              maxLength={200}
              required
            />
          </label>

          <label className={styles.field}>
            <span className={styles.label}>Your name</span>
            <input
              type="text"
              className={styles.input}
              value={displayName}
              onChange={(e) => setDisplayName(e.target.value)}
              maxLength={100}
              required
            />
          </label>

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
            <span className={styles.label}>Password (at least 8 characters)</span>
            <input
              type="password"
              className={styles.input}
              value={password}
              onChange={(e) => setPassword(e.target.value)}
              autoComplete="new-password"
              minLength={8}
              required
            />
          </label>

          <button type="submit" className={styles.primaryBtn} disabled={submitting}>
            {submitting ? 'Creating…' : 'Create household'}
          </button>
        </form>

        <div className={styles.footerLinks}>
          <Link to="/login">Already have an account? Sign in</Link>
          <Link to="/privacy">Privacy</Link>
        </div>
      </div>
    </div>
  );
}
