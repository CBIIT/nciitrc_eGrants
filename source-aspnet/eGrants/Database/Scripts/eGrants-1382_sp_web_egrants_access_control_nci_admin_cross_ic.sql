USE [EIM]
GO

/****** Object:  StoredProcedure [dbo].[sp_web_egrants_access_control]    Script Date: 12/10/2026 2:19:09 PM ******/
SET ANSI_NULLS ON
GO

SET QUOTED_IDENTIFIER ON
GO

/*
    Script: eGrants-1382_sp_web_egrants_access_control_nci_admin_cross_ic.sql
    Purpose:
      - Allow NCI admins to load users across ICs in Access Control UI.
      - Preserve existing behavior for non-NCI admins.
      - Ensure last_updated_by / created_by resolves operator person_id reliably.
*/

ALTER PROCEDURE [dbo].[sp_web_egrants_access_control]

@act  				varchar(20),
@index_id			int,
@active_id			int,
@user_id			int,
@login_id			varchar(50),
@first_name			varchar(50),
@middle_name		varchar(20),
@last_name			varchar(50),
@email_address		varchar(100),
@phone_number		varchar(10),
@coordinator_id		int,
@position_id		smallint,
@ic_id				smallint,
@egrants_tab		int,
@mgt_tab			int,
@admin_tab			int,
@docman_tab		int,
@cft_tab			int,
@dashboard_tab		int,
@iccoord_tab		int,
@is_coordinator		bit,
@end_date			varchar(10),
@ic  				varchar(10),
@operator 			varchar(50)

AS
/************************************************************************************************************/
/***																														***/
/***	Procedure Name:sp_web_egrants_access_control (sp_web_admin_user_edit)	***/
/***	Description:edit user info																	***/
/***	Created:	08/23/2013	Leon																		***/
/***	Modified:	12/12/2013	Leon	added @active_type									***/
/***	Modified:	03/28/2014	Leon	added start_date, end_date						***/
/***	Modified:	09/16/2014	Leon	change code for visual studio					***/
/***	Modified:	10/04/2016	Leon	change code for .net MVC						***/
/***	Modified:	01/24/2019	Leon	add code for iccoord_tab						***/
/***	Modified:	06/07/2019	Leon	add preview to check if userid duplicate 	***/
/***	Modified:	10/16/2026		persist profile_id on update; return user's own IC on search ***/
/***	Modified:	12/10/2026		allow NCI admin cross-IC load in Access Control			***/
/************************************************************************************************************/
SET NOCOUNT ON

declare @person_id			int
declare @profile_id			int 
declare @profile			varchar(10)
declare @people_history_id	int
declare @user_name			varchar(20)
declare @operator_is_nci_admin	bit

declare @count	int
declare @return_notice	varchar(300)

SET @profile_id	=(SELECT profile_id	FROM profiles WHERE [profile]=@ic)
SET @person_id=(SELECT person_id FROM people WHERE userid=@Operator and profile_id=@profile_id)

-- Fallback so operator is still resolved even when profile-specific row is not found
IF @person_id IS NULL
BEGIN
    SELECT TOP 1 @person_id = person_id
    FROM people
    WHERE userid = @Operator
      AND application_type='egrants'
    ORDER BY CASE WHEN active=1 THEN 0 ELSE 1 END, person_id
END

SET @operator_is_nci_admin = 0
SELECT TOP 1
    @operator_is_nci_admin = CASE
        WHEN ISNULL(p.[admin],0) > 0 AND UPPER(ISNULL(pr.[profile],'')) = 'NCI' THEN 1
        ELSE 0
    END
FROM people p
LEFT JOIN profiles pr ON p.profile_id = pr.profile_id
WHERE p.userid = @Operator
  AND p.application_type='egrants'
ORDER BY CASE WHEN p.active=1 THEN 0 ELSE 1 END, p.person_id

IF @login_id <>'' and @login_id is not null SET @login_id=rtrim(ltrim(@login_id))
IF @user_name <>'' and @user_name is not null SET @user_name=rtrim(ltrim(@user_name))
IF @end_date='' or @end_date is null SET @end_date=null
IF @is_coordinator is null set @is_coordinator=0
IF @is_coordinator=1 set @coordinator_id=null

/**set default act**/
if (@act='load') goto to_load
if (@act ='create') or (@act ='create_by_request') goto to_preview  ---goto to_create modified by Leon at 6/4/2019
if (@act ='update') goto to_preview --goto to_update modified by Leon at 6/4/2019
if (@act ='search') goto to_search
if (@act ='active') goto to_active
if (@act ='inactive') goto to_inactive
--if (@act='review') goto to_view
----------------------
to_preview:---check database before create new or update 

if (@act ='create' or @act ='create_by_request')
begin
set @count=(select count(*) from people where application_type='egrants' and userid = @login_id)
end
if @act ='update' 
begin
set @count=(select count(*) from people where application_type='egrants' and userid = @login_id and person_id<>@user_id)
end

if @count=0 
begin
if @act ='create' or @act ='create_by_request' goto to_create
if @act ='update' goto to_update
end

if @count>0
begin
set @return_notice= @login_id+' already exists in the system.'
select @return_notice
end

RETURN
------------------
to_create:

---create new user's data
INSERT INTO people 
(
userid,
active,
application_type,
position_id, 
profile_id,
first_name,
middle_initial,
last_name,
person_name,
email,
phone_number,
egrants,
mgt,
[admin],
iccoord,
docman,
cft,
dashboard,
is_coordinator,
ic_coordinator_id,
[start_date],
[end_date],
Created_by,Created_date,
last_updated_by,last_updated_date
)
SELECT 
@login_id,
@active_id, 
'egrants',
@position_id,
@ic_id,
@first_name,
ISNULL(@middle_name, null),
@last_name,
@last_name+', '+@first_name,
ISNULL(@email_address,null),
ISNULL(@phone_number,null),
ISNULL(@egrants_tab,0),
ISNULL(@mgt_tab,0),
ISNULL(@admin_tab,0),
ISNULL(@docman_tab,0),
ISNULL(@cft_tab,0),
ISNULL(@iccoord_tab,0),
ISNULL(@dashboard_tab,0),
@is_coordinator,
@coordinator_id,
GETDATE(),
isnull(@end_date,null),
@person_id,GETDATE(),
@person_id,GETDATE()

if @act ='create_by_request' 
begin
UPDATE dbo.cord_manager SET status='approved' WHERE user_login=@login_id  and disabled_date is null
end

set @return_notice='done'
select @return_notice

RETURN
-------------------------
to_update:

---update user's data
UPDATE people 
SET 
userid=@login_id,
first_name=@first_name,
middle_initial=ISNULL(@middle_name,null),
last_name=ISNULL(@last_name,null),
person_name=@last_name+', '+@first_name,
phone_number=ISNULL(@phone_number,null),
email=ISNULL(@email_address,null),
position_id=@position_id,
profile_id=@ic_id,
egrants=ISNULL(@egrants_tab,0),
mgt=ISNULL(@mgt_tab,0),
[admin]=ISNULL(@admin_tab,0),
iccoord = ISNULL(@iccoord_tab,0),
docman=ISNULL(@docman_tab,null),
cft=ISNULL(@cft_tab,null),
dashboard = ISNULL(@dashboard_tab,0),
ic_coordinator_id=ISNULL(@coordinator_id,null), 
is_coordinator=ISNULL(@is_coordinator,0),
end_date=ISNULL(@end_date,null),	
last_updated_by=@person_id,
last_updated_date=GETDATE()
WHERE person_id=@user_id

IF @is_coordinator=0 and @coordinator_id>0 
BEGIN
UPDATE people set ic_coordinator_id=@coordinator_id, is_coordinator=0 WHERE person_id=@user_id
END
ELSE IF @is_coordinator=1
BEGIN
UPDATE people set ic_coordinator_id=null, is_coordinator=1 WHERE person_id=@user_id
END

set @return_notice='done'
select @return_notice

RETURN
-------------------------
to_active:

/**update user's data**/
update people set active=1,last_updated_by=@person_id,last_updated_date=GETDATE() where person_id=@user_id

RETURN
-------------------------
to_inactive:

/**update user's data**/
update people set active=0,end_date=GETDATE(),last_updated_by=@person_id,last_updated_date=GETDATE() where person_id=@user_id

RETURN
-------------------------
to_search:

SELECT 
person_id,
userid,
person_name,
first_name,
last_name,
middle_initial as middle_name,
email,
phone_number,
ic_coordinator_id as coordinator_id,
is_coordinator,
UPPER(pr.[profile]) as ic,
active,
application_type,
CASE WHEN egrants>0 THEN 'y' ELSE 'n' END as can_egrants,
CASE WHEN [admin]>0 THEN 'y' ELSE 'n' END as can_admin,
CASE WHEN mgt>0 THEN 'y' ELSE 'n' END as can_mgt,
CASE WHEN docman>0 THEN 'y' ELSE 'n' END as can_docman,
CASE WHEN cft>0 THEN 'y' ELSE 'n' END as can_cft,
CASE WHEN iccoord>0 THEN 'y' ELSE 'n' END as can_iccoord,
CASE WHEN dashboard>0 THEN 'y' ELSE 'n' END as can_dashboard,
convert(varchar,start_date,101)as [start_date], 
convert(varchar,end_date,101)as end_date, 
CASE 
    WHEN end_date is null 
    THEN 'active' 
    ELSE 'inactive' 
    END 
as [status],
pp.position_id,
pp.position_name
FROM dbo.people AS [user] 
inner join people_positions as pp on [user].position_id=pp.position_id
left join profiles as pr on [user].profile_id=pr.profile_id
WHERE person_id=@user_id 

RETURN
--------------------------
to_load:

-----display all users data 
IF @active_id = 2 
BEGIN
SELECT distinct
[user].person_id,
[user].userid,
[user].person_name,
[user].first_name,
[user].last_name,
[user].middle_initial as middle_name,
[user].email,
[user].phone_number,
[user].ic_coordinator_id as coordinator_id,
[user].is_coordinator,
UPPER(pr.[profile]) as ic,
[user].active,
[user].application_type,
CASE WHEN [user].egrants>0 THEN 'y' ELSE 'n' END as can_egrants,
CASE WHEN [user].[admin]>0 THEN 'y' ELSE 'n' END as can_admin,
CASE WHEN [user].mgt>0 THEN 'y' ELSE 'n' END as can_mgt,
CASE WHEN [user].docman>0 THEN 'y' ELSE 'n' END as can_docman,
CASE WHEN [user].cft>0 THEN 'y' ELSE 'n' END as can_cft,
CASE WHEN [user].iccoord>0 THEN 'y' ELSE 'n' END as can_iccoord,
CASE WHEN [user].dashboard>0 THEN 'y' ELSE 'n' END as can_dashboard,
convert(varchar,[user].[start_date],101) as [start_date],
convert(varchar,[user].end_date,101) as end_date,
pp.position_id,
pp.position_name
FROM dbo.character_index c
INNER JOIN people as [user] on LEFT([user].last_name,1)=c.character_index
INNER JOIN people_positions as pp on [user].position_id=pp.position_id
LEFT JOIN profiles as pr on [user].profile_id=pr.profile_id
WHERE [user].application_type='egrants'
  and [user].last_name is not null
  and [user].first_name is not null
  and c.index_id=@index_id
  and (
        @operator_is_nci_admin = 1
        or [user].profile_id=@profile_id
      )
ORDER BY [user].person_name
END

ELSE

---display active or inactive users data 
BEGIN
SELECT 
[user].person_id,
[user].userid,
[user].person_name,
[user].first_name,
[user].last_name,
[user].middle_initial as middle_name,
[user].email,
[user].phone_number,
[user].ic_coordinator_id as coordinator_id,
[user].is_coordinator,
UPPER(pr.[profile]) as ic,
[user].active,
[user].application_type,
CASE WHEN [user].egrants>0 THEN 'y' ELSE 'n' END as can_egrants,
CASE WHEN [user].[admin]>0 THEN 'y' ELSE 'n' END as can_admin,
CASE WHEN [user].mgt>0 THEN 'y' ELSE 'n' END as can_mgt,
CASE WHEN [user].docman>0 THEN 'y' ELSE 'n' END as can_docman,
CASE WHEN [user].cft>0 THEN 'y' ELSE 'n' END as can_cft,
CASE WHEN [user].iccoord>0 THEN 'y' ELSE 'n' END as can_iccoord,
CASE WHEN [user].dashboard>0 THEN 'y' ELSE 'n' END as can_dashboard,
convert(varchar,[user].[start_date],101) as [start_date],
convert(varchar,[user].end_date,101) as end_date,
pp.position_id,
pp.position_name
FROM dbo.character_index c
INNER JOIN people as [user] on LEFT([user].last_name,1)=c.character_index
INNER JOIN people_positions as pp on [user].position_id=pp.position_id
LEFT JOIN profiles as pr on [user].profile_id=pr.profile_id
WHERE [user].application_type='egrants'
  and [user].last_name is not null
  and [user].first_name is not null
  and [user].active=@active_id
  and c.index_id=@index_id
  and (
        @operator_is_nci_admin = 1
        or [user].profile_id=@profile_id
      )
ORDER BY [user].person_name
END

RETURN
GO
