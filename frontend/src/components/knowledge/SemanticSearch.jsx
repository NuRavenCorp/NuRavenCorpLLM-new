import React, { useState } from 'react';
import { Card } from '../common/Card';
import { Input } from '../common/Input';
import { Button } from '../common/Button';
import { Chip } from '../common/Chip';
import { api, endpoints } from '../../lib/api';
import { truncate } from '../../lib/format';
import { FiSearch } from 'react-icons/fi';

export function SemanticSearch({ onResults }) {
  const [query, setQuery] = useState('');
  const [results, setResults] = useState(null);
  const [loading, setLoading] = useState(false);

  const run = async () => {
    if (!query.trim()) { setResults(null); onResults?.(null); return; }
    setLoading(true);
    try {
      const { data } = await api.get(endpoints.knowledge);
      const normalized = (Array.isArray(data) ? data : [])
        .map((item) => {
          const title = item.fileName ?? item.title ?? 'Untitled document';
          const content = `${item.chunkCount ?? 0} indexed chunks${item.agentId ? ` · agent ${item.agentId}` : ''}`;
          const isMatch = title.toLowerCase().includes(query.toLowerCase());
          return {
            id: item.id ?? `${item.agentId ?? 'global'}:${title}`,
            title,
            content,
            source: item.agentId ? `agent:${item.agentId}` : 'global',
            score: isMatch ? 0.75 : 0.45
          };
        })
        .filter((entry) => entry.title.toLowerCase().includes(query.toLowerCase()))
        .slice(0, 8);

      setResults(normalized);
      onResults?.(normalized);
    } catch (error) {
      setResults([
        {
          id: 'error',
          title: 'Search unavailable',
          content: error?.response?.data?.message || error?.message || 'Knowledge index is currently unavailable.',
          source: 'system',
          score: 0
        }
      ]);
      onResults?.([]);
    } finally { setLoading(false); }
  };

  return (
    <Card title="Semantic search">
      <div style={{ display: 'flex', gap: 10 }}>
        <Input
          icon={<FiSearch />}
          placeholder="Search your knowledge base…"
          value={query}
          onChange={(e) => setQuery(e.target.value)}
          onKeyDown={(e) => e.key === 'Enter' && run()}
        />
        <Button loading={loading} onClick={run}>Search</Button>
      </div>
      {results && (
        <div style={{ marginTop: 16, display: 'flex', flexDirection: 'column', gap: 10 }}>
          {results.map((r, i) => (
            <div key={i} style={{
              padding: 12, borderRadius: 10,
              background: 'var(--surface-2)', border: '1px solid var(--border)',
            }}>
              <div style={{ display: 'flex', justifyContent: 'space-between', marginBottom: 6 }}>
                <strong style={{ fontSize: 13 }}>{r.title}</strong>
                <Chip tone="accent">{(r.score * 100).toFixed(0)}%</Chip>
              </div>
              <p style={{ fontSize: 12, color: 'var(--text-secondary)' }}>{truncate(r.content, 200)}</p>
            </div>
          ))}
        </div>
      )}
    </Card>
  );
}
