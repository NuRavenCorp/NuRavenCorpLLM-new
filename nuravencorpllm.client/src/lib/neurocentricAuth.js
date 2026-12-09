import authService from '../services/authService';
import { resolveApiBase } from './runtimeUrls';

const TOKEN_KEY = 'token';
const API = resolveApiBase(import.meta.env.VITE_API_URL, '').replace(/\/+$/, '');
const toApiUrl = (path) => {
  const normalized = path.startsWith('/') ? path : `/${path}`;
  return API ? `${API}${normalized}` : normalized;
};

export function authToken() {
  return localStorage.getItem(TOKEN_KEY) || authService.getToken();
}

export async function login(name) {
  const response = await fetch(toApiUrl('/api/auth/login'), {
    method: 'POST',
    headers: { 'Content-Type': 'application/json' },
    body: JSON.stringify({ name })
  });

  if (!response.ok) {
    throw new Error(`Login failed: ${response.status}`);
  }

  const data = await response.json();
  const token = data?.token;
  if (!token) {
    throw new Error('No token returned from login.');
  }

  localStorage.setItem(TOKEN_KEY, token);
  localStorage.setItem('accessToken', token);
  return data;
}
