SET QUOTED_IDENTIFIER ON;
SET ANSI_NULLS ON;
IF OBJECT_ID('Agency.CarrierPortalLink','U') IS NULL
BEGIN
	CREATE TABLE Agency.CarrierPortalLink (
		LinkId uniqueidentifier NOT NULL DEFAULT NEWID() PRIMARY KEY,
		TenantId uniqueidentifier NOT NULL REFERENCES Core.Tenant(TenantId),
		AgencyCarrierId uniqueidentifier NULL REFERENCES Agency.Carrier(CarrierId),
		CoreCarrierId uniqueidentifier NULL REFERENCES Core.Carrier(CarrierId),
		CarrierId AS ISNULL(AgencyCarrierId,CoreCarrierId) PERSISTED,
		Kind nvarchar(120) NOT NULL,
		Destination nvarchar(512) NOT NULL CHECK (Destination LIKE 'https://%'),
		Evidence nvarchar(240) NOT NULL CHECK (LEN(TRIM(Evidence))>=8),
		VerifiedByUserId uniqueidentifier NULL REFERENCES IAM.[User](UserId),
		VerifiedDateUtc datetime2 NULL,
		CreatedDateUtc datetime2 NOT NULL DEFAULT SYSUTCDATETIME(),
		CreatedByUserId uniqueidentifier NOT NULL REFERENCES IAM.[User](UserId),
		ModifiedDateUtc datetime2 NULL, ModifiedByUserId uniqueidentifier NULL REFERENCES IAM.[User](UserId),
		IsDeleted bit NOT NULL DEFAULT 0,
		CHECK ((AgencyCarrierId IS NULL AND CoreCarrierId IS NOT NULL) OR (AgencyCarrierId IS NOT NULL AND CoreCarrierId IS NULL)),
		CHECK ((VerifiedDateUtc IS NULL AND VerifiedByUserId IS NULL) OR (VerifiedDateUtc IS NOT NULL AND VerifiedByUserId IS NOT NULL AND VerifiedByUserId<>CreatedByUserId))
	);
	CREATE UNIQUE INDEX UX_CarrierPortalLink_Current ON Agency.CarrierPortalLink(TenantId,CarrierId,Kind) WHERE IsDeleted=0;
END;
INSERT Platform.OperationalOption(TenantId,OptionGroupCode,OptionCode,DisplayName,SortOrder)
SELECT NULL,'Carrier.PortalLink',t.Code,t.Label,t.Seq FROM (VALUES
	('Website','Carrier website',1),('Portal','Carrier portal',2),('Rater','Browser rater',3)) t(Code,Label,Seq)
WHERE NOT EXISTS (SELECT 1 FROM Platform.OperationalOption o WITH(UPDLOCK,HOLDLOCK) WHERE o.TenantId IS NULL AND o.OptionGroupCode='Carrier.PortalLink' AND o.OptionCode=t.Code);