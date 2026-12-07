import { ConversationList } from './ConversationList';

export function Sidebar({ tab, onTabChange, conversationId, onSelectConversation, onNewConversation }) {
  const item = (id, label) => (
    <button
      type="button"
      onClick={() => onTabChange(id)}
      className={`nc-side-button${tab === id ? ' is-active' : ''}`}
    >
      {label}
    </button>
  );

  return (
    <aside className="nc-sidebar">
      <h2 className="panel-title">Neurocentric AI</h2>
      <div className="nc-side-list">
        {item('chat', 'Chat')}
          {item('crawler', '🔍 Route Crawler')}
          {item('diagnostics', 'Website Repair Diagnostics')}
          {item('ingest', 'Knowledge Base')}
      </div>
      {tab === 'chat' ? (
        <ConversationList
          activeId={conversationId}
          onSelect={onSelectConversation}
          onNew={onNewConversation}
        />
      ) : null}
    </aside>
  );
}
