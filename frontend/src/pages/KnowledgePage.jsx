import React, { useCallback, useEffect, useMemo, useState } from 'react';
import { Layout } from '../components/common/Layout';
import { Card } from '../components/common/Card';
import { EmptyState } from '../components/common/EmptyState';
import { Button } from '../components/common/Button';
import { DocumentGrid } from '../components/knowledge/DocumentGrid';
import { SemanticSearch } from '../components/knowledge/SemanticSearch';
import { api, endpoints } from '../lib/api';
import { FiBook } from 'react-icons/fi';

export default function KnowledgePage() {
  const [documents, setDocuments] = useState([]);
  const [loading, setLoading] = useState(true);
  const [error, setError] = useState('');
  const [refreshTick, setRefreshTick] = useState(0);

  const loadDocuments = useCallback(async () => {
    setLoading(true);
    setError('');
    try {
      const { data } = await api.get(endpoints.knowledge);
      const normalized = (Array.isArray(data) ? data : []).map((item, index) => {
        const fileName = item.fileName ?? item.title ?? `document-${index + 1}`;
        const agentId = item.agentId ?? null;
        const uploadedAt = item.uploadedAt ?? item.createdAt ?? new Date().toISOString();
        return {
          id: `${agentId ?? 'global'}:${fileName}:${index}`,
          rawFileName: fileName,
          title: fileName,
          chunkCount: Number(item.chunkCount ?? 0),
          createdAt: uploadedAt,
          sourceKind: agentId ? `agent:${agentId}` : 'global',
          isPublic: true,
          isApproved: true
        };
      });

      setDocuments(normalized);
    } catch (requestError) {
      setError(requestError?.response?.data?.message || requestError?.message || 'Unable to load knowledge documents.');
      setDocuments([]);
    } finally {
      setLoading(false);
    }
  }, []);

  useEffect(() => {
    loadDocuments();
  }, [loadDocuments, refreshTick]);

  const handleDelete = useCallback(async (fileName) => {
    if (!fileName) return;
    try {
      await api.delete(`${endpoints.knowledge}/${encodeURIComponent(fileName)}`);
      setRefreshTick((value) => value + 1);
    } catch (requestError) {
      setError(requestError?.response?.data?.message || requestError?.message || 'Unable to delete document.');
    }
  }, []);

  const subtitle = useMemo(() => {
    if (loading) return 'Loading knowledge base…';
    if (documents.length === 0) return 'No documents indexed yet.';
    return `${documents.length} document${documents.length === 1 ? '' : 's'} indexed`;
  }, [documents.length, loading]);

  return (
    <Layout
      title="Knowledge"
      subtitle={subtitle}
      action={<Button variant="secondary" onClick={() => setRefreshTick((value) => value + 1)}>Refresh</Button>}
    >
      <SemanticSearch />

      <Card title="Indexed documents" style={{ marginTop: 16 }}>
        {error && (
          <div style={{
            marginBottom: 14,
            padding: '10px 12px',
            borderRadius: 10,
            border: '1px solid rgba(239, 68, 68, 0.45)',
            background: 'rgba(239, 68, 68, 0.12)',
            color: '#fecaca',
            fontSize: 13
          }}>
            {error}
          </div>
        )}

        {loading ? (
          <p style={{ color: 'var(--text-secondary)', margin: 0 }}>Loading knowledge documents…</p>
        ) : documents.length === 0 ? (
          <EmptyState
            icon={<FiBook />}
            title="No documents indexed yet"
            description="Upload content from the ingestion flow, then return here to search and manage your knowledge base."
          />
        ) : (
          <DocumentGrid
            documents={documents}
            onDelete={(documentId) => {
              const target = documents.find((doc) => doc.id === documentId);
              if (target?.rawFileName) {
                handleDelete(target.rawFileName);
              }
            }}
          />
        )}
      </Card>
    </Layout>
  );
}
