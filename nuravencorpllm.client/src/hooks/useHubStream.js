import { useCallback, useEffect, useRef, useState } from 'react';
import * as signalR from '@microsoft/signalr';
import { toApiUrl } from '../lib/neurocentricApi';
import { authToken } from '../lib/neurocentricAuth';

export function useHubStream(hubPath, methodName) {
  const connectionRef = useRef(null);
  const subscriptionRef = useRef(null);
  const [text, setText] = useState('');
  const [citations, setCitations] = useState([]);
  const [state, setState] = useState('idle');
  const [error, setError] = useState(null);

  useEffect(() => {
    const connection = new signalR.HubConnectionBuilder()
      .withUrl(toApiUrl(hubPath), {
        accessTokenFactory: () => authToken() || ''
      })
      .withAutomaticReconnect()
      .configureLogging(signalR.LogLevel.Warning)
      .build();

    connectionRef.current = connection;
    setState('connecting');
    connection.start()
      .then(() => setState('idle'))
      .catch((e) => {
        setError(String(e));
        setState('error');
      });

    return () => {
      subscriptionRef.current?.dispose();
      subscriptionRef.current = null;
      connection.stop();
    };
  }, [hubPath]);

  const start = useCallback(async (...args) => {
    const connection = connectionRef.current;
    if (!connection) return;

    if (connection.state === signalR.HubConnectionState.Disconnected) {
      await connection.start();
    }

    setText('');
    setCitations([]);
    setError(null);
    setState('streaming');

    const subscription = connection.stream(methodName, ...args).subscribe({
      next: (event) => {
        if (event?.type === 'token' && event.text) {
          setText((previous) => previous + event.text);
        } else if (event?.type === 'citations') {
          setCitations(Array.isArray(event.citations) ? event.citations : []);
        }
      },
      complete: () => {
        setState('done');
        subscriptionRef.current = null;
      },
      error: (e) => {
        setError(String(e));
        setState('error');
        subscriptionRef.current = null;
      }
    });

    subscriptionRef.current = subscription;
  }, [methodName]);

  const stop = useCallback(() => {
    subscriptionRef.current?.dispose();
    subscriptionRef.current = null;
    setState('done');
  }, []);

  return { text, citations, state, error, start, stop };
}
