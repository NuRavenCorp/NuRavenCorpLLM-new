import { formatDistanceToNow, format } from 'date-fns';

const toValidDate = (value) => {
  if (value == null || value === '') return null;
  const date = new Date(value);
  return Number.isNaN(date.getTime()) ? null : date;
};

export const relativeTime = (date, fallback = '—') => {
  const parsed = toValidDate(date);
  return parsed ? formatDistanceToNow(parsed, { addSuffix: true }) : fallback;
};

export const absoluteTime = (date, fallback = '—') => {
  const parsed = toValidDate(date);
  return parsed ? format(parsed, 'MMM d, yyyy HH:mm') : fallback;
};

export const formatNumber = (n) => {
  if (n == null) return '—';
  const num = Number(n);
  if (num >= 1_000_000_000) return (num / 1_000_000_000).toFixed(1) + 'B';
  if (num >= 1_000_000) return (num / 1_000_000).toFixed(1) + 'M';
  if (num >= 1_000) return (num / 1_000).toFixed(1) + 'K';
  return num.toLocaleString();
};

export const formatCurrency = (n, currency = 'USD') =>
  new Intl.NumberFormat('en-US', { style: 'currency', currency }).format(n || 0);

export const truncate = (s, n = 80) =>
  s && s.length > n ? s.substring(0, n) + '…' : s;

export const percent = (n) => `${((n || 0) * 100).toFixed(1)}%`;
