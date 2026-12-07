import { useMemo, useState } from 'react';
import { useHubStream } from '../../hooks/useHubStream';

function buildDiagnosticPrompt({ url, issue, expected, consoleLog, networkLog, codeSnippet }) {
  const sections = [
    'NeurocentricAI deep reasoning request: Website repair diagnostic with resource-mining guidance.',
    `Target URL: ${url || 'N/A'}`,
    `Observed issue: ${issue || 'N/A'}`,
    `Expected behavior: ${expected || 'N/A'}`,
    '',
    'Console errors:',
    consoleLog || 'N/A',
    '',
    'Network/API failures:',
    networkLog || 'N/A',
    '',
    'Relevant code snippet:',
    codeSnippet || 'N/A',
    '',
    'Return: root cause, step-by-step fix, minimal code patch suggestions, and verification checks.'
  ];

  return sections.join('\n');
}

export function WebsiteRepairDiagnosticsPanel({ conversationId }) {
  const [url, setUrl] = useState('');
  const [issue, setIssue] = useState('');
  const [expected, setExpected] = useState('');
  const [consoleLog, setConsoleLog] = useState('');
  const [networkLog, setNetworkLog] = useState('');
  const [codeSnippet, setCodeSnippet] = useState('');
  const [localError, setLocalError] = useState('');
  const { text, state, error, start, stop } = useHubStream('/hubs/chat', 'Stream');

  const prompt = useMemo(
    () => buildDiagnosticPrompt({ url, issue, expected, consoleLog, networkLog, codeSnippet }),
    [url, issue, expected, consoleLog, networkLog, codeSnippet]
  );

  const busy = state === 'streaming';

  const runDiagnostic = async () => {
    setLocalError('');
    if (!conversationId) {
      setLocalError('Conversation is not ready yet. Create/select a conversation first.');
      return;
    }

    if (!issue.trim()) {
      setLocalError('Describe the observed issue before running diagnostics.');
      return;
    }

    await start(conversationId, prompt);
  };

  return (
    <section className="nc-diagnostics-panel">
      <h3 className="panel-title">Website Repair Diagnostics</h3>
      <p className="tip-text">
        Share code/runtime symptoms and run a NeurocentricAI deep-reasoning diagnostic.
      </p>

      <label className="nc-convo-label">
        Target URL
        <input
          className="nc-kb-input"
          value={url}
          onChange={(event) => setUrl(event.target.value)}
          placeholder="https://example.com/page"
        />
      </label>

      <label className="nc-convo-label">
        Observed issue
        <textarea
          className="prompt-area nc-diagnostics-field"
          value={issue}
          onChange={(event) => setIssue(event.target.value)}
          placeholder="What is failing?"
          rows={3}
        />
      </label>

      <label className="nc-convo-label">
        Expected behavior
        <textarea
          className="prompt-area nc-diagnostics-field"
          value={expected}
          onChange={(event) => setExpected(event.target.value)}
          placeholder="What should happen instead?"
          rows={2}
        />
      </label>

      <label className="nc-convo-label">
        Console errors
        <textarea
          className="prompt-area nc-diagnostics-field"
          value={consoleLog}
          onChange={(event) => setConsoleLog(event.target.value)}
          placeholder="Paste console stack traces/errors"
          rows={4}
        />
      </label>

      <label className="nc-convo-label">
        Network/API failures
        <textarea
          className="prompt-area nc-diagnostics-field"
          value={networkLog}
          onChange={(event) => setNetworkLog(event.target.value)}
          placeholder="Failed requests, status codes, response body snippets"
          rows={4}
        />
      </label>

      <label className="nc-convo-label">
        Relevant code snippet
        <textarea
          className="prompt-area nc-diagnostics-field"
          value={codeSnippet}
          onChange={(event) => setCodeSnippet(event.target.value)}
          placeholder="Paste the code block related to the issue"
          rows={6}
        />
      </label>

      <div className="nc-diagnostics-actions">
        <button type="button" className="submit-btn" onClick={busy ? stop : runDiagnostic}>
          {busy ? 'Stop diagnostic' : 'Run Neurocentric diagnostic'}
        </button>
      </div>

      {localError ? <p className="error-text">{localError}</p> : null}
      {error ? <p className="error-text">{error}</p> : null}

      <div className="nc-diagnostics-result">
        <h4>Diagnostic output</h4>
        <pre>{text || 'No output yet.'}</pre>
      </div>
    </section>
  );
}
