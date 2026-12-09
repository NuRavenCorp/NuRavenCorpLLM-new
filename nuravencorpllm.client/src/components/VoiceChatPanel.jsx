import { useCallback, useMemo, useRef, useState } from 'react';
import ReactMarkdown from 'react-markdown';
import remarkGfm from 'remark-gfm';
import rehypeHighlight from 'rehype-highlight';
import { Avatar } from './avatar/Avatar';
import { useSpeech } from '../hooks/useSpeech';
import { useSpeakingAmplitude } from '../hooks/useSpeechAmplitude';
import { useAssistant } from '../hooks/useAssistant';
import { CitationChip } from './neurocentric/CitationChip';
import { ChunkDrawer } from './neurocentric/ChunkDrawer';

function stripMarkdown(md) {
  return (md || '')
    .replace(/```[\s\S]*?```/g, ' code block ')
    .replace(/`([^`]+)`/g, '$1')
    .replace(/!\[[^\]]*\]\([^)]*\)/g, '')
    .replace(/\[([^\]]+)\]\([^)]*\)/g, '$1')
    .replace(/[#>*_~\-]/g, '')
    .replace(/\s+/g, ' ')
    .trim();
}

export function VoiceChatPanel({ conversationId }) {
  const [textOnly, setTextOnly] = useState(false);
  const [input, setInput] = useState('');
  const [interim, setInterim] = useState('');
  const [speakingText, setSpeakingText] = useState('');
  const [drawerChunk, setDrawerChunk] = useState(null);
  const speakingActiveRef = useRef(false);
  const lastSpokenRef = useRef('');

  const { messages, streamingText, isThinking, send } = useAssistant(conversationId);

  const onTranscript = useCallback((t, isFinal) => {
    if (isFinal) {
      setInterim('');
      if (t.trim()) send(t.trim(), false);
    } else {
      setInterim(t);
    }
  }, [send]);

  const speech = useSpeech({ onTranscript });
  const amp = useSpeakingAmplitude(speakingActiveRef.current, speakingText);

  // Speak completed assistant response
  const latestAssistant = useMemo(() => {
    for (let i = messages.length - 1; i >= 0; i--) {
      const m = messages[i];
      if ((m.role === 'Assistant' || m.role === 'assistant') && m.content) return m.content;
    }
    return null;
  }, [messages]);

  if (!textOnly && latestAssistant && latestAssistant !== lastSpokenRef.current && !streamingText) {
    lastSpokenRef.current = latestAssistant;
    queueMicrotask(() => {
      const stripped = stripMarkdown(latestAssistant);
      setSpeakingText(stripped);
      speakingActiveRef.current = true;
      speech.speak(stripped, { rate: 1.05 });
      const check = setInterval(() => {
        if (!window.speechSynthesis?.speaking) {
          clearInterval(check);
          speakingActiveRef.current = false;
          setSpeakingText('');
        }
      }, 200);
    });
  }

  const avatarState = useMemo(() => {
    if (textOnly) return 'text-only';
    if (speech.listening) return 'listening';
    if (isThinking || !!streamingText) return 'thinking';
    if (speakingActiveRef.current) return 'speaking';
    return 'idle';
  }, [textOnly, speech.listening, isThinking, streamingText]);

  const handleListen = () => {
    if (speech.listening) speech.stopListening();
    else speech.startListening();
  };

  const handleTextSend = () => {
    if (!input.trim()) return;
    send(input.trim(), false);
    setInput('');
  };

  return (
    <div style={{ display: 'flex', height: '100%', background: 'var(--color-bg, #0f172a)', borderRadius: 16, overflow: 'hidden' }}>
      <div style={{ flex: 1, display: 'flex', flexDirection: 'column', minWidth: 0 }}>

        {/* Avatar stage */}
        <div style={{ display: 'flex', flexDirection: 'column', alignItems: 'center', padding: '32px 0 16px' }}>
          <Avatar
            state={avatarState}
            amplitude={amp}
            listeningLevel={speech.level}
            size={240}
          />

          {/* Controls */}
          <div style={{ display: 'flex', gap: 10, marginTop: 20, alignItems: 'center' }}>
            <button
              onClick={handleListen}
              disabled={textOnly || !speech.supported}
              style={{
                padding: '10px 24px', borderRadius: 999, fontWeight: 600,
                color: '#fff', border: 'none', cursor: 'pointer',
                background: speech.listening ? '#e11d48' : '#4f46e5',
                opacity: (textOnly || !speech.supported) ? 0.4 : 1,
                animation: speech.listening ? 'pulse 1.5s infinite' : 'none',
              }}
            >
              {speech.listening ? 'Stop listening' : 'Listen'}
            </button>

            <button
              onClick={() => { setTextOnly(v => !v); speech.stopSpeaking(); speech.stopListening(); }}
              style={{
                padding: '10px 18px', borderRadius: 999, fontWeight: 500,
                cursor: 'pointer', border: '1px solid rgba(255,255,255,0.15)',
                background: textOnly ? 'rgba(255,255,255,0.15)' : 'transparent',
                color: '#e0e7ff',
              }}
            >
              {textOnly ? 'Voice mode' : 'Text only'}
            </button>

            {speakingActiveRef.current && (
              <button
                onClick={() => { speech.stopSpeaking(); speakingActiveRef.current = false; setSpeakingText(''); }}
                style={{
                  padding: '10px 16px', borderRadius: 999, cursor: 'pointer',
                  background: 'rgba(239,68,68,0.15)', color: '#fca5a5',
                  border: '1px solid rgba(239,68,68,0.3)',
                }}
              >
                Stop voice
              </button>
            )}
          </div>

          {interim && (
            <p style={{ marginTop: 12, fontSize: '0.85rem', color: '#94a3b8', fontStyle: 'italic', maxWidth: 400, textAlign: 'center' }}>
              "{interim}"
            </p>
          )}
        </div>

        {/* Messages */}
        <div style={{ flex: 1, overflowY: 'auto', padding: '0 20px 16px', display: 'flex', flexDirection: 'column', gap: 10 }}>
          {messages.map((m) => {
            const isUser = m.role === 'User' || m.role === 'user';
            return (
              <div key={m.id} style={{
                maxWidth: '80%',
                alignSelf: isUser ? 'flex-end' : 'flex-start',
                background: isUser ? '#4f46e5' : 'rgba(255,255,255,0.07)',
                borderRadius: 16, padding: '10px 16px',
                color: '#f1f5f9', fontSize: '0.9rem', lineHeight: 1.6,
              }}>
                <ReactMarkdown remarkPlugins={[remarkGfm]} rehypePlugins={[rehypeHighlight]}>
                  {m.content || ''}
                </ReactMarkdown>
              </div>
            );
          })}
          {streamingText && (
            <div style={{
              maxWidth: '80%', alignSelf: 'flex-start',
              background: 'rgba(255,255,255,0.07)',
              borderRadius: 16, padding: '10px 16px',
              color: '#f1f5f9', fontSize: '0.9rem', lineHeight: 1.6,
            }}>
              <ReactMarkdown remarkPlugins={[remarkGfm]}>{streamingText}</ReactMarkdown>
            </div>
          )}
          {isThinking && !streamingText && (
            <div style={{ color: '#94a3b8', fontSize: '0.85rem', paddingLeft: 4 }}>
              WiseRaven is thinking…
            </div>
          )}
        </div>

        {/* Text input */}
        <div style={{ padding: '12px 16px', borderTop: '1px solid rgba(255,255,255,0.08)', display: 'flex', gap: 10 }}>
          <textarea
            value={input}
            onChange={(e) => setInput(e.target.value)}
            onKeyDown={(e) => { if (e.key === 'Enter' && !e.shiftKey) { e.preventDefault(); handleTextSend(); } }}
            rows={2}
            placeholder={textOnly ? 'Type your message…' : 'Type or use the Listen button…'}
            style={{
              flex: 1, resize: 'none', borderRadius: 12,
              padding: '10px 14px', fontSize: '0.9rem',
              background: 'rgba(255,255,255,0.06)',
              border: '1px solid rgba(255,255,255,0.12)',
              color: '#f1f5f9', outline: 'none',
            }}
          />
          <button
            onClick={handleTextSend}
            disabled={isThinking}
            style={{
              padding: '0 20px', borderRadius: 12, fontWeight: 600,
              color: '#fff', background: '#4f46e5', border: 'none',
              cursor: 'pointer', opacity: isThinking ? 0.5 : 1,
            }}
          >
            Send
          </button>
        </div>
      </div>

      <ChunkDrawer chunkId={drawerChunk} onClose={() => setDrawerChunk(null)} />
    </div>
  );
}
