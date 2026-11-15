import { useEffect, useRef } from 'react';
import * as signalR from '@microsoft/signalr';

const HUB_ORIGIN = (() => {
  const raw = (import.meta.env.VITE_WS_URL || '').trim().replace(/\/+$/, '');
  if (raw) return raw;
  if (typeof window !== 'undefined') return window.location.origin;
  return '';
})();

export function useWiseRavenAiSync(handlers) {
  const connectionRef = useRef(null);

  useEffect(() => {
    const connection = new signalR.HubConnectionBuilder()
      .withUrl(`${HUB_ORIGIN}/hubs/media`, {
        accessTokenFactory: () => localStorage.getItem('accessToken') || ''
      })
      .withAutomaticReconnect()
      .configureLogging(signalR.LogLevel.Warning)
      .build();

    connection.on('KaraokeCommand', (payload) => handlers?.onKaraoke?.(payload));
    connection.on('PodcastCommand', (payload) => handlers?.onPodcast?.(payload));
    connection.on('LiveCommand', (payload) => handlers?.onLive?.(payload));
    connection.on('RequestConfirmation', (payload) => handlers?.onConfirmation?.(payload));
    connection.on('ActionConfirmed', (payload) => handlers?.onActionConfirmed?.(payload));

    connection.start().then(() => {
      connectionRef.current = connection;
    }).catch(() => {});

    return () => {
      connection.stop();
    };
  }, [handlers]);

  return connectionRef;
}
