import { useState } from 'react';
import { useQuery } from '@tanstack/react-query';
import { useAuth } from '../auth/AuthContext';
import { apiFetch } from '../api/client';
import { Card, PageHeader, uiStyles } from '../components/ui/Primitives';

interface Operation {
  path: string;
  description: string;
  destructive: boolean;
}

export function DeveloperTools() {
  const { session } = useAuth();
  const [busy, setBusy] = useState(false);
  const [status, setStatus] = useState('');
  const operations = useQuery({
    queryKey: ['dev', 'endpoints'],
    queryFn: () => apiFetch<Operation[]>('/Dev/Registry'),
    enabled: session?.isDevelopment === true,
  });
  if (!session?.isDevelopment) return null;

  async function run(operation: Operation) {
    if (operation.destructive && !window.confirm(operation.description)) return;
    setBusy(true);
    try {
      const response = await fetch(operation.path, { method: 'POST' });
      setStatus(operation.path + ' — ' + response.status + ' ' + response.statusText);
    } catch {
      setStatus('Could not reach the development server.');
    } finally {
      setBusy(false);
    }
  }

  return (
    <>
      <PageHeader title="Developer tools" />
      <p role="status">{busy ? 'Running…' : status}</p>
      {operations.error && <p role="alert">Could not load development operations.</p>}
      {operations.data?.map((operation) => (
        <Card key={operation.path} title={operation.path}>
          <p>{operation.description}</p>
          <button type="button" className={uiStyles.btn} disabled={busy} onClick={() => void run(operation)}>
            {operation.destructive ? 'Reset data…' : 'Run'}
          </button>
        </Card>
      ))}
    </>
  );
}
