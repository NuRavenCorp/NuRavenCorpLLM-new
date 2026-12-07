import { useEffect, useState } from 'react';
import { MainLayout } from '../components/common/Layout/MainLayout';
import { Sidebar } from '../components/neurocentric/Sidebar';
import { ChatPanel } from '../components/neurocentric/ChatPanel';
import { KnowledgeBasePanel } from '../components/neurocentric/KnowledgeBasePanel';
import { WebsiteRepairDiagnosticsPanel } from '../components/neurocentric/WebsiteRepairDiagnosticsPanel';
import { CrawlerPanel } from '../components/neurocentric/CrawlerPanel';
import { createConversation, listConversations } from '../lib/neurocentricApi';
import { authToken } from '../lib/neurocentricAuth';
import { LoginGate } from '../components/neurocentric/LoginGate';

export default function NeurocentricPage() {
  const [authed, setAuthed] = useState(Boolean(authToken()));
  const [tab, setTab] = useState('chat');
  const [conversationId, setConversationId] = useState(null);
  const [loadingConversation, setLoadingConversation] = useState(true);

  const newConversation = async () => {
    const conversation = await createConversation();
    setConversationId(conversation?.id || null);
  };

  useEffect(() => {
    if (!authed) {
      return undefined;
    }

    let active = true;
    const initialize = async () => {
      try {
        const conversations = await listConversations();
        if (!active) return;

        if (Array.isArray(conversations) && conversations.length > 0) {
          setConversationId(conversations[0].id);
        } else {
          const created = await createConversation();
          if (active) {
            setConversationId(created?.id || null);
          }
        }
      } finally {
        if (active) {
          setLoadingConversation(false);
        }
      }
    };

    initialize();
    return () => {
      active = false;
    };
  }, [authed]);

  if (!authed) {
    return <LoginGate onLoggedIn={() => setAuthed(true)} />;
  }

  return (
    <MainLayout>
      <div className="nc-shell glass-card">
        <Sidebar
          tab={tab}
          onTabChange={setTab}
          conversationId={conversationId}
          onSelectConversation={setConversationId}
          onNewConversation={newConversation}
        />
        <main className="nc-main">
          {tab === 'chat' ? (
            loadingConversation ? <p className="tip-text">Loading conversation...</p> : conversationId ? <ChatPanel conversationId={conversationId} /> : null
          ) : tab === 'crawler' ? (
            <CrawlerPanel conversationId={conversationId} />
          ) : tab === 'diagnostics' ? (
            <WebsiteRepairDiagnosticsPanel conversationId={conversationId} />
          ) : (
            <KnowledgeBasePanel />
          )}
        </main>
      </div>
    </MainLayout>
  );
}
