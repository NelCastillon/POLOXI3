SET XACT_ABORT ON;
DECLARE @Category int = (SELECT StatusCategoryId FROM Master.StatusCategory WHERE CategoryCode=N'INVOICE');
IF @Category IS NULL THROW 52660,N'Invoice status category is required.',1;
IF NOT EXISTS(SELECT 1 FROM Master.StatusCode WHERE StatusCategoryId=@Category AND StatusCode=N'VOID')
	INSERT Master.StatusCode(StatusCategoryId,StatusCode,StatusName,SortOrder,IsTerminal,IsActive)
	VALUES(@Category,N'VOID',N'Void',8,1,1);
