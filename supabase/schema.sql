-- Supabase Free Tier Schema for Parental Control App
-- Run this in your Supabase SQL Editor.

create extension if not exists "pgcrypto";

-- 1. Registered child laptops
create table if not exists public.devices (
    id text primary key,
    parent_user_id uuid not null references auth.users(id) on delete cascade,
    device_name text not null,
    is_locked boolean not null default false,
    lock_reason text,
    last_seen_utc timestamptz not null default now(),
    created_at_utc timestamptz not null default now()
);

-- 2. App usage sessions
create table if not exists public.app_usage_logs (
    id bigserial primary key,
    device_id text not null references public.devices(id) on delete cascade,
    process_name text not null,
    window_title text not null,
    started_at_utc timestamptz not null,
    ended_at_utc timestamptz not null,
    duration_seconds integer not null check (duration_seconds >= 0),
    created_at_utc timestamptz not null default now()
);
create index if not exists idx_app_usage_device_time
    on public.app_usage_logs(device_id, started_at_utc desc);

-- 3. Tamper-proof browsing history (remains even if cleared on laptop)
create table if not exists public.browsing_history (
    id bigserial primary key,
    device_id text not null references public.devices(id) on delete cascade,
    browser text not null,
    url text not null,
    title text not null,
    visited_at_utc timestamptz not null,
    source text not null default 'history_sync',
    created_at_utc timestamptz not null default now()
);
create index if not exists idx_browsing_history_device_time
    on public.browsing_history(device_id, visited_at_utc desc);

-- 4. Remote commands (LOCK, UNLOCK, SCREENSHOT, LIVE_START, LIVE_STOP)
create table if not exists public.device_commands (
    id uuid primary key default gen_random_uuid(),
    device_id text not null references public.devices(id) on delete cascade,
    command_type text not null,
    payload_json jsonb,
    created_at_utc timestamptz not null default now(),
    executed_at_utc timestamptz
);
create index if not exists idx_device_commands_pending
    on public.device_commands(device_id, created_at_utc)
    where executed_at_utc is null;

-- 5. Enable Row-Level Security (Parent-only access)
alter table public.devices enable row level security;
alter table public.app_usage_logs enable row level security;
alter table public.browsing_history enable row level security;
alter table public.device_commands enable row level security;

create policy "Parent manages own devices"
    on public.devices for all
    using (auth.uid() = parent_user_id)
    with check (auth.uid() = parent_user_id);

create policy "Parent reads/writes own device app logs"
    on public.app_usage_logs for all
    using (exists (
        select 1 from public.devices d
        where d.id = device_id and d.parent_user_id = auth.uid()
    ))
    with check (exists (
        select 1 from public.devices d
        where d.id = device_id and d.parent_user_id = auth.uid()
    ));

create policy "Parent reads/writes own device browsing history"
    on public.browsing_history for all
    using (exists (
        select 1 from public.devices d
        where d.id = device_id and d.parent_user_id = auth.uid()
    ))
    with check (exists (
        select 1 from public.devices d
        where d.id = device_id and d.parent_user_id = auth.uid()
    ));

create policy "Parent manages own device commands"
    on public.device_commands for all
    using (exists (
        select 1 from public.devices d
        where d.id = device_id and d.parent_user_id = auth.uid()
    ))
    with check (exists (
        select 1 from public.devices d
        where d.id = device_id and d.parent_user_id = auth.uid()
    ));

-- 6. Enable Realtime for instant Lock/Unlock
alter publication supabase_realtime add table public.devices;
alter publication supabase_realtime add table public.device_commands;
