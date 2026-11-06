import axios from 'axios';

const runtimeOrigin = typeof window !== 'undefined' ? window.location.origin : 'http://localhost:5000';
const configuredBaseUrl = (import.meta.env.VITE_API_URL || runtimeOrigin).trim().replace(/\/+$/, '');
const baseURL = configuredBaseUrl.toLowerCase().endsWith('/api')
  ? configuredBaseUrl
  : `${configuredBaseUrl}/api`;

const fallbackBaseURL = `${runtimeOrigin.replace(/\/+$/, '')}/api`;
const apiBaseCandidates = Array.from(new Set([baseURL, fallbackBaseURL, '/api'].filter(Boolean)));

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
      // Force redirect to login so React auth state resets cleanly
      if (typeof window !== 'undefined' && !window.location.pathname.startsWith('/login')) {
        window.location.href = '/login';
      }
    }
    return Promise.reject(error);
  }
);

export const endpoints = {
  clients: '/clients',
  conversations: '/assistant/conversations',
  knowledge: '/assistant/knowledge',
  ingestion: '/ingestion',
  craft: '/craft',
  models: '/models',
  learning: '/learning',
  analytics: '/analytics',
  governance: '/governance',
};

function authHeaders() {
  const token = localStorage.getItem('nr_token');
  const apiKey = localStorage.getItem('nr_api_key');
  const headers = { 'Content-Type': 'application/json' };
  if (token) headers.Authorization = `Bearer ${token}`;
  if (apiKey) headers['X-API-Key'] = apiKey;
  return headers;
}

function normalizePath(path) {
  return path.startsWith('/') ? path : `/${path}`;
}

async function parseBody(response) {
  const contentType = response.headers.get('content-type') || '';
  if (contentType.includes('application/json')) {
    return response.json();
  }
  const text = await response.text();
  return text ? { message: text } : null;
}

async function postJsonWithFallback(path, body) {
  const route = normalizePath(path);
  let lastError = null;

  for (const base of apiBaseCandidates) {
    const endpoint = `${base.replace(/\/+$/, '')}${route}`;
    try {
      const response = await fetch(endpoint, {
        method: 'POST',
        headers: authHeaders(),
        body: JSON.stringify(body),
      });

      const payload = await parseBody(response);
      if (!response.ok) {
        const message = payload?.message || `Request failed (${response.status})`;
        // 401/403 are auth failures — fail immediately, do not retry other bases
        if (response.status === 401 || response.status === 403) {
          throw new Error(message);
        }
        const retriable = response.status === 404 || response.status >= 500;
        if (retriable) {
          lastError = new Error(message);
          continue;
        }
        throw new Error(message);
      }

      return payload;
    } catch (error) {
      lastError = error;
    }
  }

  throw lastError || new Error('Unable to reach API endpoint.');
}

export const assistantKnowledgeApi = {
  ingest(payload) {
    return postJsonWithFallback(`${endpoints.knowledge}/ingest`, payload);
  },
  search(payload) {
    return postJsonWithFallback(`${endpoints.knowledge}/search`, payload);
  },
};
