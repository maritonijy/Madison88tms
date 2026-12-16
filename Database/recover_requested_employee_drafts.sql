-- Targeted, additive recovery for the Employee drafts supplied on 2026-12-16.
-- Run this in Supabase SQL Editor after the normal draft table setup.
--
-- This script:
--   * copies only the listed user IDs from validation_drafts to employee_drafts;
--   * keeps the most recently updated copy;
--   * preserves every legacy row;
--   * reports any requested user IDs that were not found.

begin;

do $$
begin
    if to_regclass('public.validation_drafts') is null
       or to_regclass('public.employee_drafts') is null then
        raise exception 'Draft tables are missing. Run the normal database setup scripts first.';
    end if;
end
$$;

alter table public.validation_drafts
    add column if not exists created_at timestamptz;

update public.validation_drafts
set created_at = coalesce(created_at, updated_at, now())
where created_at is null;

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

with requested_employee_drafts(user_id) as (
    select unnest(array[
        '48d5d166-3681-459c-9ac7-c8717953feb3',
        '6a086269-9c4b-4503-b1b9-eb03c2b01a50',
        '2402baec-e850-43ec-ad07-544dcdcea64e',
        'ef79efc9-2a51-4fcb-92ee-42d64a4e84f1',
        '32f98558-5464-42a4-b7a4-ad6af53ae69a',
        '43f0d94c-4152-41aa-b427-932d149328d8',
        'e147eeb4-0e7b-4632-b8d1-ee569bea3966',
        '25f6ba4f-5dc2-45a6-932b-9f39a14dc0af',
        '5cd8b3d0-b7bb-4e8a-a65e-d28e51670bcd',
        '582712e9-3f31-4ddd-ac60-defd9d43c203',
        '6fd1554a-b8b7-4e9a-8e34-fb0eefec1598',
        '2d425a01-a619-4f7d-ab65-1b4e57dc52ec',
        '77e42097-c937-4328-ba4b-55fb7f54ab23',
        '61ee98e3-1cd0-4590-8256-026ad4aafe76',
        'e5effca6-d6ef-4cd1-90ab-ec2bc4c68113',
        '6c0ca339-abb7-400a-ab08-bcda994ab08e',
        '13219504-d0be-4f8b-af1c-31585b8ee654',
        '67dec04a-0d66-4bda-9f6a-e3a8c07498bc',
        '2bbaaf0f-d714-47b8-a0bc-7e968bdf8bc2',
        'c84e315b-870e-4fdc-a8a0-5217a00002cd',
        '2a059098-5584-4997-b463-4f9c6bd6b260',
        '92c277c8-b2de-499f-a063-ce9a73cc9151',
        '5b1dde9c-a3db-4187-806b-bcc8ec8bc220'
    ]::uuid[])
)
insert into public.employee_drafts (user_id, form_data, created_at, updated_at)
select legacy.user_id,
       legacy.form_data,
       coalesce(legacy.created_at, legacy.updated_at, now()),
       coalesce(legacy.updated_at, now())
from public.validation_drafts legacy
join requested_employee_drafts requested
    on requested.user_id = legacy.user_id
on conflict (user_id) do update
set form_data = excluded.form_data,
    updated_at = excluded.updated_at,
    created_at = least(public.employee_drafts.created_at, excluded.created_at)
where excluded.updated_at > public.employee_drafts.updated_at;

commit;

-- Verification only. The missing count should be zero if every requested
-- draft exists in validation_drafts.
with requested_employee_drafts(user_id) as (
    select unnest(array[
        '48d5d166-3681-459c-9ac7-c8717953feb3',
        '6a086269-9c4b-4503-b1b9-eb03c2b01a50',
        '2402baec-e850-43ec-ad07-544dcdcea64e',
        'ef79efc9-2a51-4fcb-92ee-42d64a4e84f1',
        '32f98558-5464-42a4-b7a4-ad6af53ae69a',
        '43f0d94c-4152-41aa-b427-932d149328d8',
        'e147eeb4-0e7b-4632-b8d1-ee569bea3966',
        '25f6ba4f-5dc2-45a6-932b-9f39a14dc0af',
        '5cd8b3d0-b7bb-4e8a-a65e-d28e51670bcd',
        '582712e9-3f31-4ddd-ac60-defd9d43c203',
        '6fd1554a-b8b7-4e9a-8e34-fb0eefec1598',
        '2d425a01-a619-4f7d-ab65-1b4e57dc52ec',
        '77e42097-c937-4328-ba4b-55fb7f54ab23',
        '61ee98e3-1cd0-4590-8256-026ad4aafe76',
        'e5effca6-d6ef-4cd1-90ab-ec2bc4c68113',
        '6c0ca339-abb7-400a-ab08-bcda994ab08e',
        '13219504-d0be-4f8b-af1c-31585b8ee654',
        '67dec04a-0d66-4bda-9f6a-e3a8c07498bc',
        '2bbaaf0f-d714-47b8-a0bc-7e968bdf8bc2',
        'c84e315b-870e-4fdc-a8a0-5217a00002cd',
        '2a059098-5584-4997-b463-4f9c6bd6b260',
        '92c277c8-b2de-499f-a063-ce9a73cc9151',
        '5b1dde9c-a3db-4187-806b-bcc8ec8bc220'
    ]::uuid[])
)
select
    (select count(*) from requested_employee_drafts) as requested_count,
    (select count(*)
     from requested_employee_drafts requested
     join public.validation_drafts legacy on legacy.user_id = requested.user_id) as legacy_found_count,
    (select count(*)
     from requested_employee_drafts requested
     join public.employee_drafts current_draft on current_draft.user_id = requested.user_id) as employee_drafts_found_count,
    (select count(*)
     from requested_employee_drafts requested
     left join public.validation_drafts legacy on legacy.user_id = requested.user_id
     where legacy.user_id is null) as missing_legacy_count;

with requested_employee_drafts(user_id) as (
    select unnest(array[
        '48d5d166-3681-459c-9ac7-c8717953feb3',
        '6a086269-9c4b-4503-b1b9-eb03c2b01a50',
        '2402baec-e850-43ec-ad07-544dcdcea64e',
        'ef79efc9-2a51-4fcb-92ee-42d64a4e84f1',
        '32f98558-5464-42a4-b7a4-ad6af53ae69a',
        '43f0d94c-4152-41aa-b427-932d149328d8',
        'e147eeb4-0e7b-4632-b8d1-ee569bea3966',
        '25f6ba4f-5dc2-45a6-932b-9f39a14dc0af',
        '5cd8b3d0-b7bb-4e8a-a65e-d28e51670bcd',
        '582712e9-3f31-4ddd-ac60-defd9d43c203',
        '6fd1554a-b8b7-4e9a-8e34-fb0eefec1598',
        '2d425a01-a619-4f7d-ab65-1b4e57dc52ec',
        '77e42097-c937-4328-ba4b-55fb7f54ab23',
        '61ee98e3-1cd0-4590-8256-026ad4aafe76',
        'e5effca6-d6ef-4cd1-90ab-ec2bc4c68113',
        '6c0ca339-abb7-400a-ab08-bcda994ab08e',
        '13219504-d0be-4f8b-af1c-31585b8ee654',
        '67dec04a-0d66-4bda-9f6a-e3a8c07498bc',
        '2bbaaf0f-d714-47b8-a0bc-7e968bdf8bc2',
        'c84e315b-870e-4fdc-a8a0-5217a00002cd',
        '2a059098-5584-4997-b463-4f9c6bd6b260',
        '92c277c8-b2de-499f-a063-ce9a73cc9151',
        '5b1dde9c-a3db-4187-806b-bcc8ec8bc220'
    ]::uuid[])
)
select requested.user_id, current_draft.created_at, current_draft.updated_at
from requested_employee_drafts requested
left join public.employee_drafts current_draft on current_draft.user_id = requested.user_id
order by current_draft.updated_at desc nulls last, requested.user_id;
