import React from 'react';
import { Layout } from '../components/common/Layout';
import { Card } from '../components/common/Card';

export default function ModelsPage() {
  return (
    <Layout title="Inference" subtitle="Provider-agnostic model runtime and routing">
      <Card title="Inference Control Plane">
        <p style={{ color: 'var(--text-secondary)', marginBottom: 10 }}>
          This area is reserved for decoupling orchestration from OpenAI/Ollama-specific flows.
        </p>
        <p style={{ color: 'var(--text-secondary)', margin: 0 }}>
          Current behavior remains unchanged; migration steps are additive and compatibility-first.
        </p>
      </Card>
    </Layout>
  );
}
