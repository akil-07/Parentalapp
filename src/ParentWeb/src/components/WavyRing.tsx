export function WavyRing({ percent }: { percent: number }) {
  const clamped = Math.max(0, Math.min(100, percent));
  const r = 52;
  const c = 2 * Math.PI * r;
  const offset = c - (clamped / 100) * c;

  return (
    <div style={{ position: 'relative', width: 132, height: 132, flexShrink: 0 }}>
      <svg viewBox="0 0 132 132" width="132" height="132" style={{ transform: 'rotate(-90deg)' }}>
        <circle
          cx="66"
          cy="66"
          r={r}
          fill="none"
          stroke="rgba(255,255,255,0.14)"
          strokeWidth="10"
        />
        <circle
          cx="66"
          cy="66"
          r={r}
          fill="none"
          stroke="var(--primary)"
          strokeWidth="10"
          strokeLinecap="round"
          strokeDasharray={c}
          strokeDashoffset={offset}
          style={{ transition: 'stroke-dashoffset 0.4s ease' }}
        />
      </svg>
      <div
        style={{
          position: 'absolute',
          inset: 0,
          display: 'flex',
          flexDirection: 'column',
          alignItems: 'center',
          justifyContent: 'center',
        }}
      >
        <span style={{ fontSize: 28, fontWeight: 800, letterSpacing: '-0.02em' }}>{clamped}%</span>
        <span style={{ fontSize: 11, opacity: 0.78 }}>daily limit</span>
      </div>
    </div>
  );
}
