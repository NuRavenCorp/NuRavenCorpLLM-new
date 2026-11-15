import { useMemo, useState } from 'react';
import api from '../../services/api';
import { useWiseRavenAiSync } from '../../hooks/useWiseRavenAiSync';

export default function WiseRavenAiController({
  onKaraokeCommand,
  onPodcastCommand,
  onLiveCommand
}) {
  const [prompt, setPrompt] = useState('');
  const [reply, setReply] = useState('');
  const [pendingConfirm, setPendingConfirm] = useState(null);
  const [isListening, setIsListening] = useState(false);
  const [isSending, setIsSending] = useState(false);

  const handlers = useMemo(() => ({
    onKaraoke: onKaraokeCommand,
    onPodcast: onPodcastCommand,
    onLive: onLiveCommand,
    onConfirmation: (payload) => setPendingConfirm(payload)
  }), [onKaraokeCommand, onPodcastCommand, onLiveCommand]);

  const connRef = useWiseRavenAiSync(handlers);

  const sendCommand = async (text) => {
    const trimmed = String(text || '').trim();
    if (!trimmed) return;
    setIsSending(true);
    setReply('Processing...');
    try {
      const data = await api.post('/ai/command', { prompt: trimmed });
      setReply(data?.reply || 'Done.');
      setPrompt('');
    } catch (err) {
      setReply(err?.message || 'Command failed.');
    } finally {
      setIsSending(false);
    }
  };

  const toggleVoiceCommand = () => {
    const SpeechRecognition = window.SpeechRecognition || window.webkitSpeechRecognition;
    if (!SpeechRecognition) {
      setReply('Browser speech recognition unavailable.');
      return;
    }

    const recognition = new SpeechRecognition();
    recognition.lang = 'en-US';
    recognition.interimResults = false;
    recognition.onstart = () => setIsListening(true);
    recognition.onend = () => setIsListening(false);
    recognition.onresult = (event) => {
      const transcript = event?.results?.[0]?.[0]?.transcript || '';
      if (transcript) {
        setPrompt(transcript);
        sendCommand(transcript);
      }
    };
    recognition.start();
  };

  const handleConfirmDecision = async (approved) => {
    const current = pendingConfirm;
    if (!current) return;
    if (approved) {
      if (current.Feature === 'Live' || current.feature === 'Live') {
        onLiveCommand?.({ Action: current.Action || current.action });
      } else if (current.Feature === 'Podcast' || current.feature === 'Podcast') {
        onPodcastCommand?.({ Action: current.Action || current.action });
      }
    }

    try {
      await connRef.current?.invoke('ConfirmAction', current.ActionId || current.actionId, approved);
    } catch {
      // Ignore confirmation send failures on UI path.
    }
    setPendingConfirm(null);
  };

  return (
    <div style={{ padding: '1rem', border: '1px solid #333', borderRadius: 8 }}>
      <h3>WiseRaven AI Assistant</h3>
      <div style={{ display: 'flex', gap: 8 }}>
        <input
          type="text"
          value={prompt}
          onChange={(e) => setPrompt(e.target.value)}
          onKeyDown={(e) => e.key === 'Enter' && sendCommand(prompt)}
          placeholder="Queue song, mute mic, switch scene..."
          style={{ flex: 1, padding: 8 }}
          disabled={isSending}
        />
        <button onClick={() => sendCommand(prompt)} disabled={isSending}>Send</button>
        <button onClick={toggleVoiceCommand} disabled={isSending}>
          {isListening ? 'Listening...' : '🎤 Voice'}
        </button>
      </div>
      {reply && <p style={{ marginTop: 8, fontSize: '0.9rem' }}>AI: {reply}</p>}

      {pendingConfirm && (
        <div style={{ marginTop: 12, padding: 12, backgroundColor: '#2a1215', border: '1px solid #f5222d', borderRadius: 6 }}>
          <p><strong>Confirm Action:</strong> {pendingConfirm.Message || pendingConfirm.message}</p>
          <div style={{ display: 'flex', gap: 8 }}>
            <button onClick={() => handleConfirmDecision(true)}>Yes, Proceed</button>
            <button onClick={() => handleConfirmDecision(false)}>Cancel</button>
          </div>
        </div>
      )}
    </div>
  );
}
