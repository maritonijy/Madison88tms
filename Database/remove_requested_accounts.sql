-- Permanently removes the five requested accounts and their associated records.
-- Run this once in the Supabase SQL Editor for the configured project.
begin;

create temporary table target_accounts (email text primary key) on commit drop;
insert into target_accounts (email) values
    ('emjdg713@gmail.com'),
    ('sapinosomaritonijoy@gmail.com'),
    ('tonimari.madison88@gmail.com'),
    ('madison88tms@gmail.com'),
    ('toni.madison88@outlook.com');

-- Remove application records before deleting auth.users.
delete from public.employee_submissions
where user_id in (
    select u.id
    from auth.users u
    join target_accounts t on lower(u.email) = t.email
);

delete from public.validation_submissions
where user_id in (
    select u.id
    from auth.users u
    join target_accounts t on lower(u.email) = t.email
);

delete from public.validation_drafts
where user_id in (
    select u.id
    from auth.users u
    join target_accounts t on lower(u.email) = t.email
);

delete from public.employee_drafts
where user_id in (
    select u.id
    from auth.users u
    join target_accounts t on lower(u.email) = t.email
);

delete from public.user_signups
where lower(email) in (select email from target_accounts)
   or user_id in (
       select u.id
       from auth.users u
       join target_accounts t on lower(u.email) = t.email
   );

delete from public.admin_created_accounts
where lower(email) in (select email from target_accounts)
   or user_id in (
       select u.id
       from auth.users u
       join target_accounts t on lower(u.email) = t.email
   );

delete from public.audit_logs
where lower(email) in (select email from target_accounts)
   or user_id in (
       select u.id
       from auth.users u
       join target_accounts t on lower(u.email) = t.email
   );

-- Deleting the Auth users also removes their Supabase Auth identities and sessions.
delete from auth.users
where lower(email) in (select email from target_accounts);

commit;
