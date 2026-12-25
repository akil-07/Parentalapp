export interface DeviceInfo {
  id: string;
  device_name: string;
  is_locked: boolean;
  lock_reason: string | null;
  last_seen_utc: string;
  daily_limit_minutes?: number;
}

export interface AppUsageLog {
  id: number | string;
  device_id: string;
  process_name: string;
  window_title: string;
  started_at_utc: string;
  ended_at_utc: string;
  duration_seconds: number;
}

export interface BrowsingHistoryEntry {
  id: number | string;
  device_id: string;
  browser: string;
  url: string;
  title: string;
  visited_at_utc: string;
  source: string;
}

export interface ScreenSnapshot {
  imageBase64: string;
  activeProcess: string;
  capturedAtUtc: string;
}

export interface TimeRequest {
  requestedAtUtc: string;
  minutes: number;
  status: string;
}

export interface FirebaseConfig {
  databaseUrl: string;
  apiKey: string;
  email: string;
  authToken: string;
  deviceId: string;
}
