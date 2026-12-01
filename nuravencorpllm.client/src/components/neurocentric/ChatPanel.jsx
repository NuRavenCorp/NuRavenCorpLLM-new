import { useEffect, useMemo, useState } from 'react';
import ReactMarkdown from 'react-markdown';
import remarkGfm from 'remark-gfm';
import rehypeHighlight from 'rehype-highlight';
import 'highlight.js/styles/github-dark.css';
import { useHubStream } from '../../hooks/useHubStream';
import { getConversationMessages } from '../../lib/neurocentricApi';
import { CitationChip } from './CitationChip';
import { ChunkDrawer } from './ChunkDrawer';
import { FeedbackButtons } from './FeedbackButtons';

export function ChatPanel({ conversationId }) {
  const [input, setInput] = useState('');
  const [history, setHistory] = useState([]);
  const [historyError, setHistoryError] = useState('');
  const [drawerChunk, setDrawerChunk] = useState(null);
  const { text: streaming, citations, state, start, stop, error } = useHubStream('/hubs/chat', 'Stream');

  const busy = state === 'streaming';

  useEffect(() => {
    let active = true;
    const loadHistory = async () => {
      if (!conversationId) {
        setHistory([]);
        return;
      }

      setHistoryError('');
      try {
        const messages = await getConversationMessages(conversationId);
        if (!active) return;

        const normalized = (Array.isArray(messages) ? messages : []).map((message) => {
          let parsedCitations = [];
          if (typeof message.citationsJson === 'string' && message.citationsJson.trim()) {
            try {
              const parsed = JSON.parse(message.citationsJson);
              if (Array.isArray(parsed)) {
                parsedCitations = parsed;
              }
            } catch {
              parsedCitations = [];
            }
          }

          return {
            role: message.role === 'user' ? 'user' : 'assistant',
            text: message.text || '',
            citations: parsedCitations
          };
        });

        setHistory(normalized);
      } catch (loadError) {
        if (active) {
          setHistoryError(loadError?.message || 'Failed to load conversation.');
        }
      }
    };

    loadHistory();
    return () => {
      active = false;
    };
  }, [conversationId]);

  const send = async () => {
    if (!conversationId || !input.trim() || busy) return;
    const message = input;
    setInput('');
    setHistory((previous) => [
      ...previous,
      { role: 'user', text: message, citations: [] },
      { role: 'assistant', text: '', citations: [] }
    ]);
    await start(conversationId, message);
  };

  const rendered = useMemo(() => {
    if (!streaming && citations.length === 0) return history;
    const copy = [...history];
    for (let i = copy.length - 1; i >= 0; i--) {
      if (copy[i].role === 'assistant') {
        copy[i] = {
          ...copy[i],
          text: streaming || copy[i].text,
          citations: citations.length > 0 ? citations : (copy[i].citations || [])
        };
        break;
      }
    }
    return copy;
  }, [history, streaming, citations]);

  const withCitationAnchors = (text, citationSet) => {
    if (!Array.isArray(citationSet) || citationSet.length === 0 || !text) {
      return text;
    }

    return text.replace(/\[(\d+)\]/g, (match, value) => {
      const idx = Number(value) - 1;
      if (!Number.isInteger(idx) || idx < 0 || idx >= citationSet.length) {
        return match;
      }

      return `[${idx + 1}](cite:${idx})`;
    });
  };

  return (
    <div className="nc-chat-shell">
      <div className="nc-chat-panel">
        <div className="nc-chat-messages">
          {rendered.map((message, index) => (
            <div
              key={`${message.role}-${index}`}
              className={`nc-chat-bubble ${message.role === 'user' ? 'is-user' : 'is-assistant'}`}
            >
              <ReactMarkdown
                remarkPlugins={[remarkGfm]}
                rehypePlugins={[rehypeHighlight]}
                components={{
                  a: ({ href, ...props }) => {
                    if (typeof href === 'string' && href.startsWith('cite:')) {
                      const idx = Number(href.slice('cite:'.length));
                      if (Number.isInteger(idx) && idx >= 0 && message.citations?.[idx]) {
                        return (
                          <CitationChip
                            index={idx + 1}
                            citation={message.citations[idx]}
                            onOpen={setDrawerChunk}
                          />
                        );
                      }
                      return null;
                    }
                    return <a href={href} {...props} />;
                  }
                }}
              >
                {withCitationAnchors(message.text || '...', message.citations)}
              </ReactMarkdown>
              {message.role === 'assistant'
                && state === 'done'
                && index === rendered.length - 1
                && rendered[index - 1]?.role === 'user' ? (
                  <FeedbackButtons query={rendered[index - 1].text} target="General" />
                ) : null}
            </div>
          ))}
          {historyError && <p className="error-text">{historyError}</p>}
          {error && <p className="error-text">{error}</p>}
        </div>
        <div className="nc-chat-input">
          <textarea
            value={input}
            onChange={(event) => setInput(event.target.value)}
            onKeyDown={(event) => {
              if (event.key === 'Enter' && !event.shiftKey) {
                event.preventDefault();
                send();
              }
            }}
            rows={2}
            placeholder="Ask anything… (Shift+Enter for newline)"
            className="prompt-area"
          />
          <button onClick={busy ? stop : send} className="submit-btn">
            {busy ? 'Stop' : 'Send'}
          </button>
        </div>
      </div>
      <ChunkDrawer chunkId={drawerChunk} onClose={() => setDrawerChunk(null)} />
    </div>
  );
}
