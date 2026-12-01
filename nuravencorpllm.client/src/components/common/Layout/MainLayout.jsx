import React from 'react';
import { NavLink, useNavigate } from 'react-router-dom';
import authService from '../../../services/authService';

export const MainLayout = ({ children }) => {
  const navigate = useNavigate();
  const user = authService.getUser();

  const handleLogout = () => {
    authService.logout();
    navigate('/login', { replace: true });
  };

  return (
    <div className="app-shell">
      <aside className="app-sidebar">
        <div className="brand">WiseRavenShare</div>
        <nav className="side-nav">
          <NavLink to="/ai" className={({ isActive }) => `side-nav-item${isActive ? ' active' : ''}`}>
            <span className="side-nav-icon">✨</span>
            <span>AI Command</span>
          </NavLink>
          <NavLink to="/assistant" className={({ isActive }) => `side-nav-item${isActive ? ' active' : ''}`}>
            <span className="side-nav-icon">🤖</span>
            <span>Assistant</span>
          </NavLink>
          <NavLink to="/journalism" className={({ isActive }) => `side-nav-item${isActive ? ' active' : ''}`}>
            <span className="side-nav-icon">📰</span>
            <span>Journalism Suite</span>
          </NavLink>
          <NavLink to="/learning" className={({ isActive }) => `side-nav-item${isActive ? ' active' : ''}`}>
            <span className="side-nav-icon">🎓</span>
            <span>Learning</span>
          </NavLink>
          <NavLink to="/neurocentric" className={({ isActive }) => `side-nav-item${isActive ? ' active' : ''}`}>
            <span className="side-nav-icon">🧠</span>
            <span>Neurocentric</span>
          </NavLink>
        </nav>

        <div style={{ marginTop: 'auto', paddingTop: 16, borderTop: '1px solid rgba(255,255,255,0.08)' }}>
          {user && (
            <p style={{ margin: '0 0 8px', fontSize: '0.78rem', color: '#97a0b8', overflow: 'hidden', textOverflow: 'ellipsis', whiteSpace: 'nowrap' }}>
              {user.email || user.name}
            </p>
          )}
          <button onClick={handleLogout} className="link-btn" style={{ width: '100%', justifyContent: 'center', fontSize: '0.85rem' }}>
            Sign out
          </button>
        </div>
      </aside>
      <section className="app-content">{children}</section>
    </div>
  );
};
