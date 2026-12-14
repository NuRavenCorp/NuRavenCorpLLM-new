import React, { useMemo, useState } from 'react';
import { Layout } from '../components/common/Layout';
import { Card } from '../components/common/Card';
import { Input } from '../components/common/Input';
import { Button } from '../components/common/Button';
import { api } from '../lib/api';
import { absoluteTime } from '../lib/format';
import { FiBarChart2 } from 'react-icons/fi';

export default function AnalyticsPage() {
  const [fromDate, setFromDate] = useState('');
  const [toDate, setToDate] = useState('');
  const [loading, setLoading] = useState(false);
  const [status, setStatus] = useState('');
  const [rows, setRows] = useState([]);
  const [health, setHealth] = useState([]);
  const [snapshot, setSnapshot] = useState(null);

  const filteredRows = useMemo(() => {
    const from = fromDate ? new Date(`${fromDate}T00:00:00Z`).getTime() : Number.NEGATIVE_INFINITY;
    const to = toDate ? new Date(`${toDate}T23:59:59Z`).getTime() : Number.POSITIVE_INFINITY;
    return rows.filter((item) => {
      const t = new Date(item.createdAt || item.lastMessageAt || item.updatedAt || item.at || Date.now()).getTime();
      return t >= from && t <= to;
    });
  }, [rows, fromDate, toDate]);

  const run = async () => {
    if (fromDate && toDate && fromDate > toDate) {
      setStatus('Start date must be before end date.');
      return;
    }

    setLoading(true);
    setStatus('Loading analytics...');
    try {
      const [historyResp, healthResp] = await Promise.all([
        api.get('/ai-data/history?limit=200').catch(() => ({ data: [] })),
        api.get('/agent-network/health').catch(() => ({ data: [] })),
      ]);
      const snapshotResp = await api.get('/metrics/snapshot').catch(() => ({ data: null }));
      const conversationsResp = await api.get('/assistant/conversations?limit=200').catch(() => ({ data: [] }));
      const historyRows = Array.isArray(historyResp.data) ? historyResp.data : [];
      const healthRows = Array.isArray(healthResp.data) ? healthResp.data : [healthResp.data].filter(Boolean);
      const conversations = Array.isArray(conversationsResp.data)
        ? conversationsResp.data
        : Array.isArray(conversationsResp.data?.items)
          ? conversationsResp.data.items
          : [];

      const fallbackSnapshot = {
        requestsTotal: conversations.reduce((sum, c) => sum + Number(c?.messageCount || 0), 0),
        tokensTotal: conversations.reduce((sum, c) => sum + Number(c?.tokenUsage || 0), 0),
        tokensPerSecond: 0,
        avgLatencyMs: 0,
        p95LatencyMs: 0,
        errorRate: 0,
      };

      setRows(historyRows);
      setHealth(healthRows);
      setSnapshot(
        snapshotResp.data && typeof snapshotResp.data === 'object'
          ? snapshotResp.data
          : fallbackSnapshot
      );
      setStatus('Analytics loaded.');
    } catch (error) {
      setStatus(error?.message || 'Analytics load failed.');
      setRows([]);
      setHealth([]);
      setSnapshot(null);
    } finally {
      setLoading(false);
    }
  };

  React.useEffect(() => {
    run();
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, []);

  return (
    <Layout title="Analytics" subtitle="Usage, cost, latency, anomalies">
      <Card title="Date range filter" subtitle="Select date window before running analytics">
        <div style={{ display: 'grid', gridTemplateColumns: '1fr 1fr auto', gap: 12, alignItems: 'end' }}>
          <Input type="date" label="From" value={fromDate} onChange={(e) => setFromDate(e.target.value)} />
          <Input type="date" label="To" value={toDate} onChange={(e) => setToDate(e.target.value)} />
          <Button icon={<FiBarChart2 />} onClick={run} loading={loading}>Run analytics</Button>
        </div>
        <p style={{ marginTop: 10, fontSize: 12, color: 'var(--text-muted)' }}>{status || 'Ready'}</p>
      </Card>

      <Card title="Metrics snapshot" subtitle="Live platform aggregate metrics" style={{ marginTop: 16 }}>
        {!snapshot ? (
          <p style={{ color: 'var(--text-secondary)', fontSize: 13 }}>Snapshot unavailable. Verify /api/metrics/snapshot.</p>
        ) : (
          <div style={{ display: 'grid', gridTemplateColumns: 'repeat(3, minmax(0, 1fr))', gap: 12 }}>
            <Metric label="Requests (24h)" value={snapshot.requestsTotal} />
            <Metric label="Tokens (24h)" value={snapshot.tokensTotal} />
            <Metric label="Tokens/sec (5m)" value={snapshot.tokensPerSecond} />
            <Metric label="Avg latency (ms)" value={snapshot.avgLatencyMs} />
            <Metric label="P95 latency (ms)" value={snapshot.p95LatencyMs} />
            <Metric label="Error rate" value={snapshot.errorRate} />
          </div>
        )}
      </Card>

      <Card title={`AI Query History (${filteredRows.length})`} subtitle="Filtered by selected date range" style={{ marginTop: 16 }}>
        {filteredRows.length === 0 ? (
          <p style={{ color: 'var(--text-secondary)', fontSize: 13 }}>No records in this range.</p>
        ) : (
          <div className="scroll-y" style={{ maxHeight: 360 }}>
            <table style={{ width: '100%', fontSize: 12, borderCollapse: 'collapse' }}>
              <thead>
                <tr style={{ textAlign: 'left', borderBottom: '1px solid var(--border)' }}>
                  <th style={{ padding: '8px 6px' }}>When</th>
                  <th style={{ padding: '8px 6px' }}>Prompt</th>
                  <th style={{ padding: '8px 6px' }}>Source</th>
                </tr>
              </thead>
              <tbody>
                {filteredRows.map((row, idx) => (
                  <tr key={row.id || idx} style={{ borderBottom: '1px solid var(--border)' }}>
                    <td style={{ padding: '8px 6px', color: 'var(--text-muted)' }}>{absoluteTime(row.createdAt || row.updatedAt || row.at || Date.now())}</td>
                    <td style={{ padding: '8px 6px' }}>{truncate(row.prompt || row.query || row.title || '—', 120)}</td>
                    <td style={{ padding: '8px 6px', color: 'var(--text-muted)' }}>{row.sourceId || row.source || 'n/a'}</td>
                  </tr>
                ))}
              </tbody>
            </table>
          </div>
        )}
      </Card>

      <Card title={`Agent Network Health (${health.length})`} subtitle="Latest site status snapshot" style={{ marginTop: 16 }}>
        {health.length === 0 ? (
          <p style={{ color: 'var(--text-secondary)', fontSize: 13 }}>No health records available.</p>
        ) : (
          <pre className="mono" style={{ margin: 0, fontSize: 11, maxHeight: 240, overflow: 'auto', whiteSpace: 'pre-wrap' }}>
            {JSON.stringify(health, null, 2)}
          </pre>
        )}
      </Card>
    </Layout>
  );
}

function truncate(value, limit) {
  const text = String(value || '');
  return text.length > limit ? `${text.slice(0, limit)}…` : text;
}

function Metric({ label, value }) {
  return (
    <div style={{ border: '1px solid var(--border)', borderRadius: 10, padding: 12, background: 'var(--surface-2)' }}>
      <div style={{ fontSize: 11, color: 'var(--text-muted)' }}>{label}</div>
      <div style={{ marginTop: 6, fontSize: 18, fontWeight: 700 }}>{value ?? 0}</div>
    </div>
  );
}
