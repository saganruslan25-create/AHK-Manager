-- Run after supabase_profile_setup.sql and after public.store_scripts exists.
-- Client users can submit scripts, but approval, verification, edits, and deletes
-- are enforced by authenticated server-side functions and row-level security.
-- Deploy supabase/functions/verify-admin-email-otp before enabling admin sign-in.
-- Add ahkmanager-auth://auth/callback to Authentication URL Configuration > Redirect URLs.
do $$
begin
    if to_regclass('public.store_scripts') is null then
        raise exception 'public.store_scripts does not exist. Create the store table before applying this migration.';
    end if;
    if to_regclass('public.profiles') is null then
        raise exception 'public.profiles does not exist. Run supabase_profile_setup.sql first.';
    end if;
    if to_regclass('public.app_owners') is null then
        raise exception 'public.app_owners does not exist. Run supabase_profile_setup.sql first.';
    end if;
end;
$$;

create table if not exists public.admin_verified_sessions (
    session_id uuid primary key,
    user_id uuid not null references auth.users (id) on delete cascade,
    expires_at timestamptz not null,
    created_at timestamptz not null default now()
);

alter table public.admin_verified_sessions enable row level security;
revoke all on public.admin_verified_sessions from public, anon, authenticated;
grant all on public.admin_verified_sessions to service_role;
create index if not exists admin_verified_sessions_expires_at_idx
    on public.admin_verified_sessions (expires_at);

alter table public.store_scripts
    add column if not exists updated_at timestamptz not null default now();

create or replace function public.has_email_otp_session()
returns boolean
language sql
stable
security definer
set search_path = public, pg_temp
as $$
    select coalesce(auth.jwt() -> 'amr', '[]'::jsonb)
        @> '[{"method": "otp"}]'::jsonb
       and exists (
           select 1
           from public.admin_verified_sessions
           where session_id = (auth.jwt() ->> 'session_id')::uuid
             and user_id = auth.uid()
             and expires_at > now()
       );
$$;

revoke all on function public.has_email_otp_session() from public, anon;
grant execute on function public.has_email_otp_session() to authenticated;

create or replace function public.is_app_owner()
returns boolean
language sql
stable
security definer
set search_path = public, pg_temp
as $$
    select exists (
        select 1
        from public.app_owners
        where user_id = auth.uid()
    ) and public.has_email_otp_session();
$$;

revoke all on function public.is_app_owner() from public, anon;
grant execute on function public.is_app_owner() to authenticated;

create or replace function public.is_store_admin()
returns boolean
language sql
stable
security definer
set search_path = public, pg_temp
as $$
    select exists (
        select 1
        from public.profiles
        where id = auth.uid()
          and role_tag = 'Admin'
    ) and public.has_email_otp_session();
$$;

revoke all on function public.is_store_admin() from public;
grant execute on function public.is_store_admin() to anon, authenticated;

create or replace function public.set_store_script_updated_at()
returns trigger
language plpgsql
set search_path = public, pg_temp
as $$
begin
    new.updated_at := now();
    return new;
end;
$$;

drop trigger if exists store_scripts_set_updated_at on public.store_scripts;
create trigger store_scripts_set_updated_at
    before update on public.store_scripts
    for each row execute function public.set_store_script_updated_at();

create or replace function public.enforce_store_script_submission()
returns trigger
language plpgsql
set search_path = public, pg_temp
as $$
begin
    if auth.uid() is not null then
        new.owner_id := auth.uid();
        new.category := 'hotkeys';
        new.moderation_status := 'pending';
        new.is_verified := false;
        new.updated_at := now();
    end if;
    return new;
end;
$$;

drop trigger if exists store_scripts_enforce_submission on public.store_scripts;
create trigger store_scripts_enforce_submission
    before insert on public.store_scripts
    for each row execute function public.enforce_store_script_submission();

create or replace function public.update_own_store_script(
    target_script_id uuid,
    new_name text,
    new_description text,
    new_code text,
    new_ahk_version text
)
returns void
language plpgsql
security definer
set search_path = public, pg_temp
as $$
begin
    if auth.uid() is null then
        raise exception 'Authentication is required.';
    end if;
    if new_name is null or char_length(btrim(new_name)) not between 1 and 100 then
        raise exception 'Script name must contain 1 to 100 characters.';
    end if;
    if new_description is null or char_length(new_description) > 2000 then
        raise exception 'Script description must not exceed 2000 characters.';
    end if;
    if new_code is null or char_length(btrim(new_code)) = 0
        or octet_length(convert_to(new_code, 'UTF8')) > 262144 then
        raise exception 'Script code must be non-empty and no larger than 256 KiB.';
    end if;
    if new_ahk_version is null or new_ahk_version not in ('v1', 'v2') then
        raise exception 'Unsupported AutoHotkey version.';
    end if;

    update public.store_scripts
    set name = btrim(new_name),
        description = btrim(new_description),
        code = new_code,
        ahk_version = new_ahk_version,
        moderation_status = 'pending',
        is_verified = false
    where id = target_script_id
      and owner_id = auth.uid();

    if not found then
        raise exception 'Script not found or not owned by the current account.';
    end if;
end;
$$;

create or replace function public.moderate_store_script(
    target_script_id uuid,
    new_status text,
    mark_verified boolean default false
)
returns void
language plpgsql
security definer
set search_path = public, pg_temp
as $$
begin
    if not public.is_store_admin() then
        raise exception 'Only store administrators can moderate scripts.';
    end if;
    if new_status is null or new_status not in ('approved', 'rejected') then
        raise exception 'Unsupported moderation action.';
    end if;
    if mark_verified is null then
        raise exception 'Verification choice is required.';
    end if;
    if new_status <> 'approved' and mark_verified then
        raise exception 'Only an approved script can be verified.';
    end if;

    update public.store_scripts
    set moderation_status = new_status,
        is_verified = mark_verified
    where id = target_script_id
      and moderation_status = 'pending';

    if not found then
        raise exception 'Pending script not found.';
    end if;
end;
$$;

create or replace function public.delete_store_script(target_script_id uuid)
returns void
language plpgsql
security definer
set search_path = public, pg_temp
as $$
begin
    if auth.uid() is null then
        raise exception 'Authentication is required.';
    end if;

    delete from public.store_scripts
    where id = target_script_id
      and (owner_id = auth.uid() or public.is_store_admin());

    if not found then
        raise exception 'Script not found or permission denied.';
    end if;
end;
$$;

revoke all on function public.update_own_store_script(uuid, text, text, text, text) from public, anon;
revoke all on function public.moderate_store_script(uuid, text, boolean) from public, anon;
revoke all on function public.delete_store_script(uuid) from public, anon;
grant execute on function public.update_own_store_script(uuid, text, text, text, text) to authenticated;
grant execute on function public.moderate_store_script(uuid, text, boolean) to authenticated;
grant execute on function public.delete_store_script(uuid) to authenticated;

alter table public.store_scripts enable row level security;
revoke all on public.store_scripts from public, anon, authenticated;

create table if not exists public.store_notifications (
    id uuid primary key default gen_random_uuid(),
    user_id uuid not null references auth.users (id) on delete cascade,
    notification_type text not null check (
        notification_type in ('script_approved', 'script_rejected', 'script_removed')
    ),
    script_id uuid references public.store_scripts (id) on delete set null,
    script_name text not null,
    created_at timestamptz not null default now(),
    read_at timestamptz
);

alter table public.store_notifications enable row level security;
revoke all on public.store_notifications from public, anon, authenticated;
grant select on public.store_notifications to authenticated;
create index if not exists store_notifications_user_created_at_idx
    on public.store_notifications (user_id, created_at desc);
create index if not exists store_notifications_unread_idx
    on public.store_notifications (user_id)
    where read_at is null;

drop policy if exists "Users read their own store notifications"
    on public.store_notifications;
create policy "Users read their own store notifications"
    on public.store_notifications for select to authenticated
    using (user_id = auth.uid());

create or replace function public.notify_store_script_moderation()
returns trigger
language plpgsql
security definer
set search_path = public, pg_temp
as $$
begin
    if old.moderation_status = 'pending'
        and new.moderation_status in ('approved', 'rejected') then
        insert into public.store_notifications (
            user_id,
            notification_type,
            script_id,
            script_name
        )
        values (
            old.owner_id,
            case new.moderation_status
                when 'approved' then 'script_approved'
                else 'script_rejected'
            end,
            new.id,
            new.name
        );
    end if;
    return new;
end;
$$;

revoke all on function public.notify_store_script_moderation() from public, anon, authenticated;
drop trigger if exists store_scripts_notify_moderation on public.store_scripts;
create trigger store_scripts_notify_moderation
    after update of moderation_status on public.store_scripts
    for each row execute function public.notify_store_script_moderation();

create or replace function public.notify_store_script_removal()
returns trigger
language plpgsql
security definer
set search_path = public, pg_temp
as $$
begin
    if old.owner_id is distinct from auth.uid() then
        insert into public.store_notifications (
            user_id,
            notification_type,
            script_name
        )
        values (
            old.owner_id,
            'script_removed',
            old.name
        );
    end if;
    return old;
end;
$$;

revoke all on function public.notify_store_script_removal() from public, anon, authenticated;
drop trigger if exists store_scripts_notify_removal on public.store_scripts;
create trigger store_scripts_notify_removal
    before delete on public.store_scripts
    for each row execute function public.notify_store_script_removal();

create or replace function public.mark_store_notifications_read()
returns void
language plpgsql
security definer
set search_path = public, pg_temp
as $$
begin
    if auth.uid() is null then
        raise exception 'Authentication is required.';
    end if;

    update public.store_notifications
    set read_at = now()
    where user_id = auth.uid()
      and read_at is null;
end;
$$;

revoke all on function public.mark_store_notifications_read() from public, anon;
grant execute on function public.mark_store_notifications_read() to authenticated;

do $$
declare
    existing_column_grant record;
begin
    for existing_column_grant in
        select distinct grantee, privilege_type, column_name
        from information_schema.column_privileges
        where table_schema = 'public'
          and table_name = 'store_scripts'
          and grantee in ('PUBLIC', 'anon', 'authenticated')
          and privilege_type in ('INSERT', 'UPDATE')
    loop
        if existing_column_grant.grantee = 'PUBLIC' then
            execute format(
                'revoke %s (%I) on table public.store_scripts from PUBLIC',
                existing_column_grant.privilege_type,
                existing_column_grant.column_name
            );
        else
            execute format(
                'revoke %s (%I) on table public.store_scripts from %I',
                existing_column_grant.privilege_type,
                existing_column_grant.column_name,
                existing_column_grant.grantee
            );
        end if;
    end loop;
end;
$$;

grant select on public.store_scripts to anon, authenticated;
grant insert (owner_id, name, description, code, ahk_version)
    on public.store_scripts to authenticated;

do $$
declare
    existing_policy record;
begin
    for existing_policy in
        select policyname
        from pg_policies
        where schemaname = 'public'
          and tablename = 'store_scripts'
    loop
        execute format('drop policy if exists %I on public.store_scripts', existing_policy.policyname);
    end loop;
end;
$$;

create policy "Store scripts visible to readers"
    on public.store_scripts for select to anon, authenticated
    using (
        moderation_status = 'approved'
        or (
            auth.uid() is not null
            and (owner_id = auth.uid() or public.is_store_admin())
        )
    );

create policy "Users submit scripts for review"
    on public.store_scripts for insert to authenticated
    with check (
        owner_id = auth.uid()
        and moderation_status = 'pending'
        and is_verified = false
    );

create table if not exists public.player_presence (
    user_id uuid primary key references auth.users (id) on delete cascade,
    activity text not null check (
        activity in (
            'library', 'settings', 'store', 'profile', 'account', 'templates',
            'publishing', 'scripts', 'notifications', 'moderation', 'admin'
        )
    ),
    last_seen_at timestamptz not null default now()
);

alter table public.player_presence enable row level security;
revoke all on public.player_presence from public, anon, authenticated;
grant select on public.player_presence to authenticated;

drop policy if exists "Signed-in users can view player presence"
    on public.player_presence;
create policy "Signed-in users can view player presence"
    on public.player_presence for select to authenticated
    using (auth.uid() is not null);

create or replace function public.set_my_presence(new_activity text)
returns void
language plpgsql
security definer
set search_path = public, pg_temp
as $$
begin
    if auth.uid() is null then
        raise exception 'Authentication is required.';
    end if;
    if new_activity is null or new_activity not in (
        'library', 'settings', 'store', 'profile', 'account', 'templates',
        'publishing', 'scripts', 'notifications', 'moderation', 'admin'
    ) then
        raise exception 'Unsupported activity.';
    end if;

    insert into public.player_presence (user_id, activity, last_seen_at)
    values (auth.uid(), new_activity, now())
    on conflict (user_id) do update
    set activity = excluded.activity,
        last_seen_at = excluded.last_seen_at;
end;
$$;

create or replace function public.clear_my_presence()
returns void
language plpgsql
security definer
set search_path = public, pg_temp
as $$
begin
    if auth.uid() is null then
        raise exception 'Authentication is required.';
    end if;
    delete from public.player_presence where user_id = auth.uid();
end;
$$;

revoke all on function public.set_my_presence(text) from public, anon;
revoke all on function public.clear_my_presence() from public, anon;
grant execute on function public.set_my_presence(text) to authenticated;
grant execute on function public.clear_my_presence() to authenticated;

notify pgrst, 'reload schema';
