using System.Collections.Concurrent;
using Legal.Api.Security;
using Legal.Application.Abstractions.Intelligence;
using Legal.Application.Abstractions.Services;
using Legal.Application.Features.Intelligence;
using Legal.Application.Features.Intelligence.Decision;

namespace Legal.Api.Services;

// Async start+poll transport for long-running POLOXI Wide searches. The pipeline runs unchanged on
// a background task with its own DI scope; this store only tracks per-operation status and the
// final response so no HTTP request has to outlive the pipeline. In-memory and single-instance by
// design; expired operations are evicted after the retention window.
public sealed class Wide2SearchOperationStore(IServiceScopeFactory scopeFactory,ILogger<Wide2SearchOperationStore> logger)
{
    private static readonly TimeSpan Retention=TimeSpan.FromMinutes(10);
    private readonly ConcurrentDictionary<Guid,Operation> _operations=new();

    public Guid Start(WideSearchRequest request)
    {
        EvictExpired();
        var operationId=Guid.NewGuid();
        var operation=new Operation(request.TenantId);
        _operations[operationId]=operation;
        // Background execution: own scope (the wide service is scoped) and no request-linked token —
        // the caller's HTTP request completes immediately and must not cancel the pipeline. The
        // operation's own token supports explicit user-initiated cancellation via Cancel().
        _=Task.Run(async()=>
        {
            try
            {
                using var scope=scopeFactory.CreateScope();
                // The pipeline runs detached from the HTTP request, so the tenant claim is unavailable
                // in this scope. Seed the ambient tenant from the request so tenant-scoped retrieval
                // (official legal authority sources, DB-backed epistemic settings) resolves correctly.
                if(scope.ServiceProvider.GetService<IEpistemicTenantAccessor>() is HttpEpistemicTenantAccessor ambient)
                    ambient.SetAmbientTenant(request.TenantId);
                var service=scope.ServiceProvider.GetRequiredService<IIntelligenceWide2Service>();
                var response=await service.SearchDynamicAsync(request,operation.Token);
                // Matter-scoped results must be committed before the operation reports success: otherwise
                // Search History and Judz can never recover a result the client saw as completed.
                if((request.MatterId??request.DecisionMatterId) is{} matterId&&matterId!=Guid.Empty)
                {
                    Guid runId;
                    try
                    {
                        var ledgerWriter=scope.ServiceProvider.GetRequiredService<IAnalysisRunLedgerWriter>();
                        runId=await ledgerWriter.RecordWideRunAsync(request,response,CancellationToken.None)
                            ?? throw new InvalidOperationException("The completed analysis did not create a saved run.");
                    }
                    catch(Exception ledgerEx)
                    {
                        logger.LogError(ledgerEx,"Wide result persistence failed for operation {OperationId}.",operationId);
                        operation.Fail("Analysis completed but could not be saved to Search History. The result is not available to Judz; contact support before running it again.");
                        return;
                    }

                    // Persist the Next Best Action panel ONCE at execution time, keyed by the recorded run,
                    // so reopening a saved run is LLM-free: the read-only history view serves the full NBA
                    // panel from the DB instead of re-invoking gpt-6-astra (INTELLIGENCE_WIDE_ANSWER). Fully
                    // fail-soft and only for matter-scoped runs that were actually recorded.
                    try
                    {
                        var nbaService=scope.ServiceProvider.GetRequiredService<INextBestActionService>();
                        var nba=await nbaService.GenerateAsync(request.TenantId,matterId,matterId,request.UserId==Guid.Empty?null:request.UserId,response,CancellationToken.None);
                        var resultRepository=scope.ServiceProvider.GetRequiredService<IWideRunResultRepository>();
                        await resultRepository.SaveNextBestActionAsync(request.TenantId,runId,nba,CancellationToken.None);
                    }
                    catch(Exception nbaEx)
                    {
                        logger.LogWarning(nbaEx,"Next Best Action capture failed for Wide operation {OperationId}; saved result remains available.",operationId);
                    }
                }
                operation.Complete(response);
            }
            catch(OperationCanceledException)when(operation.Token.IsCancellationRequested)
            {
                operation.MarkCancelled();
            }
            catch(Exception ex)
            {
                logger.LogError(ex,"POLOXI Wide background operation {OperationId} failed.",operationId);
                operation.Fail(ex.Message);
            }
        });
        return operationId;
    }

    // Explicit user-initiated cancellation (tenant-scoped). Idempotent; returns false when unknown.
    public bool Cancel(Guid tenantId,Guid operationId)
    {
        if(!_operations.TryGetValue(operationId,out var operation)||operation.TenantId!=tenantId)return false;
        operation.RequestCancel();
        return true;
    }

    public WideSearchOperationStatusResponse? GetStatus(Guid tenantId,Guid operationId)
    {
        EvictExpired();
        if(!_operations.TryGetValue(operationId,out var operation)||operation.TenantId!=tenantId)return null;
        var status=operation.Snapshot();
        return status with{OperationId=operationId};
    }

    private void EvictExpired()
    {
        // Retain terminal results from completion, not creation, so long searches and repeated polls
        // can retrieve the result. Running operations have no completion timestamp and are not evicted.
        var cutoff=DateTime.UtcNow-Retention;
        foreach(var(key,operation)in _operations)
            if(operation.FinishedUtc is{}finishedUtc&&finishedUtc<cutoff)_operations.TryRemove(key,out _);
    }

    private sealed class Operation(Guid tenantId)
    {
        private readonly object _gate=new();
        private readonly CancellationTokenSource _cancellation=new();
        private WideSearchResponse? _response;
        private string? _error;
        private DateTime? _finishedUtc;
        private string _statusCode="RUNNING";
        public Guid TenantId{get;}=tenantId;
        public CancellationToken Token=>_cancellation.Token;
        public DateTime? FinishedUtc{get{lock(_gate){return _finishedUtc;}}}

        public void Complete(WideSearchResponse response){lock(_gate){if(_statusCode!="RUNNING")return;_response=response;_statusCode="COMPLETED";_finishedUtc=DateTime.UtcNow;}}
        public void Fail(string error){lock(_gate){if(_statusCode!="RUNNING")return;_error=error;_statusCode="FAILED";_finishedUtc=DateTime.UtcNow;}}
        public void MarkCancelled(){lock(_gate){if(_statusCode!="RUNNING")return;_statusCode="CANCELLED";_finishedUtc=DateTime.UtcNow;}}
        public void RequestCancel()
        {
            lock(_gate)
            {
                if(_statusCode!="RUNNING")return;
                _statusCode="CANCELLED";
                _finishedUtc=DateTime.UtcNow;
            }
            // Signal outside the lock: callbacks may re-enter operation state.
            _cancellation.Cancel();
        }
        public WideSearchOperationStatusResponse Snapshot(){lock(_gate){return new(Guid.Empty,_statusCode,_response,_error);}}
    }
}

