import { useEffect, useRef, useState } from 'react';
import { createKB, listKBs, uploadToKB } from '../../lib/neurocentricApi';
import { useIngestionStatus } from '../../hooks/useIngestionStatus';

export function KnowledgeBasePanel() {
  const [knowledgeBases, setKnowledgeBases] = useState([]);
  const [activeKb, setActiveKb] = useState(null);
  const [newName, setNewName] = useState('');
  const [documents, setDocuments] = useState([]);
  const [dragging, setDragging] = useState(false);
  const [error, setError] = useState('');
  const inputRef = useRef(null);
  const progress = useIngestionStatus();

  useEffect(() => {
    let active = true;
    const load = async () => {
      try {
        const rows = await listKBs();
        if (!active) return;
        const list = Array.isArray(rows) ? rows : [];
        setKnowledgeBases(list);
        if (list.length > 0) {
          setActiveKb((previous) => previous || list[0].id);
        }
      } catch (loadError) {
        if (active) {
          setError(loadError?.message || 'Failed to load knowledge bases.');
        }
      }
    };

    load();
    return () => {
      active = false;
    };
  }, []);

  const create = async () => {
    const trimmed = newName.trim();
    if (!trimmed) return;
    try {
      const kb = await createKB(trimmed);
      setKnowledgeBases((previous) => [...previous, kb]);
      setActiveKb(kb.id);
      setNewName('');
    } catch (createError) {
      setError(createError?.message || 'Failed to create knowledge base.');
    }
  };

  const upload = async (files) => {
    if (!files || !activeKb) return;
    setError('');
    for (const file of Array.from(files)) {
      try {
        const { id } = await uploadToKB(activeKb, file);
        setDocuments((previous) => [{ id, name: file.name }, ...previous]);
      } catch (uploadError) {
        setError(uploadError?.message || 'Upload failed.');
      }
    }
  };

  return (
    <div className="nc-ingestion-panel">
      <div className="nc-kb-row">
        <select
          value={activeKb || ''}
          onChange={(event) => setActiveKb(event.target.value)}
          className="prompt-area nc-kb-select"
        >
          <option value="" disabled>Select knowledge base</option>
          {knowledgeBases.map((kb) => <option key={kb.id} value={kb.id}>{kb.name}</option>)}
        </select>
        <input
          value={newName}
          onChange={(event) => setNewName(event.target.value)}
          placeholder="New KB name"
          className="prompt-area nc-kb-input"
        />
        <button type="button" className="submit-btn" onClick={create}>Create</button>
      </div>

      <div
        className={`nc-dropzone${dragging ? ' is-active' : ''}`}
        onDragOver={(event) => {
          event.preventDefault();
          setDragging(true);
        }}
        onDragLeave={() => setDragging(false)}
        onDrop={(event) => {
          event.preventDefault();
          setDragging(false);
          upload(event.dataTransfer.files);
        }}
        onClick={() => inputRef.current?.click()}
      >
        <p>Drop files here or click to upload</p>
        <input ref={inputRef} type="file" multiple hidden onChange={(event) => upload(event.target.files)} />
      </div>

      {error ? <p className="error-text">{error}</p> : null}

      <ul className="nc-upload-list">
        {documents.map((doc) => {
          const item = progress[doc.id];
          const pct = item?.pct ?? 0;
          const state = item?.status ?? 'queued';
          return (
            <li key={doc.id} className="glass-card">
              <div className="nc-upload-head">
                <span>{doc.name}</span>
                <span>{state}{state === 'processing' ? ` · ${pct}%` : ''}</span>
              </div>
              <div className="nc-progress-track">
                <div
                  className={`nc-progress-fill ${
                    state === 'failed' ? 'is-failed' : state === 'completed' ? 'is-completed' : ''
                  }`}
                  style={{ width: `${state === 'completed' ? 100 : pct}%` }}
                />
              </div>
              {item?.error ? <p className="error-text">{item.error}</p> : null}
            </li>
          );
        })}
      </ul>
    </div>
  );
}
