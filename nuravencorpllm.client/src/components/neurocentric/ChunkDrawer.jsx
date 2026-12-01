import { useEffect, useState } from 'react';
import { getChunk } from '../../lib/neurocentricApi';

export function ChunkDrawer({ chunkId, onClose }) {
  const [detail, setDetail] = useState(null);
  const [error, setError] = useState('');

  useEffect(() => {
    let active = true;
    const load = async () => {
      if (!chunkId) {
        setDetail(null);
        setError('');
        return;
      }

      setError('');
      try {
        const row = await getChunk(chunkId);
        if (active) {
          setDetail(row);
        }
      } catch (loadError) {
        if (active) {
          setError(loadError?.message || 'Failed to load chunk.');
        }
      }
    };

    load();
    return () => {
      active = false;
    };
  }, [chunkId]);

  if (!chunkId) {
    return null;
  }

  return (
    <aside className="nc-chunk-drawer">
      <div className="nc-chunk-drawer-head">
        <div>
          <h3 className="panel-title">Source chunk</h3>
          {detail?.documentName ? <p className="tip-text">{detail.documentName}</p> : null}
        </div>
        <button type="button" className="link-btn" onClick={onClose}>Close</button>
      </div>
      <div className="nc-chunk-drawer-body">
        {error ? <p className="error-text">{error}</p> : <p>{detail?.text || 'Loading...'}</p>}
      </div>
    </aside>
  );
}
