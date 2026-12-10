import api from './api';

function shouldFallbackToLegacyAi(error) {
  const message = String(error?.message || '').toLowerCase();
  return message.includes('405') || message.includes('404') || message.includes('method not allowed');
}

async function askViaLegacyAi(prompt) {
  const token = localStorage.getItem('accessToken');
  const response = await fetch('/ai', {
    method: 'POST',
    headers: {
      'Content-Type': 'application/json',
      ...(token ? { Authorization: `Bearer ${token}` } : {})
    },
    body: JSON.stringify({ prompt })
  });

  if (!response.ok) {
    const text = await response.text();
    throw new Error(text || `Request failed: ${response.status}`);
  }

  const contentType = response.headers.get('content-type') || '';
  if (contentType.includes('application/json')) {
    return response.json();
  }

  const text = await response.text();
  return { answer: text };
}

export const aiDataService = {
  ask: async (prompt) => {
    try {
      return await api.post('/ai-data/ask', { prompt });
    } catch (error) {
      if (!shouldFallbackToLegacyAi(error)) {
        throw error;
      }

      return askViaLegacyAi(prompt);
    }
  },
  sources: async () => api.get('/ai-data/sources'),
  templates: async () => api.get('/ai-data/templates'),
  history: async (limit = 50) => api.get(`/ai-data/history?limit=${limit}`)
};
