import { useState, type FormEvent } from 'react';
import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query';
import { settingsApi } from '../../api/slice2';
import { ApiError } from '../../api/client';
import { Badge, Card, PageHeader, uiStyles } from '../../components/ui/Primitives';
import { useToast } from '../../components/ui/ToastContext';

const AVATAR_HUES = [145, 35, 215, 10, 275, 175, 55, 320];

function formatDate(iso: string): string {
  const d = new Date(iso);
  if (Number.isNaN(d.getTime())) return iso;
  return d.toLocaleDateString(undefined, { month: 'short', day: 'numeric', year: 'numeric' });
}

export function MembersSettingsPage() {
  const queryClient = useQueryClient();
  const { showToast } = useToast();

  const [email, setEmail] = useState('');
  const [formError, setFormError] = useState<string | null>(null);
  const [copiedId, setCopiedId] = useState<string | null>(null);

  const query = useQuery({
    queryKey: ['settings', 'members'],
    queryFn: () => settingsApi.getMembers(),
  });

  const inviteMutation = useMutation({
    mutationFn: () => settingsApi.createInvite(email.trim()),
    onSuccess: (updated) => {
      setEmail('');
      setFormError(null);
      queryClient.setQueryData(['settings', 'members'], updated);
      showToast('Invite created. Share the link manually.');
    },
    onError: (err) => {
      setFormError(err instanceof ApiError ? err.message : 'Could not create invite.');
    },
  });

  const revokeMutation = useMutation({
    mutationFn: (id: string) => settingsApi.revokeInvite(id),
    onSuccess: (updated) => {
      queryClient.setQueryData(['settings', 'members'], updated);
      showToast('Invite revoked.');
    },
    onError: (err) => {
      showToast(err instanceof ApiError ? err.message : 'Could not revoke invite.', 'error');
    },
  });

  const copyLink = async (id: string, url: string) => {
    try {
      await navigator.clipboard.writeText(url);
      setCopiedId(id);
      window.setTimeout(() => setCopiedId((prev) => (prev === id ? null : prev)), 2000);
    } catch {
      showToast('Copy failed — select the link manually.', 'error');
    }
  };

  const members = query.data?.members ?? [];
  const invites = query.data?.invites ?? [];

  return (
    <div className={uiStyles.page}>
      <PageHeader
        backTo="/settings"
        backLabel="Settings"
        title="Members"
        subtitle="Everyone in your household shares the same pantry, recipes, meal plans, and shopping list."
      />

      <Card title="Household members" badge={<Badge>{members.length}</Badge>} flush>
        {query.isLoading ? (
          <div className={uiStyles.cardBody}>
            <p className={uiStyles.hint}>Loading members…</p>
          </div>
        ) : (
          <ul className={uiStyles.rowList}>
            {members.map((m, idx) => (
              <li key={m.userId} className={uiStyles.rowItem}>
                <div className={uiStyles.rowPrimary}>
                  <span
                    style={{
                      width: 30,
                      height: 30,
                      borderRadius: '9999px',
                      display: 'inline-flex',
                      alignItems: 'center',
                      justifyContent: 'center',
                      fontWeight: 700,
                      fontSize: '0.8rem',
                      background: `oklch(0.88 0.06 ${AVATAR_HUES[idx % AVATAR_HUES.length]})`,
                      color: `oklch(0.32 0.09 ${AVATAR_HUES[idx % AVATAR_HUES.length]})`,
                    }}
                  >
                    {m.initial}
                  </span>
                  <span>{m.displayName}</span>
                </div>
              </li>
            ))}
          </ul>
        )}
      </Card>

      <Card
        title="Pending invites"
        subtitle="Invites generate a private join link to share manually."
        badge={<Badge>{invites.length}</Badge>}
      >
        {formError && (
          <div className={uiStyles.errorBanner} role="alert">
            {formError}
          </div>
        )}

        <form
          onSubmit={(e: FormEvent) => {
            e.preventDefault();
            setFormError(null);
            inviteMutation.mutate();
          }}
          className={uiStyles.inlineForm}
        >
          <div className={`${uiStyles.field} ${uiStyles.fieldGrow}`}>
            <label className={uiStyles.label} htmlFor="invite-email">
              Email address
            </label>
            <input
              id="invite-email"
              type="email"
              required
              className={uiStyles.input}
              placeholder="name@example.com"
              value={email}
              onChange={(e) => setEmail(e.target.value)}
            />
          </div>
          <button
            type="submit"
            className={`${uiStyles.btn} ${uiStyles.btnPrimary}`}
            disabled={!email.trim() || inviteMutation.isPending}
          >
            {inviteMutation.isPending ? 'Inviting…' : 'Invite member'}
          </button>
        </form>

        {invites.length === 0 ? (
          <p className={uiStyles.hint}>No pending invites.</p>
        ) : (
          <ul className={uiStyles.rowList}>
            {invites.map((inv) => (
              <li key={inv.id} className={uiStyles.rowItem} style={{ paddingInline: 0 }}>
                <div className={uiStyles.rowMain}>
                  <div className={uiStyles.rowPrimary}>
                    <span>{inv.email}</span>
                    {inv.isExpired && <Badge tone="warning">Expired</Badge>}
                  </div>
                  <span className={uiStyles.rowSecondary}>
                    Invited by {inv.invitedBy} · {inv.isExpired ? 'expired' : 'expires'}{' '}
                    {formatDate(inv.expiresAt)}
                  </span>
                  <input
                    type="text"
                    readOnly
                    aria-label={`Join link for ${inv.email}`}
                    className={`${uiStyles.input} ${uiStyles.mono}`}
                    style={{ marginTop: 6, fontSize: '0.75rem' }}
                    value={inv.joinUrl}
                    onFocus={(e) => e.currentTarget.select()}
                  />
                </div>
                <div className={uiStyles.rowTrailing}>
                  <button
                    type="button"
                    className={`${uiStyles.btn} ${uiStyles.btnSecondary} ${uiStyles.btnSm}`}
                    onClick={() => void copyLink(inv.id, inv.joinUrl)}
                  >
                    {copiedId === inv.id ? 'Copied!' : 'Copy link'}
                  </button>
                  <button
                    type="button"
                    className={`${uiStyles.btn} ${uiStyles.btnDanger} ${uiStyles.btnSm}`}
                    disabled={revokeMutation.isPending}
                    onClick={() => {
                      if (window.confirm(`Revoke invite for ${inv.email}?`)) {
                        revokeMutation.mutate(inv.id);
                      }
                    }}
                  >
                    Revoke
                  </button>
                </div>
              </li>
            ))}
          </ul>
        )}
      </Card>
    </div>
  );
}
