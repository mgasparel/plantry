import { useEffect, useState, type FormEvent } from 'react';
import { Link, Navigate, useNavigate, useSearchParams } from 'react-router-dom';
import { useQuery } from '@tanstack/react-query';
import { ApiError, authApi } from '../api/client';
import { useAuth } from '../auth/AuthContext';
import styles from './AuthLayout.module.css';

export function JoinPage() {
  const { session, join } = useAuth();
  const navigate = useNavigate();
  const [searchParams] = useSearchParams();
  const token = searchParams.get('token') ?? '';

  const [email, setEmail] = useState('');
  const [displayName, setDisplayName] = useState('');
  const [password, setPassword] = useState('');
  const [error, setError] = useState<string | null>(null);
  const [deadEnd, setDeadEnd] = useState<string | null>(null);
  const [submitting, setSubmitting] = useState(false);

  const inviteQuery = useQuery({
    queryKey: ['auth', 'invite', token],
    queryFn: () => authApi.validateInvite(token),
    enabled: Boolean(token) && !session?.authenticated,
    retry: false,
  });

  useEffect(() => {
    if (inviteQuery.data?.email && !email) {
      setEmail(inviteQuery.data.email);
    }
  }, [inviteQuery.data?.email, email]);

  if (session?.authenticated) {
    return <Navigate to="/today" replace />;
  }

  const resolvedDeadEnd =
    deadEnd ??
    (!token
      ? 'This invite link is missing a token.'
      : inviteQuery.error instanceof ApiError
        ? inviteQuery.error.message
        : inviteQuery.isError
          ? 'This invite link is not valid.'
          : null);

  async function handleSubmit(e: FormEvent) {
    e.preventDefault();
    setError(null);
    setSubmitting(true);
    try {
      await join({ token, email, displayName, password });
      navigate('/today', { replace: true });
    } catch (err) {
      if (err instanceof ApiError && err.errorCode === 'invite_unavailable') {
        setDeadEnd(err.message);
      } else if (err instanceof ApiError) {
        const fieldMsg = err.errors
          ? Object.values(err.errors).flat().join(' ')
          : undefined;
        setError(fieldMsg || err.message);
      } else {
        setError('Unable to accept invite. Please try again.');
      }
    } finally {
      setSubmitting(false);
    }
  }

  return (
    <div className={styles.page}>
      <div className={styles.card}>
        <div className={styles.wordmark}>Plantry</div>

        {inviteQuery.isLoading ? (
          <p className={styles.subtitle}>Checking invite link…</p>
        ) : resolvedDeadEnd ? (
          <>
            <h1 className={styles.title}>Invite unavailable</h1>
            <p className={styles.subtitle}>{resolvedDeadEnd}</p>
            <div className={styles.actions}>
              <Link to="/login" className={styles.ghostLink}>
                Sign in
              </Link>
              <Link to="/register" className={styles.ghostLink}>
                Create a household
              </Link>
            </div>
          </>
        ) : (
          <>
            <div>
              <h1 className={styles.title}>Join household</h1>
              <p className={styles.subtitle}>
                Create your account to join the invited household.
              </p>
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
                {submitting ? 'Joining…' : 'Join household'}
              </button>
            </form>
          </>
        )}
      </div>
    </div>
  );
}
