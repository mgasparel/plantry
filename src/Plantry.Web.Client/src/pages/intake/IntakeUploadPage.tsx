import { useEffect, useRef, useState } from 'react';
import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query';
import { Link, useNavigate } from 'react-router-dom';
import { intakeApi, refreshIntake } from '../../api/slice6';
import { LoadState } from './IntakeCommon';
import { UploadPanels } from './UploadPanels';
import { UploadIcon } from './UploadIcon';
import styles from './IntakeUpload.module.css';

const accept = 'image/jpeg,image/png,image/webp,image/heic,image/heif,image/*';
const messages = [
  'Reading the receipt…',
  'Finding line items…',
  'Matching to your catalog…',
  'Almost there…',
];
type Scan = (file: File | null) => void;

function ReceiptLines({ scanning = false }: { scanning?: boolean }) {
  const widths = scanning ? [70, 90, 55, 85, 60, 95, 50, 80] : [60, 80, 45, 75, 55, 85, 40, 70];
  return widths.map((width) => (
    <div key={width} className={styles.line} style={{ width: width + '%' }} />
  ));
}

function ScanProgress() {
  const [stage, setStage] = useState(0);
  useEffect(() => {
    if (stage === messages.length - 1) return;
    const timer = window.setTimeout(() => setStage(stage + 1), 1400);
    return () => window.clearTimeout(timer);
  }, [stage]);
  return (
    <div className={styles.scanStage} role="status">
      <div className={styles.scanCard}>
        <div className={styles.scanReceipt} aria-hidden="true">
          <div className={styles.scanLine} />
          <ReceiptLines scanning />
        </div>
        <div className={styles.scanStatus}>
          <h2>Scanning your receipt</h2>
          <p>{messages[stage]}</p>
          <div className={styles.scanDots} aria-hidden="true">
            <span />
            <span />
            <span />
          </div>
        </div>
      </div>
    </div>
  );
}

function ManualLink() {
  return (
    <p>
      <Link className={styles.link} to="/intake/manual">
        No receipt? Enter it manually
      </Link>
    </p>
  );
}

function ChooseReceipt({ scan }: { scan: Scan }) {
  const picker = useRef<HTMLInputElement>(null);
  return (
    <>
      <h2>Drop a receipt photo to start</h2>
      <p>JPEG, PNG, WebP, HEIC or HEIF — or a snapshot straight from your phone.</p>
      <div className={styles.actions}>
        <button type="button" className={styles.primary} onClick={() => picker.current?.click()}>
          <UploadIcon name="camera" /> Upload receipt
        </button>
        <button type="button" className={styles.ghost} onClick={() => scan(null)}>
          <UploadIcon name="image" /> Use sample receipt
        </button>
      </div>
      <ManualLink />
      <input
        ref={picker}
        hidden
        aria-label="Receipt photo"
        type="file"
        accept={accept}
        onChange={(e) => {
          const file = e.currentTarget.files?.[0];
          if (file) scan(file);
        }}
      />
    </>
  );
}

function RetryForm({ scan, error }: { scan: Scan; error: Error | null }) {
  const picker = useRef<HTMLInputElement>(null);
  return (
    <form
      className={styles.retry}
      onSubmit={(e) => {
        e.preventDefault();
        const file = picker.current?.files?.[0];
        if (file) scan(file);
      }}
    >
      {error && (
        <div className={styles.error} role="alert">
          {error.message}
        </div>
      )}
      <div className={styles.field}>
        <label htmlFor="receipt">Receipt photo</label>
        <input
          id="receipt"
          ref={picker}
          type="file"
          required
          accept={accept}
          aria-describedby="receipt-hint"
        />
        <span id="receipt-hint">A clear, flat photo works best. Max 10 MB.</span>
      </div>
      <div>
        <button type="submit" className={styles.primary}>
          Scan receipt
        </button>{' '}
        <Link className={styles.ghost} to="/pantry">
          Cancel
        </Link>
      </div>
    </form>
  );
}

function Dropzone({
  available,
  children,
  scan,
}: {
  available: boolean;
  children: React.ReactNode;
  scan: Scan;
}) {
  const [dragging, setDragging] = useState(false);
  if (!available)
    return (
      <div className={styles.dropzone}>
        <div className={styles.content}>
          <div className={styles.empty}>
            <UploadIcon name="lock" />
            <div className={styles.emptyTitle}>Receipt scanning isn't set up</div>
            <p className={styles.emptyBody}>
              An AI API key is required to scan receipts. Set one with{' '}
              <code>dotnet user-secrets set "AI:ApiKey" "&lt;key&gt;"</code> and restart the app.
            </p>
            <ManualLink />
          </div>
        </div>
      </div>
    );
  return (
    <div
      className={dragging ? styles.dropzone + ' ' + styles.drag : styles.dropzone}
      onDragOver={(e) => {
        e.preventDefault();
        setDragging(true);
      }}
      onDragLeave={(e) => {
        if (!(e.relatedTarget instanceof Node && e.currentTarget.contains(e.relatedTarget)))
          setDragging(false);
      }}
      onDrop={(e) => {
        e.preventDefault();
        setDragging(false);
        const file = e.dataTransfer.files[0];
        if (file) scan(file);
      }}
    >
      <div className={styles.visual} aria-hidden="true">
        <div className={styles.illustration}>
          <ReceiptLines />
        </div>
      </div>
      <div className={styles.content}>{children}</div>
    </div>
  );
}

export function IntakeUploadPage() {
  const navigate = useNavigate();
  const client = useQueryClient();
  const overview = useQuery({ queryKey: ['intake', 'overview'], queryFn: intakeApi.overview });
  const submitting = useRef(false);
  const [retry, setRetry] = useState(false);
  const upload = useMutation({
    mutationFn: intakeApi.upload,
    onSuccess: (result) => {
      refreshIntake(client);
      if (result.status === 'Ready') navigate('/intake/review/' + result.sessionId);
      else void overview.refetch();
    },
    onSettled: () => {
      submitting.current = false;
    },
  });
  function scan(file: File | null) {
    if (submitting.current) return;
    submitting.current = true;
    upload.mutate(file);
  }
  const data = overview.data;
  if (!data) return <LoadState error={overview.error} />;
  if (upload.isPending)
    return (
      <div className={styles.wrap}>
        <ScanProgress />
      </div>
    );
  return (
    <div className={styles.wrap}>
      <header className={styles.head}>
        <h1>Add groceries</h1>
        <p>
          Snap your receipt and Plantry reads every line, matches it to your catalog, and queues it
          for a quick review. A full grocery run, logged in under a minute.
        </p>
      </header>
      <Dropzone available={data.aiAvailable} scan={scan}>
        {upload.data?.status === 'Failed' ? (
          <div className={styles.empty} role="alert">
            <UploadIcon name="alert" />
            <div className={styles.emptyTitle}>We couldn't read that receipt</div>
            <p className={styles.emptyBody}>{upload.data.parseError || 'Try a clearer photo.'}</p>
            <button
              type="button"
              className={styles.primary}
              onClick={() => {
                upload.reset();
                setRetry(true);
              }}
            >
              Try another photo
            </button>
          </div>
        ) : retry || upload.error ? (
          <RetryForm scan={scan} error={upload.error} />
        ) : (
          <ChooseReceipt scan={scan} />
        )}
      </Dropzone>
      <UploadPanels data={data} />
    </div>
  );
}
