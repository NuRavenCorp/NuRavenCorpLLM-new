import { useState } from 'react';
import { useCrawler } from '../../hooks/useCrawler';

const STATUS_BADGE = {
  ok: { label: '200–299', className: 'nc-crawl-badge--ok' },
  redirect: { label: '3xx', className: 'nc-crawl-badge--redirect' },
  broken: { label: '4xx', className: 'nc-crawl-badge--broken' },
  server_error: { label: '5xx', className: 'nc-crawl-badge--server' },
  error: { label: 'ERR', className: 'nc-crawl-badge--error' }
};

function StatusBadge({ category, statusCode }) {
  const def = STATUS_BADGE[category] || STATUS_BADGE.error;
  return (
    <span className={`nc-crawl-badge ${def.className}`}>
      {statusCode > 0 ? statusCode : def.label}
    </span>
  );
}

function IssueRow({ issue }) {
  return (
    <tr className="nc-crawl-issue-row">
      <td><span className={`nc-crawl-badge nc-crawl-badge--${issue.kind}`}>{issue.kind.replace('_', ' ')}</span></td>
      <td className="nc-crawl-url" title={issue.url}>{issue.url}</td>
      <td>{issue.statusCode ?? '—'}</td>
      <td className="nc-crawl-detail">{issue.detail}</td>
    </tr>
  );
}

function RouteTable({ entries }) {
  const [filter, setFilter] = useState('all');

  const filtered = filter === 'all'
    ? entries
    : entries.filter((e) => e.category === filter);

  return (
    <div className="nc-crawl-route-table-wrap">
      <div className="nc-crawl-filter-row">
        {['all', 'ok', 'redirect', 'broken', 'server_error', 'error'].map((f) => (
          <button
            key={f}
            type="button"
            onClick={() => setFilter(f)}
            className={`nc-crawl-filter-btn${filter === f ? ' is-active' : ''}`}
          >
            {f === 'all' ? 'All' : f.replace('_', ' ')}
          </button>
        ))}
      </div>
      <div className="nc-crawl-table-scroll">
        <table className="nc-crawl-table">
          <thead>
            <tr>
              <th>Status</th>
              <th>URL</th>
              <th>Latency</th>
              <th>Redirect / Error</th>
            </tr>
          </thead>
          <tbody>
            {filtered.map((e, i) => (
              <tr key={i} className={e.category !== 'ok' ? 'nc-crawl-row--issue' : ''}>
                <td><StatusBadge category={e.category} statusCode={e.statusCode} /></td>
                <td className="nc-crawl-url" title={e.url}>
                  <a href={e.url} target="_blank" rel="noreferrer">{e.url}</a>
                </td>
                <td>{e.latencyMs != null ? `${Math.round(e.latencyMs)}ms` : '—'}</td>
                <td className="nc-crawl-detail">{e.redirectTo || e.error || ''}</td>
              </tr>
            ))}
            {filtered.length === 0 && (
              <tr><td colSpan={4} className="tip-text">No entries match filter.</td></tr>
            )}
          </tbody>
        </table>
      </div>
    </div>
  );
}

export function CrawlerPanel({ conversationId }) {
  const [targetUrl, setTargetUrl] = useState('');
  const [maxDepth, setMaxDepth] = useState(2);
  const [maxPages, setMaxPages] = useState(60);
  const [sameDomain, setSameDomain] = useState(true);
  const [view, setView] = useState('routes'); // routes | issues

  const { status, result, error, scan, diagnose, reset } = useCrawler();

  const busy = status === 'scanning';

  const handleScan = async () => {
    if (!targetUrl.trim()) return;
    await scan({ targetUrl: targetUrl.trim(), maxDepth, maxPages, sameDomainOnly: sameDomain });
  };

  const handleDiagnose = async () => {
    if (!targetUrl.trim()) return;
    await diagnose({
      targetUrl: targetUrl.trim(),
      sessionId: conversationId,
      maxDepth,
      maxPages: Math.min(maxPages, 40),
      sameDomainOnly: sameDomain
    });
  };

  const summary = result?.routeMap?.summary;
  const entries = result?.routeMap?.entries ?? [];
  const issues = result?.issues ?? [];
  const pipelineBody = result?.pipeline?.body;

  return (
    <section className="nc-crawler-panel">
      <h3 className="panel-title">Route Crawler &amp; Diagnostic</h3>
      <p className="tip-text">
        Crawl a site to map routes and discover broken links, server errors, and redirects.
        Optionally forward the full report to NeurocentricAI for deep-reasoning repair guidance.
      </p>

      <div className="nc-crawler-form">
        <label className="nc-convo-label" style={{ gridColumn: '1 / -1' }}>
          Target URL
          <input
            className="nc-kb-input"
            value={targetUrl}
            onChange={(e) => setTargetUrl(e.target.value)}
            placeholder="https://wiseravenshare.com"
            disabled={busy}
          />
        </label>

        <label className="nc-convo-label">
          Max depth
          <input
            type="number"
            className="nc-kb-input"
            min={1}
            max={5}
            value={maxDepth}
            onChange={(e) => setMaxDepth(Number(e.target.value))}
            disabled={busy}
          />
        </label>

        <label className="nc-convo-label">
          Max pages
          <input
            type="number"
            className="nc-kb-input"
            min={1}
            max={100}
            value={maxPages}
            onChange={(e) => setMaxPages(Number(e.target.value))}
            disabled={busy}
          />
        </label>

        <label className="nc-convo-label" style={{ flexDirection: 'row', alignItems: 'center', gap: 8 }}>
          <input
            type="checkbox"
            checked={sameDomain}
            onChange={(e) => setSameDomain(e.target.checked)}
            disabled={busy}
          />
          Same domain only
        </label>
      </div>

      <div className="nc-diagnostics-actions">
        <button
          type="button"
          className="submit-btn"
          onClick={busy ? reset : handleScan}
          disabled={!targetUrl.trim() && !busy}
        >
          {busy ? 'Cancel' : '🔍 Scan routes'}
        </button>
        <button
          type="button"
          className="submit-btn"
          style={{ background: 'rgba(118,75,162,0.55)' }}
          onClick={busy ? undefined : handleDiagnose}
          disabled={busy || !targetUrl.trim()}
          title="Crawl + send full report to NeurocentricAI for repair guidance"
        >
          🧠 Scan &amp; diagnose with Neurocentric
        </button>
      </div>

      {error ? <p className="error-text">{error}</p> : null}

      {status === 'scanning' && (
        <p className="tip-text nc-crawl-scanning">⏳ Crawling… this may take up to 60 seconds for large sites.</p>
      )}

      {result && (
        <>
          {/* Summary bar */}
          <div className="nc-crawl-summary">
            <span className="nc-crawl-stat">Pages: <strong>{result.totalPagesVisited}</strong></span>
            <span className="nc-crawl-stat">Links found: <strong>{result.totalLinksDiscovered}</strong></span>
            <span className="nc-crawl-stat">Issues: <strong>{result.issueCount}</strong></span>
            <span className="nc-crawl-stat">Time: <strong>{Math.round(result.durationMs)}ms</strong></span>
            {summary && Object.entries(summary).map(([k, v]) => (
              <span key={k} className="nc-crawl-stat">
                <StatusBadge category={k} statusCode={0} /> <strong>{v}</strong>
              </span>
            ))}
          </div>

          {/* Tab selector */}
          <div className="nc-side-list" style={{ marginBottom: 8 }}>
            <button
              type="button"
              className={`nc-side-button${view === 'routes' ? ' is-active' : ''}`}
              onClick={() => setView('routes')}
            >
              Route map ({entries.length})
            </button>
            <button
              type="button"
              className={`nc-side-button${view === 'issues' ? ' is-active' : ''}`}
              onClick={() => setView('issues')}
            >
              Issues ({issues.length})
            </button>
            {pipelineBody && (
              <button
                type="button"
                className={`nc-side-button${view === 'repair' ? ' is-active' : ''}`}
                onClick={() => setView('repair')}
              >
                Neurocentric repair guidance
              </button>
            )}
          </div>

          {view === 'routes' && <RouteTable entries={entries} />}

          {view === 'issues' && (
            issues.length === 0 ? (
              <p className="tip-text">✅ No issues detected.</p>
            ) : (
              <div className="nc-crawl-table-scroll">
                <table className="nc-crawl-table">
                  <thead>
                    <tr>
                      <th>Kind</th>
                      <th>URL</th>
                      <th>Code</th>
                      <th>Detail</th>
                    </tr>
                  </thead>
                  <tbody>
                    {issues.map((issue, i) => <IssueRow key={i} issue={issue} />)}
                  </tbody>
                </table>
              </div>
            )
          )}

          {view === 'repair' && pipelineBody && (
            <div className="nc-diagnostics-result">
              <h4>Neurocentric repair guidance</h4>
              <pre>{pipelineBody}</pre>
            </div>
          )}
        </>
      )}
    </section>
  );
}
