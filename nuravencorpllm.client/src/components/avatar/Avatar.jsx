import { useEffect, useRef, useState } from 'react';

const WAVE_POINTS = 64;

function useAnimationFrame(active, cb) {
  const raf = useRef(0);
  const start = useRef(0);
  useEffect(() => {
    if (!active) return;
    start.current = performance.now();
    const loop = (now) => {
      cb((now - start.current) / 1000);
      raf.current = requestAnimationFrame(loop);
    };
    raf.current = requestAnimationFrame(loop);
    return () => cancelAnimationFrame(raf.current);
  }, [active, cb]);
}

function buildMouthPath({ state, phase, amplitude, listeningLevel }) {
  const cx = 100;
  const cy = 130;
  const speaking = state === 'speaking';
  const thinking = state === 'thinking';
  const listening = state === 'listening';
  const width = speaking ? 60 + amplitude * 20 : thinking ? 50 : 40;
  const height = speaking
    ? 10 + amplitude * 30
    : thinking
    ? 3 + Math.sin(phase * 4) * 2
    : listening
    ? 2 + listeningLevel * 3
    : 1;

  const points = [];
  for (let i = 0; i <= WAVE_POINTS; i++) {
    const t = i / WAVE_POINTS;
    const x = cx - width / 2 + t * width;
    let y = cy;
    if (speaking) {
      y += Math.sin((t * 6 + phase * 6) * Math.PI) * height * 0.5;
      y += Math.sin((t * 11 + phase * 9) * Math.PI) * height * 0.25;
    } else if (thinking) {
      y += Math.sin((t * 3 + phase * 2) * Math.PI) * height;
    } else if (listening) {
      y += Math.sin(t * Math.PI) * height * Math.sin(phase * 3);
    } else {
      y += Math.sin((t + phase * 0.5) * Math.PI) * 0.5;
    }
    points.push(`${i === 0 ? 'M' : 'L'}${x.toFixed(2)},${y.toFixed(2)}`);
  }
  return points.join(' ');
}

function labelFor(state) {
  switch (state) {
    case 'listening': return 'Listening';
    case 'thinking': return 'Thinking';
    case 'speaking': return 'Speaking';
    case 'text-only': return 'Text only';
    default: return 'Ready';
  }
}

export function Avatar({ state, amplitude = 0.5, listeningLevel = 0, size = 280 }) {
  const [phase, setPhase] = useState(0);
  const isAnimated = state === 'thinking' || state === 'speaking';

  useAnimationFrame(isAnimated, (t) => setPhase(t));

  const speaking = state === 'speaking';
  const thinking = state === 'thinking';
  const listening = state === 'listening';

  const path = buildMouthPath({ state, phase, amplitude, listeningLevel });
  const earScale = listening ? 0.6 + listeningLevel * 0.6 : 0;

  return (
    <div style={{ position: 'relative', width: size, height: size }}>
      <svg viewBox="0 0 200 200" width={size} height={size}>
        <defs>
          <radialGradient id="faceGrad" cx="50%" cy="40%" r="60%">
            <stop offset="0%" stopColor="#6366f1" />
            <stop offset="100%" stopColor="#312e81" />
          </radialGradient>
          <filter id="glow">
            <feGaussianBlur stdDeviation="3" result="b" />
            <feMerge>
              <feMergeNode in="b" />
              <feMergeNode in="SourceGraphic" />
            </feMerge>
          </filter>
        </defs>

        {/* Face */}
        <circle cx="100" cy="100" r="70" fill="url(#faceGrad)" />

        {/* Eyes — narrow slightly when thinking */}
        <ellipse cx="75" cy="85" rx={thinking ? 5 : 6} ry={thinking ? 3 : 7} fill="#e0e7ff" />
        <ellipse cx="125" cy="85" rx={thinking ? 5 : 6} ry={thinking ? 3 : 7} fill="#e0e7ff" />

        {/* Ears — alert only when listening, animated with mic level */}
        <g style={{
          transformOrigin: '100px 100px',
          transform: `scale(${earScale})`,
          opacity: earScale,
          transition: 'transform 300ms ease, opacity 300ms ease',
        }}>
          <path d="M30 60 Q15 40 35 25 Q50 40 45 65 Z" fill="#818cf8" filter="url(#glow)" />
          <path d="M170 60 Q185 40 165 25 Q150 40 155 65 Z" fill="#818cf8" filter="url(#glow)" />
        </g>

        {/* Mouth line — morphs per state */}
        <path
          d={path}
          stroke="#e0e7ff"
          strokeWidth={speaking ? 4 : 3}
          strokeLinecap="round"
          fill="none"
          style={{ filter: speaking ? 'url(#glow)' : undefined }}
        />
      </svg>

      <div style={{
        position: 'absolute', bottom: 0, left: 0, right: 0,
        textAlign: 'center', fontSize: '0.7rem',
        textTransform: 'uppercase', letterSpacing: '0.1em',
        color: '#a5b4fc',
      }}>
        {labelFor(state)}
      </div>
    </div>
  );
}
