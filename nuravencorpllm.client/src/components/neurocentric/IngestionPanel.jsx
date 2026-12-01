import { useRef, useState } from 'react';
import { uploadDocument } from '../../lib/neurocentricApi';
import { useIngestionStatus } from '../../hooks/useIngestionStatus';

export function IngestionPanel() {
  const [documents, setDocuments] = useState([]);
  const [dragging, setDragging] = useState(false);
  const [uploadError, setUploadError] = useState('');
  const inputRef = useRef(null);
  const progress = useIngestionStatus();

  const upload = async (files) => {
    if (!files) return;
    setUploadError('');
    for (const file of Array.from(files)) {
      try {
        const { id } = await uploadDocument(file);
        setDocuments((previous) => [{ id, name: file.name }, ...previous]);
      } catch (error) {
        setUploadError(error?.message || 'Upload failed.');
      }
    }
  };

  return (
    <div className="nc-ingestion-panel">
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
      {uploadError && <p className="error-text">{uploadError}</p>}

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
              {item?.error && <p className="error-text">{item.error}</p>}
            </li>
          );
        })}
      </ul>
    </div>
  );
}
