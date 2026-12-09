import { useEffect, useRef } from 'react';
import * as signalR from '@microsoft/signalr';
import { resolveHubOrigin } from '../lib/runtimeUrls';

const HUB_ORIGIN = (() => {
  return resolveHubOrigin(import.meta.env.VITE_WS_URL);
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
