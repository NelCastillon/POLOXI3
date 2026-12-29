SET QUOTED_IDENTIFIER ON;
SET ANSI_NULLS ON;
GO
IF EXISTS(SELECT 1 FROM sys.columns WHERE object_id=OBJECT_ID(N'Policy.PolicyLocation') AND name=N'CountryCode' AND system_type_id<>175)
	ALTER TABLE Policy.PolicyLocation ALTER COLUMN CountryCode CHAR(2) NOT NULL;
GO
IF EXISTS(SELECT 1 FROM sys.columns WHERE object_id=OBJECT_ID(N'Policy.PolicyReinsurance') AND name=N'CurrencyCode' AND system_type_id<>175)
	ALTER TABLE Policy.PolicyReinsurance ALTER COLUMN CurrencyCode CHAR(3) NOT NULL;
GO
IF OBJECT_ID(N'Policy.PolicyLocation',N'U') IS NOT NULL
AND NOT EXISTS(
	SELECT 1 FROM sys.foreign_key_columns f
	WHERE f.parent_object_id=OBJECT_ID(N'Policy.PolicyLocation')
	AND f.parent_column_id=COLUMNPROPERTY(OBJECT_ID(N'Policy.PolicyLocation'),N'CountryCode',N'ColumnId')
	AND f.referenced_object_id=OBJECT_ID(N'Master.Country'))
	ALTER TABLE Policy.PolicyLocation WITH CHECK ADD CONSTRAINT FK_PolicyLocation_Country FOREIGN KEY(CountryCode) REFERENCES Master.Country(CountryCode);
GO
IF OBJECT_ID(N'Policy.PolicyReinsurance',N'U') IS NOT NULL
AND NOT EXISTS(
	SELECT 1 FROM sys.foreign_key_columns f
	WHERE f.parent_object_id=OBJECT_ID(N'Policy.PolicyReinsurance')
	AND f.parent_column_id=COLUMNPROPERTY(OBJECT_ID(N'Policy.PolicyReinsurance'),N'CurrencyCode',N'ColumnId')
	AND f.referenced_object_id=OBJECT_ID(N'Master.Currency'))
	ALTER TABLE Policy.PolicyReinsurance WITH CHECK ADD CONSTRAINT FK_PolicyReinsurance_Currency FOREIGN KEY(CurrencyCode) REFERENCES Master.Currency(CurrencyCode);
GO
