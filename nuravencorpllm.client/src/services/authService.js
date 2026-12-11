// src/services/authService.js
import api from './api';

const TOKEN_KEY = 'accessToken';
const USER_KEY  = 'authUser';

const authService = {
  async login(email, password) {
    const data = await api.post('/auth/login', { email, password });
    const token =
      data?.token ??
      data?.Token ??
      data?.accessToken ??
      data?.AccessToken ??
      data?.jwtToken;

    if (!token) throw new Error('No token returned from server.');

    const user = data?.user ?? {
      email: data?.email ?? email,
      name: data?.name ?? data?.displayName ?? email?.split('@')?.[0] ?? 'User'
    };

    localStorage.setItem(TOKEN_KEY, token);
    localStorage.setItem(USER_KEY, JSON.stringify(user));
    return data;
  },

  logout() {
    localStorage.removeItem(TOKEN_KEY);
    localStorage.removeItem(USER_KEY);
  },

  getToken() {
    return localStorage.getItem(TOKEN_KEY);
  },

  getUser() {
    try {
      return JSON.parse(localStorage.getItem(USER_KEY) || 'null');
    } catch {
      return null;
    }
  },

  isAuthenticated() {
    const token = this.getToken();
    if (!token) return false;
    try {
      const payload = JSON.parse(atob(token.split('.')[1]));
      return payload.exp * 1000 > Date.now();
    } catch {
      return false;
    }
  },
};

export default authService;
