import { useEffect, useRef, useState } from 'react';

/**
 * Synthetic speaking amplitude — approximates speech cadence.
 * Real waveform tap isn't available from Web Speech API.
 * Produces a lively wave that responds to word count.
 */
export function useSpeakingAmplitude(speaking, text) {
  const [amp, setAmp] = useState(0);
  const raf = useRef(0);

  useEffect(() => {
    if (!speaking) {
      setAmp(0);
      return;
    }
    const start = performance.now();
    const words = Math.max(1, (text || '').split(/\s+/).length);
    const duration = Math.max(1000, words * 350);

    const loop = (now) => {
      const t = Math.min(1, (now - start) / duration);
      const env = Math.min(1, t * 8) * Math.min(1, (1 - t) * 4);
      const osc = 0.6 + 0.4 * Math.sin(now / 90) * Math.sin(now / 230);
      setAmp(env * osc);
      if (t < 1) {
        raf.current = requestAnimationFrame(loop);
      } else {
        setAmp(0);
      }
    };
    raf.current = requestAnimationFrame(loop);
    return () => cancelAnimationFrame(raf.current);
  }, [speaking, text]);

  return amp;
}
