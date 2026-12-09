const LOCAL_HOSTNAMES = new Set(['localhost', '127.0.0.1', '::1']);

function isLocalHostname(hostname) {
  const host = String(hostname || '').toLowerCase();
  return LOCAL_HOSTNAMES.has(host) || host.endsWith('.local');
}

function shouldFallbackFromLocalTarget(rawValue) {
  if (!rawValue || typeof window === 'undefined') return false;

  try {
    const parsed = new URL(rawValue, window.location.origin);
    return isLocalHostname(parsed.hostname) && !isLocalHostname(window.location.hostname);
  } catch {
    return false;
  }
}

export function resolveApiBase(rawValue, fallback = '/api') {
  const normalized = String(rawValue || '').trim().replace(/\/+$/, '');
  if (!normalized) return fallback;
  if (shouldFallbackFromLocalTarget(normalized)) return fallback;
  return normalized;
}

export function resolveHubOrigin(rawValue) {
  const normalized = String(rawValue || '').trim().replace(/\/+$/, '');
  if (!normalized) {
    return typeof window !== 'undefined' ? window.location.origin : '';
  }
  if (shouldFallbackFromLocalTarget(normalized)) {
    return typeof window !== 'undefined' ? window.location.origin : '';
  }
  return normalized;
}
