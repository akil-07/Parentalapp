import { useEffect, useMemo, useState } from 'react';
import { onAuthStateChanged, type User } from 'firebase/auth';
import { Loader, Shape, WavyBar, WavyRing } from './components/shapes';
import { applyTheme } from './theme';
import {
  auth,
  FIREBASE_DB_URL,
  PRIMARY_PARENT_EMAIL,
  signInWithGoogle,
  signOutParent,
  verifyIsParent,
} from './firebaseApp';
import {
  addAllowedParent,
  clearTimeRequest,
  fetchAllowedParents,
  fetchDashboardData,
  isConfigured,
  loadConfig,
  removeAllowedParent,
  saveConfig,
  sendRemoteCommand,
} from './dataClient';
import type {
  AppUsageLog,
  BrowsingHistoryEntry,
  DeviceInfo,
  FirebaseConfig,
  ScreenSnapshot,
  TimeRequest,
} from './types';

type Tab = 'today' | 'screen' | 'apps' | 'history' | 'timeline';

const TABS: { id: Tab; label: string; icon: string }[] = [
  { id: 'today', label: 'Today', icon: 'today' },
  { id: 'screen', label: 'Screen', icon: 'screenshot_monitor' },
  { id: 'apps', label: 'Apps', icon: 'apps' },
  { id: 'history', label: 'History', icon: 'public' },
  { id: 'timeline', label: 'Timeline', icon: 'insights' },
];

const Icon = ({ n, fill = false }: { n: string; fill?: boolean }) => (
  <span className={`msr${fill ? ' fill' : ''}`} aria-hidden="true">{n}</span>
);

function fmtDuration(seconds: number): string {
  const mins = Math.round(seconds / 60);
  if (mins < 60) return `${mins}m`;
  const h = Math.floor(mins / 60);
  const m = mins % 60;
  return m > 0 ? `${h}h ${m}m` : `${h}h`;
}

function fmtTime(iso: string): string {
  try {
    return new Date(iso).toLocaleTimeString([], { hour: '2-digit', minute: '2-digit', hour12: false });
  } catch {
    return '--:--';
  }
}

function greeting(h: number) {
  return h < 5 ? 'Still up?' : h < 12 ? 'Good morning' : h < 17 ? 'Good afternoon' : h < 21 ? 'Good evening' : 'Night shift';
}

function appCategory(proc: string): 'Study' | 'Browser' | 'Games' | 'Other' {
  const p = proc.toLowerCase();
  if (p.includes('code') || p.includes('word') || p.includes('onenote')) return 'Study';
  if (p.includes('chrome') || p.includes('edge') || p.includes('firefox') || p.includes('brave')) return 'Browser';
  if (p.includes('java') || p.includes('minecraft') || p.includes('steam') || p.includes('roblox')) return 'Games';
  return 'Other';
}

export default function App() {
  const [tab, setTab] = useState<Tab>('today');
  const [cfg, setCfg] = useState<FirebaseConfig>(loadConfig);
  const [device, setDevice] = useState<DeviceInfo | null>(null);
  const [apps, setApps] = useState<AppUsageLog[]>([]);
  const [history, setHistory] = useState<BrowsingHistoryEntry[]>([]);
  const [snapshot, setSnapshot] = useState<ScreenSnapshot | null>(null);
  const [timeRequest, setTimeRequest] = useState<TimeRequest | null>(null);
  const [isDemo, setIsDemo] = useState(true);
  const [search, setSearch] = useState('');
  const [showSettings, setShowSettings] = useState(false);
  const [statusMsg, setStatusMsg] = useState<string | null>(null);
  const [busyLock, setBusyLock] = useState(false);
  const [allowedParents, setAllowedParents] = useState<string[]>([PRIMARY_PARENT_EMAIL]);
  const [newParentEmail, setNewParentEmail] = useState('');

  const [authUser, setAuthUser] = useState<User | null>(null);
  const [authState, setAuthState] = useState<'loading' | 'signed_out' | 'authorized' | 'denied'>('loading');
  const [authError, setAuthError] = useState<string | null>(null);

  // Apply Momentum's exact Material 3 Expressive dark palette
  useEffect(() => {
    applyTheme('#0E8A7B', true, 'expressive', 0, false);
  }, []);

  // Google Sign-In + Parent Allowlist Gate
  useEffect(() => {
    return onAuthStateChanged(auth, async (user) => {
      if (!user) {
        setAuthUser(null);
        setAuthState('signed_out');
        return;
      }
      setAuthUser(user);
      setAuthState('loading');
      const ok = await verifyIsParent(user);
      if (!ok) {
        setAuthState('denied');
        return;
      }
      const token = await user.getIdToken();
      const nextCfg: FirebaseConfig = {
        ...cfg,
        databaseUrl: FIREBASE_DB_URL,
        email: user.email ?? PRIMARY_PARENT_EMAIL,
        authToken: token,
      };
      setCfg(nextCfg);
      saveConfig(nextCfg);
      setAuthState('authorized');
    });
  }, []);

  const refresh = async (activeCfg = cfg) => {
    try {
      const data = await fetchDashboardData(activeCfg);
      setDevice(data.device);
      setApps(data.apps);
      setHistory(data.history);
      setSnapshot(data.snapshot);
      setTimeRequest(data.timeRequest);
      setIsDemo(data.isDemo);
      setStatusMsg(null);
      if (!data.isDemo) {
        const parents = await fetchAllowedParents(activeCfg);
        setAllowedParents(parents);
      }
    } catch (err) {
      setStatusMsg(err instanceof Error ? err.message : 'Sync failed');
    }
  };

  useEffect(() => {
    if (authState !== 'authorized') return;
    void refresh();
    const id = setInterval(() => void refresh(), 15_000);
    return () => clearInterval(id);
  }, [cfg, authState]);

  const totalSeconds = useMemo(() => apps.reduce((sum, a) => sum + a.duration_seconds, 0), [apps]);
  const dailyLimitSeconds = 4 * 3600;
  const pct = Math.min(1, totalSeconds / dailyLimitSeconds);

  const categoryTotals = useMemo(() => {
    const totals = { Study: 0, Browser: 0, Games: 0, Other: 0 };
    for (const a of apps) totals[appCategory(a.process_name)] += a.duration_seconds;
    return totals;
  }, [apps]);

  const filteredHistory = useMemo(() => {
    const q = search.trim().toLowerCase();
    if (!q) return history;
    return history.filter(
      (h) =>
        h.url.toLowerCase().includes(q) ||
        h.title.toLowerCase().includes(q) ||
        h.browser.toLowerCase().includes(q)
    );
  }, [history, search]);

  const toggleLock = async (lock: boolean) => {
    setBusyLock(true);
    try {
      const reason = lock ? 'Paused remotely from Parent App' : undefined;
      await sendRemoteCommand(cfg, lock ? 'LOCK' : 'UNLOCK', reason ? { reason } : undefined);
      setDevice((d) => (d ? { ...d, is_locked: lock, lock_reason: reason ?? null } : d));
      setStatusMsg(lock ? 'Lock command sent to laptop.' : 'Unlock command sent to laptop.');
    } catch (err) {
      setStatusMsg(err instanceof Error ? err.message : 'Failed to send command');
    } finally {
      setBusyLock(false);
    }
  };

  const requestSnapshot = async () => {
    try {
      await sendRemoteCommand(cfg, 'SNAPSHOT');
      setStatusMsg(isDemo ? 'Demo snapshot refreshed.' : 'Snapshot requested — laptop will upload in ~3s.');
      if (!isDemo) setTimeout(() => void refresh(), 4000);
    } catch (err) {
      setStatusMsg(err instanceof Error ? err.message : 'Failed to request snapshot');
    }
  };

  const grantExtraTime = async (minutes: number) => {
    try {
      await sendRemoteCommand(cfg, 'ADD_TIME', { minutes });
      await clearTimeRequest(cfg);
      setTimeRequest(null);
      setDevice((d) => (d ? { ...d, is_locked: false, lock_reason: null } : d));
      setStatusMsg(`Granted +${minutes} minutes to laptop.`);
    } catch (err) {
      setStatusMsg(err instanceof Error ? err.message : 'Failed to grant time');
    }
  };

  const currentApp = apps[0];
  const now = new Date();
  const remainingMins = Math.max(0, Math.round((dailyLimitSeconds - totalSeconds) / 60));

  const AuthBackdrop = () => (
    <div style={{ position: 'fixed', inset: 0, overflow: 'hidden', pointerEvents: 'none', zIndex: 0 }}>
      <div
        style={{
          position: 'absolute',
          top: '-18%',
          left: '-10%',
          width: 520,
          height: 520,
          borderRadius: '50%',
          background: 'radial-gradient(circle, color-mix(in srgb, var(--primary) 22%, transparent), transparent 70%)',
          filter: 'blur(40px)',
        }}
      />
      <div
        style={{
          position: 'absolute',
          bottom: '-20%',
          right: '-10%',
          width: 540,
          height: 540,
          borderRadius: '50%',
          background: 'radial-gradient(circle, color-mix(in srgb, var(--tertiary) 22%, transparent), transparent 70%)',
          filter: 'blur(44px)',
        }}
      />
      <Shape
        shape="cookie12"
        size={100}
        spin={4}
        style={{ position: 'absolute', top: '8%', left: '8%', width: 160, height: 160, color: 'var(--primary)', opacity: 0.08 }}
      />
      <Shape
        shape="flower"
        size={100}
        spin={-5}
        style={{ position: 'absolute', bottom: '10%', right: '9%', width: 200, height: 200, color: 'var(--tertiary)', opacity: 0.08 }}
      />
      <Shape
        shape="clover4"
        size={100}
        spin={3}
        style={{ position: 'absolute', top: '22%', right: '14%', width: 110, height: 110, color: 'var(--secondary)', opacity: 0.07 }}
      />
    </div>
  );

  if (authState === 'loading') {
    return (
      <div style={{ position: 'relative', display: 'grid', placeItems: 'center', minHeight: '100dvh', padding: 24 }}>
        <AuthBackdrop />
        <div style={{ position: 'relative', zIndex: 1, display: 'flex', flexDirection: 'column', alignItems: 'center', gap: 16 }}>
          <Loader size={56} />
          <span className="muted">Checking parent access...</span>
        </div>
      </div>
    );
  }

  if (authState === 'signed_out') {
    return (
      <div style={{ position: 'relative', display: 'grid', placeItems: 'center', minHeight: '100dvh', padding: 24 }}>
        <AuthBackdrop />
        <section
          className="card"
          style={{
            position: 'relative',
            zIndex: 1,
            maxWidth: 400,
            width: '100%',
            display: 'flex',
            flexDirection: 'column',
            alignItems: 'center',
            textAlign: 'center',
            gap: 14,
            padding: '36px 28px',
          }}
        >
          <div className="rail-logo" style={{ width: 60, height: 60, margin: 0 }}>
            <Shape shape="cookie9" size={100} spin={10} />
            <Icon n="shield_person" fill />
          </div>
          <div className="overline">GUARDIAN FAMILY CONTROL</div>
          <h1 className="display-sm" style={{ margin: 0 }}>Parent Sign In</h1>
          <p className="muted small" style={{ margin: '0 0 6px', lineHeight: 1.5, maxWidth: 300 }}>
            Sign in with your authorized Google account to view laptop activity and lock controls.
          </p>
          {authError && (
            <p className="err small" style={{ margin: 0 }}>{authError}</p>
          )}
          <button
            className="btn filled lg"
            style={{ width: '100%', marginTop: 6 }}
            onClick={async () => {
              setAuthError(null);
              try {
                await signInWithGoogle();
              } catch (err) {
                setAuthError(err instanceof Error ? err.message : 'Google Sign-In failed');
              }
            }}
          >
            <svg width="18" height="18" viewBox="0 0 24 24" aria-hidden="true">
              <path fill="currentColor" d="M21.35 11.1h-9.17v2.73h6.51c-.33 3.81-3.5 5.44-6.5 5.44C8.36 19.27 5 16.25 5 12c0-4.1 3.2-7.27 7.2-7.27 3.09 0 4.9 1.97 4.9 1.97L19 4.72S16.56 2 12.1 2C6.42 2 2.03 6.8 2.03 12c0 5.05 4.13 10 10.22 10 5.35 0 9.25-3.67 9.25-9.09 0-1.15-.15-1.81-.15-1.81Z" />
            </svg>
            Sign in with Google
          </button>
        </section>
      </div>
    );
  }

  if (authState === 'denied') {
    return (
      <div style={{ display: 'grid', placeItems: 'center', minHeight: '100dvh', padding: 24 }}>
        <section
          className="card"
          style={{
            maxWidth: 420,
            width: '100%',
            display: 'flex',
            flexDirection: 'column',
            alignItems: 'center',
            textAlign: 'center',
            gap: 12,
            padding: '36px 28px',
            background: 'var(--error-container)',
            color: 'var(--on-error-container)',
          }}
        >
          <Icon n="block" fill />
          <h1 className="headline" style={{ margin: 0 }}>Sorry, you are not in the parent sign-in</h1>
          <p style={{ opacity: 0.88, margin: '0 0 8px', fontSize: 14, lineHeight: 1.5 }}>
            <b>{authUser?.email ?? 'This account'}</b> is not authorized to access this family dashboard.
          </p>
          <button
            className="btn filled lg"
            style={{ width: '100%' }}
            onClick={() => void signOutParent()}
          >
            <Icon n="logout" />
            Sign out &amp; try another account
          </button>
        </section>
      </div>
    );
  }

  return (
    <div className="app">
      {/* Left Navigation Rail (exact Momentum .rail) */}
      <nav className="rail" aria-label="Main">
        <div className="rail-logo">
          <Shape shape="cookie9" size={100} spin={10} />
          <Icon n="bolt" fill />
        </div>

        <button
          className="fab rail-fab"
          onClick={() => void toggleLock(!device?.is_locked)}
          aria-label={device?.is_locked ? 'Unlock Laptop' : 'Lock Laptop'}
          title={device?.is_locked ? 'Unlock Laptop' : 'Lock Laptop'}
        >
          <Icon n={device?.is_locked ? 'lock_open' : 'lock'} />
        </button>

        {TABS.map((t) => (
          <button
            key={t.id}
            className={'nav-item' + (tab === t.id ? ' on' : '')}
            onClick={() => setTab(t.id)}
            aria-current={tab === t.id ? 'page' : undefined}
          >
            <span className="nav-ind">
              {tab === t.id && <span className="nav-pill" />}
              <Icon n={t.icon} fill={tab === t.id} />
            </span>
            <span className="nav-l">{t.label}</span>
          </button>
        ))}
      </nav>

      {/* Main Content (exact Momentum .main + .topbar) */}
      <div className="main">
        <header className="topbar">
          <div className="brand">
            <Shape shape="cookie9" size={100} spin={10} className="brand-shape" />
            <span>Guardian</span>
          </div>

          <button className="lvl-pill" onClick={() => setTab('timeline')} title="Daily screen time budget">
            <span className="lvl-n">{fmtDuration(totalSeconds)}</span>
            <WavyBar value={pct} height={10} className="lvl-bar" />
          </button>

          <button
            className={'dis-pill' + (device?.is_locked ? ' lo' : ' hi')}
            onClick={() => void toggleLock(!device?.is_locked)}
            title="Tap to toggle laptop lock"
          >
            <Icon n={device?.is_locked ? 'lock' : 'shield'} fill />
            <b>{device?.is_locked ? 'Locked' : 'Safe'}</b>
          </button>

          <button
            className={'sync-pill ' + (isDemo ? 'idle' : 'ok')}
            onClick={() => setShowSettings(true)}
            title={isDemo ? 'Demo Mode — tap to connect Supabase' : 'Synced with Supabase'}
          >
            <Icon n={isDemo ? 'cloud' : 'cloud_done'} fill />
            <span>{isDemo ? 'Demo' : 'Synced'}</span>
          </button>

          <button className="icon-btn" title="Settings" onClick={() => setShowSettings(true)}>
            <Icon n="settings" />
          </button>
        </header>

        {statusMsg && (
          <div className="card" style={{ padding: '10px 16px', marginBottom: 14 }}>
            <span className="small">{statusMsg}</span>
          </div>
        )}

        <main>
          {tab === 'today' && (
            <div className="view today">
              <header className="greet">
                <div>
                  <div className="overline">
                    {now.toLocaleDateString(undefined, { weekday: 'long', day: 'numeric', month: 'long' })} · {device?.device_name ?? 'KID-LAPTOP'}
                  </div>
                  <h1 className="display-sm">{greeting(now.getHours())}</h1>
                </div>
              </header>

              {timeRequest && (
                <div className="contest-banner">
                  <Icon n="more_time" fill />
                  <div>
                    <div className="cb-t">Requesting +{timeRequest.minutes} more minutes</div>
                    <div className="muted small">Sent from lock screen at {fmtTime(timeRequest.requestedAtUtc)}</div>
                  </div>
                  <div className="row">
                    <button className="btn filled sm" onClick={() => void grantExtraTime(timeRequest.minutes)}>
                      Approve +{timeRequest.minutes}m
                    </button>
                    <button
                      className="btn tonal sm"
                      onClick={async () => {
                        await clearTimeRequest(cfg);
                        setTimeRequest(null);
                      }}
                    >
                      Deny
                    </button>
                  </div>
                </div>
              )}

              <div className="cols side-first">
                {/* Side column first in DOM (mobile shows Now card first, desktop puts it right) */}
                <aside className="col-side" aria-label="Now and device status">
                  <section className={'now card' + (device?.is_locked ? '' : ' live')}>
                    <div className="now-top">
                      <span className={'badge' + (device?.is_locked ? ' err' : ' live')}>
                        <i className="dot" />
                        {device?.is_locked ? 'LOCKED' : 'NOW'}
                      </span>
                      <span className="muted">{fmtTime(device?.last_seen_utc ?? now.toISOString())}</span>
                    </div>
                    <h2 className="headline now-title">
                      {device?.is_locked ? 'Laptop is Locked' : (currentApp?.process_name ?? 'Idle')}
                    </h2>
                    <WavyBar value={pct} height={16} />
                    <div className="muted small">
                      {device?.is_locked
                        ? (device.lock_reason ?? 'Screen time paused by parent')
                        : (currentApp?.window_title ?? 'Waiting for activity')}
                    </div>
                    <div className="row wrap">
                      <button
                        className="btn filled lg"
                        disabled={busyLock}
                        onClick={() => void toggleLock(!device?.is_locked)}
                      >
                        <Icon n={device?.is_locked ? 'lock_open' : 'lock'} fill />
                        {device?.is_locked ? 'Unlock Laptop' : 'Lock Laptop'}
                      </button>
                      <button className="btn tonal lg" onClick={() => void grantExtraTime(15)}>
                        <Icon n="more_time" />
                        +15m
                      </button>
                      <button className="btn tonal lg" onClick={() => { setTab('screen'); void requestSnapshot(); }}>
                        <Icon n="screenshot_monitor" />
                        See Screen
                      </button>
                    </div>
                  </section>

                  <section className="combo card">
                    <div className="combo-badge">
                      <Shape shape="burst" size={100} spin={50} style={{ color: 'var(--tertiary)' }} />
                      <span>{history.length}</span>
                    </div>
                    <div className="grow">
                      <div className="combo-title">
                        Tamper-proof shield — <b>{history.length} URLs</b> preserved
                      </div>
                      <WavyBar value={1} color="var(--tertiary)" track="var(--tertiary-container)" />
                      <div className="muted small">
                        Browsing history stays saved here even if cleared on the laptop.
                      </div>
                    </div>
                  </section>

                  <section className="donow card" onClick={() => setTab('history')} style={{ cursor: 'pointer' }}>
                    <div className="donow-ic">
                      <Shape shape="flower" size={100} />
                      <Icon n="public" fill />
                    </div>
                    <div className="col">
                      <div className="overline">HISTORY AUDIT</div>
                      <div className="donow-t">Inspect {history.length} preserved websites</div>
                      <div className="muted small">Chrome, Edge &amp; Firefox</div>
                    </div>
                  </section>

                  <section className="work card">
                    <div className="work-top">
                      <div>
                        <div className="overline">SCREEN TIME TODAY</div>
                        <div className="work-n">{fmtDuration(totalSeconds)}</div>
                      </div>
                      <div className="work-ic">
                        <Shape shape="clover4" size={100} />
                        <Icon n="laptop_windows" fill />
                      </div>
                    </div>
                    <WavyBar value={pct} height={14} />
                    <div className="muted small">
                      <Icon n="flag" /> {fmtDuration(remainingMins * 60)} left of your 4h daily limit
                    </div>
                  </section>
                </aside>

                {/* Main Left Column */}
                <div className="col-main">
                  <section className="hero card">
                    <div className="hero-ring">
                      <Shape shape={pct >= 1 ? 'burst' : pct > 0.5 ? 'cookie9' : 'cookie6'} size={100} spin={8} className="hero-blob" />
                      <div className="hero-ring-svg">
                        <WavyRing
                          value={pct}
                          size={220}
                          stroke={13}
                          amp={4}
                          waves={12}
                          track="color-mix(in srgb, var(--on-primary-container) 14%, transparent)"
                          color="var(--primary)"
                        />
                      </div>
                      <div className="hero-center">
                        <div className="hero-pct">{Math.round(pct * 100)}<small>%</small></div>
                        <div className="hero-sub">{fmtDuration(totalSeconds)} / 4h</div>
                      </div>
                    </div>

                    <div className="hero-info">
                      <h2 className="headline">
                        {remainingMins > 0 ? (
                          <>{fmtDuration(remainingMins * 60)} left in <span className="hl">daily budget</span></>
                        ) : (
                          <>Daily limit <span className="hl">reached</span></>
                        )}
                      </h2>
                      <div className="stat-chips">
                        <div className="stat-chip lit">
                          <Icon n="apps" fill />
                          <b>{apps.length}</b>
                          <span>app sessions</span>
                        </div>
                        <div className="stat-chip">
                          <Icon n="public" fill />
                          <b>{history.length}</b>
                          <span>sites saved</span>
                        </div>
                        <div className="stat-chip">
                          <Icon n={device?.is_locked ? 'lock' : 'verified_user'} fill />
                          <span>{device?.is_locked ? 'Locked' : 'Protected'}</span>
                        </div>
                      </div>
                    </div>
                  </section>

                  <section className="card timeline">
                    <div className="card-head">
                      <h3 className="title"><Icon n="view_timeline" fill /> App Activity</h3>
                      <button className="btn text sm" onClick={() => setTab('timeline')}>
                        <Icon n="insights" /> Timeline
                      </button>
                    </div>
                    <ul className="tl">
                      {apps.map((a, idx) => {
                        const cat = appCategory(a.process_name);
                        const tone = cat === 'Study' ? 'primary' : cat === 'Browser' ? 'tertiary' : 'secondary';
                        const isTop = idx === 0 && !device?.is_locked;
                        return (
                          <li key={a.id} className={'task ' + (isTop ? 'live' : 'done')}>
                            <div className="task-time">
                              <b>{fmtTime(a.started_at_utc)}</b>
                              <span>{fmtTime(a.ended_at_utc)}</span>
                            </div>
                            <div className="check" style={{ color: `var(--${tone}-container)` }}>
                              <Shape shape={isTop ? 'cookie9' : 'square'} size={100} fill={isTop ? 'var(--primary)' : 'currentColor'} />
                              <span className="check-cat" style={{ color: isTop ? 'var(--on-primary)' : `var(--on-${tone}-container)` }}>
                                <Icon n={cat === 'Browser' ? 'public' : cat === 'Games' ? 'sports_esports' : 'terminal'} />
                              </span>
                            </div>
                            <div className="task-body">
                              <div className="task-title">{a.window_title || a.process_name}</div>
                              <div className="task-meta">
                                <b>{fmtDuration(a.duration_seconds)}</b>
                                <span>·</span>
                                <span>{a.process_name}</span>
                                <span>·</span>
                                <span>{cat}</span>
                                {isTop && <span className="badge live sm"><i className="dot" />now</span>}
                              </div>
                            </div>
                          </li>
                        );
                      })}
                    </ul>
                  </section>
                </div>
              </div>
            </div>
          )}

          {tab === 'screen' && (
            <div className="view">
              <header className="greet">
                <div>
                  <div className="overline">LIVE SCREEN SNAPSHOT</div>
                  <h1 className="display-sm">What he is seeing</h1>
                </div>
              </header>
              <section className="card">
                <div className="card-head">
                  <h3 className="title">
                    <Icon n="screenshot_monitor" fill />
                    {snapshot ? `${snapshot.activeProcess} · ${fmtTime(snapshot.capturedAtUtc)}` : 'No snapshot yet'}
                  </h3>
                  <button className="btn filled sm" onClick={() => void requestSnapshot()}>
                    <Icon n="photo_camera" fill /> Capture Now
                  </button>
                </div>
                {snapshot ? (
                  <img
                    src={
                      snapshot.imageBase64.startsWith('svg:')
                        ? `data:image/svg+xml;base64,${snapshot.imageBase64.slice(4)}`
                        : `data:image/jpeg;base64,${snapshot.imageBase64}`
                    }
                    alt="Child laptop screen"
                    style={{ width: '100%', borderRadius: 18, border: '1px solid var(--outline-variant)' }}
                  />
                ) : (
                  <p className="muted">Tap &ldquo;Capture Now&rdquo; to request a fresh screen snapshot from the laptop.</p>
                )}
              </section>
            </div>
          )}

          {tab === 'apps' && (
            <div className="view">
              <header className="greet">
                <div>
                  <div className="overline">APPLICATIONS</div>
                  <h1 className="display-sm">What he used</h1>
                </div>
              </header>
              <section className="card timeline">
                <ul className="tl">
                  {apps.map((a) => (
                    <li key={a.id} className="task">
                      <div className="task-time">
                        <b>{fmtTime(a.started_at_utc)}</b>
                        <span>{fmtTime(a.ended_at_utc)}</span>
                      </div>
                      <div className="check" style={{ color: 'var(--primary-container)' }}>
                        <Shape shape="cookie6" size={100} fill="currentColor" />
                        <span className="check-cat" style={{ color: 'var(--on-primary-container)' }}>
                          <Icon n={appCategory(a.process_name) === 'Games' ? 'sports_esports' : 'deployed_code'} />
                        </span>
                      </div>
                      <div className="task-body">
                        <div className="task-title">{a.process_name}</div>
                        <div className="task-meta">
                          <b>{fmtDuration(a.duration_seconds)}</b>
                          <span>·</span>
                          <span>{a.window_title || 'Active window'}</span>
                        </div>
                      </div>
                    </li>
                  ))}
                </ul>
              </section>
            </div>
          )}

          {tab === 'history' && (
            <div className="view">
              <header className="greet">
                <div>
                  <div className="overline">PRESERVED BROWSING LOG</div>
                  <h1 className="display-sm">Browsing History</h1>
                </div>
              </header>
              <div style={{ marginBottom: 14 }}>
                <input
                  className="cf-input"
                  style={{ width: '100%' }}
                  placeholder="Search URL, title, or browser (Chrome / Edge / Firefox)..."
                  value={search}
                  onChange={(e) => setSearch(e.target.value)}
                />
              </div>
              <section className="card timeline">
                <ul className="tl">
                  {filteredHistory.map((h) => (
                    <li key={h.id} className="task">
                      <div className="task-time">
                        <b>{fmtTime(h.visited_at_utc)}</b>
                        <span>{h.browser}</span>
                      </div>
                      <div className="check" style={{ color: 'var(--tertiary-container)' }}>
                        <Shape shape="circle" size={100} fill="currentColor" />
                        <span className="check-cat" style={{ color: 'var(--on-tertiary-container)' }}>
                          <Icon n="public" />
                        </span>
                      </div>
                      <div className="task-body">
                        <div className="task-title">{h.title || h.url}</div>
                        <div className="task-meta">
                          <span>{h.url}</span>
                          <span className="chip mini tert">{h.source === 'extension' ? 'Live' : 'Synced'}</span>
                        </div>
                      </div>
                    </li>
                  ))}
                </ul>
              </section>
            </div>
          )}

          {tab === 'timeline' && (
            <div className="view tm">
              <header className="greet">
                <div>
                  <div className="overline">PROGRESS</div>
                  <h1 className="display-sm">What he actually did</h1>
                </div>
              </header>

              <div className="seg tm-seg3">
                <button className="seg-b" onClick={() => setTab('apps')}>Apps</button>
                <button className="seg-b" onClick={() => setTab('history')}>History</button>
                <button className="seg-b on">Timeline</button>
              </div>

              <section className="card">
                <div className="tm-kpis">
                  <div className="tm-kpi tm-k1">
                    <b>{fmtDuration(totalSeconds)}</b>
                    <span>total screen</span>
                  </div>
                  <div className="tm-kpi">
                    <b>{fmtDuration(categoryTotals.Study)}</b>
                    <span>study</span>
                  </div>
                  <div className="tm-kpi">
                    <b>{fmtDuration(categoryTotals.Browser)}</b>
                    <span>browser</span>
                  </div>
                  <div className="tm-kpi">
                    <b>{fmtDuration(categoryTotals.Games)}</b>
                    <span>games</span>
                  </div>
                  <div className="tm-kpi">
                    <b>{history.length}</b>
                    <span>sites saved</span>
                  </div>
                </div>

                <div className="tm-cats" style={{ marginTop: 14 }}>
                  <div className="tm-catbar">
                    <i style={{ flex: Math.max(1, categoryTotals.Study), background: 'var(--primary)' }} />
                    <i style={{ flex: Math.max(1, categoryTotals.Browser), background: 'var(--tertiary)' }} />
                    <i style={{ flex: Math.max(1, categoryTotals.Games), background: 'var(--secondary)' }} />
                  </div>
                  <div className="legend">
                    <span><i style={{ background: 'var(--primary)' }} /> Study <b>{fmtDuration(categoryTotals.Study)}</b></span>
                    <span><i style={{ background: 'var(--tertiary)' }} /> Browser <b>{fmtDuration(categoryTotals.Browser)}</b></span>
                    <span><i style={{ background: 'var(--secondary)' }} /> Games <b>{fmtDuration(categoryTotals.Games)}</b></span>
                  </div>
                </div>
              </section>

              <section className="card timeline">
                <ul className="tl">
                  {apps.map((a) => {
                    const cat = appCategory(a.process_name);
                    const tone = cat === 'Study' ? 'primary' : cat === 'Browser' ? 'tertiary' : 'secondary';
                    return (
                      <li key={a.id} className="task">
                        <div className="task-time">
                          <b>{fmtTime(a.started_at_utc)}</b>
                          <span>{fmtTime(a.ended_at_utc)}</span>
                        </div>
                        <div className="task-body" style={{ background: `var(--${tone}-container)`, color: `var(--on-${tone}-container)`, padding: '10px 14px', borderRadius: 12 }}>
                          <div className="task-title">{a.window_title || a.process_name}</div>
                          <div className="task-meta" style={{ color: 'inherit', opacity: 0.82 }}>
                            {fmtTime(a.started_at_utc)}–{fmtTime(a.ended_at_utc)} · {fmtDuration(a.duration_seconds)}
                          </div>
                        </div>
                      </li>
                    );
                  })}
                </ul>
              </section>
            </div>
          )}
        </main>
      </div>

      {/* Mobile Bottom Nav (exact Momentum .navbar) */}
      <nav className="navbar" aria-label="Main">
        {TABS.map((t) => (
          <button
            key={t.id}
            className={'nav-item' + (tab === t.id ? ' on' : '')}
            onClick={() => setTab(t.id)}
          >
            <span className="nav-ind">
              {tab === t.id && <span className="nav-pill" />}
              <Icon n={t.icon} fill={tab === t.id} />
            </span>
            <span className="nav-l">{t.label}</span>
          </button>
        ))}
      </nav>

      {/* Settings Modal */}
      {showSettings && (
        <div className="scrim open" onClick={() => setShowSettings(false)}>
          <div className="sheet open" onClick={(e) => e.stopPropagation()} style={{ maxWidth: 460, margin: 'auto', borderRadius: 28, padding: 24, maxHeight: '90dvh', overflowY: 'auto' }}>
            <h3 className="title" style={{ marginTop: 0 }}>Parent Account &amp; Device</h3>
            <p className="muted small">
              Signed in as <b>{authUser?.email ?? cfg.email}</b>
            </p>
            <div style={{ display: 'flex', flexDirection: 'column', gap: 10, marginBottom: 16 }}>
              <input
                className="cf-input"
                placeholder="Device ID (e.g. KID-LAPTOP)"
                value={cfg.deviceId}
                onChange={(e) => setCfg({ ...cfg, deviceId: e.target.value })}
              />
            </div>

            <div className="row" style={{ marginBottom: 18 }}>
              <button
                className="btn filled lg"
                onClick={async () => {
                  saveConfig(cfg);
                  setShowSettings(false);
                  await refresh(cfg);
                }}
              >
                Save Device
              </button>
              <button
                className="btn tonal lg"
                onClick={async () => {
                  setShowSettings(false);
                  await signOutParent();
                }}
              >
                Sign Out
              </button>
            </div>

            <div style={{ borderTop: '1px solid var(--outline-variant)', paddingTop: 14 }}>
              <h4 className="title" style={{ fontSize: 14, margin: '0 0 8px' }}>Authorized Parent Emails</h4>
              <div style={{ display: 'flex', flexDirection: 'column', gap: 6, marginBottom: 10 }}>
                {allowedParents.map((em) => (
                  <div key={em} className="row" style={{ justifyContent: 'space-between', padding: '6px 10px', borderRadius: 10, background: 'var(--surface-container)' }}>
                    <span className="small">{em}</span>
                    {em === 'akilsudhagar7@gmail.com' ? (
                      <span className="chip mini on">Primary</span>
                    ) : (
                      <button
                        className="btn text sm"
                        onClick={async () => {
                          if (isConfigured(cfg)) await removeAllowedParent(cfg, em);
                          setAllowedParents((prev) => prev.filter((x) => x !== em));
                        }}
                      >
                        Remove
                      </button>
                    )}
                  </div>
                ))}
              </div>
              <div className="row">
                <input
                  className="cf-input"
                  style={{ flex: 1 }}
                  placeholder="Add another parent email..."
                  value={newParentEmail}
                  onChange={(e) => setNewParentEmail(e.target.value)}
                />
                <button
                  className="btn tonal sm"
                  onClick={async () => {
                    const email = newParentEmail.trim().toLowerCase();
                    if (!email || !email.includes('@')) return;
                    try {
                      if (isConfigured(cfg)) await addAllowedParent(cfg, email);
                      if (!allowedParents.includes(email)) {
                        setAllowedParents((prev) => [...prev, email]);
                      }
                      setNewParentEmail('');
                    } catch (err) {
                      setStatusMsg(err instanceof Error ? err.message : 'Could not add email');
                    }
                  }}
                >
                  Add
                </button>
              </div>
            </div>
          </div>
        </div>
      )}
    </div>
  );
}
