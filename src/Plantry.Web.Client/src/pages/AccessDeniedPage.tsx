import { Link } from 'react-router-dom';
import styles from './AuthLayout.module.css';

export function AccessDeniedPage() {
  return (
    <div className={styles.page}>
      <div className={styles.card}>
        <div className={styles.wordmark}>Plantry</div>
        <h1 className={styles.title}>Access denied</h1>
        <p className={styles.subtitle}>You don’t have permission to view this page.</p>
        <div className={styles.actions}>
          <Link to="/today" className={styles.ghostLink}>
            Back to Today
          </Link>
          <Link to="/login" className={styles.ghostLink}>
            Sign in
          </Link>
        </div>
      </div>
    </div>
  );
}
