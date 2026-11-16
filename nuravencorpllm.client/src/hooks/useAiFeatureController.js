/**
 * useAiFeatureController
 *
 * Connects to NuRavenCorpLLM's /hubs/ai-control SignalR hub and bridges
 * incoming AI commands into your existing front-end communicators
 * (BroadcastChannel, RTCDataChannel) and local action registry.
 *
 * Usage:
 *   const { sendIntent, sendSingleCommand, connectionState } =
 *     useAiFeatureController('WiseRavenShare', userId, {
 *       Navigate:    ({ routeOrId }) => navigate(routeOrId),
 *       OpenModal:   ({ routeOrId }) => openModal(routeOrId),
 *       ToggleSidebar: () => toggleSidebar(),
 *     });
 *
 * The hook wires into the EXISTING useWiseRavenAiSync pattern — it uses a
 * separate connection so the two don't interfere.
 *
 * DISCUSSION: once wiseravenshare and wiseravenstream adopt this hook, pass
 * their hub URLs via VITE_AI_CONTROL_HUB_URL per-app.
 */

import { useEffect, useRef, useState, useCallback } from 'react';
import * as signalR from '@microsoft/signalr';

const HUB_URL = (() => {
  const raw = (import.meta.env.VITE_AI_CONTROL_HUB_URL || '').trim().replace(/\/+$/, '');
  if (raw) return `${raw}/hubs/ai-control`;
  if (typeof window !== 'undefined') return `${window.location.origin}/hubs/ai-control`;
  return '/hubs/ai-control';
})();

/**
 * @param {string} siteName       – One of: WiseRavenShare | NuRavenCorpLLM | WiseRavenStream
 * @param {string} userId         – Authenticated user ID (string / UUID)
 * @param {Record<string,Function>} actionRegistry – Map from SiteAction → handler(payload)
 * @param {RTCDataChannel|null} [webrtcDataChannel] – Optional peer data channel for P2P relay
 */
export function useAiFeatureController(
  siteName,
  userId,
  actionRegistry,
  webrtcDataChannel = null
) {
  const connectionRef   = useRef(null);
  const registryRef     = useRef(actionRegistry);
  const [connectionState, setConnectionState] = useState('disconnected');

  // Keep registry ref fresh without re-running the effect.
  registryRef.current = actionRegistry;

  // ── BroadcastChannel for cross-tab sync within the same origin ─────────────
  const localBusRef = useRef(null);

  useEffect(() => {
    if (!siteName || !userId) return;

    const localBus = new BroadcastChannel(`nuraven:${siteName}:ai-commands`);
    localBusRef.current = localBus;

    // Relay broadcast messages from other tabs into local handlers.
    localBus.onmessage = ({ data }) => {
      const handler = registryRef.current?.[data?.action];
      if (handler) handler(data?.payload ?? {});
    };

    // ── SignalR connection ────────────────────────────────────────────────────
    const connection = new signalR.HubConnectionBuilder()
      .withUrl(HUB_URL, {
        accessTokenFactory: () => localStorage.getItem('nrAccessToken')
                                   || localStorage.getItem('accessToken')
                                   || ''
      })
      .withAutomaticReconnect([0, 2000, 5000, 10000])
      .configureLogging(signalR.LogLevel.Warning)
      .build();

    connection.onreconnecting(() => setConnectionState('reconnecting'));
    connection.onreconnected(() => {
      setConnectionState('connected');
      connection.invoke('RegisterSite', siteName, userId).catch(() => {});
    });
    connection.onclose(() => setConnectionState('disconnected'));

    // ── ExecuteFeature handler ────────────────────────────────────────────────
    connection.on('ExecuteFeature', async (command) => {
      const handler = registryRef.current?.[command?.action];
      let result = null;

      if (handler) {
        try {
          result = await handler(command?.payload ?? {});
        } catch (err) {
          console.warn('[useAiFeatureController] handler error:', err);
        }
      }

      // Relay to other tabs in this site via BroadcastChannel.
      localBus.postMessage(command);

      // Relay to peer via WebRTC data channel (optional).
      if (webrtcDataChannel?.readyState === 'open') {
        try { webrtcDataChannel.send(JSON.stringify(command)); } catch (_) {}
      }

      // If the backend is waiting for a response, return the result.
      if (command?.requiresResponse && command?.correlationId) {
        connection
          .invoke('SubmitStepResult', command.correlationId, JSON.stringify(result ?? { status: 'ok' }))
          .catch(() => {});
      }
    });

    // ── Status indicator ──────────────────────────────────────────────────────
    connection.on('AiStatusChanged', ({ status }) => {
      // Surfaces as connectionState so callers can show a subtle status badge.
      if (status === 'processing' || status === 'busy' || status === 'idle') {
        setConnectionState(status === 'idle' ? 'connected' : status);
      }
    });

    // ── Start ─────────────────────────────────────────────────────────────────
    connection.start()
      .then(() => {
        setConnectionState('connected');
        return connection.invoke('RegisterSite', siteName, userId);
      })
      .catch(() => setConnectionState('error'));

    connectionRef.current = connection;

    return () => {
      localBus.close();
      connection.stop().catch(() => {});
    };
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [siteName, userId]);

  // ── Public API ────────────────────────────────────────────────────────────

  /** Trigger a multi-step AI chain from natural language. */
  const sendIntent = useCallback((intent, currentUiState = {}) => {
    connectionRef.current
      ?.invoke('StartChainedIntent', intent, JSON.stringify(currentUiState))
      .catch(() => {});
  }, []);

  /** Dispatch a single typed command directly (no LLM inference). */
  const sendSingleCommand = useCallback((targetSite, action, payload = {}) => {
    connectionRef.current
      ?.invoke('SendSingleCommand', targetSite, action, JSON.stringify(payload))
      .catch(() => {});
  }, []);

  return { sendIntent, sendSingleCommand, connectionState };
}
