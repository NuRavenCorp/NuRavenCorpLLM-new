import { useCallback, useState } from 'react';
import { authedFetch, toApiUrl } from '../lib/neurocentricApi';

const IDLE = 'idle';
const SCANNING = 'scanning';
const DONE = 'done';
const ERROR = 'error';

export function useCrawler() {
  const [status, setStatus] = useState(IDLE);
  const [result, setResult] = useState(null);
  const [error, setError] = useState(null);

  const scan = useCallback(async ({ targetUrl, maxDepth = 2, maxPages = 60, sameDomainOnly = true }) => {
    setStatus(SCANNING);
    setResult(null);
    setError(null);

    try {
      const response = await authedFetch(toApiUrl('/api/neurocentric/crawler/scan'), {
        method: 'POST',
        headers: { 'Content-Type': 'application/json' },
        body: JSON.stringify({ targetUrl, maxDepth, maxPages, sameDomainOnly })
      });

      if (!response.ok) {
        const body = await response.json().catch(() => ({}));
        throw new Error(body?.message || `HTTP ${response.status}`);
      }

      const data = await response.json();
      setResult(data);
      setStatus(DONE);
      return data;
    } catch (err) {
      setError(err?.message || 'Crawl failed');
      setStatus(ERROR);
      return null;
    }
  }, []);

  const diagnose = useCallback(async ({ targetUrl, sessionId, maxDepth = 2, maxPages = 40, sameDomainOnly = true }) => {
    setStatus(SCANNING);
    setResult(null);
    setError(null);

    try {
      const response = await authedFetch(toApiUrl('/api/neurocentric/crawler/diagnose'), {
        method: 'POST',
        headers: { 'Content-Type': 'application/json' },
        body: JSON.stringify({ targetUrl, sessionId, maxDepth, maxPages, sameDomainOnly })
      });

      if (!response.ok) {
        const body = await response.json().catch(() => ({}));
        throw new Error(body?.message || `HTTP ${response.status}`);
      }

      const data = await response.json();
      setResult(data);
      setStatus(DONE);
      return data;
    } catch (err) {
      setError(err?.message || 'Diagnose failed');
      setStatus(ERROR);
      return null;
    }
  }, []);

  const reset = useCallback(() => {
    setStatus(IDLE);
    setResult(null);
    setError(null);
  }, []);

  return { status, result, error, scan, diagnose, reset };
}
