import React from 'react';
import { Layout } from '../components/common/Layout';
import { Card } from '../components/common/Card';
import { Input, Textarea } from '../components/common/Input';
import { Button } from '../components/common/Button';
import { SemanticSearch } from '../components/knowledge/SemanticSearch';
import { assistantKnowledgeApi } from '../lib/api';

const defaultForm = {
  title: '',
  content: '',
  source: 'ui_ingestion',
  sourceUrl: '',
  category: 'document',
  tags: '',
  note: '',
};

function buildStatus(data) {
  if (!data) return '';
  const chunks = Number(data.chunksStored || 0);
  if (data.duplicate) {
    return `Already ingested: ${data.title} (${chunks} new chunks)`;
  }
  return `Ingested: ${data.title} (${chunks} chunks)`;
}

export default function KnowledgePage() {
  const [form, setForm] = React.useState(defaultForm);
  const [loading, setLoading] = React.useState(false);
  const [status, setStatus] = React.useState('');
  const [statusTone, setStatusTone] = React.useState('var(--text-muted)');
  const [lastResults, setLastResults] = React.useState(null);

  const submit = async () => {
    if (!form.title.trim() || !form.content.trim()) return;

    setLoading(true);
    setStatus('');
    try {
      const data = await assistantKnowledgeApi.ingest({
        title: form.title.trim(),
        content: form.content.trim(),
        source: form.source.trim() || null,
        sourceUrl: form.sourceUrl.trim() || null,
        category: form.category.trim() || null,
        tags: form.tags
          .split(',')
          .map((t) => t.trim())
          .filter(Boolean),
        note: form.note.trim() || null,
      });

      setStatusTone('var(--success)');
      setStatus(buildStatus(data));
      setForm(defaultForm);
    } catch (err) {
      setStatusTone('var(--danger)');
      setStatus(err?.message || 'Knowledge ingestion failed.');
    } finally {
      setLoading(false);
    }
  };

  return (
    <Layout title="Knowledge" subtitle="Ingest raw text and retrieve it with semantic search">
      <div style={{ display: 'grid', gap: 16 }}>
        <Card title="Add raw text to knowledge base" subtitle="Creates embeddings and stores chunked knowledge records.">
          <div style={{ display: 'grid', gap: 12 }}>
            <Input
              label="Title"
              placeholder="Document title"
              value={form.title}
              onChange={(e) => setForm((s) => ({ ...s, title: e.target.value }))}
            />
            <div style={{ display: 'grid', gridTemplateColumns: '1fr 1fr', gap: 12 }}>
              <Input
                label="Source"
                placeholder="ui_ingestion"
                value={form.source}
                onChange={(e) => setForm((s) => ({ ...s, source: e.target.value }))}
              />
              <Input
                label="Category"
                placeholder="document"
                value={form.category}
                onChange={(e) => setForm((s) => ({ ...s, category: e.target.value }))}
              />
            </div>
            <Input
              label="Source URL (optional)"
              placeholder="https://..."
              value={form.sourceUrl}
              onChange={(e) => setForm((s) => ({ ...s, sourceUrl: e.target.value }))}
            />
            <Input
              label="Tags (comma-separated)"
              placeholder="product, release, faq"
              value={form.tags}
              onChange={(e) => setForm((s) => ({ ...s, tags: e.target.value }))}
            />
            <Textarea
              label="Raw text content"
              placeholder="Paste the text you want to add to the retrieval knowledge base..."
              value={form.content}
              onChange={(e) => setForm((s) => ({ ...s, content: e.target.value }))}
            />
            <Textarea
              label="Note (optional)"
              placeholder="Why this knowledge is being added"
              value={form.note}
              onChange={(e) => setForm((s) => ({ ...s, note: e.target.value }))}
            />
            <div style={{ display: 'flex', justifyContent: 'space-between', alignItems: 'center', gap: 12 }}>
              <div style={{ fontSize: 12, color: statusTone }}>
                {status || 'Ready'}
              </div>
              <Button
                onClick={submit}
                loading={loading}
                disabled={!form.title.trim() || !form.content.trim()}
              >
                Add to knowledge base
              </Button>
            </div>
          </div>
        </Card>

        <SemanticSearch onResults={setLastResults} />
        {Array.isArray(lastResults) && (
          <div style={{ fontSize: 12, color: 'var(--text-muted)' }}>
            Retrieved {lastResults.length} result{lastResults.length === 1 ? '' : 's'} from vector knowledge.
          </div>
        )}
      </div>
    </Layout>
  );
}
