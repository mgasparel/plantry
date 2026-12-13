import styles from './AuthLayout.module.css';

interface MigratingPlaceholderProps {
  title: string;
  sliceLabel: string;
  legacyHref: string;
}

export function MigratingPlaceholderPage({
  title,
  sliceLabel,
  legacyHref,
}: MigratingPlaceholderProps) {
  return (
    <section className={styles.wideCard}>
      <h1 className={styles.title}>{title}</h1>
      <p className={styles.subtitle}>
        This surface is scheduled for migration in <strong>{sliceLabel}</strong> under ADR-025.
        While the strangler-fig migration is in progress, the live screen remains available on the
        existing server-rendered route.
      </p>
      <div className={styles.actions}>
        <a href={legacyHref} className={styles.ghostLink}>
          Open current {title} page &rarr;
        </a>
      </div>
    </section>
  );
}
