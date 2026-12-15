-- Additive migration for linking Supervisor/Manager validations to Employee forms.
-- This script does not update, delete, or rewrite any existing row.
-- Run after completed_forms_crud.sql in the Supabase SQL Editor.

alter table public.validation_submissions
    add column if not exists employee_submission_id uuid null,
    add column if not exists updated_at timestamptz null,
    add column if not exists reviewer_role text null,
    add column if not exists review_status text null;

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
end $$;

create index if not exists ix_validation_submissions_employee_submission
    on public.validation_submissions (employee_submission_id, created_at desc);

create index if not exists ix_validation_submissions_role_status
    on public.validation_submissions (reviewer_role, review_status, created_at desc);

alter table public.validation_drafts
    add column if not exists employee_submission_id uuid null;

do $$
begin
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

create index if not exists ix_validation_drafts_employee_submission
    on public.validation_drafts (employee_submission_id);
