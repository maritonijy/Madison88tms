-- Separate storage for unfinished Employee forms.
-- Run this in the Supabase SQL Editor. The migration is additive and keeps
-- unclassified legacy rows in validation_drafts rather than deleting data.

begin;

create table if not exists public.employee_drafts (
    user_id uuid primary key references auth.users (id) on delete cascade,
    form_data jsonb not null check (jsonb_typeof(form_data) = 'object'),
    updated_at timestamptz not null default now()
);

alter table public.employee_drafts enable row level security;

drop policy if exists "Users can read their own employee draft" on public.employee_drafts;
create policy "Users can read their own employee draft"
    on public.employee_drafts for select to authenticated
    using (auth.uid() = user_id);

drop policy if exists "Users can insert their own employee draft" on public.employee_drafts;
create policy "Users can insert their own employee draft"
    on public.employee_drafts for insert to authenticated
    with check (auth.uid() = user_id);

drop policy if exists "Users can update their own employee draft" on public.employee_drafts;
create policy "Users can update their own employee draft"
    on public.employee_drafts for update to authenticated
    using (auth.uid() = user_id)
    with check (auth.uid() = user_id);

drop policy if exists "Users can delete their own employee draft" on public.employee_drafts;
create policy "Users can delete their own employee draft"
    on public.employee_drafts for delete to authenticated
    using (auth.uid() = user_id);

grant select, insert, update, delete on public.employee_drafts to authenticated;

-- Move legacy drafts only when the account role is known to be Employee.
-- Existing employee_drafts rows are retained if this script is run again.
with employee_accounts as (
    select id as user_id
    from auth.users
    where lower(coalesce(raw_app_meta_data->>'account_type', '')) = 'employee'
    union
    select user_id
    from public.user_signups
    where lower(coalesce(role, '')) = 'employee'
)
insert into public.employee_drafts (user_id, form_data, updated_at)
select draft.user_id, draft.form_data, draft.updated_at
from public.validation_drafts draft
join employee_accounts employee on employee.user_id = draft.user_id
on conflict (user_id) do update
set form_data = excluded.form_data,
    updated_at = excluded.updated_at
where excluded.updated_at > public.employee_drafts.updated_at;

-- Remove only rows successfully copied for known Employee accounts. Rows with
-- no reliable role information stay in validation_drafts and remain readable
-- through the application's legacy fallback.
with employee_accounts as (
    select id as user_id
    from auth.users
    where lower(coalesce(raw_app_meta_data->>'account_type', '')) = 'employee'
    union
    select user_id
    from public.user_signups
    where lower(coalesce(role, '')) = 'employee'
)
delete from public.validation_drafts draft
using employee_accounts employee
where draft.user_id = employee.user_id
  and exists (
      select 1
      from public.employee_drafts migrated
      where migrated.user_id = draft.user_id
  );

commit;
