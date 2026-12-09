import axios from 'axios';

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

function normalizeApiBase(value) {
  const raw = String(value || '').trim().replace(/\/+$/, '');
  if (!raw) {
    return '/api';
  }

  try {
    const url = new URL(raw, typeof window !== 'undefined' ? window.location.origin : undefined);
    if (isPublicBrowserHost() && isLoopbackHost(url.hostname)) {
      return '/api';
    }

    return /\/api$/i.test(url.pathname)
      ? `${url.origin}${url.pathname}`
      : `${url.origin}${url.pathname}/api`;
  } catch {
    return /\/api$/i.test(raw) ? raw : `${raw}/api`;
  }
}

const baseURL = normalizeApiBase(import.meta.env.VITE_API_URL);

export const api = axios.create({
  baseURL,
  headers: { 'Content-Type': 'application/json' },
});

api.interceptors.request.use((config) => {
  const token = localStorage.getItem('nr_token');
  const apiKey = localStorage.getItem('nr_api_key');
  if (token) config.headers.Authorization = `Bearer ${token}`;
  if (apiKey) config.headers['X-API-Key'] = apiKey;
  return config;
});

api.interceptors.response.use(
  (r) => r,
  (error) => {
    if (error.response?.status === 401) {
      localStorage.removeItem('nr_token');
      localStorage.removeItem('nr_user');
      if (typeof window !== 'undefined' && window.location.pathname !== '/login') {
        window.location.assign('/login');
      }
    }
    return Promise.reject(error);
  }
);

export const endpoints = {
  clients: '/clients',
  conversations: '/assistant/conversations',
  knowledge: '/knowledge',
  ingestion: '/ingestion',
  craft: '/craft',
  models: '/models',
  learning: '/learning',
  analytics: '/analytics',
  governance: '/governance',
};
