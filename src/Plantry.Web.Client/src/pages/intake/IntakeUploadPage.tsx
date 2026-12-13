import { useEffect, useState } from 'react';
import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query';
import { Link, useNavigate } from 'react-router-dom';
import { intakeApi, refreshIntake } from '../../api/slice6';
import { Badge, Card, PageHeader, uiStyles as ui } from '../../components/ui/Primitives';
import { Alert, LoadState, Metrics, money, primary, secondary } from './IntakeCommon';
import styles from './Intake.module.css';

function ScanProgress() {
  const [stage, setStage] = useState(0);
  const messages = ['Reading your receipt…', 'Matching products…', 'Preparing your review…'];
  useEffect(() => {
    const timer = window.setInterval(() => setStage((previous) => Math.min(previous + 1, 2)), 2500);
    return () => window.clearInterval(timer);
  }, []);
  return (
    <div className={styles.scanning} role="status">
      <progress />
      {messages[stage]}
    </div>
  );
}

export function IntakeUploadPage() {
  const [file, setFile] = useState<File | null>(null);
  const navigate = useNavigate();
  const client = useQueryClient();
  const overview = useQuery({ queryKey: ['intake', 'overview'], queryFn: intakeApi.overview });
  const upload = useMutation({
    mutationFn: intakeApi.upload,
    onSuccess: (result) => {
      refreshIntake(client);
      if (result.status === 'Ready') navigate('/intake/review/' + result.sessionId);
      else void overview.refetch();
    },
  });
  if (!overview.data) return <LoadState error={overview.error} />;
  const data = overview.data;
  return (
    <div className={ui.page}>
      <PageHeader
        title="Scan receipt"
        actions={
          <Link className={secondary} to="/intake/manual">
            Enter a purchase
          </Link>
        }
      />
      {upload.isPending && <ScanProgress />}
      <Card>
        {!data.aiAvailable ? (
          <div className={ui.emptyState}>
            <h2 className={ui.emptyTitle}>Receipt scanning is unavailable</h2>
            <Link to="/intake/manual">Enter your purchase manually</Link>
          </div>
        ) : upload.data?.status === 'Failed' ? (
          <div className={styles.stack}>
            <p role="alert">{upload.data.parseError || 'We couldn’t read that receipt.'}</p>
            <button
              className={secondary}
              onClick={() => {
                upload.reset();
                setFile(null);
              }}
            >
              Try another photo
            </button>
          </div>
        ) : (
          <form
            className={styles.stack}
            onSubmit={(event) => {
              event.preventDefault();
              if (file) upload.mutate(file);
            }}
          >
            <Alert error={upload.error} />
            <label
              className={styles.drop}
              onDragOver={(event) => event.preventDefault()}
              onDrop={(event) => {
                event.preventDefault();
                setFile(event.dataTransfer.files[0] ?? null);
              }}
            >
              <strong>{file?.name || 'Drop a receipt photo here or choose a file'}</strong>
              <span>JPEG, PNG, WebP, HEIC or HEIF · Up to 10 MB</span>
              <input
                aria-label="Receipt photo"
                type="file"
                accept="image/jpeg,image/png,image/webp,image/heic,image/heif"
                onChange={(e) => setFile(e.target.files?.[0] ?? null)}
              />
            </label>
            <div className={styles.actions}>
              <button className={primary} disabled={!file || upload.isPending}>
                Upload receipt
              </button>
              <button
                className={secondary}
                type="button"
                disabled={upload.isPending}
                onClick={() => upload.mutate(null)}
              >
                Use sample receipt
              </button>
            </div>
          </form>
        )}
      </Card>
      <div className={styles.columns}>
        <Card title="Recent intakes" headerActions={<Link to="/intake/history">View all →</Link>}>
          {!data.recentIntakes.length && (
            <p className={ui.hint}>Your receipts and manual purchases will appear here.</p>
          )}
          {data.recentIntakes.map((row) => {
            const store = row.store || 'Purchase';
            return (
              <div key={row.id} className={styles.row}>
                <div className={ui.rowMain}>
                  {row.status === 'Committed' ? (
                    <Link to={'/intake/session/' + row.id}>{store}</Link>
                  ) : (
                    store
                  )}
                  <span className={ui.rowSecondary}>
                    {new Date(row.createdAt).toLocaleDateString()}
                  </span>
                </div>
                {row.status === 'Ready' ? (
                  <Link to={'/intake/review/' + row.id}>Resume</Link>
                ) : (
                  <Badge>{row.status}</Badge>
                )}
                <span className={ui.mono}>{money(row.amount, data.currencySymbol)}</span>
              </div>
            );
          })}
        </Card>
        <Card title="This month" footer={'Average review time · ' + data.averageReviewTimeDisplay}>
          <Metrics
            items={[
              ['Groceries', money(data.groceriesTotal, data.currencySymbol)],
              ['Receipts scanned', data.receiptsScanned],
              ['Items in pantry', data.itemsInPantry],
              ['Expiring soon', data.expiringSoonCount],
            ]}
          />
        </Card>
      </div>
    </div>
  );
}
