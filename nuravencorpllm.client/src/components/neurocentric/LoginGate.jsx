import { useState } from 'react';
import { login } from '../../lib/neurocentricAuth';

export function LoginGate({ onLoggedIn }) {
  const [name, setName] = useState('');
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState('');

  const submit = async () => {
    if (!name.trim()) return;
    setBusy(true);
    setError('');
    try {
      await login(name.trim());
      onLoggedIn?.();
    } catch (loginError) {
      setError(loginError?.message || 'Sign in failed.');
    } finally {
      setBusy(false);
    }
  };

  return (
    <div className="nc-login-shell">
      <div className="glass-card nc-login-card">
        <h1 className="panel-title">Neurocentric AI</h1>
        <input
          value={name}
          onChange={(event) => setName(event.target.value)}
          onKeyDown={(event) => event.key === 'Enter' && submit()}
          placeholder="Username"
          className="prompt-area nc-login-input"
        />
        {error ? <p className="error-text">{error}</p> : null}
        <button type="button" className="submit-btn" onClick={submit} disabled={busy}>
          {busy ? 'Signing in...' : 'Sign in'}
        </button>
      </div>
    </div>
  );
}
