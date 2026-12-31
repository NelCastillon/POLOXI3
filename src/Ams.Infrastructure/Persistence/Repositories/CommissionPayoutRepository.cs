using Ams.Application.Abstractions.Persistence;
using Ams.Application.Common.Dtos;
using Ams.Application.Common.Models;
using Ams.Application.Features.Commissions;
using Dapper;

namespace Ams.Infrastructure.Persistence.Repositories;

public sealed class CommissionPayoutRepository : ICommissionPayoutRepository
{
    private readonly ISqlConnectionFactory _connectionFactory;
    public CommissionPayoutRepository(ISqlConnectionFactory connectionFactory) => _connectionFactory = connectionFactory;

    public async Task<CommissionPayoutDto?> GetByIdAsync(Guid id, CancellationToken cancellationToken = default)
    {
        await EnsureSchemaAndSeedAsync(null, cancellationToken);

        const string sql = "SELECT PayoutId, TenantId, PayeeId, PayoutDate, TotalAmount, StatusCode, ProcessedDateUtc, Notes, CreatedDateUtc FROM Commission.CommissionPayout WHERE PayoutId = @Id AND IsDeleted = 0;";
        using var cn = await _connectionFactory.CreateOpenConnectionAsync(cancellationToken);
        return await cn.QuerySingleOrDefaultAsync<CommissionPayoutDto>(new CommandDefinition(sql, new { Id = id }, cancellationToken: cancellationToken));
    }

    public async Task<PagedResult<CommissionPayoutDto>> SearchAsync(Guid tenantId, string? searchTerm, int pageNumber = 1, int pageSize = 25, CancellationToken cancellationToken = default)
    {
        await EnsureSchemaAndSeedAsync(tenantId, cancellationToken);

        var sql = RepositorySql.BuildPagedSearchSql("Commission.CommissionPayout", "PayoutId, TenantId, PayeeId, PayoutDate, TotalAmount, StatusCode, ProcessedDateUtc, Notes, CreatedDateUtc", "Notes LIKE '%' + @SearchTerm + '%'", "PayoutDate DESC, PayoutId");
        using var cn = await _connectionFactory.CreateOpenConnectionAsync(cancellationToken);
        using var multi = await cn.QueryMultipleAsync(new CommandDefinition(sql, new { TenantId = tenantId, SearchTerm = searchTerm, Offset = (Math.Max(pageNumber, 1) - 1) * pageSize, PageSize = pageSize }, cancellationToken: cancellationToken));
        var items = (await multi.ReadAsync<CommissionPayoutDto>()).AsList();
        var total = await multi.ReadSingleAsync<int>();
        return new PagedResult<CommissionPayoutDto> { Items = items, TotalCount = total, PageNumber = pageNumber, PageSize = pageSize };
    }

    public async Task<Guid> CreateAsync(CreateCommissionPayoutRequest request, CancellationToken cancellationToken = default)
    {
        await EnsureSchemaAndSeedAsync(request.TenantId, cancellationToken);

        var id = Guid.NewGuid();
        const string sql = @"
SET XACT_ABORT ON;
BEGIN TRANSACTION;
IF @StatusCode<>N'Draft' OR @ProcessedDateUtc IS NOT NULL OR NOT EXISTS (SELECT 1 FROM Commission.CommissionAccountingOption WHERE TenantId=@TenantId AND OptionGroupCode=N'PayoutStatus' AND OptionCode=@StatusCode AND IsActive=1 AND IsDeleted=0)
    THROW 52720,'A payout must start as a configured draft.',1;
IF NOT EXISTS (SELECT 1 FROM Commission.CommissionTransaction t WITH(UPDLOCK,HOLDLOCK)
    JOIN Commission.CommissionPayee p ON p.TenantId=t.TenantId AND p.PayeeId=t.PayeeId AND p.IsActive=1 AND p.IsDeleted=0
    WHERE t.TenantId=@TenantId AND t.TransactionId=@TransactionId AND t.PayeeId=@PayeeId AND t.StatusCode=N'Approved'
      AND t.PayoutId IS NULL AND t.IsDeleted=0 AND t.CommissionAmount=@TotalAmount AND t.CommissionAmount>0
      AND NOT EXISTS (SELECT 1 FROM Commission.CommissionPayoutStatementItem i WITH(UPDLOCK,HOLDLOCK) WHERE i.TenantId=t.TenantId AND i.TransactionId=t.TransactionId AND i.IsDeleted=0))
    THROW 52721,'Select an approved unassigned transaction with the same payee and amount.',1;
INSERT INTO Commission.CommissionPayout (PayoutId, TenantId, PayeeId, PayoutDate, TotalAmount, StatusCode, Notes, CreatedDateUtc, CreatedByUserId, IsDeleted)
VALUES (@Id, @TenantId, @PayeeId, @PayoutDate, @TotalAmount, @StatusCode, @Notes, SYSUTCDATETIME(), @CreatedByUserId, 0);
UPDATE Commission.CommissionTransaction SET PayoutId=@Id,ModifiedDateUtc=SYSUTCDATETIME(),ModifiedByUserId=@CreatedByUserId
WHERE TenantId=@TenantId AND TransactionId=@TransactionId AND PayoutId IS NULL AND IsDeleted=0;
IF @@ROWCOUNT<>1 THROW 52722,'Commission assignment changed. Refresh and retry.',1;
COMMIT;";
        using var cn = await _connectionFactory.CreateOpenConnectionAsync(cancellationToken);
        await cn.ExecuteAsync(new CommandDefinition(sql, new { Id = id, request.TenantId, request.TransactionId, request.PayeeId, request.PayoutDate, request.TotalAmount, request.StatusCode, request.ProcessedDateUtc, request.Notes, request.CreatedByUserId }, cancellationToken: cancellationToken));
        return id;
    }

    public async Task UpdateAsync(Guid id, UpdateCommissionPayoutRequest request, CancellationToken cancellationToken = default)
    {
        await EnsureSchemaAndSeedAsync(request.TenantId, cancellationToken);

        const string sql = @"
SET XACT_ABORT ON;
BEGIN TRANSACTION;
IF NOT EXISTS(SELECT 1 FROM Commission.CommissionAccountingOption WHERE TenantId=@TenantId AND OptionGroupCode=N'PayoutStatus' AND OptionCode=@StatusCode AND IsActive=1 AND IsDeleted=0)
    THROW 52723,'Select an active payout status.',1;
IF NOT EXISTS (SELECT 1 FROM Commission.CommissionPayee WITH(HOLDLOCK) WHERE TenantId=@TenantId AND PayeeId=@PayeeId AND IsActive=1 AND IsDeleted=0)
    THROW 52724,'An active payout payee is required.',1;
IF NOT EXISTS (SELECT 1 FROM Commission.CommissionTransaction WITH(UPDLOCK,HOLDLOCK) WHERE TenantId=@TenantId AND PayoutId=@Id AND IsDeleted=0
    HAVING COUNT(*)=1 AND COUNT(CASE WHEN TransactionId=@TransactionId AND PayeeId=@PayeeId AND CommissionAmount=@TotalAmount AND StatusCode=N'Approved' THEN 1 END)=1)
    THROW 52724,'Reconcile the payout and its approved commission first.',1;
IF @StatusCode=N'Processed' AND NOT EXISTS (
    SELECT 1 FROM Finance.JournalControl j WITH(HOLDLOCK)
    LEFT JOIN Finance.JournalEntry rev WITH(HOLDLOCK) ON rev.TenantId=j.TenantId AND rev.SourceEventId=j.JournalEntryId
        AND rev.EntryTypeCode=N'ManualReversal' AND rev.StatusCode=N'Posted' AND rev.IsDeleted=0
    WHERE j.TenantId=@TenantId AND j.SourceEventId=@Id AND j.EntryTypeCode=N'CommissionPayout'
    HAVING COUNT(*)=1 AND COUNT(rev.JournalEntryId)=0
        AND COUNT(CASE WHEN j.ControlStatus=N'GL verified' AND j.TotalDebit=@TotalAmount AND j.EntryDate=@PayoutDate THEN 1 END)=1)
    THROW 52725,'Processing requires one unreversed verified payout journal matching the date and total.',1;
UPDATE Commission.CommissionPayout
SET PayoutDate = @PayoutDate,
    StatusCode = @StatusCode,
    ProcessedDateUtc = CASE WHEN @StatusCode=N'Processed' THEN SYSUTCDATETIME() END,
    Notes = @Notes
WHERE PayoutId=@Id AND TenantId=@TenantId AND IsDeleted=0 AND PayeeId=@PayeeId AND TotalAmount=@TotalAmount
  AND ((StatusCode=N'Draft' AND @StatusCode IN(N'Draft',N'Approved')) OR (StatusCode=N'Approved' AND @StatusCode=N'Processed' AND PayoutDate=@PayoutDate));
IF @@ROWCOUNT<>1 THROW 52726,'This payout cannot transition from its current state.',1;
IF @StatusCode=N'Processed'
BEGIN
    UPDATE Commission.CommissionTransaction SET StatusCode=N'Paid',ModifiedDateUtc=SYSUTCDATETIME(),ModifiedByUserId=@ModifiedByUserId
    WHERE TenantId=@TenantId AND TransactionId=@TransactionId AND PayoutId=@Id AND IsDeleted=0 AND StatusCode=N'Approved';
    IF @@ROWCOUNT<>1 THROW 52727,'The approved commission changed during processing.',1;
END;
COMMIT;";
        using var cn = await _connectionFactory.CreateOpenConnectionAsync(cancellationToken);
        await cn.ExecuteAsync(new CommandDefinition(sql, new { Id = id, request.TenantId, request.TransactionId, request.PayeeId, request.PayoutDate, request.TotalAmount, request.StatusCode, request.Notes, request.ModifiedByUserId }, cancellationToken: cancellationToken));
    }

    private async Task EnsureSchemaAndSeedAsync(Guid? tenantId, CancellationToken cancellationToken)
    {
        const string sql = @"
IF NOT EXISTS (SELECT 1 FROM sys.schemas WHERE name = N'Commission') EXEC(N'CREATE SCHEMA Commission');

IF OBJECT_ID(N'Commission.CommissionPlan', N'U') IS NULL
BEGIN
    CREATE TABLE Commission.CommissionPlan (CommissionPlanId UNIQUEIDENTIFIER NOT NULL DEFAULT NEWID() PRIMARY KEY, TenantId UNIQUEIDENTIFIER NOT NULL, PlanCode NVARCHAR(50) NOT NULL, PlanName NVARCHAR(200) NOT NULL, PlanTypeCode NVARCHAR(50) NOT NULL DEFAULT N'Standard', NewBusinessRatePct DECIMAL(9,4) NOT NULL DEFAULT 0, RenewalRatePct DECIMAL(9,4) NOT NULL DEFAULT 0, EffectiveStartDate DATE NOT NULL DEFAULT CONVERT(date, SYSUTCDATETIME()), StatusCode NVARCHAR(50) NOT NULL DEFAULT N'Draft', AllowSplit BIT NOT NULL DEFAULT 0, HouseAccountRules BIT NOT NULL DEFAULT 0, BranchOverrideEligible BIT NOT NULL DEFAULT 0, CreatedDateUtc DATETIME2 NOT NULL DEFAULT SYSUTCDATETIME(), CreatedByUserId UNIQUEIDENTIFIER NULL, ModifiedDateUtc DATETIME2 NULL, ModifiedByUserId UNIQUEIDENTIFIER NULL, IsDeleted BIT NOT NULL DEFAULT 0);
END;

IF OBJECT_ID(N'Commission.CommissionPayee', N'U') IS NULL
BEGIN
    CREATE TABLE Commission.CommissionPayee (PayeeId UNIQUEIDENTIFIER NOT NULL DEFAULT NEWID() PRIMARY KEY, TenantId UNIQUEIDENTIFIER NOT NULL, UserId UNIQUEIDENTIFIER NULL, CommissionPlanId UNIQUEIDENTIFIER NOT NULL, PayeeTypeCode NVARCHAR(50) NOT NULL, SplitPercentage DECIMAL(9,4) NOT NULL DEFAULT 100, EffectiveDate DATE NOT NULL DEFAULT CONVERT(date, SYSUTCDATETIME()), StatusCode NVARCHAR(50) NOT NULL DEFAULT N'Active', CreatedDateUtc DATETIME2 NOT NULL DEFAULT SYSUTCDATETIME(), IsDeleted BIT NOT NULL DEFAULT 0);
END;

IF OBJECT_ID(N'Commission.CommissionPayout', N'U') IS NULL
BEGIN
    CREATE TABLE Commission.CommissionPayout (PayoutId UNIQUEIDENTIFIER NOT NULL DEFAULT NEWID() PRIMARY KEY, TenantId UNIQUEIDENTIFIER NOT NULL, PayeeId UNIQUEIDENTIFIER NOT NULL, PayoutDate DATE NOT NULL DEFAULT CONVERT(date, SYSUTCDATETIME()), TotalAmount DECIMAL(18,2) NOT NULL DEFAULT 0, StatusCode NVARCHAR(50) NOT NULL DEFAULT N'Draft', ProcessedDateUtc DATETIME2 NULL, Notes NVARCHAR(1000) NULL, CreatedDateUtc DATETIME2 NOT NULL DEFAULT SYSUTCDATETIME(), IsDeleted BIT NOT NULL DEFAULT 0);
END
ELSE
BEGIN
    IF COL_LENGTH(N'Commission.CommissionPayout', N'PayoutId') IS NULL ALTER TABLE Commission.CommissionPayout ADD PayoutId UNIQUEIDENTIFIER NULL;
    IF COL_LENGTH(N'Commission.CommissionPayout', N'TenantId') IS NULL ALTER TABLE Commission.CommissionPayout ADD TenantId UNIQUEIDENTIFIER NOT NULL CONSTRAINT DF_CommissionPayout_TenantId DEFAULT '00000000-0000-0000-0000-000000000000';
    IF COL_LENGTH(N'Commission.CommissionPayout', N'PayeeId') IS NULL ALTER TABLE Commission.CommissionPayout ADD PayeeId UNIQUEIDENTIFIER NULL;
    IF COL_LENGTH(N'Commission.CommissionPayout', N'PayoutDate') IS NULL ALTER TABLE Commission.CommissionPayout ADD PayoutDate DATE NOT NULL CONSTRAINT DF_CommissionPayout_Date DEFAULT CONVERT(date, SYSUTCDATETIME());
    IF COL_LENGTH(N'Commission.CommissionPayout', N'TotalAmount') IS NULL ALTER TABLE Commission.CommissionPayout ADD TotalAmount DECIMAL(18,2) NOT NULL CONSTRAINT DF_CommissionPayout_Total DEFAULT 0;
    IF COL_LENGTH(N'Commission.CommissionPayout', N'StatusCode') IS NULL ALTER TABLE Commission.CommissionPayout ADD StatusCode NVARCHAR(50) NOT NULL CONSTRAINT DF_CommissionPayout_Status DEFAULT N'Draft';
    IF COL_LENGTH(N'Commission.CommissionPayout', N'ProcessedDateUtc') IS NULL ALTER TABLE Commission.CommissionPayout ADD ProcessedDateUtc DATETIME2 NULL;
    IF COL_LENGTH(N'Commission.CommissionPayout', N'Notes') IS NULL ALTER TABLE Commission.CommissionPayout ADD Notes NVARCHAR(1000) NULL;
    IF COL_LENGTH(N'Commission.CommissionPayout', N'CreatedDateUtc') IS NULL ALTER TABLE Commission.CommissionPayout ADD CreatedDateUtc DATETIME2 NOT NULL CONSTRAINT DF_CommissionPayout_Created DEFAULT SYSUTCDATETIME();
    IF COL_LENGTH(N'Commission.CommissionPayout', N'IsDeleted') IS NULL ALTER TABLE Commission.CommissionPayout ADD IsDeleted BIT NOT NULL CONSTRAINT DF_CommissionPayout_IsDeleted DEFAULT 0;
END;

";

        using var cn = await _connectionFactory.CreateOpenConnectionAsync(cancellationToken);
        await cn.ExecuteAsync(new CommandDefinition(sql, new { TenantId = tenantId }, cancellationToken: cancellationToken));
    }
}
