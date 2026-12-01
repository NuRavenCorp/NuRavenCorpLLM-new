import { useEffect, useRef, useState } from 'react';
import * as signalR from '@microsoft/signalr';
import { toApiUrl } from '../lib/neurocentricApi';
import { authToken } from '../lib/neurocentricAuth';

export function useIngestionStatus() {
  const [progress, setProgress] = useState({});
  const connectionRef = useRef(null);

  useEffect(() => {
    const connection = new signalR.HubConnectionBuilder()
      .withUrl(toApiUrl('/hubs/ingestion'), {
        accessTokenFactory: () => authToken() || ''
      })
      .withAutomaticReconnect()
      .configureLogging(signalR.LogLevel.Warning)
      .build();

    connectionRef.current = connection;
    connection.on('status', (message) => {
      if (!message?.id) return;
      setProgress((previous) => ({
        ...previous,
        [message.id]: {
          status: message.status,
          pct: message.pct,
          error: message.error
        }
      }));
    });

    connection.start().catch(console.error);
    return () => {
      connection.stop();
    };
  }, []);

  return progress;
}
