import { useEffect, useState } from 'react';
import { listConversations } from '../../lib/neurocentricApi';

export function ConversationList({ activeId, onSelect, onNew }) {
  const [conversations, setConversations] = useState([]);
  const [loading, setLoading] = useState(false);
  const [error, setError] = useState('');

  useEffect(() => {
    let active = true;
    const load = async () => {
      setLoading(true);
      setError('');
      try {
        const rows = await listConversations();
        if (active) {
          setConversations(Array.isArray(rows) ? rows : []);
        }
      } catch (loadError) {
        if (active) {
          setError(loadError?.message || 'Failed to load conversations.');
        }
      } finally {
        if (active) {
          setLoading(false);
        }
      }
    };

    load();
    return () => {
      active = false;
    };
  }, [activeId]);

  return (
    <div className="nc-conversation-list">
      <button type="button" className="submit-btn" onClick={onNew}>
        + New chat
      </button>
      {loading && <p className="tip-text">Loading...</p>}
      {error && <p className="error-text">{error}</p>}
      <ul className="nc-conversation-items">
        {conversations.map((conversation) => (
          <li key={conversation.id}>
            <button
              type="button"
              onClick={() => onSelect(conversation.id)}
              className={`nc-conversation-item${activeId === conversation.id ? ' is-active' : ''}`}
              title={conversation.title}
            >
              {conversation.title}
            </button>
          </li>
        ))}
      </ul>
    </div>
  );
}
