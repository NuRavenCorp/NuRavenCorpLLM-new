import { useEffect, useRef, useState, useCallback } from 'react';
import { createConnection } from '../lib/signalr';
import { api, endpoints } from '../lib/api';

export function useConversation(conversationId) {
  const [events, setEvents] = useState([]);
  const [streaming, setStreaming] = useState(false);
  const [streamText, setStreamText] = useState('');
  const [done, setDone] = useState(null);
  const connRef = useRef(null);

  useEffect(() => {
    const conn = createConnection('assistant');
    conn.on('chunk', (evt) => {
      const type = evt?.type ?? evt?.Type;
      const delta = evt?.delta ?? evt?.Delta;
      const message = evt?.message ?? evt?.Message;
      const error = evt?.error ?? evt?.Error;

      if (type === 'delta' && delta) {
        setStreamText((t) => t + delta);
        return;
      }

      if (type === 'done') {
        setDone({ message });
        setStreaming(false);
        return;
      }

      if (type === 'blocked' || error) {
        setEvents((e) => [...e, { type: type || 'error', data: error || evt }]);
        setStreaming(false);
      }
    });
    conn.on('error', (err) => {
      setEvents((e) => [...e, { type: 'error', data: err }]);
      setStreaming(false);
    });
    conn.start().then(() => { connRef.current = conn; }).catch(() => {});
    return () => { conn.stop().catch(() => {}); };
  }, []);

  const send = useCallback(async (prompt) => {
    if (!conversationId) return;
    setStreaming(true);
    setStreamText('');
    setDone(null);
    setEvents([]);
    try {
      if (!connRef.current) {
        throw new Error('signalr-disconnected');
      }
      await connRef.current.invoke('SendText', conversationId, prompt, false);
    } catch (err) {
      try {
        const { data } = await api.post(`${endpoints.conversations}/${conversationId}/messages`, { text: prompt, isVoice: false });
        setDone({ message: data });
        setStreaming(false);
        setEvents((e) => [...e, { type: 'fallback', data: err }]);
      } catch (fallbackErr) {
        setStreaming(false);
        const message =
          fallbackErr?.response?.data?.message ||
          fallbackErr?.message ||
          'Message send failed';
        throw new Error(message);
      }
    }
  }, [conversationId]);

  return { events, streaming, streamText, done, send };
}
