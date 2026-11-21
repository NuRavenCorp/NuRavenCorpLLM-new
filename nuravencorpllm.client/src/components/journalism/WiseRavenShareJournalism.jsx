import React, { useEffect, useRef, useState } from 'react';

export function JournalismPublishDesk({
  mediaSubmissionId,
  detectedZipCode = '',
  mediaTranscript = '',
  visualSummary = '',
  onPublishedSuccess,
}) {
  const [headline, setHeadline] = useState('');
  const [draftText, setDraftText] = useState('');
  const [zipCode, setZipCode] = useState(detectedZipCode);
  const [loading, setLoading] = useState(false);
  const [publishing, setPublishing] = useState(false);
  const [review, setReview] = useState(null);
  const [acceptedEditsCount, setAcceptedEditsCount] = useState(0);
  const [error, setError] = useState(null);
  const rawSnapshotRef = useRef(null);

  const runCheck = async () => {
    if (!draftText.trim()) return;
    if (!rawSnapshotRef.current) rawSnapshotRef.current = { headline, body: draftText };
    setLoading(true);
    setError(null);
    try {
      const res = await fetch('/api/journalism/assist', {
        method: 'POST',
        headers: { 'Content-Type': 'application/json' },
        body: JSON.stringify({ headline, draftText, mediaTranscript, visualSummary }),
      });
      if (!res.ok) throw new Error('Editorial AI service is currently unavailable.');
      setReview(await res.json());
    } catch (err) {
      setError(err.message || 'Error connecting to editorial assistant.');
    } finally {
      setLoading(false);
    }
  };

  const applyFix = (fix, index) => {
    if (!review) return;
    setDraftText((prev) => prev.replace(fix.original, fix.suggested));
    setAcceptedEditsCount((v) => v + 1);
    setReview({ ...review, grammar_fixes: review.grammar_fixes.filter((_, i) => i !== index) });
  };

  const publish = async () => {
    if (!headline.trim() || !draftText.trim()) return;
    setPublishing(true);
    setError(null);
    const rawHeadline = rawSnapshotRef.current?.headline ?? headline;
    const rawDraftText = rawSnapshotRef.current?.body ?? draftText;

    try {
      const res = await fetch('/api/journalism/publish', {
        method: 'POST',
        headers: { 'Content-Type': 'application/json' },
        body: JSON.stringify({
          mediaSubmissionId: mediaSubmissionId || null,
          zipCode: zipCode.trim() || null,
          rawHeadline,
          rawDraftText,
          publishedHeadline: headline,
          publishedBodyText: draftText,
          acceptedEditsCount,
          headlineMatchScore: review?.headline_match_score ?? null,
          aiSuggestionsSnapshot: review ?? null,
        }),
      });
      if (!res.ok) {
        const err = await res.json().catch(() => ({}));
        throw new Error(err.message || 'Publish failed.');
      }
      const data = await res.json();
      onPublishedSuccess?.(data.articleId);
    } catch (err) {
      setError(err.message || 'Could not publish article.');
    } finally {
      setPublishing(false);
    }
  };

  return (
    <div className="glass-card" style={{ marginBottom: 16 }}>
      <div className="panel-head">
        <h3 className="panel-title">Citizen Desk</h3>
        <button className="submit-btn" disabled={loading || !draftText.trim()} onClick={runCheck}>
          {loading ? 'Checking...' : 'Check Grammar & Truth'}
        </button>
      </div>
      {error && <p className="error-text">{error}</p>}
      <input className="prompt-area" placeholder="Headline" value={headline} onChange={(e) => setHeadline(e.target.value)} />
      <textarea
        className="prompt-area"
        placeholder="Write what you witnessed..."
        rows={8}
        value={draftText}
        onChange={(e) => setDraftText(e.target.value)}
      />
      <input
        className="prompt-area"
        placeholder="ZIP code"
        maxLength={5}
        value={zipCode}
        onChange={(e) => setZipCode(e.target.value.replace(/\D/g, ''))}
      />

      {review && (
        <div className="output-stack">
          <div className="mini-card">Headline match: {Math.round((review.headline_match_score || 0) * 100)}%</div>
          {(review.truth_flags || []).map((flag, i) => (
            <div className="mini-card" key={`t-${i}`}>
              <strong>Warning:</strong> {flag.warning}
              <div className="timeline-meta">{flag.sentence}</div>
            </div>
          ))}
          {(review.grammar_fixes || []).map((fix, i) => (
            <div className="mini-card" key={`g-${i}`}>
              <div className="timeline-meta">{fix.original}</div>
              <div>{fix.suggested}</div>
              <div style={{ marginTop: 8 }}>
                <button className="submit-btn" onClick={() => applyFix(fix, i)}>Accept</button>
              </div>
            </div>
          ))}
        </div>
      )}

      <div className="panel-foot">
        <span className="tip-text">
          {acceptedEditsCount > 0 ? `AI edits accepted: ${acceptedEditsCount}` : 'Unedited eyewitness report'}
        </span>
        <button className="submit-btn" disabled={publishing || !headline.trim() || !draftText.trim()} onClick={publish}>
          {publishing ? 'Publishing...' : 'Publish Story'}
        </button>
      </div>
    </div>
  );
}

export function TransparencyBadge({ articleId, aiAssisted, acceptedEditsCount, humanVerified = false, isBot = false }) {
  const [open, setOpen] = useState(false);
  const [receipt, setReceipt] = useState(null);

  const loadReceipt = async () => {
    setOpen(true);
    if (receipt) return;
    const res = await fetch(`/api/journalism/transparency/${articleId}`);
    if (res.ok) setReceipt(await res.json());
  };

  return (
    <div>
      <button className="link-btn" onClick={loadReceipt}>
        {humanVerified ? 'Human & AI Verified' : 'Integrity Checked'}
        {' • '}
        {isBot ? '🤖 Bot-Authored' : aiAssisted ? `AI edits (${acceptedEditsCount})` : 'Unedited Human Report'}
        {' • Receipt'}
      </button>
      {open && (
        <div className="glass-card" style={{ marginTop: 10 }}>
          <button className="link-btn" onClick={() => setOpen(false)}>Close</button>
          {!receipt ? (
            <div className="tip-text">Loading…</div>
          ) : (
            <div className="timeline">
              {isBot && (
                <div className="mini-card" style={{ borderLeft: '3px solid rgba(255,180,0,0.6)' }}>
                  🤖 <strong>Bot-Authored Content</strong> — This article was generated by an automated
                  engagement bot using a large language model. It is <em>not</em> an eyewitness report.
                </div>
              )}
              <div className="mini-card">Media status: {receipt.mediaStatus}</div>
              <div className="mini-card">Verification pipeline: {receipt.verificationPipeline}</div>
              <div className="mini-card">Headline match: {receipt.headlineMatchScore == null ? 'N/A' : `${Math.round(receipt.headlineMatchScore * 100)}%`}</div>
              <div className="mini-card">EXIF scrubbed: {receipt.exifMetadataScrubbed ? 'Yes' : 'No / N/A'}</div>
            </div>
          )}
        </div>
      )}
    </div>
  );
}

export function ArticleUpvoteBar({ articleId, initialUpvotes, initialPromoted, promotionThreshold = 10, isAdmin = false }) {
  const [upvotes, setUpvotes] = useState(initialUpvotes);
  const [promoted, setPromoted] = useState(initialPromoted);
  const [busy, setBusy] = useState(false);

  const toggle = async () => {
    if (busy) return;
    setBusy(true);
    try {
      const res = await fetch(`/api/journalism/feed/${articleId}/upvote`, { method: 'POST' });
      if (res.ok) {
        const data = await res.json();
        setUpvotes(data.upvotes);
        setPromoted(data.promotedToMainFeed);
      }
    } finally {
      setBusy(false);
    }
  };

  const promote = async () => {
    if (busy || promoted) return;
    setBusy(true);
    try {
      const res = await fetch(`/api/journalism/feed/${articleId}/promote`, { method: 'POST' });
      if (res.ok) setPromoted(true);
    } finally {
      setBusy(false);
    }
  };

  return (
    <div className="panel-foot">
      <button className="submit-btn" onClick={toggle} disabled={busy}>Verify & Upvote ({upvotes})</button>
      <span className="tip-text">{promoted ? 'Graduated to Main News Feed' : `${upvotes}/${promotionThreshold} votes to Main Feed`}</span>
      {isAdmin && !promoted && <button className="submit-btn" onClick={promote}>Admin Promote</button>}
    </div>
  );
}

export function BotBadge() {
  return (
    <span
      title="This content was generated by an automated engagement bot. It is AI-authored, not a human eyewitness report."
      style={{
        display: 'inline-flex',
        alignItems: 'center',
        gap: 4,
        background: 'rgba(255,180,0,0.15)',
        border: '1px solid rgba(255,180,0,0.5)',
        borderRadius: 6,
        padding: '2px 8px',
        fontSize: 11,
        fontWeight: 600,
        color: '#f5a623',
        letterSpacing: '0.03em',
        cursor: 'help',
      }}
    >
      🤖 AI-Generated Bot Content
    </span>
  );
}

export function HumanBadge() {
  return (
    <span
      style={{
        display: 'inline-flex',
        alignItems: 'center',
        gap: 4,
        background: 'rgba(80,200,120,0.12)',
        border: '1px solid rgba(80,200,120,0.4)',
        borderRadius: 6,
        padding: '2px 8px',
        fontSize: 11,
        fontWeight: 600,
        color: '#4caf7d',
      }}
    >
      👤 Human Journalist
    </span>
  );
}

export function ArticleComments({ articleId }) {
  const [comments, setComments] = useState([]);
  const [open, setOpen] = useState(false);
  const [loading, setLoading] = useState(false);
  const [submitting, setSubmitting] = useState(false);
  const [body, setBody] = useState('');
  const [error, setError] = useState(null);

  const load = async () => {
    setLoading(true);
    try {
      const res = await fetch(`/api/journalism/feed/${articleId}/comments?pageSize=50`);
      if (res.ok) {
        const data = await res.json();
        setComments(data.comments || []);
      }
    } finally {
      setLoading(false);
    }
  };

  const toggle = () => {
    if (!open) load();
    setOpen((v) => !v);
  };

  const submit = async (e) => {
    e.preventDefault();
    if (!body.trim()) return;
    setSubmitting(true);
    setError(null);
    try {
      const res = await fetch(`/api/journalism/feed/${articleId}/comment`, {
        method: 'POST',
        headers: { 'Content-Type': 'application/json' },
        body: JSON.stringify({ body: body.trim() }),
      });
      if (!res.ok) throw new Error((await res.json().catch(() => ({}))).message || 'Failed to post.');
      const newComment = await res.json();
      setComments((prev) => [...prev, newComment]);
      setBody('');
    } catch (err) {
      setError(err.message);
    } finally {
      setSubmitting(false);
    }
  };

  return (
    <div style={{ marginTop: 10 }}>
      <button className="link-btn" onClick={toggle}>
        {open ? 'Hide' : 'Show'} comments {comments.length > 0 ? `(${comments.length})` : ''}
      </button>
      {open && (
        <div style={{ marginTop: 8 }}>
          {loading ? (
            <div className="tip-text">Loading comments…</div>
          ) : comments.length === 0 ? (
            <div className="tip-text">No comments yet. Be first.</div>
          ) : (
            <div className="timeline" style={{ gap: 6 }}>
              {comments.map((c) => (
                <div
                  key={c.id}
                  className="mini-card"
                  style={{
                    borderLeft: c.isBot ? '3px solid rgba(255,180,0,0.6)' : '3px solid rgba(80,200,120,0.4)',
                    padding: '8px 12px',
                  }}
                >
                  <div style={{ display: 'flex', alignItems: 'center', gap: 8, marginBottom: 4 }}>
                    <strong style={{ fontSize: 13 }}>{c.authorDisplayName}</strong>
                    {c.isBot
                      ? <span style={{ fontSize: 11, color: '#f5a623', fontWeight: 600 }}>🤖 Bot</span>
                      : <span style={{ fontSize: 11, color: '#4caf7d', fontWeight: 600 }}>👤</span>
                    }
                    <span className="tip-text" style={{ marginLeft: 'auto' }}>
                      {new Date(c.createdAt).toLocaleTimeString([], { hour: '2-digit', minute: '2-digit' })}
                    </span>
                  </div>
                  <p style={{ margin: 0, fontSize: 13, lineHeight: 1.5 }}>{c.body}</p>
                </div>
              ))}
            </div>
          )}
          <form onSubmit={submit} style={{ marginTop: 10, display: 'flex', gap: 8 }}>
            <input
              className="prompt-area"
              style={{ flex: 1, minHeight: 0, margin: 0, padding: 8 }}
              placeholder="Add a comment…"
              value={body}
              maxLength={2000}
              onChange={(e) => setBody(e.target.value)}
            />
            <button className="submit-btn" type="submit" disabled={submitting || !body.trim()}>
              {submitting ? '…' : 'Post'}
            </button>
          </form>
          {error && <p className="error-text" style={{ marginTop: 4 }}>{error}</p>}
        </div>
      )}
    </div>
  );
}

export function CitizenJournalismFeed({ sharedZipStorageKey = 'wrs_user_zip', isAdmin = false }) {
  const [scope, setScope] = useState('local');
  const [zipCode, setZipCode] = useState(() => localStorage.getItem(sharedZipStorageKey) || '11373');
  const [zipInput, setZipInput] = useState(zipCode);
  const [locationLabel, setLocationLabel] = useState('');
  const [articles, setArticles] = useState([]);
  const [loading, setLoading] = useState(true);

  useEffect(() => {
    const load = async () => {
      setLoading(true);
      try {
        const params = new URLSearchParams({ scope });
        if (scope === 'local' && zipCode) params.set('zip', zipCode);
        const res = await fetch(`/api/journalism/feed?${params.toString()}`);
        if (res.ok) {
          const data = await res.json();
          setLocationLabel(data.locationLabel);
          setArticles(data.articles || []);
        }
      } finally {
        setLoading(false);
      }
    };
    load();
  }, [scope, zipCode]);

  const setZip = (e) => {
    e.preventDefault();
    const cleaned = zipInput.trim().slice(0, 5);
    if (cleaned.length === 5) {
      localStorage.setItem(sharedZipStorageKey, cleaned);
      setZipCode(cleaned);
      setScope('local');
    }
  };

  return (
    <div className="glass-card">
      <div className="panel-head">
        <h3 className="panel-title">Citizen Wire</h3>
        <div style={{ display: 'flex', gap: 8 }}>
          <button className="submit-btn" onClick={() => setScope('local')}>Local</button>
          <button className="submit-btn" onClick={() => setScope('national')}>National</button>
          <form onSubmit={setZip} style={{ display: 'flex', gap: 8 }}>
            <input className="prompt-area" style={{ minHeight: 0, margin: 0, padding: 8 }} value={zipInput} onChange={(e) => setZipInput(e.target.value.replace(/\D/g, ''))} />
            <button className="submit-btn" type="submit">Set ZIP</button>
          </form>
        </div>
      </div>
      <p className="tip-text">Showing reports for: {locationLabel || zipCode}</p>

      {loading ? (
        <div className="tip-text">Loading...</div>
      ) : (
        <div className="timeline">
          {articles.map((article) => (
            <div className="glass-card" key={article.id}>
              <div className="panel-head">
                <h4 className="panel-title">{article.headline}</h4>
                <span className="tip-text">{new Date(article.publishedAt).toLocaleDateString()}</span>
              </div>

              {/* Byline + transparency badges */}
              <div style={{ display: 'flex', alignItems: 'center', gap: 8, flexWrap: 'wrap', marginBottom: 8 }}>
                <span style={{ fontSize: 13, opacity: 0.8 }}>
                  By <strong>{article.authorDisplayName || 'Anonymous'}</strong>
                  {article.city && article.stateCode && ` · ${article.city}, ${article.stateCode}`}
                </span>
                {article.isBot ? <BotBadge /> : <HumanBadge />}
              </div>

              {article.publicMediaUrl && (
                article.publicMediaUrl.match(/\.(mp4|webm|mov)$/i)
                  ? <video controls src={article.publicMediaUrl} style={{ width: '100%', borderRadius: 10 }} />
                  : <img src={article.publicMediaUrl} alt={article.headline} style={{ width: '100%', borderRadius: 10 }} />
              )}
              <p className="answer-text">{article.bodyText}</p>
              <TransparencyBadge
                articleId={article.id}
                aiAssisted={article.aiAssisted}
                acceptedEditsCount={article.acceptedEditsCount}
                humanVerified={article.humanVerified}
                isBot={article.isBot}
              />
              <ArticleUpvoteBar
                articleId={article.id}
                initialUpvotes={article.upvotes}
                initialPromoted={article.promotedToMainFeed}
                isAdmin={isAdmin}
              />
              <ArticleComments articleId={article.id} />
            </div>
          ))}
        </div>
      )}
    </div>
  );
}

export function AdminModerationQueue() {
  const [items, setItems] = useState([]);
  const [loading, setLoading] = useState(true);
  const [processingId, setProcessingId] = useState(null);
  const [rejectReasons, setRejectReasons] = useState({});

  const load = async () => {
    setLoading(true);
    try {
      const res = await fetch('/api/admin/moderation/pending');
      if (res.ok) setItems(await res.json());
    } finally {
      setLoading(false);
    }
  };

  useEffect(() => {
    load();
  }, []);

  const decide = async (id, approve) => {
    setProcessingId(id);
    try {
      const res = await fetch(`/api/admin/moderation/${id}/decide`, {
        method: 'POST',
        headers: { 'Content-Type': 'application/json' },
        body: JSON.stringify({
          approve,
          rejectionReason: approve ? null : rejectReasons[id] || 'Did not meet verification standards.',
        }),
      });
      if (res.ok) setItems((prev) => prev.filter((x) => x.id !== id));
    } finally {
      setProcessingId(null);
    }
  };

  if (loading) return <div className="glass-card">Loading moderation queue...</div>;

  return (
    <div className="glass-card">
      <div className="panel-head">
        <h3 className="panel-title">Human Review Queue</h3>
        <button className="submit-btn" onClick={load}>Refresh ({items.length})</button>
      </div>
      <div className="timeline">
        {items.map((item) => (
          <div className="glass-card" key={item.id}>
            <div className="panel-head">
              <span className="subtle-title">{item.pipelineUsed}</span>
              <span className="tip-text">{Math.round((item.confidenceScore || 0) * 100)}%</span>
            </div>
            <p className="answer-text">{item.userCaption}</p>
            <input
              className="prompt-area"
              placeholder="Rejection reason..."
              value={rejectReasons[item.id] || ''}
              onChange={(e) => setRejectReasons((prev) => ({ ...prev, [item.id]: e.target.value }))}
            />
            <div className="panel-foot">
              <button className="submit-btn" disabled={processingId === item.id} onClick={() => decide(item.id, true)}>
                Approve & Scrub EXIF
              </button>
              <button className="submit-btn" disabled={processingId === item.id} onClick={() => decide(item.id, false)}>
                Reject & Purge
              </button>
            </div>
          </div>
        ))}
      </div>
    </div>
  );
}
