import { authedFetch, toApiUrl } from '../../lib/neurocentricApi';

export function FeedbackButtons({ query, target = 'General' }) {
  const send = async (accepted) => {
    if (!query?.trim()) return;
    await authedFetch(toApiUrl('/api/feedback/routing'), {
      method: 'POST',
      headers: { 'Content-Type': 'application/json' },
      body: JSON.stringify({
        query,
        target,
        accepted
      })
    });
  };

  return (
    <div className="nc-feedback-row">
      <button type="button" className="nc-feedback-btn is-good" onClick={() => send(true)}>Good</button>
      <button type="button" className="nc-feedback-btn is-bad" onClick={() => send(false)}>Bad</button>
    </div>
  );
}
