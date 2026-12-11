import { useCallback, useEffect, useRef, useState } from 'react';
import * as signalR from '@microsoft/signalr';
import { aiDataService } from '../services/aiDataService';

function isLoopbackHost(hostname) {
  const host = String(hostname || '').toLowerCase();
  return host === 'localhost'
    || host === '127.0.0.1'
    || host === '::1'
    || host.startsWith('127.');
}

function getWsBase() {
  const raw = String(import.meta.env.VITE_WS_URL || '').trim().replace(/\/+$/, '');
  if (!raw) return '';

  if (typeof window !== 'undefined') {
    try {
      const parsed = new URL(raw, window.location.origin);
      if (!isLoopbackHost(window.location.hostname) && isLoopbackHost(parsed.hostname)) {
        return '';
      }
      return `${parsed.origin}${parsed.pathname}`.replace(/\/+$/, '');
    } catch {
      return '';
    }
  }

  return raw;
}

export function useAiData() {
  const [events, setEvents] = useState([]);
  const [activeSources, setActiveSources] = useState([]);
  const [finalResponse, setFinalResponse] = useState(null);
  const [isStreaming, setIsStreaming] = useState(false);
  const [error, setError] = useState(null);
  const connRef = useRef(null);

  useEffect(() => {
    const wsBase = getWsBase();
    const hubUrl = wsBase ? `${wsBase}/hubs/ai-data` : '/hubs/ai-data';
    const conn = new signalR.HubConnectionBuilder()
      .withUrl(hubUrl, {
        accessTokenFactory: () => localStorage.getItem('accessToken') || '',
        withCredentials: false
      })
      .withAutomaticReconnect([0, 2_000, 5_000, 10_000, 30_000])
      .configureLogging(signalR.LogLevel.Warning)
      .build();

    conn.on('event', (evt) => {
      setEvents((prev) => [...prev, evt]);

      if (evt.type === 'route' && evt.payload?.sources) {
        setActiveSources(evt.payload.sources);
      }

      if (evt.type === 'source_start' && evt.payload?.source) {
        setActiveSources((prev) =>
          prev.includes(evt.payload.source) ? prev : [...prev, evt.payload.source]
        );
      }

      if (evt.type === 'final') {
        setFinalResponse(evt.payload);
        setIsStreaming(false);
      }
    });

    conn.start().then(() => {
      connRef.current = conn;
    }).catch(() => {
      connRef.current = null;
    });

    return () => {
      conn.stop();
    };
  }, []);

  const ask = useCallback(async (prompt) => {
    setEvents([]);
    setActiveSources([]);
    setFinalResponse(null);
    setError(null);
    setIsStreaming(true);

    try {
      if (!connRef.current) {
        throw new Error('Streaming unavailable');
      }

      await connRef.current.invoke('Ask', prompt);
    } catch {
      try {
        const response = await aiDataService.ask(prompt);
        setFinalResponse(response);
      } catch (err) {
        setError(err?.message || 'Request failed');
      } finally {
        setIsStreaming(false);
      }
    }
  }, []);

  return { events, activeSources, finalResponse, isStreaming, error, ask };
}
