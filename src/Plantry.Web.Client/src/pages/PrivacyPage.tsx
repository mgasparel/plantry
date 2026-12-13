import { Link } from 'react-router-dom';
import styles from './AuthLayout.module.css';

export function PrivacyPage() {
  return (
    <div className={styles.page}>
      <div className={styles.wideCard}>
        <div className={styles.wordmark}>Plantry</div>
        <h1 className={styles.title}>Privacy</h1>
        <p className={styles.subtitle}>
          Plantry is a private household kitchen app. Your pantry inventory, recipes, receipts,
          meal plans, and shopping lists stay isolated to your household via row-level security
          and are never sold or shared with third parties.
        </p>
        <div className={styles.actions}>
          <Link to="/today" className={styles.ghostLink}>
            Open Plantry
          </Link>
          <Link to="/login" className={styles.ghostLink}>
            Sign in
          </Link>
        </div>
      </div>
    </div>
  );
}
