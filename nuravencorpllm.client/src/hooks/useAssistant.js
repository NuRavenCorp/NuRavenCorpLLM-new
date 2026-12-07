// src/hooks/useAssistant.js
import { useEffect, useRef, useState, useCallback } from 'react';
import * as signalR from '@microsoft/signalr';
import { assistantService } from '../services/assistantservice';

// Derive hub base from VITE_WS_URL or same origin so it works in both dev and prod.
const HUB_ORIGIN = (() => {
    const raw = (import.meta.env.VITE_WS_URL || '').trim().replace(/\/+$/, '');
    if (raw) return raw;
    if (typeof window !== 'undefined') return window.location.origin;
    return '';
})();

export function useAssistant(conversationId) {
    const [messages, setMessages] = useState([]);
    const [streamingText, setStreamingText] = useState('');
    const [isThinking, setIsThinking] = useState(false);
    const connRef = useRef(null);
    const pendingRequestRef = useRef(null);
    const restFallbackInFlightRef = useRef(false);

    // Track whether we're currently expecting a stream to complete so we can
    // reset isThinking if invoke() resolves without a done/error/blocked event.
    const streamingRef = useRef(false);

    const runRestFallback = useCallback(async (request) => {
        if (!request || restFallbackInFlightRef.current) return;
        restFallbackInFlightRef.current = true;

        try {
            const message = await assistantService.sendMessage(request.conversationId, request.text, false);
            const normalized = {
                id: message?.id ?? message?.Id ?? crypto.randomUUID(),
                role: 'Assistant',
                content: message?.content ?? message?.Content ?? 'Response received.',
                status: message?.status ?? message?.Status ?? 'Complete',
            };
            setMessages(prev => [...prev, normalized]);
        } catch (fallbackErr) {
            setMessages(prev => [...prev, {
                id: crypto.randomUUID(),
                role: 'Assistant',
                content: fallbackErr?.message || 'Message send failed. Please retry shortly.',
                status: 'Failed',
            }]);
        } finally {
            pendingRequestRef.current = null;
            setStreamingText('');
            setIsThinking(false);
            streamingRef.current = false;
            restFallbackInFlightRef.current = false;
        }
    }, []);

    useEffect(() => {
        const conn = new signalR.HubConnectionBuilder()
            .withUrl(`${HUB_ORIGIN}/hubs/assistant`, {
                accessTokenFactory: () => localStorage.getItem('accessToken') || ''
            })
            .withAutomaticReconnect()
            .configureLogging(signalR.LogLevel.Warning)
            .build();

        conn.on('chunk', (evt) => {
            const type = evt?.type ?? evt?.Type;
            const delta = evt?.delta ?? evt?.Delta;
            const message = evt?.message ?? evt?.Message;
            const error = evt?.error ?? evt?.Error;

            if (type === 'delta' && delta) {
                setStreamingText(prev => prev + delta);
                return;
            }
            if (type === 'done') {
                if (message) {
                    // Normalise PascalCase fields that may come from C# serializer.
                    const normalized = {
                        id: message.id ?? message.Id ?? crypto.randomUUID(),
                        role: (message.role ?? message.Role ?? 'Assistant').toLowerCase() === 'assistant' ? 'Assistant' : 'User',
                        content: message.content ?? message.Content ?? '',
                        status: message.status ?? message.Status ?? 'Complete',
                        createdAt: message.createdAt ?? message.CreatedAt,
                    };
                    setMessages(prev => [...prev, normalized]);
                }
                setStreamingText('');
                setIsThinking(false);
                streamingRef.current = false;
                pendingRequestRef.current = null;
                return;
            }
            if (type === 'error' || type === 'blocked') {
                if (error === 'assistant_unavailable' && pendingRequestRef.current) {
                    void runRestFallback(pendingRequestRef.current);
                    return;
                }
                if (error || type === 'blocked') {
                    setMessages(prev => [...prev, {
                        id: crypto.randomUUID(),
                        role: 'Assistant',
                        content: error || 'Your message was blocked by the safety policy.',
                        status: 'Failed',
                    }]);
                }
                setStreamingText('');
                setIsThinking(false);
                streamingRef.current = false;
                pendingRequestRef.current = null;
            }
        });

        conn.on('transcript', (text) => {
            setMessages(prev => [...prev, { id: crypto.randomUUID(), role: 'User', content: text }]);
        });
        conn.on('audio', (b64, mime) => {
            const blob = new Blob([Uint8Array.from(atob(b64), c => c.charCodeAt(0))], { type: mime });
            const audio = new Audio(URL.createObjectURL(blob));
            audio.play();
        });

        conn.onreconnected(() => { connRef.current = conn; });
        conn.onclose(() => {
            // If we were waiting for a stream that never completed, reset state.
            if (streamingRef.current) {
                setStreamingText('');
                setIsThinking(false);
                streamingRef.current = false;
            }
            pendingRequestRef.current = null;
        });

        conn.start()
            .then(() => { connRef.current = conn; })
            .catch(() => { /* silent – will fall back to REST on send */ });

        return () => { conn.stop(); };
    }, []);

    const send = useCallback(async (text, voiceReply = false) => {
        if (!text.trim()) return;
        setIsThinking(true);
        streamingRef.current = true;
        setStreamingText('');
        setMessages(prev => [...prev, { id: crypto.randomUUID(), role: 'User', content: text }]);
        pendingRequestRef.current = { conversationId, text };

        const conn = connRef.current;
        const hubReady = conn && conn.state === signalR.HubConnectionState.Connected;

        if (hubReady) {
            try {
                await conn.invoke('SendText', conversationId, text, voiceReply);
                // invoke resolves when the server method returns; chunk events arrive before this.
                // If done/error events already fired, streamingRef will be false. Reset if still pending.
                if (streamingRef.current) {
                    setStreamingText('');
                    setIsThinking(false);
                    streamingRef.current = false;
                    pendingRequestRef.current = null;
                }
                return;
            } catch {
                // Hub call failed — fall through to REST fallback.
            }
        }

        // REST fallback: used when SignalR is not connected or hub invoke fails.
        await runRestFallback({ conversationId, text });
    }, [conversationId, runRestFallback]);

    const sendAudio = useCallback(async (blob) => {
        const conn = connRef.current;
        if (!conn || conn.state !== signalR.HubConnectionState.Connected) return;
        const b64 = await blobToBase64(blob);
        await conn.invoke('SendAudio', conversationId, b64, blob.type);
    }, [conversationId]);

    return { messages, streamingText, isThinking, send, sendAudio };
}

function blobToBase64(blob) {
    return new Promise((resolve) => {
        const reader = new FileReader();
        reader.onloadend = () => resolve(reader.result.split(',')[1]);
        reader.readAsDataURL(blob);
    });
}