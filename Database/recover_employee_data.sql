-- Safe, additive recovery for Employee drafts and completed forms.
-- Run in the Supabase SQL Editor after the normal schema scripts.
--
-- This script:
--   1. Adds/backfills validation_drafts.created_at and employee_drafts.created_at.
--   2. Copies Employee drafts from validation_drafts.
--   3. Copies identifiable legacy Employee submissions from validation_submissions.
--   4. Keeps every legacy row; it never deletes or overwrites an existing
--      employee_submissions row with the same id.

begin;

-- Fail before making any change if one of the tables required by the current
-- application is missing. The error is transactional and leaves the database
-- unchanged.
do $$
begin
    if to_regclass('public.validation_drafts') is null
       or to_regclass('public.employee_drafts') is null
       or to_regclass('public.validation_submissions') is null
       or to_regclass('public.employee_submissions') is null then
        raise exception 'Required form tables are missing. Run the normal database setup scripts first.';
    end if;
end
$$;

create temporary table recovery_employee_accounts (
    user_id uuid primary key
);

insert into recovery_employee_accounts (user_id)
select id
from auth.users
where lower(coalesce(raw_app_meta_data->>'account_type', '')) = 'employee';

-- user_signups is optional for older deployments. If it exists, include its
-- Employee accounts; if it does not, continue using auth.users only.
do $$
begin
    if to_regclass('public.user_signups') is not null then
        execute $sql$
            insert into recovery_employee_accounts (user_id)
            select user_id
            from public.user_signups
            where lower(coalesce(role, '')) = 'employee'
            on conflict (user_id) do nothing
        $sql$;
    end if;
end
$$;

create temporary table recovery_draft_creation_times (
    user_id uuid primary key,
    created_at timestamptz not null
);

-- Audit logs are optional. Use them only when the table exists; they can
-- improve historical dates without making the migration depend on that table.
do $$
begin
    if to_regclass('public.audit_logs') is not null then
        execute $sql$
            insert into recovery_draft_creation_times (user_id, created_at)
            select user_id, min(occurred_at)
            from public.audit_logs
            where category = 'Drafts'
              and action ilike '%form draft%'
            group by user_id
        $sql$;
    end if;
end
$$;

-- Add the timestamp to validation drafts first. New rows receive the exact
-- insert time from the database default. For older rows, use the earliest
-- matching draft audit event when available; otherwise updated_at is the only
-- timestamp that exists and is therefore an approximation.
alter table public.validation_drafts
    add column if not exists created_at timestamptz;

update public.validation_drafts draft
set created_at = coalesce(
    (
        select audit.created_at
        from recovery_draft_creation_times audit
        where audit.user_id = draft.user_id
    ),
    draft.updated_at,
    now()
)
where draft.created_at is null;

alter table public.validation_drafts
    alter column created_at set default now(),
    alter column created_at set not null;

alter table public.employee_drafts
    add column if not exists created_at timestamptz;

update public.employee_drafts
set created_at = coalesce(created_at, updated_at, now())
where created_at is null;

alter table public.employee_drafts
    alter column created_at set default now(),
    alter column created_at set not null;

-- Copy the latest legacy draft for each known Employee. If a current draft is
-- newer, retain it; otherwise refresh it from the legacy table.
insert into public.employee_drafts (user_id, form_data, created_at, updated_at)
select draft.user_id,
       draft.form_data,
       coalesce(draft.created_at, draft.updated_at, now()),
       coalesce(draft.updated_at, now())
from public.validation_drafts draft
join recovery_employee_accounts employee on employee.user_id = draft.user_id
on conflict (user_id) do update
set form_data = excluded.form_data,
    updated_at = excluded.updated_at,
    created_at = least(public.employee_drafts.created_at, excluded.created_at)
where excluded.updated_at > public.employee_drafts.updated_at;

-- A few older deployments stored Employee submissions in
-- validation_submissions. Only migrate rows that are clearly Employee forms:
-- the account is an Employee and the payload has the Employee form's fields
-- and activities objects. Supervisor/Manager validation forms are untouched.
insert into public.employee_submissions (
    id,
    user_id,
    employee_name,
    department,
    position,
    study_date,
    form_data,
    created_at,
    updated_at
)
select legacy.id,
       legacy.user_id,
       coalesce(nullif(trim(legacy.form_data->'fields'->>'employeeName'), ''),
                nullif(trim(concat_ws(' ',
                    nullif(trim(legacy.form_data->'fields'->>'employeeFirstName'), ''),
                    nullif(trim(legacy.form_data->'fields'->>'employeeLastName'), ''))), ''),
                nullif(trim(legacy.supervisor_name), ''),
                'Recovered employee form'),
       coalesce(nullif(trim(legacy.form_data->'fields'->>'departmentTeam'), ''),
                nullif(trim(legacy.department), ''),
                'Unassigned'),
       coalesce(nullif(trim(legacy.form_data->'fields'->>'positionRole'), ''),
                nullif(trim(legacy.position), ''),
                'Unassigned'),
       case
           when coalesce(legacy.form_data->'fields'->>'studyDate', '') ~ '^\d{4}-\d{2}-\d{2}$'
               then to_date(legacy.form_data->'fields'->>'studyDate', 'YYYY-MM-DD')
           else legacy.study_date
       end,
       legacy.form_data,
       coalesce(legacy.created_at, now()),
       coalesce(legacy.updated_at, legacy.created_at, now())
from public.validation_submissions legacy
join recovery_employee_accounts employee on employee.user_id = legacy.user_id
where jsonb_typeof(legacy.form_data) = 'object'
  and jsonb_typeof(legacy.form_data->'fields') = 'object'
  and jsonb_typeof(legacy.form_data->'activities') = 'array'
on conflict (id) do nothing;

commit;

-- Verification only: these queries do not modify data.
select 'employee_drafts' as table_name, count(*) as rows
from public.employee_drafts;

select 'employee_submissions' as table_name, count(*) as rows
from public.employee_submissions;

select 'legacy_employee_drafts_kept_for_backup' as table_name, count(*) as rows
from public.validation_drafts legacy
join recovery_employee_accounts employee on employee.user_id = legacy.user_id;

select 'legacy_employee_submissions_not_in_employee_table' as table_name, count(*) as rows
from public.validation_submissions legacy
join recovery_employee_accounts employee on employee.user_id = legacy.user_id
where jsonb_typeof(legacy.form_data) = 'object'
  and jsonb_typeof(legacy.form_data->'fields') = 'object'
  and jsonb_typeof(legacy.form_data->'activities') = 'array'
  and not exists (
      select 1
      from public.employee_submissions current_form
      where current_form.id = legacy.id
  );

drop table if exists recovery_draft_creation_times;
drop table if exists recovery_employee_accounts;
