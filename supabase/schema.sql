-- Skärmtidstimer – databas i Supabase
-- Klistra in hela filen i Supabase: SQL Editor → New query → Run.
-- Filen kan köras flera gånger (den skapar bara det som saknas och uppdaterar funktionerna).
--
-- Säkerhetsmodell
--   * Föräldern loggar in i telefonappen (Supabase Auth). Radnivåskydd (RLS) gör att
--     en förälder bara ser och ändrar sina egna barn.
--   * Datorerna loggar inte in. De anropar bara device_pair och device_sync med en
--     egen slumpad nyckel (bara en SHA-256-hash av nyckeln sparas här). Nyckeln räcker
--     till att rapportera tid och läsa reglerna för det barn datorn är kopplad till.
--   * Rapporterad tid kan bara öka (greatest), så en dator kan inte "ta tillbaka" tid.

create extension if not exists pgcrypto with schema extensions;

-- ---------------------------------------------------------------- Tabeller

create table if not exists public.children (
  id              uuid primary key default gen_random_uuid(),
  owner           uuid not null default auth.uid() references auth.users(id) on delete cascade,
  name            text not null check (char_length(name) between 1 and 40),
  weekday_minutes int  not null default 60  check (weekday_minutes between 0 and 1440),
  weekend_minutes int  not null default 120 check (weekend_minutes between 0 and 1440),
  created_at      timestamptz not null default now()
);

create table if not exists public.devices (
  id         uuid primary key default gen_random_uuid(),
  child_id   uuid not null references public.children(id) on delete cascade,
  name       text not null default 'Dator' check (char_length(name) between 1 and 60),
  token_hash text not null unique,
  last_seen  timestamptz,
  created_at timestamptz not null default now()
);

create table if not exists public.pairing_codes (
  code       text primary key,
  child_id   uuid not null references public.children(id) on delete cascade,
  expires_at timestamptz not null
);

-- Sekunder aktiv tid per dator och dag (datorns lokala datum).
create table if not exists public.daily_usage (
  device_id  uuid not null references public.devices(id) on delete cascade,
  child_id   uuid not null references public.children(id) on delete cascade,
  day        date not null,
  seconds    int  not null default 0 check (seconds between 0 and 86400),
  updated_at timestamptz not null default now(),
  primary key (device_id, day)
);

-- Förälderns ändringar för en viss dag: extra minuter och "lås nu".
create table if not exists public.day_overrides (
  child_id      uuid not null references public.children(id) on delete cascade,
  day           date not null,
  extra_minutes int  not null default 0 check (extra_minutes between -1440 and 1440),
  locked        boolean not null default false,
  changed_at    timestamptz not null default now(),
  primary key (child_id, day)
);

create index if not exists daily_usage_child_day on public.daily_usage (child_id, day);
create index if not exists devices_child on public.devices (child_id);

-- ---------------------------------------------------------------- Radnivåskydd

alter table public.children      enable row level security;
alter table public.devices       enable row level security;
alter table public.pairing_codes enable row level security;
alter table public.daily_usage   enable row level security;
alter table public.day_overrides enable row level security;

-- Ingen åtkomst alls utan inloggning (datorerna går via funktionerna nedan).
revoke all on public.children, public.devices, public.pairing_codes, public.daily_usage, public.day_overrides from anon;

drop policy if exists children_own on public.children;
create policy children_own on public.children for all to authenticated
  using (owner = auth.uid()) with check (owner = auth.uid());

drop policy if exists devices_read on public.devices;
create policy devices_read on public.devices for select to authenticated
  using (exists (select 1 from public.children c where c.id = child_id and c.owner = auth.uid()));
drop policy if exists devices_rename on public.devices;
create policy devices_rename on public.devices for update to authenticated
  using (exists (select 1 from public.children c where c.id = child_id and c.owner = auth.uid()))
  with check (exists (select 1 from public.children c where c.id = child_id and c.owner = auth.uid()));
drop policy if exists devices_remove on public.devices;
create policy devices_remove on public.devices for delete to authenticated
  using (exists (select 1 from public.children c where c.id = child_id and c.owner = auth.uid()));

drop policy if exists usage_read on public.daily_usage;
create policy usage_read on public.daily_usage for select to authenticated
  using (exists (select 1 from public.children c where c.id = child_id and c.owner = auth.uid()));

drop policy if exists overrides_read on public.day_overrides;
create policy overrides_read on public.day_overrides for select to authenticated
  using (exists (select 1 from public.children c where c.id = child_id and c.owner = auth.uid()));

-- Uttryckliga rättigheter för inloggade föräldrar (nyare Supabase-projekt ger inga automatiskt).
-- Radnivåskyddet ovan avgör sedan vilka rader var och en ser.
grant usage on schema public to anon, authenticated;
grant select, insert, update, delete on public.children to authenticated;
grant select, delete on public.devices to authenticated;
grant select on public.daily_usage, public.day_overrides to authenticated;

-- Kopplingskoder läses aldrig direkt (ingen policy = ingen åtkomst).
-- Inloggade får inte skapa enheter, användning eller ändringar direkt – bara via funktionerna.
revoke insert on public.devices, public.daily_usage, public.day_overrides, public.pairing_codes from authenticated;
revoke update on public.daily_usage, public.day_overrides, public.pairing_codes from authenticated;
-- Datorer: föräldern får bara byta namn (inte nyckeln eller barnet).
revoke update on public.devices from authenticated;
grant update (name) on public.devices to authenticated;
-- TRUNCATE går förbi radnivåskyddet – ingen behöver det.
revoke truncate, references, trigger on public.children, public.devices, public.pairing_codes,
  public.daily_usage, public.day_overrides from anon, authenticated;

-- ---------------------------------------------------------------- Hjälpfunktioner

create or replace function public._assert_owner(p_child uuid)
returns void language plpgsql stable security definer set search_path = '' as $$
begin
  if auth.uid() is null or not exists (
       select 1 from public.children where id = p_child and owner = auth.uid()) then
    raise exception 'Barnet finns inte' using errcode = 'P0002';
  end if;
end $$;

-- ---------------------------------------------------------------- Förälderns funktioner

-- Skapar en kopplingskod (8 tecken, giltig i 15 minuter) för att koppla en dator till barnet.
create or replace function public.create_pairing_code(p_child uuid)
returns json language plpgsql volatile security definer set search_path = '' as $$
declare
  alphabet constant text := 'ABCDEFGHJKLMNPQRSTUVWXYZ23456789';
  bytes bytea;
  v_code text := '';
  i int;
begin
  perform public._assert_owner(p_child);
  delete from public.pairing_codes where expires_at < now() or child_id = p_child;
  bytes := extensions.gen_random_bytes(8);
  for i in 0..7 loop
    v_code := v_code || substr(alphabet, (get_byte(bytes, i) % 32) + 1, 1);
  end loop;
  insert into public.pairing_codes (code, child_id, expires_at)
    values (v_code, p_child, now() + interval '15 minutes');
  return json_build_object('code', substr(v_code, 1, 4) || '-' || substr(v_code, 5, 4),
                           'expires_at', now() + interval '15 minutes');
end $$;

-- Ge (eller ta bort, med negativt värde) extra minuter för en dag. Häver "lås nu".
create or replace function public.add_extra_time(p_child uuid, p_day date, p_minutes int)
returns void language plpgsql volatile security definer set search_path = '' as $$
begin
  perform public._assert_owner(p_child);
  if p_minutes is null or p_minutes not between -1440 and 1440 then
    raise exception 'Ogiltigt antal minuter';
  end if;
  insert into public.day_overrides as o (child_id, day, extra_minutes, locked, changed_at)
    values (p_child, p_day, p_minutes, false, now())
  on conflict (child_id, day) do update
    set extra_minutes = greatest(-1440, least(1440, o.extra_minutes + excluded.extra_minutes)),
        locked = false,
        changed_at = now();
end $$;

-- Lås nu (true) eller lås upp (false) för en dag.
create or replace function public.set_locked(p_child uuid, p_day date, p_locked boolean)
returns void language plpgsql volatile security definer set search_path = '' as $$
begin
  perform public._assert_owner(p_child);
  insert into public.day_overrides as o (child_id, day, locked, changed_at)
    values (p_child, p_day, p_locked, now())
  on conflict (child_id, day) do update set locked = excluded.locked, changed_at = now();
end $$;

-- ---------------------------------------------------------------- Datorernas funktioner

-- Kopplar en dator med en kod från telefonappen. Returnerar datorns nyckel (visas bara en gång).
create or replace function public.device_pair(p_code text, p_name text)
returns json language plpgsql volatile security definer set search_path = '' as $$
declare
  v_code  text := upper(regexp_replace(coalesce(p_code, ''), '[^A-Za-z0-9]', '', 'g'));
  v_child uuid;
  v_token text;
  v_id    uuid;
  v_name  text;
begin
  select child_id into v_child from public.pairing_codes
    where code = v_code and expires_at > now();
  if v_child is null then
    perform pg_sleep(1); -- gör gissning av koder långsam
    raise exception 'Koden är fel eller har gått ut' using errcode = 'P0002';
  end if;
  delete from public.pairing_codes where code = v_code;

  v_token := encode(extensions.gen_random_bytes(32), 'hex');
  insert into public.devices (child_id, name, token_hash)
    values (v_child, coalesce(nullif(left(trim(p_name), 60), ''), 'Dator'),
            encode(extensions.digest(v_token, 'sha256'), 'hex'))
    returning id into v_id;
  select name into v_name from public.children where id = v_child;
  return json_build_object('device_id', v_id, 'token', v_token, 'child_name', v_name);
end $$;

-- Rapporterar datorns aktiva sekunder för dagen och hämtar regler och dagens ändringar.
create or replace function public.device_sync(p_token text, p_day date, p_seconds int)
returns json language plpgsql volatile security definer set search_path = '' as $$
declare
  v_dev   public.devices%rowtype;
  v_child public.children%rowtype;
  v_ov    public.day_overrides%rowtype;
  v_today date := (now() at time zone 'Europe/Stockholm')::date;
  v_mine  int;
  v_total int;
begin
  select * into v_dev from public.devices
    where token_hash = encode(extensions.digest(coalesce(p_token, ''), 'sha256'), 'hex');
  if not found then
    raise exception 'Datorn är inte kopplad' using errcode = 'P0002';
  end if;
  if p_day is null or p_day not between v_today - 1 and v_today + 1 then
    raise exception 'Fel datum på datorn';
  end if;

  insert into public.daily_usage as u (device_id, child_id, day, seconds, updated_at)
    values (v_dev.id, v_dev.child_id, p_day, greatest(0, least(86400, coalesce(p_seconds, 0))), now())
  on conflict (device_id, day) do update
    set seconds = greatest(u.seconds, excluded.seconds), updated_at = now()
  returning seconds into v_mine;

  update public.devices set last_seen = now() where id = v_dev.id;

  select * into v_child from public.children where id = v_dev.child_id;
  select * into v_ov from public.day_overrides where child_id = v_dev.child_id and day = p_day;
  select coalesce(sum(seconds), 0) into v_total from public.daily_usage
    where child_id = v_dev.child_id and day = p_day;

  return json_build_object(
    'child_name',      v_child.name,
    'weekday_minutes', v_child.weekday_minutes,
    'weekend_minutes', v_child.weekend_minutes,
    'day',             p_day,
    'extra_minutes',   coalesce(v_ov.extra_minutes, 0),
    'locked',          coalesce(v_ov.locked, false),
    'changed_at',      v_ov.changed_at,
    'used_seconds',    v_total,
    'my_seconds',      v_mine,
    'server_time',     now());
end $$;

-- ---------------------------------------------------------------- Behörigheter för funktionerna

revoke execute on function public._assert_owner(uuid) from public, anon, authenticated;
revoke execute on function public.create_pairing_code(uuid) from public, anon;
revoke execute on function public.add_extra_time(uuid, date, int) from public, anon;
revoke execute on function public.set_locked(uuid, date, boolean) from public, anon;
revoke execute on function public.device_pair(text, text) from public;
revoke execute on function public.device_sync(text, date, int) from public;

grant execute on function public.create_pairing_code(uuid) to authenticated;
grant execute on function public.add_extra_time(uuid, date, int) to authenticated;
grant execute on function public.set_locked(uuid, date, boolean) to authenticated;
grant execute on function public.device_pair(text, text) to anon, authenticated;
grant execute on function public.device_sync(text, date, int) to anon, authenticated;
