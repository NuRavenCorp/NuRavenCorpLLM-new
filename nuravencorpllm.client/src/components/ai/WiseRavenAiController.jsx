import { useMemo, useState } from 'react';
import api from '../../services/api';
import { useWiseRavenAiSync } from '../../hooks/useWiseRavenAiSync';
import { useAiFeatureController } from '../../hooks/useAiFeatureController';

export default function WiseRavenAiController({
  onKaraokeCommand,
  onPodcastCommand,
  onLiveCommand,
  userId = null,       // pass the authenticated user ID from parent
  siteName = 'NuRavenCorpLLM'  // override per deployment
}) {
  const [prompt, setPrompt] = useState('');
  const [reply, setReply] = useState('');
  const [activeSection, setActiveSection] = useState('ingestion');
  const [pendingConfirm, setPendingConfirm] = useState(null);
  const [isListening, setIsListening] = useState(false);
  const [isSending, setIsSending] = useState(false);
  const [ingestionFile, setIngestionFile] = useState(null);
  const [ingestionNotes, setIngestionNotes] = useState('');
  const [craftMethod, setCraftMethod] = useState('POST');
  const [craftUrl, setCraftUrl] = useState('');
  const [craftPayload, setCraftPayload] = useState('{\n  "sample": true\n}');
  const [learningInput, setLearningInput] = useState('');
  const [learningSource, setLearningSource] = useState('');
  const [analyticsFrom, setAnalyticsFrom] = useState('');
  const [analyticsTo, setAnalyticsTo] = useState('');
  const [analyticsMetric, setAnalyticsMetric] = useState('engagement');
  const [governanceData, setGovernanceData] = useState(null);
  const [clientsData, setClientsData] = useState(null);
  const [audioUrl, setAudioUrl] = useState('');
  const [audioError, setAudioError] = useState('');

  const isHtmlResponse = (value) => {
    if (typeof value !== 'string') return false;
    const text = value.trim().toLowerCase();
    return text.startsWith('<!doctype') || text.startsWith('<html');
  };

  // ── Existing media-hub sync (unchanged) ────────────────────────────────────
  const handlers = useMemo(() => ({
    onKaraoke: onKaraokeCommand,
    onPodcast: onPodcastCommand,
    onLive: onLiveCommand,
    onConfirmation: (payload) => setPendingConfirm(payload)
  }), [onKaraokeCommand, onPodcastCommand, onLiveCommand]);

  const connRef = useWiseRavenAiSync(handlers);

  // ── New cross-site AI command hub (additive, non-breaking) ─────────────────
  // The action registry maps SiteAction strings → existing callbacks.
  // Only active when userId is provided (auth guard).
  const actionRegistry = useMemo(() => ({
    QueueKaraokeSong: (p) => onKaraokeCommand?.({ action: 'queue', ...p }),
    StartKaraoke:     (p) => onKaraokeCommand?.({ action: 'start', ...p }),
    StopKaraoke:      (p) => onKaraokeCommand?.({ action: 'stop',  ...p }),
    ControlPodcast:   (p) => onPodcastCommand?.(p),
    ControlLiveStream:(p) => onLiveCommand?.(p),
    ToggleSidebar:    ()  => document.dispatchEvent(new CustomEvent('nuraven:toggleSidebar')),
    Navigate:         (p) => { if (p?.routeOrId) window.location.href = p.routeOrId; }
  }), [onKaraokeCommand, onPodcastCommand, onLiveCommand]);

  const { sendIntent, connectionState } = useAiFeatureController(
    siteName,
    userId ?? '',
    actionRegistry
  );

  // ── Command submission ─────────────────────────────────────────────────────
  const sendCommand = async (text) => {
    const trimmed = String(text || '').trim();
    if (!trimmed) return;
    setIsSending(true);
    setReply('Processing...');
    try {
      // Try the new cross-site chain hub first if connected; fall back to REST.
      if (userId && connectionState === 'connected') {
        sendIntent(trimmed, { site: siteName });
        setReply('Command dispatched via AI hub.');
        setPrompt('');
        return;
      }
      const data = await api.post('/ai/command', { prompt: trimmed });
      setReply(data?.reply || 'Done.');
      setPrompt('');
    } catch (err) {
      setReply(err?.message || 'Command failed.');
    } finally {
      setIsSending(false);
    }
  };

  const submitIngestion = async () => {
    if (!ingestionFile) {
      setReply('Select a file for ingestion.');
      return;
    }

    setIsSending(true);
    try {
      const body = new FormData();
      body.append('file', ingestionFile);
      body.append('notes', ingestionNotes);
      body.append('source', siteName);
      await api.post('/ingestion/upload', body);
      setReply(`Ingestion upload started for ${ingestionFile.name}.`);
    } catch {
      await sendCommand(`Ingestion request: file=${ingestionFile.name}; notes=${ingestionNotes || 'none'}`);
    } finally {
      setIsSending(false);
    }
  };

  const submitCraftIntegration = async () => {
    if (!craftUrl.trim()) {
      setReply('Provide an API URL for craft integration.');
      return;
    }

    let payload;
    try {
      payload = craftPayload.trim() ? JSON.parse(craftPayload) : {};
    } catch {
      setReply('Craft payload must be valid JSON.');
      return;
    }

    setIsSending(true);
    try {
      const result = await api.post('/craft/integrations/test', {
        method: craftMethod,
        url: craftUrl.trim(),
        payload
      });
      if (isHtmlResponse(result)) {
        throw new Error('non-json');
      }
      setReply(typeof result === 'string' ? result : JSON.stringify(result));
    } catch {
      await sendCommand(`Craft API integration: ${craftMethod} ${craftUrl} payload=${JSON.stringify(payload)}`);
    } finally {
      setIsSending(false);
    }
  };

  const submitLearning = async () => {
    if (!learningInput.trim()) {
      setReply('Enter learning input first.');
      return;
    }

    setIsSending(true);
    try {
      const result = await api.post('/learning/conduit', {
        source: learningSource || siteName,
        input: learningInput.trim()
      });
      if (isHtmlResponse(result)) {
        throw new Error('non-json');
      }
      setReply(typeof result === 'string' ? result : JSON.stringify(result));
    } catch {
      await sendCommand(`Learning input from ${learningSource || siteName}: ${learningInput}`);
    } finally {
      setIsSending(false);
    }
  };

  const runAnalytics = async () => {
    if (!analyticsFrom || !analyticsTo) {
      setReply('Select analytics start and end dates.');
      return;
    }
    setIsSending(true);
    try {
      const result = await api.get(`/ai-data/analytics?metric=${encodeURIComponent(analyticsMetric)}&from=${analyticsFrom}&to=${analyticsTo}`);
      if (isHtmlResponse(result)) {
        throw new Error('non-json');
      }
      setReply(typeof result === 'string' ? result : JSON.stringify(result));
    } catch {
      await sendCommand(`Analytics query: metric=${analyticsMetric}, from=${analyticsFrom}, to=${analyticsTo}`);
    } finally {
      setIsSending(false);
    }
  };

  const loadGovernanceAndClients = async () => {
    setIsSending(true);
    try {
      const [governance, clients] = await Promise.all([
        api.get('/governance/status'),
        api.get('/clients/list')
      ]);
      if (isHtmlResponse(governance) || isHtmlResponse(clients)) {
        throw new Error('non-json');
      }
      setGovernanceData(governance);
      setClientsData(clients);
      setReply('Governance and clients loaded.');
    } catch {
      setGovernanceData(null);
      setClientsData(null);
      await sendCommand('Provide governance status and clients roster summary.');
    } finally {
      setIsSending(false);
    }
  };

  const analyzeAudio = async () => {
    if (!audioUrl.trim()) {
      setReply('Provide a stream audio URL.');
      return;
    }
    setAudioError('');
    setIsSending(true);
    try {
      const result = await api.post('/stream/audio/analyze', { url: audioUrl.trim() });
      if (isHtmlResponse(result)) {
        throw new Error('non-json');
      }
      setReply(typeof result === 'string' ? result : JSON.stringify(result));
    } catch {
      await sendCommand(`Analyze stream audio URL: ${audioUrl}. Explain clarity and usability.`);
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
      <div style={{ display: 'flex', justifyContent: 'space-between', alignItems: 'center' }}>
        <h3 style={{ margin: 0 }}>WiseRaven AI Assistant</h3>
        <span style={{ fontSize: '0.7rem', opacity: 0.6 }}>
          {userId ? `hub: ${connectionState}` : 'REST mode'}
        </span>
      </div>
      <div style={{ display: 'flex', gap: 8, marginTop: 8 }}>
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

      <div style={{ marginTop: 12, display: 'flex', flexWrap: 'wrap', gap: 6 }}>
        {['ingestion', 'craft', 'learning', 'analytics', 'governance', 'audio'].map((section) => (
          <button
            key={section}
            type="button"
            onClick={() => setActiveSection(section)}
            style={{
              padding: '6px 10px',
              borderRadius: 8,
              border: '1px solid #444',
              background: activeSection === section ? '#2b4b8a' : '#1f1f1f',
              color: '#fff',
              cursor: 'pointer'
            }}
          >
            {section}
          </button>
        ))}
      </div>

      <div style={{ marginTop: 10, padding: 10, border: '1px solid #2f2f2f', borderRadius: 8 }}>
        {activeSection === 'ingestion' && (
          <div style={{ display: 'grid', gap: 8 }}>
            <label style={{ fontSize: 13 }}>Ingestion Upload</label>
            <input type="file" onChange={(e) => setIngestionFile(e.target.files?.[0] || null)} />
            <textarea
              value={ingestionNotes}
              onChange={(e) => setIngestionNotes(e.target.value)}
              placeholder="Ingestion notes"
              rows={3}
              style={{ width: '100%' }}
            />
            <button type="button" onClick={submitIngestion} disabled={isSending}>Upload for Ingestion</button>
          </div>
        )}

        {activeSection === 'craft' && (
          <div style={{ display: 'grid', gap: 8 }}>
            <label style={{ fontSize: 13 }}>Craft API Integration</label>
            <div style={{ display: 'grid', gridTemplateColumns: '120px 1fr', gap: 8 }}>
              <select value={craftMethod} onChange={(e) => setCraftMethod(e.target.value)}>
                <option>GET</option><option>POST</option><option>PUT</option><option>PATCH</option><option>DELETE</option>
              </select>
              <input value={craftUrl} onChange={(e) => setCraftUrl(e.target.value)} placeholder="https://api.example.com/resource" />
            </div>
            <textarea
              value={craftPayload}
              onChange={(e) => setCraftPayload(e.target.value)}
              rows={5}
              style={{ width: '100%' }}
            />
            <button type="button" onClick={submitCraftIntegration} disabled={isSending}>Send Craft Integration</button>
          </div>
        )}

        {activeSection === 'learning' && (
          <div style={{ display: 'grid', gap: 8 }}>
            <label style={{ fontSize: 13 }}>Learning Input Methods</label>
            <input value={learningSource} onChange={(e) => setLearningSource(e.target.value)} placeholder="source: user/manual/url/system" />
            <textarea
              value={learningInput}
              onChange={(e) => setLearningInput(e.target.value)}
              rows={4}
              placeholder="Paste text to feed learning pipeline"
              style={{ width: '100%' }}
            />
            <button type="button" onClick={submitLearning} disabled={isSending}>Submit Learning Input</button>
          </div>
        )}

        {activeSection === 'analytics' && (
          <div style={{ display: 'grid', gap: 8 }}>
            <label style={{ fontSize: 13 }}>Analytics Date Range</label>
            <div style={{ display: 'grid', gridTemplateColumns: '1fr 1fr 1fr', gap: 8 }}>
              <select value={analyticsMetric} onChange={(e) => setAnalyticsMetric(e.target.value)}>
                <option value="engagement">engagement</option>
                <option value="traffic">traffic</option>
                <option value="retention">retention</option>
                <option value="conversion">conversion</option>
              </select>
              <input type="date" value={analyticsFrom} onChange={(e) => setAnalyticsFrom(e.target.value)} />
              <input type="date" value={analyticsTo} onChange={(e) => setAnalyticsTo(e.target.value)} />
            </div>
            <button type="button" onClick={runAnalytics} disabled={isSending}>Run Analytics</button>
          </div>
        )}

        {activeSection === 'governance' && (
          <div style={{ display: 'grid', gap: 8 }}>
            <label style={{ fontSize: 13 }}>Governance + Clients</label>
            <button type="button" onClick={loadGovernanceAndClients} disabled={isSending}>Load Governance + Clients</button>
            {governanceData && (
              <pre style={{ margin: 0, whiteSpace: 'pre-wrap' }}>
                {JSON.stringify(governanceData, null, 2)}
              </pre>
            )}
            {clientsData && (
              <pre style={{ margin: 0, whiteSpace: 'pre-wrap' }}>
                {JSON.stringify(clientsData, null, 2)}
              </pre>
            )}
          </div>
        )}

        {activeSection === 'audio' && (
          <div style={{ display: 'grid', gap: 8 }}>
            <label style={{ fontSize: 13 }}>Stream Audio</label>
            <input value={audioUrl} onChange={(e) => { setAudioUrl(e.target.value); setAudioError(''); }} placeholder="https://.../stream.mp3" />
            {audioUrl && (
              <audio controls src={audioUrl} onError={() => setAudioError('Audio preview failed for this URL.')} />
            )}
            {audioError && <p className="error-text">{audioError}</p>}
            <button type="button" onClick={analyzeAudio} disabled={isSending}>Analyze Audio</button>
          </div>
        )}
      </div>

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
