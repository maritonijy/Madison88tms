-- Run this in the Supabase SQL Editor to enable listing, editing, and deleting
-- completed forms, and to store completed employee forms.

drop policy if exists "Users can update their own validation submissions" on public.validation_submissions;
create policy "Users can update their own validation submissions"
    on public.validation_submissions for update to authenticated
    using (auth.uid() = user_id)
    with check (auth.uid() = user_id);

drop policy if exists "Users can delete their own validation submissions" on public.validation_submissions;
create policy "Users can delete their own validation submissions"
    on public.validation_submissions for delete to authenticated
    using (auth.uid() = user_id);

create table if not exists public.employee_submissions (
    id uuid primary key default gen_random_uuid(),
    user_id uuid not null references auth.users (id) on delete cascade,
    employee_name text not null,
    department text not null,
    position text not null,
    study_date date,
    form_data jsonb not null check (jsonb_typeof(form_data) = 'object'),
    created_at timestamptz not null default now(),
    updated_at timestamptz not null default now()
);

alter table public.validation_submissions
    add column if not exists employee_submission_id uuid null,
    add column if not exists updated_at timestamptz null,
    add column if not exists reviewer_role text null,
    add column if not exists review_status text null;

alter table public.validation_drafts
    add column if not exists created_at timestamptz,
    add column if not exists employee_submission_id uuid null;

update public.validation_drafts
set created_at = coalesce(created_at, updated_at, now())
where created_at is null;

alter table public.validation_drafts
    alter column created_at set default now(),
    alter column created_at set not null;

create table if not exists public.employee_drafts (
    user_id uuid primary key references auth.users (id) on delete cascade,
    form_data jsonb not null check (jsonb_typeof(form_data) = 'object'),
    created_at timestamptz not null default now(),
    updated_at timestamptz not null default now()
);

alter table public.employee_drafts
    add column if not exists created_at timestamptz;

update public.employee_drafts
set created_at = coalesce(created_at, updated_at, now())
where created_at is null;

alter table public.employee_drafts
    alter column created_at set default now(),
    alter column created_at set not null;

do $$
begin
    if not exists (
        select 1
        from pg_constraint
        where conname = 'validation_submissions_employee_submission_id_fkey'
          and conrelid = 'public.validation_submissions'::regclass
    ) then
        alter table public.validation_submissions
            add constraint validation_submissions_employee_submission_id_fkey
            foreign key (employee_submission_id)
            references public.employee_submissions (id)
            on delete set null;
    end if;

    if not exists (
        select 1
        from pg_constraint
        where conname = 'validation_drafts_employee_submission_id_fkey'
          and conrelid = 'public.validation_drafts'::regclass
    ) then
        alter table public.validation_drafts
            add constraint validation_drafts_employee_submission_id_fkey
            foreign key (employee_submission_id)
            references public.employee_submissions (id)
            on delete set null;
    end if;
end $$;

create index if not exists ix_validation_submissions_user_created
    on public.validation_submissions (user_id, created_at desc);

create index if not exists ix_employee_submissions_user_created
    on public.employee_submissions (user_id, created_at desc);

create index if not exists ix_employee_submissions_department_created
    on public.employee_submissions (department, created_at desc);

create index if not exists ix_validation_submissions_employee_submission
    on public.validation_submissions (employee_submission_id, created_at desc);

create index if not exists ix_validation_submissions_role_status
    on public.validation_submissions (reviewer_role, review_status, created_at desc);

create index if not exists ix_validation_drafts_employee_submission
    on public.validation_drafts (employee_submission_id);

alter table public.employee_submissions enable row level security;

drop policy if exists "Users can read their own employee submissions" on public.employee_submissions;
create policy "Users can read their own employee submissions"
    on public.employee_submissions for select to authenticated
    using (auth.uid() = user_id);

drop policy if exists "Users can add their own employee submissions" on public.employee_submissions;
create policy "Users can add their own employee submissions"
    on public.employee_submissions for insert to authenticated
    with check (auth.uid() = user_id);

drop policy if exists "Users can update their own employee submissions" on public.employee_submissions;
create policy "Users can update their own employee submissions"
    on public.employee_submissions for update to authenticated
    using (auth.uid() = user_id)
    with check (auth.uid() = user_id);

drop policy if exists "Users can delete their own employee submissions" on public.employee_submissions;
create policy "Users can delete their own employee submissions"
    on public.employee_submissions for delete to authenticated
    using (auth.uid() = user_id);

grant select, insert, update, delete on public.validation_submissions to authenticated;
grant select, insert, update, delete on public.employee_submissions to authenticated;
grant select, insert, update, delete on public.validation_drafts to authenticated;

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
