-- NxtTask: the Supabase schema the app's sync code expects.
--
-- Written from the code (IdeaSplit.Shared/Sync/SyncModels.cs, SupabaseSync.cs, SupabaseAuth.cs and
-- wwwroot/realtime.js), not dumped from the live project. Compare it with the live database
-- (e.g. `supabase db diff`) before applying it anywhere that already has data.
--
-- Sync rules the schema has to support:
--   * Rows are upserted with `on_conflict=id`, so `id` is the primary key and the client sends it.
--   * Deletions are soft: rows are PATCHed to `deleted = true` so other devices hear about them.
--   * Downloads filter and page on `updated_at` and `id`.
--   * Every column the client sends must exist (SyncRowTests checks the client side of this).

-- Projects ---------------------------------------------------------------------------------------

create table if not exists public.projects (
    id             uuid        primary key,
    user_id        uuid        not null default auth.uid() references auth.users (id) on delete cascade,
    title          text        not null default '',
    original_idea  text        not null default '',
    is_pinned      boolean     not null default false,
    is_archived    boolean     not null default false,
    schedule_type  integer     not null default 0,   -- 0 = DayWeek, 1 = ProjectDeadline
    schedule_date  date,
    created_at     timestamptz not null default now(),
    updated_at     timestamptz not null default now(),
    deleted        boolean     not null default false
);

create index if not exists projects_user_updated_idx on public.projects (user_id, updated_at);

-- Tasks ------------------------------------------------------------------------------------------

-- The client uploads projects before tasks, and parent tasks before sub-tasks, so these references hold.
create table if not exists public.tasks (
    id              uuid        primary key,
    user_id         uuid        not null default auth.uid() references auth.users (id) on delete cascade,
    project_id      uuid        not null references public.projects (id) on delete cascade,
    parent_task_id  uuid        references public.tasks (id) on delete cascade,
    title           text        not null default '',
    project_name    text,
    is_done         boolean     not null default false,
    sort_order      integer     not null default 0,
    updated_at      timestamptz not null default now(),
    deleted         boolean     not null default false
);

create index if not exists tasks_user_updated_idx on public.tasks (user_id, updated_at);
create index if not exists tasks_project_idx on public.tasks (project_id);
create index if not exists tasks_parent_idx on public.tasks (parent_task_id);

-- Routines (repeating tasks) ---------------------------------------------------------------------
-- Optional for the app: without this table routines stay on the device and sync carries on.

create table if not exists public.routines (
    id                 uuid        primary key,
    user_id            uuid        not null default auth.uid() references auth.users (id) on delete cascade,
    title              text        not null default '',
    project_name       text,
    days               integer     not null default 0,   -- bit (int)DayOfWeek set, Sunday = bit 0
    generated_through  date,
    updated_at         timestamptz not null default now(),
    deleted            boolean     not null default false
);

create index if not exists routines_user_updated_idx on public.routines (user_id, updated_at);

-- Row-level security: each user sees and changes only their own rows -----------------------------

alter table public.projects enable row level security;
alter table public.tasks    enable row level security;
alter table public.routines enable row level security;

-- projects
drop policy if exists "projects_select_own" on public.projects;
drop policy if exists "projects_insert_own" on public.projects;
drop policy if exists "projects_update_own" on public.projects;
drop policy if exists "projects_delete_own" on public.projects;
create policy "projects_select_own" on public.projects for select to authenticated using (user_id = auth.uid());
create policy "projects_insert_own" on public.projects for insert to authenticated with check (user_id = auth.uid());
create policy "projects_update_own" on public.projects for update to authenticated using (user_id = auth.uid()) with check (user_id = auth.uid());
create policy "projects_delete_own" on public.projects for delete to authenticated using (user_id = auth.uid());

-- tasks
drop policy if exists "tasks_select_own" on public.tasks;
drop policy if exists "tasks_insert_own" on public.tasks;
drop policy if exists "tasks_update_own" on public.tasks;
drop policy if exists "tasks_delete_own" on public.tasks;
create policy "tasks_select_own" on public.tasks for select to authenticated using (user_id = auth.uid());
create policy "tasks_insert_own" on public.tasks for insert to authenticated with check (user_id = auth.uid());
create policy "tasks_update_own" on public.tasks for update to authenticated using (user_id = auth.uid()) with check (user_id = auth.uid());
create policy "tasks_delete_own" on public.tasks for delete to authenticated using (user_id = auth.uid());

-- routines
drop policy if exists "routines_select_own" on public.routines;
drop policy if exists "routines_insert_own" on public.routines;
drop policy if exists "routines_update_own" on public.routines;
drop policy if exists "routines_delete_own" on public.routines;
create policy "routines_select_own" on public.routines for select to authenticated using (user_id = auth.uid());
create policy "routines_insert_own" on public.routines for insert to authenticated with check (user_id = auth.uid());
create policy "routines_update_own" on public.routines for update to authenticated using (user_id = auth.uid()) with check (user_id = auth.uid());
create policy "routines_delete_own" on public.routines for delete to authenticated using (user_id = auth.uid());

-- Account deletion (Settings > Account) ----------------------------------------------------------
-- Called as POST /rest/v1/rpc/delete_my_account. Deleting the auth user removes every row above
-- through the `on delete cascade` references.

create or replace function public.delete_my_account()
returns void
language plpgsql
security definer
set search_path = ''
as $$
begin
    if auth.uid() is null then
        raise exception 'not signed in';
    end if;
    delete from auth.users where id = auth.uid();
end;
$$;

revoke all on function public.delete_my_account() from public, anon;
grant execute on function public.delete_my_account() to authenticated;

-- Realtime (wwwroot/realtime.js) -----------------------------------------------------------------
-- Other devices hear about changes through the supabase_realtime publication; RLS limits the events
-- to the user's own rows.

do $$
declare
    t text;
begin
    foreach t in array array['projects', 'tasks', 'routines'] loop
        if exists (select 1 from pg_publication where pubname = 'supabase_realtime')
           and not exists (select 1 from pg_publication_tables
                           where pubname = 'supabase_realtime' and schemaname = 'public' and tablename = t) then
            execute format('alter publication supabase_realtime add table public.%I', t);
        end if;
    end loop;
end;
$$;
