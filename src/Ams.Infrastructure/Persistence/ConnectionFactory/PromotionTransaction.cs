using System.Data;
using System.Data.Common;
using Ams.Application.Abstractions.Persistence;
using Dapper;
using Microsoft.Data.SqlClient;

namespace Ams.Infrastructure.Persistence.ConnectionFactory;

public sealed class PromotionTransaction(ISqlConnectionFactory factory) : IPromotionTransaction
{
    internal static readonly AsyncLocal<SqlTransaction?> Current = new();

    internal static async Task<IDbConnection> OpenIndependentAsync(ISqlConnectionFactory factory, CancellationToken cancellationToken)
    {
        var saved = Current.Value;
        Current.Value = null;
        try { return await factory.CreateOpenConnectionAsync(cancellationToken); }
        finally { Current.Value = saved; }
    }

    public async Task<T> ExecuteAsync<T>(Guid tenantId, Guid intakeSessionId, Func<Task<T>> action, CancellationToken cancellationToken)
    {
        using var connection = await factory.CreateOpenConnectionAsync(cancellationToken);
        var resource = $"DocumentIntakePromotion:{tenantId:D}:{intakeSessionId:D}";
        var acquired = await connection.ExecuteScalarAsync<int>(new CommandDefinition("DECLARE @r int; EXEC @r=sys.sp_getapplock @Resource=@Resource,@LockMode='Exclusive',@LockOwner='Session',@LockTimeout=0; SELECT @r;", new { Resource = resource }, cancellationToken: cancellationToken));
        if (acquired < 0) throw new InvalidOperationException("Promotion is already running. Check its live progress before trying again.");
        try
        {
            using var transaction = (SqlTransaction)connection.BeginTransaction();
            Current.Value = transaction;
            try
            {
                var result = await action();
                transaction.Commit();
                return result;
            }
            catch
            {
                transaction.Rollback();
                throw;
            }
            finally { Current.Value = null; }
        }
        finally
        {
            await connection.ExecuteAsync(new CommandDefinition("EXEC sys.sp_releaseapplock @Resource=@Resource,@LockOwner='Session';", new { Resource = resource }, cancellationToken: CancellationToken.None));
        }
    }

    internal sealed class ConnectionLease(SqlTransaction transaction) : IDbConnection
    {
        private SqlConnection Connection => transaction.Connection ?? throw new InvalidOperationException("Promotion transaction is no longer active.");
        public string ConnectionString { get => Connection.ConnectionString; set => throw new NotSupportedException(); }
        public int ConnectionTimeout => Connection.ConnectionTimeout;
        public string Database => Connection.Database;
        public ConnectionState State => Connection.State;
        public IDbTransaction BeginTransaction() => new TransactionLease(this, transaction);
        public IDbTransaction BeginTransaction(IsolationLevel isolationLevel) => BeginTransaction();
        public void ChangeDatabase(string databaseName) => throw new NotSupportedException();
        public void Close() { }
        public IDbCommand CreateCommand() { var command = Connection.CreateCommand(); command.Transaction = transaction; return new CommandLease(command); }
        public void Open() { }
        public void Dispose() { }
    }

    private sealed class TransactionLease(ConnectionLease connection, SqlTransaction transaction) : DbTransaction
    {
        protected override DbConnection? DbConnection => transaction.Connection;
        public override IsolationLevel IsolationLevel => transaction.IsolationLevel;
        public override void Commit() { }
        public override void Rollback() { }
    }

    private sealed class CommandLease(SqlCommand command) : DbCommand
    {
        public override string CommandText { get => command.CommandText; set => command.CommandText = value; }
        public override int CommandTimeout { get => command.CommandTimeout; set => command.CommandTimeout = value; }
        public override CommandType CommandType { get => command.CommandType; set => command.CommandType = value; }
        public override bool DesignTimeVisible { get => command.DesignTimeVisible; set => command.DesignTimeVisible = value; }
        public override UpdateRowSource UpdatedRowSource { get => command.UpdatedRowSource; set => command.UpdatedRowSource = value; }
        protected override DbConnection? DbConnection { get => command.Connection; set { if (value is not null) command.Connection = (SqlConnection)value; } }
        protected override DbTransaction? DbTransaction { get => null; set { } }
        protected override DbParameterCollection DbParameterCollection => command.Parameters;
        protected override DbParameter CreateDbParameter() => command.CreateParameter();
        public override void Cancel() => command.Cancel();
        public override int ExecuteNonQuery() => command.ExecuteNonQuery();
        public override object? ExecuteScalar() => command.ExecuteScalar();
        public override void Prepare() => command.Prepare();
        protected override DbDataReader ExecuteDbDataReader(CommandBehavior behavior) => command.ExecuteReader(behavior);
        public override Task<int> ExecuteNonQueryAsync(CancellationToken cancellationToken) => command.ExecuteNonQueryAsync(cancellationToken);
        public override Task<object?> ExecuteScalarAsync(CancellationToken cancellationToken) => command.ExecuteScalarAsync(cancellationToken);
        protected override async Task<DbDataReader> ExecuteDbDataReaderAsync(CommandBehavior behavior, CancellationToken cancellationToken)
            => await command.ExecuteReaderAsync(behavior, cancellationToken);
        protected override void Dispose(bool disposing) { if (disposing) command.Dispose(); base.Dispose(disposing); }
    }
}
