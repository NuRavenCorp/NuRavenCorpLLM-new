import * as signalR from '@microsoft/signalr';

function isLoopbackHost(hostname) {
  return hostname === 'localhost'
    || hostname === '127.0.0.1'
    || hostname === '::1'
    || hostname.startsWith('127.');
}

function isPublicBrowserHost() {
  if (typeof window === 'undefined') return false;
  return !isLoopbackHost(window.location.hostname);
}

function normalizeWsBase(value) {
  const raw = String(value || '').trim().replace(/\/+$/, '');
  if (raw) {
    try {
      const url = new URL(raw, typeof window !== 'undefined' ? window.location.origin : undefined);
      if (isPublicBrowserHost() && isLoopbackHost(url.hostname)) {
        return typeof window !== 'undefined' ? window.location.origin : '';
      }

      return `${url.origin}${url.pathname}`;
    } catch {
      return raw;
    }
  }

  return typeof window !== 'undefined' ? window.location.origin : '';
}

const baseURL = normalizeWsBase(import.meta.env.VITE_WS_URL);

export function createConnection(hubPath) {
  const hubUrl = baseURL ? `${baseURL}/hubs/${hubPath}` : `/hubs/${hubPath}`;

  return new signalR.HubConnectionBuilder()
    .withUrl(hubUrl, {
      accessTokenFactory: () => localStorage.getItem('nr_token') || '',
      withCredentials: false,
    })
    .withAutomaticReconnect([0, 2_000, 5_000, 10_000, 30_000])
    .configureLogging(signalR.LogLevel.Warning)
    .build();
}
