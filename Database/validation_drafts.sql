create table if not exists public.validation_drafts (
    user_id uuid primary key references auth.users (id) on delete cascade,
    form_data jsonb not null,
    updated_at timestamptz not null default now(),
    employee_submission_id uuid null
);

-- Keep older projects compatible with the current draft payload. This is
-- additive and does not change existing draft data.
alter table public.validation_drafts
    add column if not exists employee_submission_id uuid null;

alter table public.validation_drafts enable row level security;

drop policy if exists "Users can read their own validation draft" on public.validation_drafts;
create policy "Users can read their own validation draft"
    on public.validation_drafts for select to authenticated
    using (auth.uid() = user_id);

drop policy if exists "Users can insert their own validation draft" on public.validation_drafts;
create policy "Users can insert their own validation draft"
    on public.validation_drafts for insert to authenticated
    with check (auth.uid() = user_id);

drop policy if exists "Users can update their own validation draft" on public.validation_drafts;
create policy "Users can update their own validation draft"
    on public.validation_drafts for update to authenticated
    using (auth.uid() = user_id)
    with check (auth.uid() = user_id);

drop policy if exists "Users can delete their own validation draft" on public.validation_drafts;
create policy "Users can delete their own validation draft"
    on public.validation_drafts for delete to authenticated
    using (auth.uid() = user_id);

grant select, insert, update, delete on public.validation_drafts to authenticated;
