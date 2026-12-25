import type {
  AppUsageLog,
  BrowsingHistoryEntry,
  DeviceInfo,
  FirebaseConfig,
  ScreenSnapshot,
  TimeRequest,
} from './types';

const CONFIG_KEY = 'guardian_firebase_config_v1';

export function loadConfig(): FirebaseConfig {
  try {
    const raw = localStorage.getItem(CONFIG_KEY);
    if (raw) return JSON.parse(raw) as FirebaseConfig;
  } catch {
    // ignore storage parse failure
  }
  return {
    databaseUrl: import.meta.env.VITE_FIREBASE_DB_URL ?? 'https://my-kids-208c7-default-rtdb.asia-southeast1.firebasedatabase.app',
    apiKey: import.meta.env.VITE_FIREBASE_API_KEY ?? 'AIzaSyB72nXahsyGCXuJWMMpC6H_W1qVGtZL7Iw',
    email: 'akilsudhagar7@gmail.com',
    authToken: import.meta.env.VITE_FIREBASE_AUTH_TOKEN ?? '',
    deviceId: 'KID-LAPTOP',
  };
}

export function saveConfig(cfg: FirebaseConfig): void {
  localStorage.setItem(CONFIG_KEY, JSON.stringify(cfg));
}

export function isConfigured(cfg: FirebaseConfig): boolean {
  return Boolean(cfg.databaseUrl.trim() && cfg.authToken.trim() && cfg.deviceId.trim());
}

function buildUrl(cfg: FirebaseConfig, path: string): string {
  const base = cfg.databaseUrl.trim().replace(/\/+$/, '');
  const clean = path.replace(/^\/+/, '');
  const auth = cfg.authToken.trim()
    ? `?auth=${encodeURIComponent(cfg.authToken.trim())}`
    : '';
  return `${base}/${clean}.json${auth}`;
}

export async function signInWithFirebaseEmail(
  apiKey: string,
  email: string,
  password: string
): Promise<{ idToken: string; email: string }> {
  const res = await fetch(
    `https://identitytoolkit.googleapis.com/v1/accounts:signInWithPassword?key=${encodeURIComponent(apiKey.trim())}`,
    {
      method: 'POST',
      headers: { 'Content-Type': 'application/json' },
      body: JSON.stringify({ email: email.trim(), password, returnSecureToken: true }),
    }
  );
  const data = (await res.json()) as any;
  if (!res.ok) {
    throw new Error(data?.error?.message ?? 'Firebase sign-in failed');
  }
  return { idToken: data.idToken, email: data.email };
}

export function encodeEmailKey(email: string): string {
  return email.trim().toLowerCase().replace(/\./g, ',');
}

export function decodeEmailKey(key: string): string {
  return key.replace(/,/g, '.');
}

export async function fetchAllowedParents(cfg: FirebaseConfig): Promise<string[]> {
  if (!isConfigured(cfg)) return ['akilsudhagar7@gmail.com'];
  const res = await fetch(buildUrl(cfg, 'allowedParents'));
  if (!res.ok) return ['akilsudhagar7@gmail.com'];
  const raw = (await res.json()) as Record<string, boolean> | null;
  const list = Object.entries(raw ?? {})
    .filter(([, allowed]) => allowed === true)
    .map(([k]) => decodeEmailKey(k));
  if (!list.includes('akilsudhagar7@gmail.com')) {
    list.unshift('akilsudhagar7@gmail.com');
  }
  return list;
}

export async function addAllowedParent(cfg: FirebaseConfig, email: string): Promise<void> {
  if (!isConfigured(cfg)) return;
  const key = encodeEmailKey(email);
  const res = await fetch(buildUrl(cfg, `allowedParents/${encodeURIComponent(key)}`), {
    method: 'PUT',
    headers: { 'Content-Type': 'application/json' },
    body: JSON.stringify(true),
  });
  if (!res.ok) throw new Error(`Failed to add parent email (${res.status})`);
}

export async function removeAllowedParent(cfg: FirebaseConfig, email: string): Promise<void> {
  if (!isConfigured(cfg)) return;
  const clean = email.trim().toLowerCase();
  if (clean === 'akilsudhagar7@gmail.com') return;
  const key = encodeEmailKey(clean);
  const res = await fetch(buildUrl(cfg, `allowedParents/${encodeURIComponent(key)}`), {
    method: 'DELETE',
  });
  if (!res.ok) throw new Error(`Failed to remove parent email (${res.status})`);
}

export async function fetchDashboardData(cfg: FirebaseConfig): Promise<{
  device: DeviceInfo;
  apps: AppUsageLog[];
  history: BrowsingHistoryEntry[];
  snapshot: ScreenSnapshot | null;
  timeRequest: TimeRequest | null;
  isDemo: boolean;
}> {
  if (!isConfigured(cfg)) {
    return { ...DEMO_DATA, timeRequest: null, isDemo: true };
  }

  const devId = encodeURIComponent(cfg.deviceId.trim());
  const res = await fetch(buildUrl(cfg, `devices/${devId}`));
  if (!res.ok) {
    throw new Error(`Firebase error (${res.status}). Check your Database URL and rules.`);
  }

  const raw = (await res.json()) as Record<string, any> | null;
  const status = raw?.status ?? {};

  const device: DeviceInfo = {
    id: status.id ?? cfg.deviceId,
    device_name: status.deviceName ?? cfg.deviceId,
    is_locked: Boolean(status.isLocked),
    lock_reason: status.lockReason ?? null,
    last_seen_utc: status.lastSeenUtc ?? new Date().toISOString(),
    daily_limit_minutes: status.dailyLimitMinutes ?? 240,
  };

  const apps: AppUsageLog[] = Object.entries(raw?.appUsage ?? {})
    .map(([key, v]: [string, any]) => ({
      id: key,
      device_id: v.deviceId ?? cfg.deviceId,
      process_name: v.processName ?? 'Unknown',
      window_title: v.windowTitle ?? '',
      started_at_utc: v.startedAtUtc ?? new Date().toISOString(),
      ended_at_utc: v.endedAtUtc ?? new Date().toISOString(),
      duration_seconds: Number(v.durationSeconds ?? 0),
    }))
    .sort((a, b) => b.started_at_utc.localeCompare(a.started_at_utc));

  const history: BrowsingHistoryEntry[] = Object.entries(raw?.browsingHistory ?? {})
    .map(([key, v]: [string, any]) => ({
      id: key,
      device_id: v.deviceId ?? cfg.deviceId,
      browser: v.browser ?? 'Browser',
      url: v.url ?? '',
      title: v.title ?? '',
      visited_at_utc: v.visitedAtUtc ?? new Date().toISOString(),
      source: v.source ?? 'history_sync',
    }))
    .sort((a, b) => b.visited_at_utc.localeCompare(a.visited_at_utc));

  const snap = raw?.latestSnapshot
    ? {
        imageBase64: raw.latestSnapshot.imageBase64 ?? '',
        activeProcess: raw.latestSnapshot.activeProcess ?? 'Desktop',
        capturedAtUtc: raw.latestSnapshot.capturedAtUtc ?? new Date().toISOString(),
      }
    : null;

  const timeRequest: TimeRequest | null = raw?.timeRequest?.status === 'pending'
    ? {
        requestedAtUtc: raw.timeRequest.requestedAtUtc ?? new Date().toISOString(),
        minutes: Number(raw.timeRequest.minutes ?? 15),
        status: 'pending',
      }
    : null;

  return { device, apps, history, snapshot: snap, timeRequest, isDemo: false };
}

export async function clearTimeRequest(cfg: FirebaseConfig): Promise<void> {
  if (!isConfigured(cfg)) return;
  const devId = encodeURIComponent(cfg.deviceId.trim());
  await fetch(buildUrl(cfg, `devices/${devId}/timeRequest`), { method: 'DELETE' });
}

export async function sendRemoteCommand(
  cfg: FirebaseConfig,
  commandType: 'LOCK' | 'UNLOCK' | 'SNAPSHOT' | 'ADD_TIME',
  payload?: Record<string, unknown>
): Promise<void> {
  if (!isConfigured(cfg)) return;

  const devId = encodeURIComponent(cfg.deviceId.trim());
  const res = await fetch(buildUrl(cfg, `devices/${devId}/commands`), {
    method: 'POST',
    headers: { 'Content-Type': 'application/json' },
    body: JSON.stringify({
      commandType,
      payloadJson: payload ?? null,
      createdAtUtc: new Date().toISOString(),
      executedAtUtc: null,
    }),
  });

  if (!res.ok) {
    throw new Error(`Failed to send ${commandType} command (${res.status})`);
  }
}

const now = Date.now();
const minsAgo = (m: number) => new Date(now - m * 60_000).toISOString();

// Lightweight SVG demo screenshot encoded as data URI for Demo Mode preview
const DEMO_SCREEN_SVG = btoa(
  `<svg xmlns="http://www.w3.org/2000/svg" width="800" height="450" viewBox="0 0 800 450">
    <rect width="800" height="450" fill="#18181b"/>
    <rect x="24" y="24" width="752" height="36" rx="8" fill="#27272a"/>
    <circle cx="48" cy="42" r="6" fill="#ef4444"/><circle cx="68" cy="42" r="6" fill="#f59e0b"/><circle cx="88" cy="42" r="6" fill="#22c55e"/>
    <text x="116" y="47" fill="#e4e4e7" font-family="sans-serif" font-size="14">math_homework.py - Visual Studio Code</text>
    <rect x="24" y="76" width="180" height="340" rx="10" fill="#202024"/>
    <rect x="220" y="76" width="556" height="340" rx="10" fill="#111115"/>
    <text x="248" y="120" fill="#89e8c5" font-family="monospace" font-size="16">def solve_quadratic(a, b, c):</text>
    <text x="268" y="150" fill="#a1a1aa" font-family="monospace" font-size="15">discriminant = b**2 - 4*a*c</text>
    <text x="268" y="180" fill="#a1a1aa" font-family="monospace" font-size="15">return (-b + discriminant**0.5) / (2*a)</text>
  </svg>`
);

const DEMO_DATA: {
  device: DeviceInfo;
  apps: AppUsageLog[];
  history: BrowsingHistoryEntry[];
  snapshot: ScreenSnapshot;
} = {
  device: {
    id: 'KID-LAPTOP',
    device_name: "Alex's Laptop (8 GB)",
    is_locked: false,
    lock_reason: null,
    last_seen_utc: new Date().toISOString(),
    daily_limit_minutes: 240,
  },
  apps: [
    { id: 1, device_id: 'KID-LAPTOP', process_name: 'Code', window_title: 'math_homework.py - VS Code', started_at_utc: minsAgo(25), ended_at_utc: minsAgo(2), duration_seconds: 1380 },
    { id: 2, device_id: 'KID-LAPTOP', process_name: 'chrome', window_title: 'Khan Academy — Algebra Basics', started_at_utc: minsAgo(70), ended_at_utc: minsAgo(25), duration_seconds: 2700 },
    { id: 3, device_id: 'KID-LAPTOP', process_name: 'javaw', window_title: 'Minecraft 1.21 — Survival', started_at_utc: minsAgo(115), ended_at_utc: minsAgo(70), duration_seconds: 2700 },
    { id: 4, device_id: 'KID-LAPTOP', process_name: 'Discord', window_title: '#study-group - Discord', started_at_utc: minsAgo(135), ended_at_utc: minsAgo(115), duration_seconds: 1200 },
  ],
  history: [
    { id: 1, device_id: 'KID-LAPTOP', browser: 'Chrome', url: 'https://www.khanacademy.org/math/algebra', title: 'Algebra 1 | Khan Academy', visited_at_utc: minsAgo(28), source: 'extension' },
    { id: 2, device_id: 'KID-LAPTOP', browser: 'Chrome', url: 'https://www.youtube.com/watch?v=dQw4w9WgXcQ', title: 'Quadratic Equations Explained - YouTube', visited_at_utc: minsAgo(45), source: 'extension' },
    { id: 3, device_id: 'KID-LAPTOP', browser: 'Edge', url: 'https://scratch.mit.edu/projects/104219', title: 'Physics Simulator - Scratch', visited_at_utc: minsAgo(85), source: 'history_sync' },
    { id: 4, device_id: 'KID-LAPTOP', browser: 'Chrome', url: 'https://en.wikipedia.org/wiki/Solar_System', title: 'Solar System - Wikipedia', visited_at_utc: minsAgo(110), source: 'history_sync' },
  ],
  snapshot: {
    imageBase64: `svg:${DEMO_SCREEN_SVG}`,
    activeProcess: 'Code',
    capturedAtUtc: minsAgo(1),
  },
};
