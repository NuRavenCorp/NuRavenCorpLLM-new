import { authToken } from './neurocentricAuth';
import { resolveApiBase } from './runtimeUrls';

const normalizeBase = (value) => {
  const raw = String(value || '').trim().replace(/\/+$/, '');
  if (!raw) return '';
  return raw;
};

export const API = normalizeBase(resolveApiBase(import.meta.env.VITE_API_URL, ''));

export const toApiUrl = (path) => {
  const normalized = path.startsWith('/') ? path : `/${path}`;
  if (!API) return normalized;
  return `${API}${normalized}`;
};

const authHeaders = (headers = {}) => {
  const token = authToken();
  return token ? { ...headers, Authorization: `Bearer ${token}` } : { ...headers };
};

export const authedFetch = (url, init = {}) =>
  fetch(url, {
    ...init,
    headers: authHeaders(init.headers || {})
  });

export async function uploadDocument(file) {
  const formData = new FormData();
  formData.append('file', file);

  const response = await authedFetch(toApiUrl('/api/documents'), {
    method: 'POST',
    body: formData
  });

  if (!response.ok) {
    throw new Error(`Upload failed: ${response.status}`);
  }

  return response.json();
}

export async function uploadToKB(kbId, file) {
  const formData = new FormData();
  formData.append('file', file);

  const response = await authedFetch(toApiUrl(`/api/documents?kbId=${encodeURIComponent(kbId)}`), {
    method: 'POST',
    body: formData
  });

  if (!response.ok) {
    throw new Error(`Upload failed: ${response.status}`);
  }

  return response.json();
}

export async function getDocument(id) {
  const response = await authedFetch(toApiUrl(`/api/documents/${id}`));

  if (!response.ok) {
    throw new Error(`Fetch failed: ${response.status}`);
  }

  return response.json();
}

export async function listConversations() {
  const response = await authedFetch(toApiUrl('/api/conversations'));
  if (!response.ok) {
    throw new Error(`List conversations failed: ${response.status}`);
  }
  return response.json();
}

export async function createConversation() {
  return createConversationForKb(null);
}

export async function createConversationForKb(knowledgeBaseId) {
  const body = knowledgeBaseId ? { knowledgeBaseId } : {};
  const response = await authedFetch(toApiUrl('/api/conversations'), {
    method: 'POST',
    headers: { 'Content-Type': 'application/json' },
    body: JSON.stringify(body)
  });
  if (!response.ok) {
    throw new Error(`Create conversation failed: ${response.status}`);
  }
  return response.json();
}

export async function getConversationMessages(id) {
  const response = await authedFetch(toApiUrl(`/api/conversations/${id}/messages`));
  if (!response.ok) {
    throw new Error(`Get messages failed: ${response.status}`);
  }
  return response.json();
}

export async function listKBs() {
  const response = await authedFetch(toApiUrl('/api/kbs'));
  if (!response.ok) {
    throw new Error(`List KBs failed: ${response.status}`);
  }
  return response.json();
}

export async function createKB(name) {
  const response = await authedFetch(toApiUrl('/api/kbs'), {
    method: 'POST',
    headers: { 'Content-Type': 'application/json' },
    body: JSON.stringify({ name })
  });
  if (!response.ok) {
    throw new Error(`Create KB failed: ${response.status}`);
  }
  return response.json();
}

export async function getChunk(id) {
  const response = await authedFetch(toApiUrl(`/api/chunks/${id}`));
  if (!response.ok) {
    throw new Error(`Chunk lookup failed: ${response.status}`);
  }
  return response.json();
}
