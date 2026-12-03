create table if not exists public.profiles (
    id uuid primary key references auth.users (id) on delete cascade,
    username text not null,
    about text not null default '',
    avatar_path text,
    role_tag text not null default 'Player',
    created_at timestamptz not null default now(),
    updated_at timestamptz not null default now(),
    constraint profiles_username_length check (
        char_length(username) between 3 and 24
        and username = btrim(username)
        and username !~ '[[:cntrl:]]'
        and username ~ '^[[:alnum:] ._-]{3,24}$'
    ),
    constraint profiles_role_tag check (role_tag in ('Player', 'Admin')),
    constraint profiles_about_length check (char_length(about) <= 280)
);

create unique index if not exists profiles_username_ci_unique
    on public.profiles (lower(username));

alter table public.profiles enable row level security;
revoke all on public.profiles from anon, authenticated;
grant select on public.profiles to anon, authenticated;
grant update (username, about, avatar_path) on public.profiles to authenticated;

drop policy if exists "Profiles are publicly readable" on public.profiles;
create policy "Profiles are publicly readable"
    on public.profiles for select
    using (true);

drop policy if exists "Users can update their own profile" on public.profiles;
create policy "Users can update their own profile"
    on public.profiles for update to authenticated
    using (id = auth.uid())
    with check (id = auth.uid());

create or replace function public.set_profile_updated_at()
returns trigger
language plpgsql
set search_path = public, pg_temp
as $$
begin
    new.updated_at = now();
    return new;
end;
$$;

drop trigger if exists profiles_set_updated_at on public.profiles;
create trigger profiles_set_updated_at
    before update on public.profiles
    for each row execute function public.set_profile_updated_at();

create or replace function public.create_profile_for_new_user()
returns trigger
language plpgsql
security definer
set search_path = public, pg_temp
as $$
declare
    requested_username text;
begin
    requested_username := nullif(btrim(new.raw_user_meta_data ->> 'username'), '');
    if requested_username is null then
        requested_username := 'Player_' || left(replace(new.id::text, '-', ''), 16);
    end if;

    insert into public.profiles (id, username, role_tag)
    values (new.id, requested_username, 'Player');
    return new;
end;
$$;

drop trigger if exists auth_user_created_profile on auth.users;
create trigger auth_user_created_profile
    after insert on auth.users
    for each row execute function public.create_profile_for_new_user();

with existing_users as (
    select
        users.id,
        coalesce(
            nullif(btrim(users.raw_user_meta_data ->> 'username'), ''),
            'Player_' || left(replace(users.id::text, '-', ''), 16)
        ) as requested_username
    from auth.users as users
),
ranked_users as (
    select
        id,
        requested_username,
        row_number() over (
            partition by lower(requested_username)
            order by id
        ) as username_rank
    from existing_users
)
insert into public.profiles (id, username, role_tag)
select
    id,
    case
        when username_rank = 1
            and char_length(requested_username) between 3 and 24
            and requested_username = btrim(requested_username)
            and requested_username !~ '[[:cntrl:]]'
            and requested_username ~ '^[[:alnum:] ._-]{3,24}$'
            then requested_username
        else 'Player_' || left(replace(id::text, '-', ''), 16)
    end,
    'Player'
from ranked_users
on conflict (id) do nothing;

create table if not exists public.app_owners (
    user_id uuid primary key references auth.users (id) on delete cascade,
    created_at timestamptz not null default now()
);

alter table public.app_owners enable row level security;
revoke all on public.app_owners from anon, authenticated;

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

create or replace function public.set_profile_role(target_user_id uuid, new_role text)
returns void
language plpgsql
security definer
set search_path = public, pg_temp
as $$
begin
    if not public.is_app_owner() then
        raise exception 'Only the application owner can change profile roles.';
    end if;

    if new_role not in ('Player', 'Admin') then
        raise exception 'Unsupported profile role.';
    end if;

    if not exists (select 1 from public.profiles where id = target_user_id) then
        raise exception 'Profile not found.';
    end if;

    if new_role = 'Player'
        and exists (select 1 from public.app_owners where user_id = target_user_id) then
        raise exception 'The application owner cannot be demoted.';
    end if;

    update public.profiles
    set role_tag = new_role
    where id = target_user_id;

end;
$$;

revoke all on function public.set_profile_role(uuid, text) from public, anon;
grant execute on function public.set_profile_role(uuid, text) to authenticated;

insert into storage.buckets (id, name, public, file_size_limit, allowed_mime_types)
values (
    'profile-avatars',
    'profile-avatars',
    true,
    2097152,
    array['image/jpeg', 'image/png', 'image/webp']
)
on conflict (id) do update
set public = excluded.public,
    file_size_limit = excluded.file_size_limit,
    allowed_mime_types = excluded.allowed_mime_types;

drop policy if exists "Users can upload their own profile avatar" on storage.objects;
create policy "Users can upload their own profile avatar"
    on storage.objects for insert to authenticated
    with check (
        bucket_id = 'profile-avatars'
        and (storage.foldername(name))[1] = auth.uid()::text
    );

drop policy if exists "Users can view their own profile avatar objects" on storage.objects;
create policy "Users can view their own profile avatar objects"
    on storage.objects for select to authenticated
    using (
        bucket_id = 'profile-avatars'
        and (storage.foldername(name))[1] = auth.uid()::text
    );

drop policy if exists "Users can update their own profile avatar" on storage.objects;
create policy "Users can update their own profile avatar"
    on storage.objects for update to authenticated
    using (
        bucket_id = 'profile-avatars'
        and (storage.foldername(name))[1] = auth.uid()::text
    )
    with check (
        bucket_id = 'profile-avatars'
        and (storage.foldername(name))[1] = auth.uid()::text
    );

drop policy if exists "Users can delete their own profile avatar" on storage.objects;
create policy "Users can delete their own profile avatar"
    on storage.objects for delete to authenticated
    using (
        bucket_id = 'profile-avatars'
        and (storage.foldername(name))[1] = auth.uid()::text
    );

-- After running this setup and creating the owner account, replace the email
-- and run these statements once in the Supabase SQL Editor:
-- insert into public.app_owners (user_id)
-- select id from auth.users where lower(email) = lower('YOUR_LOGIN_EMAIL')
-- on conflict (user_id) do nothing;
-- update public.profiles
-- set role_tag = 'Admin'
-- where id in (select user_id from public.app_owners);
--
-- To enable creator editing and secure script moderation, also run
-- supabase_store_security_setup.sql after the store_scripts table exists.
