import React, { useState } from 'react';
import { MainLayout } from '../../components/common/Layout/MainLayout';
import {
  AdminModerationQueue,
  CitizenJournalismFeed,
  JournalismPublishDesk,
} from '../../components/journalism/WiseRavenShareJournalism';

export default function JournalismSuitePage() {
  const [lastPublished, setLastPublished] = useState(null);

  return (
    <MainLayout>
      <div className="ai-left">
        <JournalismPublishDesk onPublishedSuccess={(id) => setLastPublished(id)} />
        {lastPublished && <div className="glass-card">Last published article: {lastPublished}</div>}
      </div>
      <div className="ai-right" style={{ marginTop: 16 }}>
        <CitizenJournalismFeed />
      </div>
      <div style={{ marginTop: 16 }}>
        <AdminModerationQueue />
      </div>
    </MainLayout>
  );
}
