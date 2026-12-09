import React, { createContext, useContext, useEffect, useState } from 'react';

const AuthContext = createContext(null);

export function AuthProvider({ children }) {
  const [user, setUser] = useState(null);
  const [token, setToken] = useState('');
  const [loading, setLoading] = useState(true);

  useEffect(() => {
    const storedToken = localStorage.getItem('nr_token');
    const userData = localStorage.getItem('nr_user');

    if (storedToken && userData) {
      try {
        const parsedUser = JSON.parse(userData);
        if (parsedUser && typeof parsedUser === 'object') {
          setUser(parsedUser);
          setToken(storedToken);
        } else {
          localStorage.removeItem('nr_token');
          localStorage.removeItem('nr_user');
        }
      } catch {
        localStorage.removeItem('nr_token');
        localStorage.removeItem('nr_user');
      }
    }
    setLoading(false);
  }, []);

  const login = (nextToken, userData) => {
    if (!nextToken || !userData) {
      throw new Error('Authentication payload is incomplete.');
    }

    localStorage.setItem('nr_token', nextToken);
    localStorage.setItem('nr_user', JSON.stringify(userData));
    setToken(nextToken);
    setUser(userData);
  };

  const logout = () => {
    localStorage.removeItem('nr_token');
    localStorage.removeItem('nr_user');
    setToken('');
    setUser(null);
  };

  return (
    <AuthContext.Provider value={{ user, token, loading, login, logout, isAuthenticated: !!user && !!token }}>
      {children}
    </AuthContext.Provider>
  );
}

export const useAuth = () => useContext(AuthContext);
