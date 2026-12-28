import { useEffect } from 'react';
import { useInfiniteQuery, useMutation, useQuery, useQueryClient } from '@tanstack/react-query';
import { Link, useLocation, useParams } from 'react-router-dom';
import { intakeApi } from '../../api/slice6';
import { Badge, Card, PageHeader, uiStyles as ui } from '../../components/ui/Primitives';
import { Alert, LoadState, Metrics, dateLabel, money, primary, secondary } from './IntakeCommon';
import styles from './Intake.module.css';

export function IntakeHistoryPage() {
  const history = useInfiniteQuery({
    queryKey: ['intake', 'history'],
    initialPageParam: null as number | string | null,
    queryFn: ({ pageParam }) => intakeApi.history(pageParam),
    getNextPageParam: (last) => last.nextCursor ?? undefined,
  });
  if (!history.data) return <LoadState error={history.error} />;
  type Block = NonNullable<typeof history.data>['pages'][number]['blocks'][number];
  const months = new Map<string, Block['rows']>();
  for (const page of history.data.pages) {
    for (const block of page.blocks) {
      months.set(block.label, [...(months.get(block.label) ?? []), ...block.rows]);
    }
  }
  const symbol = history.data.pages[0]?.currencySymbol ?? '';
  return (
    <div className={ui.page}>
      <PageHeader
        title="Intake history"
        actions={
          <>
            <Link className={secondary} to="/intake/manual">
              Enter a purchase
            </Link>
            <Link className={primary} to="/intake/upload">
              Scan receipt
            </Link>
          </>
        }
      />
      {!months.size && (
        <Card>
          <p>Your purchases will appear here.</p>
        </Card>
      )}
      {Array.from(months, ([month, rows]) => (
        <Card title={month} key={month}>
          <div className={styles.tableWrap}>
            <table>
              <thead>
                <tr>
                  <th>Store</th>
                  <th>Date</th>
                  <th>Status</th>
                  <th>Source</th>
                  <th>Items</th>
                  <th>Total</th>
                  <th>Action</th>
                </tr>
              </thead>
              <tbody>
                {rows.map((row) => (
                  <tr
                    key={row.id}
                    className={
                      ['Discarded', 'Failed'].includes(row.status) ? styles.muted : undefined
                    }
                  >
                    <td>
                      {row.status === 'Committed' ? (
                        <Link to={'/intake/session/' + row.id}>{row.store || 'Purchase'}</Link>
                      ) : (
                        row.store || 'Purchase'
                      )}
                    </td>
                    <td>{dateLabel(row.date)}</td>
                    <td>
                      <Badge tone={row.status === 'Committed' ? 'success' : 'neutral'}>
                        {row.status}
                      </Badge>
                    </td>
                    <td>{row.sourceType}</td>
                    <td>{row.itemCount ?? '—'}</td>
                    <td>{money(row.total, symbol)}</td>
                    <td>
                      {row.status === 'Ready' && (
                        <Link to={'/intake/review/' + row.id}>Resume</Link>
                      )}
                    </td>
                  </tr>
                ))}
              </tbody>
            </table>
          </div>
        </Card>
      ))}
      <Alert error={history.error} />
      {history.hasNextPage && (
        <button
          className={secondary}
          disabled={history.isFetchingNextPage}
          onClick={() => void history.fetchNextPage()}
        >
          Show earlier
        </button>
      )}
    </div>
  );
}

export function IntakeSessionPage() {
  const { sessionId = '' } = useParams();
  const client = useQueryClient();
  const flag = useMutation({
    mutationFn: (id: string) => intakeApi.flagAssociation(sessionId, id),
    onSuccess: () => client.invalidateQueries({ queryKey: ['intake', 'session', sessionId] }),
  });
  const { hash } = useLocation();
  const { data, error } = useQuery({
    queryKey: ['intake', 'session', sessionId],
    queryFn: () => intakeApi.detail(sessionId),
    retry: false,
  });
  useEffect(() => {
    if (hash && data) document.getElementById(hash.slice(1))?.scrollIntoView?.({ block: 'center' });
  }, [hash, data]);
  if (!data) return <LoadState error={error} sessionId={sessionId} />;
  const manual = data.sourceType === 'Manual';
  return (
    <div className={ui.page}>
      <PageHeader
        backTo="/intake/history"
        backLabel="Intake history"
        eyebrow={manual ? 'Manual intake' : 'Receipt intake'}
        title={data.merchantText || 'Purchase'}
        subtitle={dateLabel(data.resolvedPurchaseDate) + ' · ' + data.commitRecencyText}
      />
      <Card>
        <Metrics
          items={[
            ['Items added', data.itemsAdded],
            ['Stocked value', money(data.stockedValue, data.currencySymbol)],
            [manual ? 'Total' : 'Receipt total', money(data.total, data.currencySymbol)],
            ['Tax', money(data.tax, data.currencySymbol)],
          ]}
        />
        <div className={styles.meta}>
          <span>
            {manual ? 'Logged' : 'Scanned'} by {data.scannedByName} ·{' '}
            {new Date(data.scannedAtLocal).toLocaleString()}
          </span>
          {data.receiptNumber && <span>Receipt #{data.receiptNumber}</span>}
          {data.paymentDescriptor && <span>Paid with {data.paymentDescriptor}</span>}
        </div>
      </Card>
      <Card title="Line items">
        <div className={styles.tableWrap}>
          <table>
            <thead>
              <tr>
                <th>{manual ? 'Typed line' : 'Receipt line'}</th>
                <th>Product</th>
                <th>Quantity</th>
                <th>Price</th>
              </tr>
            </thead>
            <tbody>
              {data.lines.map((line) => {
                const anchor = 'line-' + line.importLineId;
                return (
                  <tr
                    key={anchor}
                    id={anchor}
                    className={
                      hash === '#' + anchor
                        ? styles.highlight
                        : line.isDismissed
                          ? styles.dismissed
                          : undefined
                    }
                  >
                    <td>{line.receiptText}</td>
                    <td>
                      {line.productLinkKind && line.productId ? (
                        <Link to={'/' + line.productLinkKind + '/products/' + line.productId}>
                          {line.productLabel}
                        </Link>
                      ) : (
                        line.productLabel
                      )}
                      {line.isNewProduct && <Badge>New product</Badge>}{' '}
                      {line.associationFlagged ? (
                        <Badge tone="warning">Wrong match flagged</Badge>
                      ) : !manual && !line.isDismissed && (
                        <button
                          className={secondary}
                          disabled={flag.isPending}
                          onClick={() => {
                            if (window.confirm('Flag this match? This purchase will no longer inform count estimates.'))
                              flag.mutate(line.importLineId);
                          }}
                        >
                          Flag wrong match
                        </button>
                      )}
                    </td>
                    <td>
                      {line.amendedQuantity != null ? (
                        <>
                          <del>{line.quantityDisplay}</del> {line.amendedQuantityDisplay}{' '}
                          <Badge tone="accent">Amended</Badge>
                        </>
                      ) : (
                        line.quantityDisplay
                      )}
                      {line.hasEachEstimate && <Badge>Estimated</Badge>}
                    </td>
                    <td>{line.priceDisplay}</td>
                  </tr>
                );
              })}
            </tbody>
          </table>
        </div>
        <Alert error={flag.error} />
      </Card>
    </div>
  );
}

export function IntakeDonePage() {
  const { sessionId = '' } = useParams();
  const { data, error } = useQuery({
    queryKey: ['intake', 'summary', sessionId],
    queryFn: () => intakeApi.summary(sessionId),
    retry: false,
  });
  if (!data) return <LoadState error={error} sessionId={sessionId} />;
  const { summary } = data;
  return (
    <div className={ui.page}>
      <PageHeader eyebrow={summary.merchantText ?? undefined} title="Receipt added" />
      <Card>
        <Metrics
          items={[
            ['Items added', summary.itemsAdded],
            [
              'Stocked value',
              money(summary.stockedValue, data.currencySymbol ?? data.displayCurrency),
            ],
            ['Categories', summary.categoryCount],
            ['Soonest expiry', summary.soonestExpiry ? dateLabel(summary.soonestExpiry) : '—'],
          ]}
        />
        <div className={styles.actions}>
          <Link className={primary} to="/pantry">
            View pantry
          </Link>
          <Link className={secondary} to={'/intake/session/' + sessionId}>
            View intake
          </Link>
          <Link to="/intake/upload">Scan another receipt</Link>
        </div>
      </Card>
    </div>
  );
}
