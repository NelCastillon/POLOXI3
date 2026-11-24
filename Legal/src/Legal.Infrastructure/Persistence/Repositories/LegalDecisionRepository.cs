using System.Data;
using System.Globalization;
using System.Text.Json;
using Dapper;
using Legal.Application.Abstractions.Persistence;
using Legal.Application.Features.Intelligence.Decision;
using Legal.Application.Features.Intelligence.Decision.Core;

namespace Legal.Infrastructure.Persistence.Repositories;

// Dapper repository for the self-contained POLOXI Legal Decision module. All configuration and
// decision state is read from / written to POLOXI.Legal_Decision* tables (DB is the source of truth).
public sealed partial class LegalDecisionRepository(ISqlConnectionFactory connectionFactory) : ILegalDecisionRepository
{
    public async Task<DecisionCoreSettings> GetCoreSettingsAsync(CancellationToken cancellationToken = default)
    {
        using var connection = await connectionFactory.CreateOpenConnectionAsync(cancellationToken);
        var rows = await connection.QueryAsync<(string SettingKey, string SettingValue)>(new CommandDefinition(
            "SELECT SettingKey, SettingValue FROM POLOXI.Legal_DecisionSetting WHERE IsDeleted = 0;",
            cancellationToken: cancellationToken));
        var map = rows.ToDictionary(r => r.SettingKey, r => r.SettingValue, StringComparer.OrdinalIgnoreCase);

        double D(string key, double fallback) => map.TryGetValue(key, out var v) && double.TryParse(v, NumberStyles.Any, CultureInfo.InvariantCulture, out var d) ? d : fallback;
        int I(string key, int fallback) => map.TryGetValue(key, out var v) && int.TryParse(v, NumberStyles.Any, CultureInfo.InvariantCulture, out var i) ? i : fallback;

        bool B(string key, bool fallback) => map.TryGetValue(key, out var v) && bool.TryParse(v, out var b) ? b : fallback;

        return new DecisionCoreSettings(
            D("Decision.InformationValue.Weight.Uncertainty", 0.20),
            D("Decision.InformationValue.Weight.RankingImpact", 0.25),
            D("Decision.InformationValue.Weight.Discrimination", 0.25),
            D("Decision.InformationValue.Weight.EvidenceAvail", 0.15),
            D("Decision.InformationValue.Weight.Novelty", 0.10),
            D("Decision.InformationValue.Weight.RedundancyPenalty", 0.05),
            D("Decision.Threshold.DecisionRelevance", 0.35),
            D("Decision.Threshold.FlipPotential", 0.25),
            D("Decision.Threshold.Reopen", 0.15),
            D("Decision.Threshold.ResearchExhaustionAdv", 0.10),
            D("Decision.Threshold.TransformationRelevance", 0.30),
            D("Decision.Threshold.DeepeningFlip", 0.40),
            I("Decision.MaxDepth", 4),
            I("Decision.MaxLlmCalls", 24),
            I("Decision.MaxCandidates", 8),
            B("Decision.ProposalIntegrity.EnableRecovery", false))
        {
            Verification = new DecisionVerificationSettings
            {
                Enabled = B("Decision.Verification.Enabled", true),
                ShadowMode = B("Decision.Verification.ShadowMode", true),
                MechanicalVerificationEnabled = B("Decision.Verification.Mechanical.Enabled", true),
                SemanticVerificationEnabled = B("Decision.Verification.Semantic.Enabled", true),
                MaxInputTokensPerEvidence = I("Decision.Verification.Semantic.MaxInputTokens", 2500),
                MaxOutputTokensPerEvidence = I("Decision.Verification.Semantic.MaxOutputTokens", 700),
                AllowSchemaRepair = B("Decision.Verification.Semantic.AllowSchemaRepair", true),
                MaxSchemaRepairAttempts = I("Decision.Verification.Semantic.MaxSchemaRepairAttempts", 1),
                PoloxiDeepeningEnabled = B("Decision.Verification.PoloxiDeepening.Enabled", true),
                PoloxiDecisionMaterialOnly = B("Decision.Verification.PoloxiDeepening.DecisionMaterialOnly", true),
                PoloxiMaxRounds = I("Decision.Verification.PoloxiDeepening.MaxRounds", 1),
                EnforceVerifiedEvidenceOnly = B("Decision.Verification.Authorization.EnforceVerifiedOnly", false),
                CacheEnabled = B("Decision.Verification.Cache.Enabled", true),
            },
            Preflight = new DecisionPreflightSettings
            {
                Enabled = B("Decision.Preflight.Enabled", false),
                RequireProceduralInstruction = B("Decision.Preflight.RequireProceduralInstruction", true),
                RequireFactsWhenProcedureMissing = B("Decision.Preflight.RequireFactsWhenProcedureMissing", true),
                MinimumFactsQueryLength = I("Decision.Preflight.MinimumFactsQueryLength", 40),
            },
        };
    }

    public async Task PersistVerifiedLegalPropositionsAsync(
        Guid tenantId,
        Guid decisionSessionId,
        IReadOnlyCollection<Legal.Application.Abstractions.Intelligence.VerifiedLegalProposition> propositions,
        CancellationToken cancellationToken=default)
    {
        if(propositions.Count==0)return;
        using var connection=await connectionFactory.CreateOpenConnectionAsync(cancellationToken);
        await connection.ExecuteAsync(new CommandDefinition("""
            INSERT INTO POLOXI.Legal_VerifiedLegalProposition
                (DecisionResearchNeedId,DecisionSessionId,DecisionBranchId,NormalizedAuthorityId,
                 DecisionEvidenceVerificationId,TenantId,Proposition,DispositionCode,SupportingPassage)
            SELECT @DecisionResearchNeedId,@DecisionSessionId,@DecisionBranchId,authority.NormalizedAuthorityId,
                   verification.DecisionEvidenceVerificationId,@TenantId,@Proposition,@DispositionCode,@SupportingPassage
            FROM POLOXI.Legal_NormalizedAuthority authority
            JOIN POLOXI.Legal_DecisionEvidenceVerification verification
              ON verification.DecisionEvidenceId=@DecisionEvidenceId AND verification.DecisionSessionId=@DecisionSessionId
             AND verification.TenantId=@TenantId AND verification.IsDeleted=0
            WHERE authority.AuthorityIdentity=@AuthorityIdentity;
            """,propositions.Select(item=>new
            {
                item.DecisionResearchNeedId,
                DecisionSessionId=decisionSessionId,
                item.DecisionBranchId,
                TenantId=tenantId,
                item.Proposition,
                DispositionCode=item.Verification.Disposition.ToString().ToUpperInvariant(),
                SupportingPassage=item.Verification.PropositionSupport.SupportingPassage,
                DecisionEvidenceId=item.Verification.DecisionEvidenceId,
                item.Authority.AuthorityIdentity,
            }),cancellationToken:cancellationToken));
    }

    public async Task PersistLegalResearchExecutionAsync(
        Legal.Application.Abstractions.Intelligence.LegalSearchPlan plan,
        Legal.Application.Abstractions.Intelligence.LegalAuthorityRetrievalResult result,
        CancellationToken cancellationToken = default)
    {
        var executedPlan=result.Plan;
        using var connection = await connectionFactory.CreateOpenConnectionAsync(cancellationToken);
        using var transaction = connection.BeginTransaction();
        await connection.ExecuteAsync(new CommandDefinition("""
            INSERT INTO POLOXI.Legal_AuthoritySearchPlan
                (LegalSearchPlanId,DecisionResearchNeedId,DecisionSessionId,TenantId,Proposition,Jurisdiction,AuthorityCutoffDate,OutcomeCode,AtomicPropositionId,AuthorityScopeJson)
            VALUES
                (@LegalSearchPlanId,@DecisionResearchNeedId,@DecisionSessionId,@TenantId,@Proposition,@Jurisdiction,@AuthorityCutoffDate,@OutcomeCode,@AtomicPropositionId,@AuthorityScopeJson);
            """,new
            {
                executedPlan.LegalSearchPlanId,
                executedPlan.DecisionResearchNeedId,
                executedPlan.DecisionSessionId,
                executedPlan.TenantId,
                executedPlan.Proposition,
                executedPlan.Jurisdiction,
                AuthorityCutoffDate=executedPlan.AuthorityCutoffDate.ToDateTime(TimeOnly.MinValue),
                OutcomeCode=result.Outcome.ToString().ToUpperInvariant(),
                executedPlan.AtomicPropositionId,
                AuthorityScopeJson=executedPlan.AuthorityScope is null?null:JsonSerializer.Serialize(executedPlan.AuthorityScope),
            },transaction,cancellationToken:cancellationToken));
        await connection.ExecuteAsync(new CommandDefinition("""
            INSERT INTO POLOXI.Legal_AuthoritySearchOperation
                (LegalSearchOperationId,LegalSearchPlanId,ParentOperationId,OperationKindCode,Query,AuthorityKindCode,SequenceNumber)
            VALUES
                (@LegalSearchOperationId,@LegalSearchPlanId,@ParentOperationId,@OperationKindCode,@Query,@AuthorityKindCode,@Sequence);
            """,executedPlan.Operations.Select(operation=>new{operation.LegalSearchOperationId,executedPlan.LegalSearchPlanId,operation.ParentOperationId,OperationKindCode=operation.Kind.ToString().ToUpperInvariant(),operation.Query,AuthorityKindCode=operation.AuthorityKind.ToString().ToUpperInvariant(),operation.Sequence}),transaction,cancellationToken:cancellationToken));
        await connection.ExecuteAsync(new CommandDefinition("""
            INSERT INTO POLOXI.Legal_AuthorityProviderAttempt
                (LegalProviderAttemptId,LegalSearchPlanId,LegalSearchOperationId,ProviderCode,OutcomeCode,RawResultCount,ReturnedCount,Detail,DurationMilliseconds)
            VALUES
                (@LegalProviderAttemptId,@LegalSearchPlanId,@LegalSearchOperationId,@ProviderCode,@OutcomeCode,@RawResultCount,@ReturnedCount,@Detail,@DurationMilliseconds);
            """,result.ProviderAttempts.Select(attempt=>new{attempt.LegalProviderAttemptId,attempt.LegalSearchPlanId,attempt.LegalSearchOperationId,attempt.ProviderCode,OutcomeCode=attempt.Outcome.ToString().ToUpperInvariant(),attempt.RawResultCount,attempt.ReturnedCount,attempt.Detail,attempt.DurationMilliseconds}),transaction,cancellationToken:cancellationToken));
        foreach(var authority in result.Authorities)
        {
            var normalizedAuthorityId=await connection.ExecuteScalarAsync<Guid>(new CommandDefinition("""
                IF NOT EXISTS (SELECT 1 FROM POLOXI.Legal_NormalizedAuthority WITH (UPDLOCK,HOLDLOCK) WHERE AuthorityIdentity=@AuthorityIdentity)
                    INSERT INTO POLOXI.Legal_NormalizedAuthority
                        (AuthorityIdentity,SourceRef,Title,Passage,Jurisdiction,AuthorityDate,AuthorityKindCode,ProviderCode,SourceVersion,ProviderIdentityVerified)
                    VALUES
                        (@AuthorityIdentity,@SourceRef,@Title,@Passage,@Jurisdiction,@AuthorityDate,@AuthorityKind,@ProviderCode,@SourceVersion,@ProviderIdentityVerified);
                SELECT NormalizedAuthorityId FROM POLOXI.Legal_NormalizedAuthority WHERE AuthorityIdentity=@AuthorityIdentity;
                """,new
                {
                    authority.AuthorityIdentity,
                    authority.SourceRef,
                    authority.Title,
                    authority.Passage,
                    authority.Jurisdiction,
                    AuthorityDate=authority.AuthorityDate?.ToDateTime(TimeOnly.MinValue),
                    authority.AuthorityKind,
                    authority.ProviderCode,
                    authority.SourceVersion,
                    authority.ProviderIdentityVerified,
                },transaction,cancellationToken:cancellationToken));
            await connection.ExecuteAsync(new CommandDefinition("""
                INSERT INTO POLOXI.Legal_AuthoritySearchResult
                    (LegalSearchPlanId,NormalizedAuthorityId,LegalSearchOperationId,PropositionSelectionScore,PropositionSelectionRank)
                SELECT @LegalSearchPlanId,@NormalizedAuthorityId,value,@PropositionSelectionScore,@PropositionSelectionRank
                FROM OPENJSON(@OperationIdsJson)
                WHERE NOT EXISTS
                (
                    SELECT 1 FROM POLOXI.Legal_AuthoritySearchResult
                    WHERE LegalSearchPlanId=@LegalSearchPlanId AND NormalizedAuthorityId=@NormalizedAuthorityId AND LegalSearchOperationId=value
                );
                """,new{executedPlan.LegalSearchPlanId,NormalizedAuthorityId=normalizedAuthorityId,OperationIdsJson=System.Text.Json.JsonSerializer.Serialize(authority.SearchOperationIds),authority.PropositionSelectionScore,authority.PropositionSelectionRank},transaction,cancellationToken:cancellationToken));
        }
        transaction.Commit();
    }

    public async Task PersistLegalDecisionImpactAsync(Guid tenantId,Guid decisionSessionId,Legal.Application.Abstractions.Intelligence.LegalDecisionImpactResult impact,CancellationToken cancellationToken=default)
    {
        using var connection=await connectionFactory.CreateOpenConnectionAsync(cancellationToken);
        await connection.ExecuteAsync(new CommandDefinition("""
            INSERT INTO POLOXI.Legal_AuthorityDecisionImpact
                (DecisionResearchNeedId,DecisionSessionId,DecisionBranchId,TenantId,DecisionSignalAdmitted,DependencyStateChanged,RecompetitionTriggered,WinnerChanged,OutcomeCode,Detail)
            VALUES
                (@DecisionResearchNeedId,@DecisionSessionId,@DecisionBranchId,@TenantId,@DecisionSignalAdmitted,@DependencyStateChanged,@RecompetitionTriggered,@WinnerChanged,@OutcomeCode,@Detail);
            """,new{impact.DecisionResearchNeedId,DecisionSessionId=decisionSessionId,impact.DecisionBranchId,TenantId=tenantId,impact.DecisionSignalAdmitted,impact.DependencyStateChanged,impact.RecompetitionTriggered,impact.WinnerChanged,impact.OutcomeCode,impact.Detail},cancellationToken:cancellationToken));
    }

    public async Task PersistOutputClaimProvenanceAsync(
        IReadOnlyCollection<DecisionOutputClaimProvenancePersistence> provenance,
        CancellationToken cancellationToken = default)
    {
        if (provenance.Count == 0)
            return;

        using var connection = await connectionFactory.CreateOpenConnectionAsync(cancellationToken);
        await connection.ExecuteAsync(new CommandDefinition("""
            INSERT INTO POLOXI.Legal_DecisionOutputClaimProvenance
                (OutputClaimProvenanceId, DecisionSessionId, ClaimId, SourceBranchId, SourceCandidateId,
                 DecisionEvidenceId, DecisionEvidenceAttachmentId, DecisionEvidenceVerificationId,
                 SourceSnapshotId, PassageRef, ClaimText, IsMaterial, MappingStateCode,
                 SourcePropositionId, MappingReasonCode, DispositionCode, TenantId, CreatedByUserId)
            VALUES
                (@OutputClaimProvenanceId, @DecisionSessionId, @ClaimId, @SourceBranchId, @SourceCandidateId,
                 @DecisionEvidenceId, @DecisionEvidenceAttachmentId, @DecisionEvidenceVerificationId,
                 @SourceSnapshotId, @PassageRef, @ClaimText, @IsMaterial, @MappingStateCode,
                 @SourcePropositionId, @MappingReasonCode, @DispositionCode, @TenantId, @ActorUserId);
            """, provenance, cancellationToken: cancellationToken));
    }

    public async Task PersistEvidenceVerificationsAsync(
        IReadOnlyCollection<DecisionEvidenceVerificationPersistence> verifications,
        CancellationToken cancellationToken = default)
    {
        if (verifications.Count == 0)
            return;

        using var connection = await connectionFactory.CreateOpenConnectionAsync(cancellationToken);
        using var transaction = connection.BeginTransaction(IsolationLevel.Serializable);
        foreach (var verification in verifications)
        {
            await connection.ExecuteAsync(new CommandDefinition("""
                IF @SourceSnapshotId IS NOT NULL AND NOT EXISTS
                    (SELECT 1 FROM POLOXI.Legal_EvidenceSourceSnapshot WHERE SourceSnapshotId = @SourceSnapshotId)
                BEGIN
                    INSERT INTO POLOXI.Legal_EvidenceSourceSnapshot
                        (SourceSnapshotId, DecisionEvidenceId, SourceProvider, SourceVersion, SourceRef,
                         ContentHash, PassageHash, PassageRef, ExtractionVersion, RetrievedDateUtc, TenantId)
                    VALUES
                        (@SourceSnapshotId, @DecisionEvidenceId, @SourceProvider, @SourceVersion,
                         @SourceRef,
                         @SourceContentHash, @PassageHash, @PassageRef, @ExtractionVersion, @EvaluatedDateUtc, @TenantId);
                END;

                DECLARE @NextVerificationVersion INT =
                    ISNULL((SELECT MAX(VerificationVersion)
                            FROM POLOXI.Legal_DecisionEvidenceVerification WITH (UPDLOCK, HOLDLOCK)
                            WHERE DecisionEvidenceId = @DecisionEvidenceId), 0) + 1;

                UPDATE POLOXI.Legal_DecisionEvidenceVerification
                   SET IsDeleted = 1
                 WHERE DecisionEvidenceId = @DecisionEvidenceId AND TenantId = @TenantId AND IsDeleted = 0;

                INSERT INTO POLOXI.Legal_DecisionEvidenceVerification
                    (DecisionEvidenceVerificationId, DecisionEvidenceId, DecisionSessionId, DecisionBranchId,
                     SourceTypeCode, ProfileCode, DispositionCode, IsVerified, IsDecisionAuthorized,
                     BlockingReasonsJson, MatterId, TenantId, EvaluatedDateUtc, CreatedByUserId,
                     MechanicalVerificationCount, SemanticVerificationCount, PoloxiDeepeningCount,
                     CacheHitCount, InputTokenCount, OutputTokenCount, LatencyMilliseconds,
                     SourceSnapshotId, ProfileVersion, VerificationVersion, RetrievedCount, PreScreenRejectedCount)
                VALUES
                    (@DecisionEvidenceVerificationId, @DecisionEvidenceId, @DecisionSessionId, @DecisionBranchId,
                     @SourceTypeCode, @ProfileCode, @DispositionCode, @IsVerified, @IsDecisionAuthorized,
                     @BlockingReasonsJson, @MatterId, @TenantId, @EvaluatedDateUtc, @ActorUserId,
                     @MechanicalVerificationCount, @SemanticVerificationCount, @PoloxiDeepeningCount,
                     @CacheHitCount, @InputTokenCount, @OutputTokenCount, @LatencyMilliseconds,
                     @SourceSnapshotId, @ProfileVersion, @NextVerificationVersion, @RetrievedCount, @PreScreenRejectedCount);
                """, verification, transaction, cancellationToken: cancellationToken));

            if (verification.Factors.Count > 0)
                await connection.ExecuteAsync(new CommandDefinition("""
                    INSERT INTO POLOXI.Legal_DecisionEvidenceVerificationFactor
                        (DecisionEvidenceVerificationFactorId, DecisionEvidenceVerificationId, FactorCode, StateCode,
                         ReasonCode, Reason, VerifiedValue, SourceRef, SupportingPassage, VerificationMethod,
                         SupportedComponentsJson, UnsupportedComponentsJson, EvaluatedDateUtc, TenantId, CreatedByUserId,
                         PassageRef, VerifierId, VerifierVersion)
                    VALUES
                        (@DecisionEvidenceVerificationFactorId, @DecisionEvidenceVerificationId, @FactorCode, @StateCode,
                         @ReasonCode, @Reason, @VerifiedValue, @SourceRef, @SupportingPassage, @VerificationMethod,
                         @SupportedComponentsJson, @UnsupportedComponentsJson, @EvaluatedDateUtc, @TenantId, @ActorUserId,
                         @PassageRef, @VerifierId, @VerifierVersion);
                    """, verification.Factors.Select(f => new
                    {
                        f.DecisionEvidenceVerificationFactorId,
                        verification.DecisionEvidenceVerificationId,
                        f.FactorCode,
                        f.StateCode,
                        f.ReasonCode,
                        f.Reason,
                        f.VerifiedValue,
                        f.SourceRef,
                        f.SupportingPassage,
                        f.VerificationMethod,
                        f.SupportedComponentsJson,
                        f.UnsupportedComponentsJson,
                        f.EvaluatedDateUtc,
                        f.PassageRef,
                        f.VerifierId,
                        f.VerifierVersion,
                        verification.TenantId,
                        verification.ActorUserId
                    }), transaction, cancellationToken: cancellationToken));
        }

        transaction.Commit();
    }

    public async Task<IReadOnlyCollection<DecisionEvidenceVerificationPersistence>> GetEvidenceVerificationsAsync(
        Guid tenantId, Guid decisionSessionId, CancellationToken cancellationToken = default)
    {
        using var connection = await connectionFactory.CreateOpenConnectionAsync(cancellationToken);
        var runs = (await connection.QueryAsync<DecisionEvidenceVerificationRow>(new CommandDefinition("""
            SELECT DecisionEvidenceVerificationId, DecisionEvidenceId, DecisionSessionId, DecisionBranchId,
                   SourceTypeCode, ProfileCode, DispositionCode, IsVerified, IsDecisionAuthorized,
                   BlockingReasonsJson, MatterId, TenantId, CreatedByUserId AS ActorUserId, EvaluatedDateUtc,
                   MechanicalVerificationCount, SemanticVerificationCount, PoloxiDeepeningCount,
                   CacheHitCount, InputTokenCount, OutputTokenCount, LatencyMilliseconds,
                   SourceSnapshotId, ProfileVersion, VerificationVersion
                   , RetrievedCount, PreScreenRejectedCount
            FROM POLOXI.Legal_DecisionEvidenceVerification
            WHERE TenantId = @TenantId AND DecisionSessionId = @DecisionSessionId AND IsDeleted = 0;
            """, new { TenantId = tenantId, DecisionSessionId = decisionSessionId }, cancellationToken: cancellationToken))).ToArray();
        if (runs.Length == 0)
            return [];

        var factors = (await connection.QueryAsync<DecisionEvidenceVerificationFactorRow>(new CommandDefinition("""
            SELECT f.DecisionEvidenceVerificationFactorId, f.DecisionEvidenceVerificationId, f.FactorCode,
                   f.StateCode, f.ReasonCode, f.Reason, f.VerifiedValue, f.SourceRef, f.SupportingPassage,
                    f.VerificationMethod, f.SupportedComponentsJson, f.UnsupportedComponentsJson, f.EvaluatedDateUtc,
                    f.PassageRef, f.VerifierId, f.VerifierVersion
            FROM POLOXI.Legal_DecisionEvidenceVerificationFactor f
            INNER JOIN POLOXI.Legal_DecisionEvidenceVerification v
                ON v.DecisionEvidenceVerificationId = f.DecisionEvidenceVerificationId
            WHERE v.TenantId = @TenantId AND v.DecisionSessionId = @DecisionSessionId
              AND v.IsDeleted = 0 AND f.IsDeleted = 0;
            """, new { TenantId = tenantId, DecisionSessionId = decisionSessionId }, cancellationToken: cancellationToken))).ToArray();
        var byRun = factors.GroupBy(f => f.DecisionEvidenceVerificationId).ToDictionary(g => g.Key, g => g.ToArray());
        return runs.Select(r => new DecisionEvidenceVerificationPersistence(
            r.DecisionEvidenceVerificationId, r.DecisionEvidenceId, r.DecisionSessionId, r.DecisionBranchId,
            r.SourceTypeCode, r.ProfileCode, r.DispositionCode, r.IsVerified, r.IsDecisionAuthorized,
            r.BlockingReasonsJson, r.MatterId, r.TenantId, r.ActorUserId, r.EvaluatedDateUtc,
            byRun.GetValueOrDefault(r.DecisionEvidenceVerificationId, []).Select(f =>
                new DecisionEvidenceVerificationFactorPersistence(
                    f.DecisionEvidenceVerificationFactorId, f.FactorCode, f.StateCode, f.ReasonCode,
                    f.Reason, f.VerifiedValue, f.SourceRef, f.SupportingPassage, f.VerificationMethod,
                    f.SupportedComponentsJson, f.UnsupportedComponentsJson, f.EvaluatedDateUtc)
                {
                    PassageRef = f.PassageRef,
                    VerifierId = f.VerifierId,
                    VerifierVersion = f.VerifierVersion,
                }).ToArray())
            {
                SourceSnapshotId = r.SourceSnapshotId,
                ProfileVersion = r.ProfileVersion,
                VerificationVersion = r.VerificationVersion,
                RetrievedCount = r.RetrievedCount,
                PreScreenRejectedCount = r.PreScreenRejectedCount,
                MechanicalVerificationCount = r.MechanicalVerificationCount,
                SemanticVerificationCount = r.SemanticVerificationCount,
                PoloxiDeepeningCount = r.PoloxiDeepeningCount,
                CacheHitCount = r.CacheHitCount,
                InputTokenCount = r.InputTokenCount,
                OutputTokenCount = r.OutputTokenCount,
                LatencyMilliseconds = r.LatencyMilliseconds,
            }).ToArray();
    }

    // Matter-scoped read of externally-researched, verified authority evidence for the ExternalResearch
    // decision channel. Restricts to verification rows whose SourceTypeCode is an external legal-authority
    // type and joins the retrieved DecisionEvidence source plus optional provider from the source snapshot.
    // Only the qualitative verification lifecycle crosses the boundary; no numeric factor is projected.
    public async Task<IReadOnlyCollection<ExternalResearchEvidenceDto>> GetMatterExternalResearchEvidenceAsync(
        Guid tenantId, Guid decisionMatterId, CancellationToken cancellationToken = default)
    {
        using var connection = await connectionFactory.CreateOpenConnectionAsync(cancellationToken);
        var rows = await connection.QueryAsync<ExternalResearchEvidenceDto>(new CommandDefinition("""
            SELECT v.DecisionEvidenceVerificationId,
                   v.DecisionEvidenceId,
                   v.SourceTypeCode,
                   v.DispositionCode,
                   v.IsVerified,
                   v.IsDecisionAuthorized,
                   snap.SourceProvider AS SourceProvider,
                   e.SourceRef   AS SourceRef,
                   e.SourceTitle AS SourceTitle,
                   e.Snippet     AS Snippet,
                   v.EvaluatedDateUtc
            FROM POLOXI.Legal_DecisionEvidenceVerification v
            INNER JOIN POLOXI.Legal_DecisionEvidence e
                ON e.DecisionEvidenceId = v.DecisionEvidenceId AND e.IsDeleted = 0
            LEFT JOIN POLOXI.Legal_EvidenceSourceSnapshot snap
                ON snap.SourceSnapshotId = v.SourceSnapshotId
            WHERE v.TenantId = @TenantId
              AND v.MatterId = @MatterId
              AND v.IsDeleted = 0
              AND v.SourceTypeCode IN
                  (N'CASE_LAW', N'STATUTE', N'REGULATION', N'ADMINISTRATIVE_AUTHORITY', N'SECONDARY_AUTHORITY');
            """, new { TenantId = tenantId, MatterId = decisionMatterId }, cancellationToken: cancellationToken));
        return rows.ToArray();
    }

    public async Task<DecisionV2Settings> GetV2SettingsAsync(CancellationToken cancellationToken = default)
    {
        using var connection = await connectionFactory.CreateOpenConnectionAsync(cancellationToken);
        var rows = await connection.QueryAsync<(string SettingKey, string SettingValue)>(new CommandDefinition(
            "SELECT SettingKey, SettingValue FROM POLOXI.Legal_DecisionSetting WHERE IsDeleted = 0;",
            cancellationToken: cancellationToken));
        var map = rows.ToDictionary(r => r.SettingKey, r => r.SettingValue, StringComparer.OrdinalIgnoreCase);

        bool B(string key, bool fallback) => map.TryGetValue(key, out var v) && bool.TryParse(v, out var b) ? b : fallback;
        double D(string key, double fallback) => map.TryGetValue(key, out var v) && double.TryParse(v, NumberStyles.Any, CultureInfo.InvariantCulture, out var d) ? d : fallback;
        int I(string key, int fallback) => map.TryGetValue(key, out var v) && int.TryParse(v, NumberStyles.Any, CultureInfo.InvariantCulture, out var i) ? i : fallback;

        return new DecisionV2Settings(
            B("Decision.V2.UseDependencyGraph.Default", true),
            D("Decision.V2.Materiality.Threshold", 0.50),
            D("Decision.V2.Readiness.MinAuthorityVerified", 1.00),
            D("Decision.V2.Readiness.LosingSideMargin", 0.05),
            I("Decision.V2.Propagation.MaxDepth", 6),
            I("Decision.V2.Readiness.MaxHighImpactFrontier", 0),
            B("Decision.V2.ApplyVerifiedSignalsToRanking", false),
            B("Decision.Discovery.BranchFirst.Enabled", false));
    }

    public async Task<IReadOnlyCollection<DecisionExecutionModeDto>> GetExecutionModesAsync(CancellationToken cancellationToken = default)
    {
        using var connection = await connectionFactory.CreateOpenConnectionAsync(cancellationToken);
        var rows = await connection.QueryAsync<DecisionExecutionModeDto>(new CommandDefinition(
            """
            SELECT ExecutionModeCode, DisplayName, Description, DefaultModelCode, AllowReplay, IsProductionAllowed, SortOrder, IsActive,
                   ProviderTypeCode, EndpointReference, ApiVersion, Temperature, MaxOutputTokens, TimeoutSeconds
            FROM POLOXI.Legal_DecisionExecutionMode
            WHERE IsDeleted = 0 AND IsActive = 1
            ORDER BY SortOrder, DisplayName;
            """,
            cancellationToken: cancellationToken));
        return rows.ToArray();
    }

    public async Task SaveExecutionModeAsync(SaveDecisionExecutionModeRequest request, Guid actorUserId, CancellationToken cancellationToken = default)
    {
        using var connection = await connectionFactory.CreateOpenConnectionAsync(cancellationToken);
        await connection.ExecuteAsync(new CommandDefinition(
            """
            UPDATE POLOXI.Legal_DecisionExecutionMode
            SET DisplayName        = @DisplayName,
                Description         = @Description,
                DefaultModelCode    = @DefaultModelCode,
                AllowReplay         = @AllowReplay,
                IsProductionAllowed = @IsProductionAllowed,
                ProviderTypeCode    = @ProviderTypeCode,
                EndpointReference   = @EndpointReference,
                ApiVersion          = @ApiVersion,
                Temperature         = @Temperature,
                MaxOutputTokens     = @MaxOutputTokens,
                TimeoutSeconds      = @TimeoutSeconds,
                ModifiedDateUtc     = SYSUTCDATETIME(),
                ModifiedByUserId    = @ActorUserId
            WHERE ExecutionModeCode = @ExecutionModeCode AND IsDeleted = 0;
            """,
            new
            {
                request.ExecutionModeCode,
                request.DisplayName,
                request.Description,
                request.DefaultModelCode,
                request.AllowReplay,
                request.IsProductionAllowed,
                request.ProviderTypeCode,
                request.EndpointReference,
                request.ApiVersion,
                request.Temperature,
                request.MaxOutputTokens,
                request.TimeoutSeconds,
                ActorUserId = actorUserId
            },
            cancellationToken: cancellationToken));
    }

    public async Task<IReadOnlyCollection<DecisionContextDto>> GetContextsAsync(CancellationToken cancellationToken = default)
    {
        using var connection = await connectionFactory.CreateOpenConnectionAsync(cancellationToken);
        var rows = await connection.QueryAsync<DecisionContextDto>(new CommandDefinition(
            "SELECT ContextCode, DisplayName, Description, IsDefault FROM POLOXI.Legal_DecisionContext WHERE IsDeleted = 0 AND IsActive = 1 ORDER BY SortOrder, DisplayName;",
            cancellationToken: cancellationToken));
        return rows.ToArray();
    }

    public async Task<IReadOnlyCollection<DecisionModelRouteDto>> GetModelRoutesAsync(CancellationToken cancellationToken = default)
    {
        using var connection = await connectionFactory.CreateOpenConnectionAsync(cancellationToken);
        var rows = await connection.QueryAsync<DecisionModelRouteDto>(new CommandDefinition(
            """
            SELECT FeatureCode, ProviderTypeCode, ModelCode, DeploymentName, EndpointReference, CredentialReference,
                   ApiVersion, TimeoutSeconds, MaxOutputTokens, Temperature, Priority
            FROM POLOXI.Legal_DecisionModelRoute
            WHERE IsDeleted = 0 AND IsActive = 1
            ORDER BY Priority;
            """,
            cancellationToken: cancellationToken));
        return rows.ToArray();
    }

    public async Task SaveModelRouteAsync(
        Guid actorUserId,
        SaveDecisionModelRouteRequest request,
        CancellationToken cancellationToken = default)
    {
        using var connection = await connectionFactory.CreateOpenConnectionAsync(cancellationToken);
        var affected = await connection.ExecuteAsync(new CommandDefinition(
            """
            UPDATE POLOXI.Legal_DecisionModelRoute
            SET ProviderTypeCode = @ProviderTypeCode,
                ModelCode = @ModelCode,
                DeploymentName = @DeploymentName,
                EndpointReference = @EndpointReference,
                CredentialReference = @CredentialReference,
                ApiVersion = @ApiVersion,
                TimeoutSeconds = @TimeoutSeconds,
                MaxOutputTokens = @MaxOutputTokens,
                Temperature = @Temperature,
                Priority = @Priority,
                IsActive = @IsActive,
                ModifiedDateUtc = SYSUTCDATETIME(),
                ModifiedByUserId = @ActorUserId
            WHERE FeatureCode = @FeatureCode AND IsDeleted = 0;
            """,
            new
            {
                FeatureCode = request.FeatureCode.Trim(),
                ProviderTypeCode = request.ProviderTypeCode.Trim(),
                ModelCode = request.ModelCode.Trim(),
                DeploymentName = request.DeploymentName.Trim(),
                EndpointReference = request.EndpointReference.Trim(),
                CredentialReference = string.IsNullOrWhiteSpace(request.CredentialReference) ? null : request.CredentialReference.Trim(),
                ApiVersion = request.ApiVersion.Trim(),
                request.TimeoutSeconds,
                request.MaxOutputTokens,
                request.Temperature,
                request.Priority,
                request.IsActive,
                ActorUserId = actorUserId,
            },
            cancellationToken: cancellationToken));
        if (affected == 0)
            throw new InvalidOperationException($"Decision model route '{request.FeatureCode}' was not found.");
    }

    public async Task<DecisionPromptDefinition?> GetPromptAsync(string promptCode, CancellationToken cancellationToken = default)
    {
        using var connection = await connectionFactory.CreateOpenConnectionAsync(cancellationToken);
        return await connection.QuerySingleOrDefaultAsync<DecisionPromptDefinition>(new CommandDefinition(
            """
            SELECT TOP 1 PromptCode, StageCode, SystemPrompt, UserPromptTemplate, OutputSchemaJson
            FROM POLOXI.Legal_DecisionPrompt
            WHERE IsDeleted = 0 AND IsActive = 1 AND PromptCode = @PromptCode;
            """,
            new { PromptCode = promptCode },
            cancellationToken: cancellationToken));
    }

    public async Task<IReadOnlyCollection<DecisionPromptConfigurationDto>> GetPromptConfigurationsAsync(CancellationToken cancellationToken = default)
    {
        using var connection = await connectionFactory.CreateOpenConnectionAsync(cancellationToken);
        var rows = await connection.QueryAsync<DecisionPromptConfigurationDto>(new CommandDefinition(
            """
            SELECT PromptCode, StageCode, SystemPrompt, UserPromptTemplate, OutputSchemaJson,
                   IsActive, CreatedDateUtc, ModifiedDateUtc
            FROM POLOXI.Legal_DecisionPrompt
            WHERE IsDeleted = 0
            ORDER BY StageCode, PromptCode;
            """,
            cancellationToken: cancellationToken));
        return rows.ToArray();
    }

    public async Task SavePromptConfigurationAsync(
        Guid actorUserId,
        SaveDecisionPromptConfigurationRequest request,
        CancellationToken cancellationToken = default)
    {
        using var connection = await connectionFactory.CreateOpenConnectionAsync(cancellationToken);
        var affected = await connection.ExecuteAsync(new CommandDefinition(
            """
            UPDATE POLOXI.Legal_DecisionPrompt
            SET StageCode = @StageCode,
                SystemPrompt = @SystemPrompt,
                UserPromptTemplate = @UserPromptTemplate,
                OutputSchemaJson = @OutputSchemaJson,
                IsActive = @IsActive,
                ModifiedDateUtc = SYSUTCDATETIME(),
                ModifiedByUserId = @ActorUserId
            WHERE PromptCode = @PromptCode AND IsDeleted = 0;
            """,
            new
            {
                PromptCode = request.PromptCode.Trim(),
                StageCode = request.StageCode.Trim(),
                SystemPrompt = request.SystemPrompt.Trim(),
                UserPromptTemplate = request.UserPromptTemplate.Trim(),
                OutputSchemaJson = string.IsNullOrWhiteSpace(request.OutputSchemaJson) ? null : request.OutputSchemaJson.Trim(),
                request.IsActive,
                ActorUserId = actorUserId,
            },
            cancellationToken: cancellationToken));
        if (affected == 0)
            throw new InvalidOperationException($"Decision prompt '{request.PromptCode}' was not found.");
    }

    public async Task CreatePromptConfigurationAsync(
        Guid tenantId,
        Guid actorUserId,
        CreateDecisionPromptConfigurationRequest request,
        CancellationToken cancellationToken = default)
    {
        using var connection = await connectionFactory.CreateOpenConnectionAsync(cancellationToken);
        var exists = await connection.ExecuteScalarAsync<int>(new CommandDefinition(
            """
            SELECT COUNT(1) FROM POLOXI.Legal_DecisionPrompt
            WHERE PromptCode = @PromptCode AND IsDeleted = 0;
            """,
            new { PromptCode = request.PromptCode.Trim() },
            cancellationToken: cancellationToken));
        if (exists > 0)
            throw new InvalidOperationException($"Decision prompt '{request.PromptCode}' already exists.");

        await connection.ExecuteAsync(new CommandDefinition(
            """
            INSERT INTO POLOXI.Legal_DecisionPrompt
                (DecisionPromptId, PromptCode, StageCode, SystemPrompt, UserPromptTemplate, OutputSchemaJson,
                 IsActive, TenantId, CreatedByUserId)
            VALUES
                (NEWID(), @PromptCode, @StageCode, @SystemPrompt, @UserPromptTemplate, @OutputSchemaJson,
                 @IsActive, @TenantId, @ActorUserId);
            """,
            new
            {
                PromptCode = request.PromptCode.Trim(),
                StageCode = request.StageCode.Trim(),
                SystemPrompt = request.SystemPrompt.Trim(),
                UserPromptTemplate = request.UserPromptTemplate.Trim(),
                OutputSchemaJson = string.IsNullOrWhiteSpace(request.OutputSchemaJson) ? null : request.OutputSchemaJson.Trim(),
                request.IsActive,
                TenantId = tenantId == Guid.Empty ? (Guid?)null : tenantId,
                ActorUserId = actorUserId == Guid.Empty ? (Guid?)null : actorUserId,
            },
            cancellationToken: cancellationToken));
    }

    public async Task DeletePromptConfigurationAsync(
        Guid actorUserId,
        string promptCode,
        CancellationToken cancellationToken = default)
    {
        using var connection = await connectionFactory.CreateOpenConnectionAsync(cancellationToken);
        var affected = await connection.ExecuteAsync(new CommandDefinition(
            """
            UPDATE POLOXI.Legal_DecisionPrompt
            SET IsDeleted = 1,
                ModifiedDateUtc = SYSUTCDATETIME(),
                ModifiedByUserId = @ActorUserId
            WHERE PromptCode = @PromptCode AND IsDeleted = 0;
            """,
            new { PromptCode = promptCode.Trim(), ActorUserId = actorUserId },
            cancellationToken: cancellationToken));
        if (affected == 0)
            throw new InvalidOperationException($"Decision prompt '{promptCode}' was not found.");
    }

    public async Task<IReadOnlyCollection<DecisionSettingDto>> GetSettingsAsync(string? keyPrefix = null, CancellationToken cancellationToken = default)
    {
        using var connection = await connectionFactory.CreateOpenConnectionAsync(cancellationToken);
        var rows = await connection.QueryAsync<DecisionSettingDto>(new CommandDefinition(
            """
            SELECT SettingKey, SettingValue, DataTypeCode, Description, CreatedDateUtc, ModifiedDateUtc
            FROM POLOXI.Legal_DecisionSetting
            WHERE IsDeleted = 0
              AND (@KeyPrefix IS NULL OR SettingKey LIKE @KeyPrefix + N'%')
            ORDER BY SettingKey;
            """,
            new { KeyPrefix = string.IsNullOrWhiteSpace(keyPrefix) ? null : keyPrefix },
            cancellationToken: cancellationToken));
        return rows.ToArray();
    }

    public async Task<Legal.Application.Features.Intelligence.Decision.Core.FactBindingConfig?> GetFactBindingConfigAsync(CancellationToken cancellationToken = default)
    {
        // The 0339 config tables are optional infrastructure. If they are not yet present, return null so the
        // caller falls back to the validator's embedded DefaultConfig (deterministic guardrails always run).
        using var connection = await connectionFactory.CreateOpenConnectionAsync(cancellationToken);

        var tablesExist = await connection.ExecuteScalarAsync<int>(new CommandDefinition(
            """
            SELECT CASE WHEN OBJECT_ID(N'POLOXI.Legal_FactBindingKind', N'U') IS NOT NULL
                         AND OBJECT_ID(N'POLOXI.Legal_FactBindingRule', N'U') IS NOT NULL
                        THEN 1 ELSE 0 END;
            """,
            cancellationToken: cancellationToken));
        if (tablesExist == 0)
            return null;

        var kindRows = await connection.QueryAsync<(string Scope, string KindCode, string KeywordPattern, int MatchPriority)>(new CommandDefinition(
            """
            SELECT Scope, KindCode, KeywordPattern, MatchPriority
            FROM POLOXI.Legal_FactBindingKind
            WHERE IsDeleted = 0 AND IsActive = 1 AND TenantId IS NULL
            ORDER BY Scope, MatchPriority DESC;
            """,
            cancellationToken: cancellationToken));

        var ruleRows = await connection.QueryAsync<(string FieldKindCode, string PropositionKindCode, string Admissibility, string? Rationale)>(new CommandDefinition(
            """
            SELECT FieldKindCode, PropositionKindCode, Admissibility, Rationale
            FROM POLOXI.Legal_FactBindingRule
            WHERE IsDeleted = 0 AND IsActive = 1 AND TenantId IS NULL;
            """,
            cancellationToken: cancellationToken));

        var kindRules = kindRows
            .Select(r => new Legal.Application.Features.Intelligence.Decision.Core.FactBindingKindRule(
                r.Scope,
                r.KindCode,
                (r.KeywordPattern ?? string.Empty)
                    .Split([' ', ',', ';'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries),
                r.MatchPriority))
            .ToArray();

        var admissibilityRules = ruleRows
            .Select(r => new Legal.Application.Features.Intelligence.Decision.Core.FactBindingAdmissibilityRule(
                r.FieldKindCode,
                r.PropositionKindCode,
                string.Equals(r.Admissibility, "ALLOW", StringComparison.OrdinalIgnoreCase),
                r.Rationale))
            .ToArray();

        if (kindRules.Length == 0 && admissibilityRules.Length == 0)
            return null;

        return new Legal.Application.Features.Intelligence.Decision.Core.FactBindingConfig(kindRules, admissibilityRules);
    }

    public async Task SaveSettingAsync(
        Guid actorUserId,
        SaveDecisionSettingRequest request,
        CancellationToken cancellationToken = default)
    {
        using var connection = await connectionFactory.CreateOpenConnectionAsync(cancellationToken);
        var affected = await connection.ExecuteAsync(new CommandDefinition(
            """
            UPDATE POLOXI.Legal_DecisionSetting
            SET SettingValue = @SettingValue,
                ModifiedDateUtc = SYSUTCDATETIME(),
                ModifiedByUserId = @ActorUserId
            WHERE SettingKey = @SettingKey AND IsDeleted = 0;
            """,
            new
            {
                SettingKey = request.SettingKey.Trim(),
                SettingValue = request.SettingValue.Trim(),
                ActorUserId = actorUserId,
            },
            cancellationToken: cancellationToken));
        if (affected == 0)
            throw new InvalidOperationException($"Decision setting '{request.SettingKey}' was not found.");
    }

    public async Task PersistSessionAsync(DecisionSessionPersistence session, CancellationToken cancellationToken = default)
    {
        using var connection = await connectionFactory.CreateOpenConnectionAsync(cancellationToken);
        using var transaction = connection.BeginTransaction();

        await connection.ExecuteAsync(new CommandDefinition(
            """
            INSERT INTO POLOXI.Legal_DecisionSession
                (DecisionSessionId, QueryText, ContextCode, ModelCode, UsePoloxiEngine, StatusCode, TerminalStateCode,
                 TerminationReason, WinnerCandidateId, ContractCompleteness, CandidateEntropy, DecisionMargin, DepthReached,
                 LlmCallCount, DurationMs, FinalAnswer, ClarificationQuestion, ClarificationTarget, CorrelationId,
                 MatterId, NextBestActionText, NextBestActionImpactCode, NextBestActionRationale,
                 ResearchStatusCode, ResearchFailureDetail, ParentDecisionSessionId,
                 MatterJurisdiction, GoverningLaw, CourtOrForum, AuthorityCutoffDate, AuthorityScopeJson,
                 TenantId, CreatedByUserId, ModeCode)
            VALUES
                (@DecisionSessionId, @QueryText, @ContextCode, @ModelCode, @UsePoloxiEngine, @StatusCode, @TerminalStateCode,
                 @TerminationReason, @WinnerCandidateId, @ContractCompleteness, @CandidateEntropy, @DecisionMargin, @DepthReached,
                 @LlmCallCount, @DurationMs, @FinalAnswer, @ClarificationQuestion, @ClarificationTarget, @CorrelationId,
                 @MatterId, @NextBestActionText, @NextBestActionImpactCode, @NextBestActionRationale,
                 @ResearchStatusCode, @ResearchFailureDetail, @ParentDecisionSessionId,
                 @MatterJurisdiction, @GoverningLaw, @CourtOrForum, @AuthorityCutoffDate, @AuthorityScopeJson,
                 @TenantId, @ActorUserId, @ModeCode);
            """,
            new
            {
                session.DecisionSessionId, session.QueryText, session.ContextCode, session.ModelCode, session.UsePoloxiEngine,
                session.StatusCode, session.TerminalStateCode, session.TerminationReason, session.WinnerCandidateId,
                session.ContractCompleteness, session.CandidateEntropy, session.DecisionMargin, session.DepthReached,
                session.LlmCallCount, session.DurationMs, session.FinalAnswer, session.ClarificationQuestion,
                session.ClarificationTarget, session.CorrelationId, session.MatterId, session.NextBestActionText,
                session.NextBestActionImpactCode, session.NextBestActionRationale,
                session.ResearchStatusCode, session.ResearchFailureDetail, session.ParentDecisionSessionId,
                session.MatterJurisdiction, session.GoverningLaw, session.CourtOrForum,
                AuthorityCutoffDate = session.AuthorityCutoffDate?.ToDateTime(TimeOnly.MinValue),
                AuthorityScopeJson=session.AuthorityScope is null?null:JsonSerializer.Serialize(session.AuthorityScope),
                session.TenantId, session.ActorUserId, session.ModeCode
            },
            transaction, cancellationToken: cancellationToken));

        if (session.Candidates.Count > 0)
            await connection.ExecuteAsync(new CommandDefinition(
                """
                INSERT INTO POLOXI.Legal_DecisionCandidate
                    (DecisionCandidateId, DecisionSessionId, CandidateCode, DisplayName, Outcome, LegalSupport, FactSupport,
                     EvidenceSupport, AuthoritySupport, VerificationScore, Uncertainty, Discrimination, RankingImpact, Diversity,
                     RedundancyPenalty, CompositeScore, DecisionSupportCeiling, RankOrder, IsWinner, IsEliminated, ProposedScore, OriginatingOutcomeNodeIds, TenantId, CreatedByUserId)
                VALUES
                    (@DecisionCandidateId, @DecisionSessionId, @CandidateCode, @DisplayName, @Outcome, @LegalSupport, @FactSupport,
                     @EvidenceSupport, @AuthoritySupport, @Verification, @Uncertainty, @Discrimination, @RankingImpact, @Diversity,
                     @RedundancyPenalty, @CompositeScore, @DecisionSupportCeiling, @RankOrder, @IsWinner, @IsEliminated, @ProposedScore, @OriginatingOutcomeNodeIds, @TenantId, @ActorUserId);
                """,
                session.Candidates.Select(c => new
                {
                    c.DecisionCandidateId, session.DecisionSessionId, c.CandidateCode, c.DisplayName, c.Outcome, c.LegalSupport,
                    c.FactSupport, c.EvidenceSupport, c.AuthoritySupport, c.Verification, c.Uncertainty, c.Discrimination,
                    c.RankingImpact, c.Diversity, c.RedundancyPenalty, c.CompositeScore, c.DecisionSupportCeiling, c.RankOrder,
                    c.IsWinner, c.IsEliminated, c.ProposedScore, c.OriginatingOutcomeNodeIds, session.TenantId, session.ActorUserId
                }),
                transaction, cancellationToken: cancellationToken));

        if (session.Branches.Count > 0)
            await connection.ExecuteAsync(new CommandDefinition(
                """
                INSERT INTO POLOXI.Legal_DecisionBranch
                    (DecisionBranchId, DecisionSessionId, ParentDecisionBranchId, LevelNumber, BranchCode, DisplayName, Interpretation,
                     BranchStateCode, InformationValue, DecisionRelevance, FlipPotential, EvidenceAvailability, AdvScore, Cost,
                     IsOnFrontier, StopReason, SortOrder, GenerationOriginCode, DecisionDomainConceptId, DomainConceptCode,
                     GuardrailMatchScore, GuardrailActionCode, GuardrailVersion, TenantId, CreatedByUserId)
                VALUES
                    (@DecisionBranchId, @DecisionSessionId, @ParentDecisionBranchId, @LevelNumber, @BranchCode, @DisplayName, @Interpretation,
                     @BranchStateCode, @InformationValue, @DecisionRelevance, @FlipPotential, @EvidenceAvailability, @AdvScore, @Cost,
                     @IsOnFrontier, @StopReason, @SortOrder, @GenerationOriginCode, @DecisionDomainConceptId, @DomainConceptCode,
                     @GuardrailMatchScore, @GuardrailActionCode, @GuardrailVersion, @TenantId, @ActorUserId);
                """,
                session.Branches.Select(b => new
                {
                    b.DecisionBranchId, session.DecisionSessionId, b.ParentDecisionBranchId, b.LevelNumber, b.BranchCode, b.DisplayName,
                    b.Interpretation, b.BranchStateCode, b.InformationValue, b.DecisionRelevance, b.FlipPotential, b.EvidenceAvailability,
                    b.AdvScore, b.Cost, b.IsOnFrontier, b.StopReason, b.SortOrder, b.GenerationOriginCode, b.DecisionDomainConceptId,
                    b.DomainConceptCode, b.GuardrailMatchScore, b.GuardrailActionCode, b.GuardrailVersion,
                    session.TenantId, session.ActorUserId
                }),
                transaction, cancellationToken: cancellationToken));

        if (session.Evidence.Count > 0)
            await connection.ExecuteAsync(new CommandDefinition(
                """
                INSERT INTO POLOXI.Legal_DecisionEvidence
                    (DecisionEvidenceId, DecisionSessionId, DecisionBranchId, SourceRef, SourceTitle, Snippet, IdentityFactor,
                     CitationFactor, HoldingFactor, WeightFactor, PropositionFit, VerificationValue, VerificationStatus, LifecycleState,
                     SupportedObjective, SupportingPassage, TenantId, CreatedByUserId)
                VALUES
                    (@DecisionEvidenceId, @DecisionSessionId, @DecisionBranchId, @SourceRef, @SourceTitle, @Snippet, @IdentityFactor,
                     @CitationFactor, @HoldingFactor, @WeightFactor, @PropositionFit, @VerificationValue, @VerificationStatus, @LifecycleState,
                     @SupportedObjective, @SupportingPassage, @TenantId, @ActorUserId);
                """,
                session.Evidence.Select(e => new
                {
                    e.DecisionEvidenceId, session.DecisionSessionId, e.DecisionBranchId, e.SourceRef, e.SourceTitle, e.Snippet,
                    e.IdentityFactor, e.CitationFactor, e.HoldingFactor, e.WeightFactor, e.PropositionFit, e.VerificationValue,
                    e.VerificationStatus, e.LifecycleState, e.SupportedObjective, e.SupportingPassage, session.TenantId, session.ActorUserId
                }),
                transaction, cancellationToken: cancellationToken));

        if (session.FlipPoints.Count > 0)
            await connection.ExecuteAsync(new CommandDefinition(
                """
                INSERT INTO POLOXI.Legal_DecisionFlipPoint
                    (DecisionFlipPointId, DecisionSessionId, DecisionBranchId, Description, ChangeCost, WinnerChanges, RankDelta, TargetCandidateId, TargetCandidateCode, PolarityCode, TenantId, CreatedByUserId)
                VALUES
                    (@DecisionFlipPointId, @DecisionSessionId, @DecisionBranchId, @Description, @ChangeCost, @WinnerChanges, @RankDelta, @TargetCandidateId, @TargetCandidateCode, @PolarityCode, @TenantId, @ActorUserId);
                """,
                session.FlipPoints.Select(f => new
                {
                    f.DecisionFlipPointId, session.DecisionSessionId, f.DecisionBranchId, f.Description, f.ChangeCost, f.WinnerChanges,
                    f.RankDelta, f.TargetCandidateId, f.TargetCandidateCode, f.PolarityCode, session.TenantId, session.ActorUserId
                }),
                transaction, cancellationToken: cancellationToken));

        if (session.Events.Count > 0)
            await connection.ExecuteAsync(new CommandDefinition(
                """
                INSERT INTO POLOXI.Legal_DecisionEvent
                    (DecisionEventId, DecisionSessionId, ParentDecisionEventId, SequenceNumber, EventType, StageCode, PayloadJson, ProvenanceJson, TenantId, CreatedByUserId)
                VALUES
                    (@DecisionEventId, @DecisionSessionId, @ParentDecisionEventId, @SequenceNumber, @EventType, @StageCode, @PayloadJson, @ProvenanceJson, @TenantId, @ActorUserId);
                """,
                session.Events.Select(ev => new
                {
                    ev.DecisionEventId, session.DecisionSessionId, ev.ParentDecisionEventId, ev.SequenceNumber, ev.EventType,
                    ev.StageCode, ev.PayloadJson, ev.ProvenanceJson, session.TenantId, session.ActorUserId
                }),
                transaction, cancellationToken: cancellationToken));

        // Branch-first (DECISION_DISCOVERY_V2) enrichment (§4): explicit Candidate × Branch relations.
        if (session.CandidateBranchRelations.Count > 0)
            await connection.ExecuteAsync(new CommandDefinition(
                """
                INSERT INTO POLOXI.Legal_DecisionCandidateBranchRelation
                    (DecisionCandidateBranchRelationId, DecisionSessionId, DecisionCandidateId, DecisionBranchId, RelationTypeCode, Rationale, TenantId, CreatedByUserId)
                VALUES
                    (@DecisionCandidateBranchRelationId, @DecisionSessionId, @DecisionCandidateId, @DecisionBranchId, @RelationTypeCode, @Rationale, @TenantId, @ActorUserId);
                """,
                session.CandidateBranchRelations.Select(r => new
                {
                    r.DecisionCandidateBranchRelationId, session.DecisionSessionId, r.DecisionCandidateId, r.DecisionBranchId,
                    r.RelationTypeCode, r.Rationale, session.TenantId, session.ActorUserId
                }),
                transaction, cancellationToken: cancellationToken));

        // Branch-first (DECISION_DISCOVERY_V2) enrichment (§5,§6): unresolved propositions + fact
        // provenance persisted as typed dependency nodes carrying evidence/authority needs & verification.
        if (session.Dependencies.Count > 0)
            await connection.ExecuteAsync(new CommandDefinition(
                """
                INSERT INTO POLOXI.Legal_DecisionDependency
                    (DecisionDependencyId, DecisionSessionId, DecisionCandidateId, NodeKind, Statement, Support, IsEssential, FailureCode,
                     ProvenanceCode, EvidenceNeeded, AuthorityNeeded, IsVerified, LinkedBranchCode, TenantId, CreatedByUserId)
                VALUES
                    (@DecisionDependencyId, @DecisionSessionId, @DecisionCandidateId, @NodeKind, @Statement, @Support, @IsEssential, @FailureCode,
                     @ProvenanceCode, @EvidenceNeeded, @AuthorityNeeded, @IsVerified, @LinkedBranchCode, @TenantId, @ActorUserId);
                """,
                session.Dependencies.Select(d => new
                {
                    d.DecisionDependencyId, session.DecisionSessionId, d.DecisionCandidateId, d.NodeKind, d.Statement, d.Support,
                    d.IsEssential, d.FailureCode, d.ProvenanceCode, d.EvidenceNeeded, d.AuthorityNeeded, d.IsVerified,
                    d.LinkedBranchCode, session.TenantId, session.ActorUserId
                }),
                transaction, cancellationToken: cancellationToken));

        // Branch-first (DECISION_DISCOVERY_V2) enrichment (§1): the first-class DecisionIntent (the
        // specific decision + its scope) persisted one-per-session. Descriptive proposal-stage content.
        if (session.DecisionIntent is { } intent)
            await connection.ExecuteAsync(new CommandDefinition(
                """
                INSERT INTO POLOXI.Legal_DecisionIntent
                    (DecisionIntentId, DecisionSessionId, DecisionTarget, DecisionType, RequestedDisposition, CurrentOutcome,
                     DecisionScope, TimeHorizon, ProceduralStage, UserConstraints, MaterialAmbiguity, TenantId, CreatedByUserId)
                VALUES
                    (@DecisionIntentId, @DecisionSessionId, @DecisionTarget, @DecisionType, @RequestedDisposition, @CurrentOutcome,
                     @DecisionScope, @TimeHorizon, @ProceduralStage, @UserConstraints, @MaterialAmbiguity, @TenantId, @ActorUserId);
                """,
                new
                {
                    intent.DecisionIntentId, session.DecisionSessionId, intent.DecisionTarget, intent.DecisionType,
                    intent.RequestedDisposition, intent.CurrentOutcome, intent.DecisionScope, intent.TimeHorizon,
                    intent.ProceduralStage, intent.UserConstraints, intent.MaterialAmbiguity, session.TenantId, session.ActorUserId
                },
                transaction, cancellationToken: cancellationToken));

        // R1 Outcome Proposal Hierarchy (§2 DISCOVERY): the outcome-interpretation nodes (O1, O1.1, …)
        // persisted per session as a first-class DISCOVERY artifact. NEVER evaluation branches; they
        // carry no evidentiary support and do not influence POLOXI Core's Branch/Candidate scoring.
        if (session.OutcomeNodes.Count > 0)
            await connection.ExecuteAsync(new CommandDefinition(
                """
                INSERT INTO POLOXI.Legal_DecisionOutcomeNode
                    (DecisionOutcomeNodeId, DecisionSessionId, OutcomeNodeCode, ParentOutcomeNodeCode, LevelNumber, Title,
                     Description, DistinguishingProposition, SortOrder, RelationshipToDecisionTarget, NormalizationStatus, NormalizationReason, TenantId, CreatedByUserId)
                VALUES
                    (@DecisionOutcomeNodeId, @DecisionSessionId, @OutcomeNodeCode, @ParentOutcomeNodeCode, @LevelNumber, @Title,
                     @Description, @DistinguishingProposition, @SortOrder, @RelationshipToDecisionTarget, @NormalizationStatus, @NormalizationReason, @TenantId, @ActorUserId);
                """,
                session.OutcomeNodes.Select(o => new
                {
                    o.DecisionOutcomeNodeId, session.DecisionSessionId, o.OutcomeNodeCode, o.ParentOutcomeNodeCode, o.LevelNumber,
                    o.Title, o.Description, o.DistinguishingProposition, o.SortOrder, o.RelationshipToDecisionTarget, o.NormalizationStatus, o.NormalizationReason, session.TenantId, session.ActorUserId
                }),
                transaction, cancellationToken: cancellationToken));

        transaction.Commit();
    }

    public async Task PersistClarificationAsync(
        DecisionClarificationPersistence clarification,
        CancellationToken cancellationToken = default)
    {
        using var connection = await connectionFactory.CreateOpenConnectionAsync(cancellationToken);
        await connection.ExecuteAsync(new CommandDefinition(
            """
            INSERT INTO POLOXI.Legal_DecisionClarification
                (DecisionClarificationId, DecisionSessionId, ParentDecisionSessionId, Question, Target, Answer,
                 DecisionBranchId, DecisionCandidateId, DecisionGraphNodeId, DecisionGraphEdgeId, ScopeCode,
                 TenantId, CreatedDateUtc, CreatedByUserId)
            SELECT @DecisionClarificationId, @DecisionSessionId, @ParentDecisionSessionId, @Question, @Target, @Answer,
                   @DecisionBranchId, @DecisionCandidateId, @DecisionGraphNodeId, @DecisionGraphEdgeId, @ScopeCode,
                   @TenantId, @CreatedDateUtc, @ActorUserId
            WHERE EXISTS (SELECT 1 FROM POLOXI.Legal_DecisionSession WHERE DecisionSessionId = @DecisionSessionId AND TenantId = @TenantId AND IsDeleted = 0)
              AND EXISTS (SELECT 1 FROM POLOXI.Legal_DecisionSession WHERE DecisionSessionId = @ParentDecisionSessionId AND TenantId = @TenantId AND IsDeleted = 0);
            """,
            clarification,
            cancellationToken: cancellationToken));
    }

    public async Task<IReadOnlyCollection<DecisionClarificationPersistence>> GetClarificationLineageAsync(
        Guid tenantId,
        Guid parentDecisionSessionId,
        CancellationToken cancellationToken = default)
    {
        using var connection = await connectionFactory.CreateOpenConnectionAsync(cancellationToken);
        var rows = await connection.QueryAsync<DecisionClarificationPersistence>(new CommandDefinition(
            """
            ;WITH SessionLineage AS
            (
                SELECT DecisionSessionId, ParentDecisionSessionId, 0 AS Depth
                FROM POLOXI.Legal_DecisionSession
                WHERE DecisionSessionId = @ParentDecisionSessionId AND TenantId = @TenantId AND IsDeleted = 0
                UNION ALL
                SELECT parent.DecisionSessionId, parent.ParentDecisionSessionId, lineage.Depth + 1
                FROM POLOXI.Legal_DecisionSession parent
                INNER JOIN SessionLineage lineage ON lineage.ParentDecisionSessionId = parent.DecisionSessionId
                WHERE parent.TenantId = @TenantId AND parent.IsDeleted = 0 AND lineage.Depth < 31
            )
            SELECT clarification.DecisionClarificationId, clarification.DecisionSessionId,
                   clarification.ParentDecisionSessionId, clarification.Question, clarification.Target,
                   clarification.Answer, clarification.DecisionBranchId, clarification.DecisionCandidateId,
                   clarification.DecisionGraphNodeId, clarification.DecisionGraphEdgeId,
                   clarification.ScopeCode, clarification.TenantId,
                   clarification.CreatedByUserId AS ActorUserId, clarification.CreatedDateUtc
            FROM POLOXI.Legal_DecisionClarification clarification
            INNER JOIN SessionLineage lineage ON lineage.DecisionSessionId = clarification.DecisionSessionId
            WHERE clarification.TenantId = @TenantId AND clarification.IsDeleted = 0
            ORDER BY clarification.CreatedDateUtc, clarification.DecisionClarificationId
            OPTION (MAXRECURSION 32);
            """,
            new { TenantId = tenantId, ParentDecisionSessionId = parentDecisionSessionId },
            cancellationToken: cancellationToken));
        return rows.AsList();
    }

    public async Task AppendSessionEventsAsync(Guid tenantId, Guid userId, Guid decisionSessionId, IReadOnlyCollection<DecisionEventPersistence> events, CancellationToken cancellationToken = default)
    {
        if (events.Count == 0)
            return;

        using var connection = await connectionFactory.CreateOpenConnectionAsync(cancellationToken);

        // Continue the sequence from the last persisted event for this session so the B3 solver's
        // post-persistence stages sort after the original run in the timeline.
        var baseSequence = await connection.ExecuteScalarAsync<int?>(new CommandDefinition(
            "SELECT MAX(SequenceNumber) FROM POLOXI.Legal_DecisionEvent WHERE DecisionSessionId = @DecisionSessionId;",
            new { DecisionSessionId = decisionSessionId }, cancellationToken: cancellationToken)) ?? -1;

        await connection.ExecuteAsync(new CommandDefinition(
            """
            INSERT INTO POLOXI.Legal_DecisionEvent
                (DecisionEventId, DecisionSessionId, ParentDecisionEventId, SequenceNumber, EventType, StageCode, PayloadJson, ProvenanceJson, TenantId, CreatedByUserId)
            VALUES
                (@DecisionEventId, @DecisionSessionId, @ParentDecisionEventId, @SequenceNumber, @EventType, @StageCode, @PayloadJson, @ProvenanceJson, @TenantId, @ActorUserId);
            """,
            events.Select((ev, i) => new
            {
                DecisionEventId = ev.DecisionEventId,
                DecisionSessionId = decisionSessionId,
                ev.ParentDecisionEventId,
                SequenceNumber = baseSequence + 1 + i,
                ev.EventType,
                ev.StageCode,
                ev.PayloadJson,
                ev.ProvenanceJson,
                TenantId = tenantId,
                ActorUserId = userId
            }),
            cancellationToken: cancellationToken));
    }

    public async Task<DecisionSessionPersistence?> GetSessionAsync(Guid tenantId, Guid decisionSessionId, CancellationToken cancellationToken = default)
    {
        using var connection = await connectionFactory.CreateOpenConnectionAsync(cancellationToken);
        var session = await connection.QuerySingleOrDefaultAsync<SessionRow>(new CommandDefinition(
            """
            SELECT DecisionSessionId, TenantId, CreatedByUserId AS ActorUserId, QueryText, ContextCode, ModelCode, UsePoloxiEngine,
                   StatusCode, TerminalStateCode, TerminationReason, WinnerCandidateId, ContractCompleteness, CandidateEntropy,
                   DecisionMargin, DepthReached, LlmCallCount, DurationMs, FinalAnswer, ClarificationQuestion, ClarificationTarget, CorrelationId,
                   MatterId, NextBestActionText, NextBestActionImpactCode, NextBestActionRationale,
                    ResearchStatusCode, ResearchFailureDetail, ParentDecisionSessionId,
                    MatterJurisdiction, GoverningLaw, CourtOrForum, AuthorityCutoffDate, AuthorityScopeJson, ModeCode
            FROM POLOXI.Legal_DecisionSession
            WHERE IsDeleted = 0 AND TenantId = @TenantId AND DecisionSessionId = @DecisionSessionId;
            """,
            new { TenantId = tenantId, DecisionSessionId = decisionSessionId },
            cancellationToken: cancellationToken));
        if (session is null)
            return null;

        var candidates = (await connection.QueryAsync<DecisionCandidatePersistence>(new CommandDefinition(
            """
            SELECT DecisionCandidateId, CandidateCode, DisplayName, Outcome, LegalSupport, FactSupport, EvidenceSupport,
                   AuthoritySupport, VerificationScore AS Verification, Uncertainty, Discrimination, RankingImpact, Diversity,
                   RedundancyPenalty, CompositeScore, DecisionSupportCeiling, RankOrder, IsWinner, IsEliminated, ProposedScore, OriginatingOutcomeNodeIds
            FROM POLOXI.Legal_DecisionCandidate WHERE IsDeleted = 0 AND DecisionSessionId = @DecisionSessionId ORDER BY RankOrder;
            """,
            new { DecisionSessionId = decisionSessionId }, cancellationToken: cancellationToken))).ToArray();

        var branches = (await connection.QueryAsync<DecisionBranchPersistence>(new CommandDefinition(
            """
            SELECT DecisionBranchId, ParentDecisionBranchId, LevelNumber, BranchCode, DisplayName, Interpretation, BranchStateCode,
                   InformationValue, DecisionRelevance, FlipPotential, EvidenceAvailability, AdvScore, Cost, IsOnFrontier, StopReason, SortOrder,
                   COALESCE(GenerationOriginCode, N'DYNAMIC_LLM') AS GenerationOriginCode, DecisionDomainConceptId, DomainConceptCode,
                   GuardrailMatchScore, GuardrailActionCode, GuardrailVersion
            FROM POLOXI.Legal_DecisionBranch WHERE IsDeleted = 0 AND DecisionSessionId = @DecisionSessionId ORDER BY LevelNumber, SortOrder;
            """,
            new { DecisionSessionId = decisionSessionId }, cancellationToken: cancellationToken))).ToArray();

        var evidenceRows = await connection.QueryAsync<DecisionEvidenceRow>(new CommandDefinition(
            """
            SELECT DecisionEvidenceId, DecisionBranchId, SourceRef, SourceTitle, Snippet, IdentityFactor, CitationFactor,
                   HoldingFactor, WeightFactor, PropositionFit, VerificationValue, VerificationStatus, LifecycleState, SupportedObjective, SupportingPassage
            FROM POLOXI.Legal_DecisionEvidence WHERE IsDeleted = 0 AND DecisionSessionId = @DecisionSessionId;
            """,
            new { DecisionSessionId = decisionSessionId }, cancellationToken: cancellationToken));
        var evidence = evidenceRows.Select(Map).ToArray();

        var flipPointRows = await connection.QueryAsync<DecisionFlipPointRow>(new CommandDefinition(
            """
            SELECT DecisionFlipPointId, DecisionBranchId, Description, ChangeCost, WinnerChanges, RankDelta,
                   TargetCandidateId, TargetCandidateCode, PolarityCode
            FROM POLOXI.Legal_DecisionFlipPoint WHERE IsDeleted = 0 AND DecisionSessionId = @DecisionSessionId;
            """,
            new { DecisionSessionId = decisionSessionId }, cancellationToken: cancellationToken));
        var flipPoints = flipPointRows.Select(row => new DecisionFlipPointPersistence(
            row.DecisionFlipPointId, row.DecisionBranchId, row.Description, row.ChangeCost, row.WinnerChanges, row.RankDelta)
        {
            TargetCandidateId = row.TargetCandidateId,
            TargetCandidateCode = row.TargetCandidateCode,
            PolarityCode = string.IsNullOrWhiteSpace(row.PolarityCode) ? "UNRESOLVED" : row.PolarityCode,
        }).ToArray();

        // Branch-first (DECISION_DISCOVERY_V2) enrichment (§4): Candidate × Branch relation edges.
        var candidateBranchRelations = (await connection.QueryAsync<DecisionCandidateBranchRelationPersistence>(new CommandDefinition(
            """
            SELECT DecisionCandidateBranchRelationId, DecisionCandidateId, DecisionBranchId, RelationTypeCode, Rationale
            FROM POLOXI.Legal_DecisionCandidateBranchRelation WHERE IsDeleted = 0 AND DecisionSessionId = @DecisionSessionId;
            """,
            new { DecisionSessionId = decisionSessionId }, cancellationToken: cancellationToken))).ToArray();

        // Branch-first (DECISION_DISCOVERY_V2) enrichment (§5,§6): unresolved propositions + fact provenance.
        var dependencies = (await connection.QueryAsync<DecisionDependencyPersistence>(new CommandDefinition(
            """
            SELECT DecisionDependencyId, DecisionCandidateId, NodeKind, Statement, Support, IsEssential, FailureCode,
                   ProvenanceCode, EvidenceNeeded, AuthorityNeeded, IsVerified, LinkedBranchCode
            FROM POLOXI.Legal_DecisionDependency WHERE IsDeleted = 0 AND DecisionSessionId = @DecisionSessionId
              AND NodeKind IN (N'UNRESOLVED_PROPOSITION', N'FACT_PROVENANCE');
            """,
            new { DecisionSessionId = decisionSessionId }, cancellationToken: cancellationToken))).ToArray();

        // Branch-first (DECISION_DISCOVERY_V2) enrichment (§1): the first-class DecisionIntent (one per session).
        var decisionIntent = (await connection.QueryAsync<DecisionIntentPersistence>(new CommandDefinition(
            """
            SELECT TOP (1) DecisionIntentId, DecisionTarget, DecisionType, RequestedDisposition, CurrentOutcome,
                   DecisionScope, TimeHorizon, ProceduralStage, UserConstraints, MaterialAmbiguity
            FROM POLOXI.Legal_DecisionIntent WHERE IsDeleted = 0 AND DecisionSessionId = @DecisionSessionId
            ORDER BY CreatedDateUtc DESC;
            """,
            new { DecisionSessionId = decisionSessionId }, cancellationToken: cancellationToken))).FirstOrDefault();

        // R1 Outcome Proposal Hierarchy (§2 DISCOVERY): rehydrate the outcome-interpretation nodes.
        var outcomeNodes = (await connection.QueryAsync<DecisionOutcomeNodePersistence>(new CommandDefinition(
            """
            SELECT DecisionOutcomeNodeId, OutcomeNodeCode, ParentOutcomeNodeCode, LevelNumber, Title,
                   Description, DistinguishingProposition, SortOrder, RelationshipToDecisionTarget, NormalizationStatus, NormalizationReason
            FROM POLOXI.Legal_DecisionOutcomeNode WHERE IsDeleted = 0 AND DecisionSessionId = @DecisionSessionId
            ORDER BY SortOrder;
            """,
            new { DecisionSessionId = decisionSessionId }, cancellationToken: cancellationToken))).ToArray();

        return new DecisionSessionPersistence(
            session.DecisionSessionId, session.TenantId, session.ActorUserId, session.QueryText, session.ContextCode,
            session.ModelCode, session.UsePoloxiEngine, session.StatusCode, session.TerminalStateCode, session.TerminationReason,
            session.WinnerCandidateId, session.ContractCompleteness, session.CandidateEntropy, session.DecisionMargin,
            session.DepthReached, session.LlmCallCount, session.DurationMs, session.FinalAnswer, session.ClarificationQuestion,
            session.ClarificationTarget, session.CorrelationId, candidates, branches, evidence, flipPoints, [])
        {
            MatterId = session.MatterId,
            NextBestActionText = session.NextBestActionText,
            NextBestActionImpactCode = session.NextBestActionImpactCode,
            NextBestActionRationale = session.NextBestActionRationale,
            ResearchStatusCode = session.ResearchStatusCode,
            ResearchFailureDetail = session.ResearchFailureDetail,
            ParentDecisionSessionId = session.ParentDecisionSessionId,
            MatterJurisdiction = session.MatterJurisdiction,
            GoverningLaw = session.GoverningLaw,
            CourtOrForum = session.CourtOrForum,
            AuthorityCutoffDate = session.AuthorityCutoffDate is { } cutoff
                ? DateOnly.FromDateTime(cutoff)
                : null,
            AuthorityScope = DeserializeAuthorityScope(session.AuthorityScopeJson),
            ModeCode = session.ModeCode,
            CandidateBranchRelations = candidateBranchRelations,
            Dependencies = dependencies,
            DecisionIntent = decisionIntent,
            OutcomeNodes = outcomeNodes,
        };
    }

    public async Task PersistResearchEvidenceAsync(
        Guid tenantId, Guid userId, Guid decisionSessionId,
        IReadOnlyCollection<DecisionEvidencePersistence> evidence,
        CancellationToken cancellationToken = default)
    {
        if (evidence.Count == 0)
            return;

        using var connection = await connectionFactory.CreateOpenConnectionAsync(cancellationToken);
        await connection.ExecuteAsync(new CommandDefinition(
            """
            INSERT INTO POLOXI.Legal_DecisionEvidence
                (DecisionEvidenceId, DecisionSessionId, DecisionBranchId, SourceRef, SourceTitle, Snippet, IdentityFactor,
                 CitationFactor, HoldingFactor, WeightFactor, PropositionFit, VerificationValue, VerificationStatus, LifecycleState,
                 SupportedObjective, SupportingPassage, TenantId, CreatedByUserId)
            VALUES
                (@DecisionEvidenceId, @DecisionSessionId, @DecisionBranchId, @SourceRef, @SourceTitle, @Snippet, @IdentityFactor,
                 @CitationFactor, @HoldingFactor, @WeightFactor, @PropositionFit, @VerificationValue, @VerificationStatus, @LifecycleState,
                 @SupportedObjective, @SupportingPassage, @TenantId, @ActorUserId);
            """,
            evidence.Select(e => new
            {
                e.DecisionEvidenceId,
                DecisionSessionId = decisionSessionId,
                e.DecisionBranchId,
                e.SourceRef,
                e.SourceTitle,
                e.Snippet,
                e.IdentityFactor,
                e.CitationFactor,
                e.HoldingFactor,
                e.WeightFactor,
                e.PropositionFit,
                e.VerificationValue,
                e.VerificationStatus,
                e.LifecycleState,
                e.SupportedObjective,
                e.SupportingPassage,
                TenantId = tenantId,
                ActorUserId = userId
            }), cancellationToken: cancellationToken));
    }

    public async Task UpdateResearchEvidenceAsync(
        Guid tenantId, Guid userId, Guid decisionSessionId,
        IReadOnlyCollection<DecisionEvidencePersistence> evidence,
        CancellationToken cancellationToken = default)
    {
        if (evidence.Count == 0)
            return;

        using var connection = await connectionFactory.CreateOpenConnectionAsync(cancellationToken);
        await connection.ExecuteAsync(new CommandDefinition("""
            UPDATE POLOXI.Legal_DecisionEvidence
               SET IdentityFactor = @IdentityFactor,
                   CitationFactor = @CitationFactor,
                   HoldingFactor = @HoldingFactor,
                   WeightFactor = @WeightFactor,
                   PropositionFit = @PropositionFit,
                   VerificationValue = @VerificationValue,
                   VerificationStatus = @VerificationStatus,
                    LifecycleState = @LifecycleState,
                   SupportedObjective = @SupportedObjective,
                   SupportingPassage = @SupportingPassage,
                   ModifiedDateUtc = SYSUTCDATETIME(),
                   ModifiedByUserId = @ActorUserId
             WHERE DecisionEvidenceId = @DecisionEvidenceId
               AND DecisionSessionId = @DecisionSessionId
               AND TenantId = @TenantId
               AND IsDeleted = 0;
            """, evidence.Select(e => new
            {
                e.DecisionEvidenceId,
                DecisionSessionId = decisionSessionId,
                TenantId = tenantId,
                ActorUserId = userId,
                e.IdentityFactor,
                e.CitationFactor,
                e.HoldingFactor,
                e.WeightFactor,
                e.PropositionFit,
                e.VerificationValue,
                e.VerificationStatus,
                e.LifecycleState,
                e.SupportedObjective,
                e.SupportingPassage
            }), cancellationToken: cancellationToken));
    }

    // ── Matter aggregate + cockpit support ──────────────────────────────────────────────────────
    public Task<IReadOnlyCollection<DecisionMatterDto>> GetMattersAsync(Guid tenantId, CancellationToken cancellationToken = default)
        => GetMattersAsync(tenantId, includeAllTenants: false, cancellationToken);

    public async Task<IReadOnlyCollection<DecisionMatterDto>> GetMattersAsync(Guid tenantId, bool includeAllTenants, CancellationToken cancellationToken = default)
    {
        using var connection = await connectionFactory.CreateOpenConnectionAsync(cancellationToken);
        var rows = await connection.QueryAsync<MatterRow>(new CommandDefinition(
            $"""
            SELECT
                m.DecisionMatterId, m.Title, m.MatterTypeCode, m.Jurisdiction, m.Posture, m.Description, m.StatusCode,
                m.PracticeAreaCode, m.ClaimTypeCode, m.DomainPackCode,
                m.Subtype, m.CourtSystem, m.State, m.CourtLevel, m.County, m.GoverningLaw,
                m.MovingParty, m.RespondingParty, m.MotionTarget, m.RequestedDisposition, m.AdditionalNarrative,
                m.MatterScopeOutThreshold,
                m.MatterSubtypeId,
                sub.Code           AS DomainPackMatterTypeCode,
                sub.Name           AS DomainPackMatterTypeName,
                m.MatterTypeId,
                bmt.Name           AS MatterTypeName,
                m.CreatedDateUtc, m.ModifiedDateUtc,
                s.DecisionSessionId AS LatestSessionId,
                c.DisplayName       AS CurrentOutcome,
                s.StatusCode        AS DecisionStatusCode,
                s.CreatedDateUtc    AS LastDecidedUtc,
                (SELECT COUNT(1) FROM POLOXI.Legal_DecisionFlipPoint fp
                    WHERE fp.IsDeleted = 0 AND fp.DecisionSessionId = s.DecisionSessionId AND fp.WinnerChanges = 1) AS CriticalFlipPointCount
            FROM POLOXI.Legal_DecisionMatter m
            LEFT JOIN POLOXI.Legal_MatterSubtype sub
                ON sub.IsDeleted = 0 AND sub.MatterSubtypeId = m.MatterSubtypeId
            LEFT JOIN POLOXI.Legal_MatterType bmt
                ON bmt.IsDeleted = 0 AND bmt.MatterTypeId = m.MatterTypeId
            OUTER APPLY (
                SELECT TOP 1 ss.DecisionSessionId, ss.StatusCode, ss.WinnerCandidateId, ss.CreatedDateUtc
                FROM POLOXI.Legal_DecisionSession ss
                WHERE ss.IsDeleted = 0 AND ss.MatterId = m.DecisionMatterId
                ORDER BY ss.CreatedDateUtc DESC
            ) s
            LEFT JOIN POLOXI.Legal_DecisionCandidate c
                ON c.IsDeleted = 0 AND c.DecisionCandidateId = s.WinnerCandidateId
            WHERE m.IsDeleted = 0 {(includeAllTenants ? string.Empty : "AND m.TenantId = @TenantId")}
            ORDER BY COALESCE(m.ModifiedDateUtc, m.CreatedDateUtc) DESC;
            """,
            new { TenantId = tenantId },
            cancellationToken: cancellationToken));
        return rows.Select(MapMatter).ToArray();
    }

    public async Task<DecisionMatterDto?> GetMatterAsync(Guid tenantId, Guid decisionMatterId, CancellationToken cancellationToken = default)
    {
        using var connection = await connectionFactory.CreateOpenConnectionAsync(cancellationToken);
        var row = await connection.QuerySingleOrDefaultAsync<MatterRow>(new CommandDefinition(
            """
            SELECT
                m.DecisionMatterId, m.Title, m.MatterTypeCode, m.Jurisdiction, m.Posture, m.Description, m.StatusCode,
                m.PracticeAreaCode, m.ClaimTypeCode, m.DomainPackCode,
                m.Subtype, m.CourtSystem, m.State, m.CourtLevel, m.County, m.GoverningLaw,
                m.MovingParty, m.RespondingParty, m.MotionTarget, m.RequestedDisposition, m.AdditionalNarrative,
                m.MatterScopeOutThreshold,
                m.MatterSubtypeId,
                sub.Code           AS DomainPackMatterTypeCode,
                sub.Name           AS DomainPackMatterTypeName,
                m.MatterTypeId,
                bmt.Name           AS MatterTypeName,
                m.CreatedDateUtc, m.ModifiedDateUtc,
                s.DecisionSessionId AS LatestSessionId,
                c.DisplayName       AS CurrentOutcome,
                s.StatusCode        AS DecisionStatusCode,
                s.CreatedDateUtc    AS LastDecidedUtc,
                (SELECT COUNT(1) FROM POLOXI.Legal_DecisionFlipPoint fp
                    WHERE fp.IsDeleted = 0 AND fp.DecisionSessionId = s.DecisionSessionId AND fp.WinnerChanges = 1) AS CriticalFlipPointCount
            FROM POLOXI.Legal_DecisionMatter m
            LEFT JOIN POLOXI.Legal_MatterSubtype sub
                ON sub.IsDeleted = 0 AND sub.MatterSubtypeId = m.MatterSubtypeId
            LEFT JOIN POLOXI.Legal_MatterType bmt
                ON bmt.IsDeleted = 0 AND bmt.MatterTypeId = m.MatterTypeId
            OUTER APPLY (
                SELECT TOP 1 ss.DecisionSessionId, ss.StatusCode, ss.WinnerCandidateId, ss.CreatedDateUtc
                FROM POLOXI.Legal_DecisionSession ss
                WHERE ss.IsDeleted = 0 AND ss.MatterId = m.DecisionMatterId
                ORDER BY ss.CreatedDateUtc DESC
            ) s
            LEFT JOIN POLOXI.Legal_DecisionCandidate c
                ON c.IsDeleted = 0 AND c.DecisionCandidateId = s.WinnerCandidateId
            WHERE m.IsDeleted = 0 AND m.TenantId = @TenantId AND m.DecisionMatterId = @DecisionMatterId;
            """,
            new { TenantId = tenantId, DecisionMatterId = decisionMatterId },
            cancellationToken: cancellationToken));
        return row is null ? null : MapMatter(row);
    }

    public async Task<Guid> CreateMatterAsync(Guid tenantId, Guid userId, DecisionMatterCreateRequest request, CancellationToken cancellationToken = default)
    {
        using var connection = await connectionFactory.CreateOpenConnectionAsync(cancellationToken);

        // Duplicate guard: a matter is "the same" when its normalized Title + MatterType +
        // Jurisdiction match an existing non-deleted matter for this tenant. This mirrors the
        // persisted MatterDedupeKey column and the filtered unique index (migration 0384).
        // Pre-check gives a clean message; the unique-violation catch below is the race-safe backstop.
        var dedupeKey = BuildMatterDedupeKey(request.Title, request.MatterTypeCode, request.Jurisdiction);
        var existingId = await connection.QuerySingleOrDefaultAsync<Guid?>(new CommandDefinition(
            """
            SELECT TOP 1 DecisionMatterId
            FROM POLOXI.Legal_DecisionMatter
            WHERE IsDeleted = 0 AND TenantId = @TenantId AND MatterDedupeKey = @DedupeKey;
            """,
            new { TenantId = tenantId, DedupeKey = dedupeKey },
            cancellationToken: cancellationToken));
        if (existingId is { } duplicateId && duplicateId != Guid.Empty)
            throw new DuplicateMatterException(
                "A matter with the same title, type, and jurisdiction already exists.", duplicateId);

        var id = Guid.NewGuid();
        // Migration 0461: resolve the canonical subtype FK from the supplied subtype code (fail-open).
        var matterSubtypeId = await ResolveMatterSubtypeIdAsync(
            connection, tenantId, request.MatterTypeCode, request.DomainPackMatterTypeCode, cancellationToken);
        // Migration 0458: resolve the broad Matter Type lookup FK from the supplied broad code (fail-open).
        var matterTypeId = await ResolveMatterTypeIdAsync(connection, tenantId, request.MatterTypeCode, cancellationToken);
        try
        {
            await connection.ExecuteAsync(new CommandDefinition(
                """
                INSERT INTO POLOXI.Legal_DecisionMatter
                    (DecisionMatterId, Title, MatterTypeCode, MatterTypeId, Jurisdiction, Posture, Description, StatusCode, TenantId, CreatedByUserId,
                     PracticeAreaCode, ClaimTypeCode, DomainPackCode, MatterSubtypeId,
                     Subtype, CourtSystem, State, CourtLevel, County, GoverningLaw, MovingParty, RespondingParty, MotionTarget, RequestedDisposition, AdditionalNarrative)
                VALUES
                    (@DecisionMatterId, @Title, @MatterTypeCode, @MatterTypeId, @Jurisdiction, @Posture, @Description, N'OPEN', @TenantId, @UserId,
                     @PracticeAreaCode, @ClaimTypeCode, @DomainPackCode, @MatterSubtypeId,
                     @Subtype, @CourtSystem, @State, @CourtLevel, @County, @GoverningLaw, @MovingParty, @RespondingParty, @MotionTarget, @RequestedDisposition, @AdditionalNarrative);
                """,
                new
                {
                    DecisionMatterId = id,
                    request.Title,
                    request.MatterTypeCode,
                    MatterTypeId = matterTypeId,
                    request.Jurisdiction,
                    request.Posture,
                    request.Description,
                    request.PracticeAreaCode,
                    request.ClaimTypeCode,
                    request.DomainPackCode,
                    MatterSubtypeId = matterSubtypeId,
                    request.Subtype,
                    request.CourtSystem,
                    request.State,
                    request.CourtLevel,
                    request.County,
                    request.GoverningLaw,
                    request.MovingParty,
                    request.RespondingParty,
                    request.MotionTarget,
                    request.RequestedDisposition,
                    request.AdditionalNarrative,
                    TenantId = tenantId,
                    UserId = userId == Guid.Empty ? (Guid?)null : userId
                },
                cancellationToken: cancellationToken));
            return id;
        }
        catch (Microsoft.Data.SqlClient.SqlException ex) when (ex.Number is 2601 or 2627)
        {
            // Lost the race against a concurrent insert; translate the unique-index violation.
            throw new DuplicateMatterException(
                "A matter with the same title, type, and jurisdiction already exists.", Guid.Empty);
        }
    }

    // Normalized duplicate signature; must stay in sync with the persisted MatterDedupeKey
    // computed column defined in migration 0384 (lowercased, trimmed, pipe-delimited).
    private static string BuildMatterDedupeKey(string? title, string? matterTypeCode, string? jurisdiction)
        => string.Join('|',
            (title ?? string.Empty).Trim().ToLowerInvariant(),
            (matterTypeCode ?? string.Empty).Trim().ToLowerInvariant(),
            (jurisdiction ?? string.Empty).Trim().ToLowerInvariant());

    // Migration 0461: resolves the canonical Legal_MatterSubtype row for the matter's broad
    // Matter Type and supplied subtype code. Fail-open — null/blank/unknown code returns NULL
    // so the matter simply receives no deterministic matter-type filtering.
    private static async Task<Guid?> ResolveMatterSubtypeIdAsync(
        System.Data.IDbConnection connection, Guid tenantId, string? broadMatterTypeCode, string? subtypeCode, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(subtypeCode))
            return null;

        return await connection.QuerySingleOrDefaultAsync<Guid?>(new CommandDefinition(
            """
            SELECT TOP 1 s.MatterSubtypeId
            FROM POLOXI.Legal_MatterSubtype s
            JOIN POLOXI.Legal_MatterType t
              ON t.MatterTypeId = s.MatterTypeId AND t.IsDeleted = 0
            WHERE s.IsDeleted = 0 AND s.IsActive = 1
              AND (s.TenantId = @TenantId OR s.TenantId IS NULL)
              AND LOWER(LTRIM(RTRIM(s.Code))) = LOWER(LTRIM(RTRIM(@SubtypeCode)))
              AND (@BroadMatterTypeCode IS NULL OR LOWER(LTRIM(RTRIM(t.Code))) = LOWER(LTRIM(RTRIM(@BroadMatterTypeCode))))
            ORDER BY CASE WHEN s.TenantId = @TenantId THEN 0 ELSE 1 END, s.SortOrder;
            """,
            new
            {
                TenantId = tenantId,
                BroadMatterTypeCode = string.IsNullOrWhiteSpace(broadMatterTypeCode) ? null : broadMatterTypeCode,
                SubtypeCode = subtypeCode
            },
            cancellationToken: cancellationToken));
    }

    // Migration 0458: resolves the broad Legal_MatterType lookup row from its stable machine code
    // (e.g. PERSONAL_INJURY). Fail-open — null/blank/unknown code returns NULL (legacy free text kept).
    private static async Task<Guid?> ResolveMatterTypeIdAsync(
        System.Data.IDbConnection connection, Guid tenantId, string? matterTypeCode, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(matterTypeCode))
            return null;

        return await connection.QuerySingleOrDefaultAsync<Guid?>(new CommandDefinition(
            """
            SELECT TOP 1 MatterTypeId
            FROM POLOXI.Legal_MatterType
            WHERE IsDeleted = 0 AND IsActive = 1
              AND (TenantId = @TenantId OR TenantId IS NULL)
              AND LOWER(LTRIM(RTRIM(Code))) = LOWER(LTRIM(RTRIM(@Code)))
            ORDER BY CASE WHEN TenantId = @TenantId THEN 0 ELSE 1 END, SortOrder;
            """,
            new { TenantId = tenantId, Code = matterTypeCode },
            cancellationToken: cancellationToken));
    }

    // Migration 0458: broad Matter Type catalog (global rows TenantId NULL; tenant rows override).
    public async Task<IReadOnlyCollection<MatterTypeDto>> GetMatterTypesAsync(Guid tenantId, CancellationToken cancellationToken = default)
    {
        using var connection = await connectionFactory.CreateOpenConnectionAsync(cancellationToken);
        var rows = await connection.QueryAsync<MatterTypeDto>(new CommandDefinition(
            """
            WITH Ranked AS
            (
                SELECT MatterTypeId, Code, Name, Description, SortOrder,
                       ROW_NUMBER() OVER (PARTITION BY Code ORDER BY CASE WHEN TenantId = @TenantId THEN 0 ELSE 1 END, SortOrder) AS ScopeRank
                FROM POLOXI.Legal_MatterType
                WHERE IsDeleted = 0 AND IsActive = 1
                  AND (TenantId = @TenantId OR TenantId IS NULL)
            )
            SELECT MatterTypeId, Code, Name, Description, SortOrder
            FROM Ranked WHERE ScopeRank = 1 ORDER BY SortOrder, Name;
            """,
            new { TenantId = tenantId },
            cancellationToken: cancellationToken));
        return rows.ToArray();
    }

    // Migration 0460: canonical MatterType -> Subtype catalog (global rows TenantId NULL; tenant rows override).
    public async Task<IReadOnlyCollection<MatterSubtypeDto>> GetMatterSubtypesAsync(Guid tenantId, CancellationToken cancellationToken = default)
    {
        using var connection = await connectionFactory.CreateOpenConnectionAsync(cancellationToken);
        var rows = await connection.QueryAsync<MatterSubtypeDto>(new CommandDefinition(
            """
            WITH Ranked AS
            (
                SELECT s.MatterSubtypeId, s.MatterTypeId, t.Code AS MatterTypeCode, s.Code, s.Name, s.Description, s.SortOrder,
                       ROW_NUMBER() OVER (PARTITION BY s.MatterTypeId, s.Code ORDER BY CASE WHEN s.TenantId = @TenantId THEN 0 ELSE 1 END, s.SortOrder) AS ScopeRank
                FROM POLOXI.Legal_MatterSubtype s
                JOIN POLOXI.Legal_MatterType t ON t.MatterTypeId = s.MatterTypeId AND t.IsDeleted = 0
                WHERE s.IsDeleted = 0 AND s.IsActive = 1
                  AND (s.TenantId = @TenantId OR s.TenantId IS NULL)
            )
            SELECT MatterSubtypeId, MatterTypeId, MatterTypeCode, Code, Name, Description, SortOrder
            FROM Ranked WHERE ScopeRank = 1 ORDER BY MatterTypeCode, SortOrder, Name;
            """,
            new { TenantId = tenantId },
            cancellationToken: cancellationToken));
        return rows.ToArray();
    }


    // ── Domain Pack (practice-area domain semantics) ───────────────────────────────────────────
    // Loads a database-backed Domain Pack (global default rows use TenantId NULL; tenant rows override)
    // with its dimensions, evidence types, verification profiles, and matter-type taxonomy. Advisory
    // configuration only — POLOXI Core decision reasoning is unchanged.
    public async Task<DecisionDomainPackDto?> GetDomainPackAsync(Guid tenantId, string packCode, CancellationToken cancellationToken = default)
    {
        using var connection = await connectionFactory.CreateOpenConnectionAsync(cancellationToken);
        var pack = await connection.QuerySingleOrDefaultAsync<DomainPackRow>(new CommandDefinition(
            """
            SELECT TOP 1 DecisionDomainPackId, PackCode, PracticeAreaCode, Name, Description, MatterTypeCode
            FROM POLOXI.Legal_DecisionDomainPack
            WHERE IsDeleted = 0 AND IsActive = 1 AND PackCode = @PackCode
              AND (TenantId = @TenantId OR TenantId IS NULL)
            ORDER BY CASE WHEN TenantId = @TenantId THEN 0 ELSE 1 END, SortOrder;
            """,
            new { TenantId = tenantId, PackCode = packCode },
            cancellationToken: cancellationToken));
        if (pack is null)
            return null;

        return await BuildDomainPackAsync(connection, pack, tenantId, cancellationToken);
    }

    public async Task<IReadOnlyCollection<DecisionDomainPackDto>> GetDomainPacksAsync(Guid tenantId, CancellationToken cancellationToken = default)
    {
        using var connection = await connectionFactory.CreateOpenConnectionAsync(cancellationToken);
        var packs = (await connection.QueryAsync<DomainPackRow>(new CommandDefinition(
            """
            WITH RankedPack AS
            (
                SELECT DecisionDomainPackId, PackCode, PracticeAreaCode, Name, Description, MatterTypeCode,
                       ROW_NUMBER() OVER
                       (
                           PARTITION BY PackCode
                           ORDER BY CASE WHEN TenantId = @TenantId THEN 0 ELSE 1 END, SortOrder
                       ) AS ScopeRank
                FROM POLOXI.Legal_DecisionDomainPack
                WHERE IsDeleted = 0 AND IsActive = 1
                  AND (TenantId = @TenantId OR TenantId IS NULL)
            )
            SELECT DecisionDomainPackId, PackCode, PracticeAreaCode, Name, Description, MatterTypeCode
            FROM RankedPack WHERE ScopeRank = 1 ORDER BY PracticeAreaCode, PackCode;
            """,
            new { TenantId = tenantId },
            cancellationToken: cancellationToken))).ToArray();

        var result = new List<DecisionDomainPackDto>(packs.Length);
        foreach (var pack in packs)
            result.Add(await BuildDomainPackAsync(connection, pack, tenantId, cancellationToken));
        return result;
    }

    private static async Task<DecisionDomainPackDto> BuildDomainPackAsync(System.Data.IDbConnection connection, DomainPackRow pack, Guid tenantId, CancellationToken cancellationToken)
    {
        var dimensions = (await connection.QueryAsync<DecisionDomainPackDimensionDto>(new CommandDefinition(
            """
            SELECT DimensionCode, Name, Description, PoloxiImportanceScore FROM POLOXI.Legal_DecisionDomainPackDimension
            WHERE IsDeleted = 0 AND IsActive = 1 AND DecisionDomainPackId = @PackId ORDER BY SortOrder, Name;
            """, new { PackId = pack.DecisionDomainPackId }, cancellationToken: cancellationToken))).ToArray();

        var evidenceTypes = (await connection.QueryAsync<DecisionDomainPackEvidenceTypeDto>(new CommandDefinition(
            """
            SELECT EvidenceTypeCode, Name, DimensionCode, Description, PoloxiImportanceScore,
                   IsRequiredCoverage, MatterTypeCodes, RelevanceKeywords, IncidentFamilyCodes
            FROM POLOXI.Legal_DecisionDomainPackEvidenceType
            WHERE IsDeleted = 0 AND IsActive = 1 AND DecisionDomainPackId = @PackId ORDER BY SortOrder, Name;
            """, new { PackId = pack.DecisionDomainPackId }, cancellationToken: cancellationToken))).ToArray();

        // Migration 0461: normalized Evidence Type <-> canonical Matter Subtype junction (source of
        // truth; the comma MatterTypeCodes string above is deprecated). Empty tag set = applies to
        // every matter type.
        var matterTypeTagRows = (await connection.QueryAsync<(string EvidenceTypeCode, string MatterTypeCode)>(new CommandDefinition(
            """
            SELECT e.EvidenceTypeCode, s.Code AS MatterTypeCode
            FROM POLOXI.Legal_DecisionDomainPackEvidenceTypeMatterType j
            JOIN POLOXI.Legal_DecisionDomainPackEvidenceType e ON e.DecisionDomainPackEvidenceTypeId = j.DecisionDomainPackEvidenceTypeId
            JOIN POLOXI.Legal_MatterSubtype s ON s.MatterSubtypeId = j.MatterSubtypeId
            WHERE j.IsDeleted = 0 AND e.IsDeleted = 0 AND s.IsDeleted = 0
              AND e.DecisionDomainPackId = @PackId
            ORDER BY e.EvidenceTypeCode, s.SortOrder, s.Code;
            """, new { PackId = pack.DecisionDomainPackId }, cancellationToken: cancellationToken)))
            .GroupBy(r => r.EvidenceTypeCode, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => (IReadOnlyCollection<string>)g.Select(x => x.MatterTypeCode).Distinct(StringComparer.OrdinalIgnoreCase).ToArray(), StringComparer.OrdinalIgnoreCase);
        if (matterTypeTagRows.Count > 0)
            evidenceTypes = evidenceTypes
                .Select(e => matterTypeTagRows.TryGetValue(e.EvidenceTypeCode, out var tags) ? e with { MatterTypeCodeTags = tags } : e)
                .ToArray();

        var profiles = (await connection.QueryAsync<DecisionDomainPackVerificationProfileDto>(new CommandDefinition(
            """
            SELECT ProfileCode, Name, EvidenceTypeCode, Description FROM POLOXI.Legal_DecisionDomainPackVerificationProfile
            WHERE IsDeleted = 0 AND IsActive = 1 AND DecisionDomainPackId = @PackId ORDER BY SortOrder, Name;
            """, new { PackId = pack.DecisionDomainPackId }, cancellationToken: cancellationToken))).ToArray();

        // Migration 0461: pack subtype vocabulary is now derived from the canonical catalog via the
        // pack's broad MatterTypeCode (one pack per broad type).
        var matterTypes = (await connection.QueryAsync<DecisionDomainPackMatterTypeDto>(new CommandDefinition(
            """
            SELECT s.Code AS SubtypeCode, s.Name, s.Description
            FROM POLOXI.Legal_MatterSubtype s
            JOIN POLOXI.Legal_MatterType t ON t.MatterTypeId = s.MatterTypeId AND t.IsDeleted = 0
            JOIN POLOXI.Legal_DecisionDomainPack p ON p.MatterTypeCode = t.Code AND p.IsDeleted = 0
            WHERE s.IsDeleted = 0 AND s.IsActive = 1 AND p.DecisionDomainPackId = @PackId
            ORDER BY s.SortOrder, s.Name;
            """, new { PackId = pack.DecisionDomainPackId }, cancellationToken: cancellationToken))).ToArray();

        var concepts = (await connection.QueryAsync<DecisionDomainConceptDto>(new CommandDefinition(
            """
            WITH RankedConcept AS
            (
                SELECT DecisionDomainConceptId, ConceptCode, DimensionCode, Name, Description, ConceptKindCode,
                       SourceClassCode, VerificationProfileCode, JurisdictionCode, MatterTypeCode,
                       IsRequiredCoverage, IsFallbackEligible, SortOrder, VersionNumber,
                       ROW_NUMBER() OVER
                       (
                           PARTITION BY ConceptCode
                           ORDER BY CASE WHEN TenantId = @TenantId THEN 0 ELSE 1 END, VersionNumber DESC, SortOrder
                       ) AS ScopeRank
                FROM POLOXI.Legal_DecisionDomainConcept
                WHERE IsDeleted = 0 AND IsActive = 1 AND DecisionDomainPackId = @PackId
                  AND (TenantId = @TenantId OR TenantId IS NULL)
            )
            SELECT DecisionDomainConceptId, ConceptCode, DimensionCode, Name, Description, ConceptKindCode,
                   SourceClassCode, VerificationProfileCode, JurisdictionCode, MatterTypeCode,
                   IsRequiredCoverage, IsFallbackEligible, SortOrder, VersionNumber
            FROM RankedConcept WHERE ScopeRank = 1 ORDER BY SortOrder, Name;
            """, new { PackId = pack.DecisionDomainPackId, TenantId = tenantId }, cancellationToken: cancellationToken))).ToArray();

        var conceptRelations = (await connection.QueryAsync<DecisionDomainConceptRelationDto>(new CommandDefinition(
            """
            WITH RankedRelation AS
            (
                SELECT DecisionDomainConceptRelationId, SourceConceptCode, TargetConceptCode, RelationTypeCode,
                       ConstraintCode, Description, JurisdictionCode, MatterTypeCode, IsHardConstraint, SortOrder,
                       ROW_NUMBER() OVER
                       (
                           PARTITION BY SourceConceptCode, TargetConceptCode, RelationTypeCode
                           ORDER BY CASE WHEN TenantId = @TenantId THEN 0 ELSE 1 END, SortOrder
                       ) AS ScopeRank
                FROM POLOXI.Legal_DecisionDomainConceptRelation
                WHERE IsDeleted = 0 AND IsActive = 1 AND DecisionDomainPackId = @PackId
                  AND (TenantId = @TenantId OR TenantId IS NULL)
            )
            SELECT DecisionDomainConceptRelationId, SourceConceptCode, TargetConceptCode, RelationTypeCode,
                   ConstraintCode, Description, JurisdictionCode, MatterTypeCode, IsHardConstraint, SortOrder
            FROM RankedRelation WHERE ScopeRank = 1 ORDER BY SortOrder;
            """, new { PackId = pack.DecisionDomainPackId, TenantId = tenantId }, cancellationToken: cancellationToken))).ToArray();

        // Canonical Decision Outcome candidates (migration 0396). Global (TenantId NULL) rows are defaults;
        // tenant rows override by OutcomeCode. These are injected into the candidate universe so the Decision
        // Outcome cards are never starved. Shared evaluation FACTORS are NOT part of this set.
        var outcomeCandidates = (await connection.QueryAsync<DecisionDomainPackOutcomeCandidateDto>(new CommandDefinition(
            """
            WITH RankedOutcome AS
            (
                SELECT OutcomeCode, Name, Description, RoleCode, RequiresVerification, MatterTypeCode, SortOrder,
                       RequiresFactualPredicate, FactualPredicateKeywords, ArchetypeCode, DecisionContractCode, ContractKind,
                       ROW_NUMBER() OVER
                       (
                           PARTITION BY OutcomeCode
                           ORDER BY CASE WHEN TenantId = @TenantId THEN 0 ELSE 1 END, SortOrder
                       ) AS ScopeRank
                FROM POLOXI.Legal_DecisionDomainPackOutcomeCandidate
                WHERE IsDeleted = 0 AND IsActive = 1 AND DecisionDomainPackId = @PackId
                  AND (TenantId = @TenantId OR TenantId IS NULL)
            )
            SELECT OutcomeCode, Name, Description, RoleCode, RequiresVerification, MatterTypeCode, SortOrder,
                   RequiresFactualPredicate, FactualPredicateKeywords, ArchetypeCode, DecisionContractCode, ContractKind
            FROM RankedOutcome WHERE ScopeRank = 1 ORDER BY SortOrder, OutcomeCode;
            """, new { PackId = pack.DecisionDomainPackId, TenantId = tenantId }, cancellationToken: cancellationToken))).ToArray();

        // Option 5 conditional relevance rules (migration 0433). Tenant rows plus platform defaults.
        var relevanceRules = (await connection.QueryAsync<DecisionDomainPackRelevanceRuleDto>(new CommandDefinition(
            """
            SELECT TargetKindCode, TargetCode, SignalKindCode, SignalValue, EffectCode, Priority, Reason
            FROM POLOXI.Legal_DecisionDomainPackRelevanceRule
            WHERE IsDeleted = 0 AND IsActive = 1 AND DecisionDomainPackId = @PackId
              AND (TenantId = @TenantId OR TenantId IS NULL)
            ORDER BY Priority, TargetCode;
            """, new { PackId = pack.DecisionDomainPackId, TenantId = tenantId }, cancellationToken: cancellationToken))).ToArray();

        // Incident families (migration 0445). Tenant rows override platform rows by FamilyCode.
        var incidentFamilies = (await connection.QueryAsync<DecisionDomainPackIncidentFamilyDto>(new CommandDefinition(
            """
            WITH RankedFamily AS
            (
                SELECT FamilyCode, Name, Description, MatterSignalPatterns, SortOrder,
                       ROW_NUMBER() OVER
                       (
                           PARTITION BY FamilyCode
                           ORDER BY CASE WHEN TenantId = @TenantId THEN 0 ELSE 1 END, SortOrder
                       ) AS ScopeRank
                FROM POLOXI.Legal_DecisionDomainPackIncidentFamily
                WHERE IsDeleted = 0 AND IsActive = 1 AND DecisionDomainPackId = @PackId
                  AND (TenantId = @TenantId OR TenantId IS NULL)
            )
            SELECT FamilyCode, Name, Description, MatterSignalPatterns, SortOrder
            FROM RankedFamily WHERE ScopeRank = 1 ORDER BY SortOrder, FamilyCode;
            """, new { PackId = pack.DecisionDomainPackId, TenantId = tenantId }, cancellationToken: cancellationToken))).ToArray();

        // Decision contracts (migration 0451). Independent decision landscapes; tenant rows override global by ContractCode.
        var decisionContracts = (await connection.QueryAsync<DecisionDomainPackDecisionContractDto>(new CommandDefinition(
            """
            WITH RankedContract AS
            (
                SELECT ContractCode, ContractKind, Name, Description, DecisionQuestion, SortOrder,
                       ROW_NUMBER() OVER
                       (
                           PARTITION BY ContractCode
                           ORDER BY CASE WHEN TenantId = @TenantId THEN 0 ELSE 1 END, SortOrder
                       ) AS ScopeRank
                FROM POLOXI.Legal_DecisionDomainPackDecisionContract
                WHERE IsDeleted = 0 AND IsActive = 1 AND DecisionDomainPackId = @PackId
                  AND (TenantId = @TenantId OR TenantId IS NULL)
            )
            SELECT ContractCode, ContractKind, Name, Description, DecisionQuestion, SortOrder
            FROM RankedContract WHERE ScopeRank = 1 ORDER BY SortOrder, ContractCode;
            """, new { PackId = pack.DecisionDomainPackId, TenantId = tenantId }, cancellationToken: cancellationToken))).ToArray();

        // Directional candidate x dimension vectors (migration 0451). Tenant rows override global by (OutcomeCode, DimensionCode).
        var outcomeCandidateDimensions = (await connection.QueryAsync<DecisionDomainPackOutcomeCandidateDimensionDto>(new CommandDefinition(
            """
            WITH RankedOcd AS
            (
                SELECT OutcomeCode, DimensionCode, DirectionCode, Weight, IsEssentialElement, Rationale, SortOrder,
                       ROW_NUMBER() OVER
                       (
                           PARTITION BY OutcomeCode, DimensionCode
                           ORDER BY CASE WHEN TenantId = @TenantId THEN 0 ELSE 1 END, SortOrder
                       ) AS ScopeRank
                FROM POLOXI.Legal_DecisionDomainPackOutcomeCandidateDimension
                WHERE IsDeleted = 0 AND IsActive = 1 AND DecisionDomainPackId = @PackId
                  AND (TenantId = @TenantId OR TenantId IS NULL)
            )
            SELECT OutcomeCode, DimensionCode, DirectionCode, Weight, IsEssentialElement, Rationale, SortOrder
            FROM RankedOcd WHERE ScopeRank = 1 ORDER BY OutcomeCode, SortOrder, DimensionCode;
            """, new { PackId = pack.DecisionDomainPackId, TenantId = tenantId }, cancellationToken: cancellationToken))).ToArray();

        // Essential/corroborating evidence requirements (migration 0451). Tenant rows override global by (OutcomeCode, EvidenceTypeCode).
        var outcomeCandidateEvidenceRequirements = (await connection.QueryAsync<DecisionDomainPackOutcomeCandidateEvidenceRequirementDto>(new CommandDefinition(
            """
            WITH RankedReq AS
            (
                SELECT OutcomeCode, EvidenceTypeCode, IsEssential, MinVerificationProfileCode, Rationale, SortOrder,
                       ROW_NUMBER() OVER
                       (
                           PARTITION BY OutcomeCode, EvidenceTypeCode
                           ORDER BY CASE WHEN TenantId = @TenantId THEN 0 ELSE 1 END, SortOrder
                       ) AS ScopeRank
                FROM POLOXI.Legal_DecisionDomainPackOutcomeCandidateEvidenceRequirement
                WHERE IsDeleted = 0 AND IsActive = 1 AND DecisionDomainPackId = @PackId
                  AND (TenantId = @TenantId OR TenantId IS NULL)
            )
            SELECT OutcomeCode, EvidenceTypeCode, IsEssential, MinVerificationProfileCode, Rationale, SortOrder
            FROM RankedReq WHERE ScopeRank = 1 ORDER BY OutcomeCode, SortOrder, EvidenceTypeCode;
            """, new { PackId = pack.DecisionDomainPackId, TenantId = tenantId }, cancellationToken: cancellationToken))).ToArray();

        return new DecisionDomainPackDto(
            pack.DecisionDomainPackId, pack.PackCode, pack.PracticeAreaCode, pack.Name, pack.Description,
            dimensions, evidenceTypes, profiles, matterTypes)
        {
            MatterTypeCode = pack.MatterTypeCode,
            Concepts = concepts,
            ConceptRelations = conceptRelations,
            OutcomeCandidates = outcomeCandidates,
            RelevanceRules = relevanceRules,
            IncidentFamilies = incidentFamilies,
            DecisionContracts = decisionContracts,
            OutcomeCandidateDimensions = outcomeCandidateDimensions,
            OutcomeCandidateEvidenceRequirements = outcomeCandidateEvidenceRequirements,
        };
    }

    // ── Domain Pack entity/event taxonomy, terminology, and evidence→signal map reads (migration 0373) ──
    // Global (TenantId NULL) rows are defaults; tenant rows override by business code. Advisory config.
    public async Task<IReadOnlyCollection<DecisionDomainEntityTypeDto>> GetDomainEntityTypesAsync(Guid tenantId, string packCode, CancellationToken cancellationToken = default)
    {
        using var connection = await connectionFactory.CreateOpenConnectionAsync(cancellationToken);
        var packId = await ResolveDomainPackIdOrNullAsync(connection, tenantId, packCode, cancellationToken);
        if (packId is null)
            return [];
        return (await connection.QueryAsync<DecisionDomainEntityTypeDto>(new CommandDefinition(
            """
            WITH Ranked AS
            (
                SELECT EntityTypeCode, Name, DimensionCode, Description, SortOrder,
                       ROW_NUMBER() OVER (PARTITION BY EntityTypeCode
                           ORDER BY CASE WHEN TenantId = @TenantId THEN 0 ELSE 1 END, SortOrder) AS ScopeRank
                FROM POLOXI.Legal_DecisionDomainEntityType
                WHERE IsDeleted = 0 AND IsActive = 1 AND DecisionDomainPackId = @PackId
                  AND (TenantId = @TenantId OR TenantId IS NULL)
            )
            SELECT EntityTypeCode, Name, DimensionCode, Description, SortOrder
            FROM Ranked WHERE ScopeRank = 1 ORDER BY SortOrder, Name;
            """, new { PackId = packId.Value, TenantId = tenantId }, cancellationToken: cancellationToken))).ToArray();
    }

    public async Task<IReadOnlyCollection<DecisionDomainEventTypeDto>> GetDomainEventTypesAsync(Guid tenantId, string packCode, CancellationToken cancellationToken = default)
    {
        using var connection = await connectionFactory.CreateOpenConnectionAsync(cancellationToken);
        var packId = await ResolveDomainPackIdOrNullAsync(connection, tenantId, packCode, cancellationToken);
        if (packId is null)
            return [];
        return (await connection.QueryAsync<DecisionDomainEventTypeDto>(new CommandDefinition(
            """
            WITH Ranked AS
            (
                SELECT EventTypeCode, Name, DimensionCode, Description, SortOrder,
                       ROW_NUMBER() OVER (PARTITION BY EventTypeCode
                           ORDER BY CASE WHEN TenantId = @TenantId THEN 0 ELSE 1 END, SortOrder) AS ScopeRank
                FROM POLOXI.Legal_DecisionDomainEventType
                WHERE IsDeleted = 0 AND IsActive = 1 AND DecisionDomainPackId = @PackId
                  AND (TenantId = @TenantId OR TenantId IS NULL)
            )
            SELECT EventTypeCode, Name, DimensionCode, Description, SortOrder
            FROM Ranked WHERE ScopeRank = 1 ORDER BY SortOrder, Name;
            """, new { PackId = packId.Value, TenantId = tenantId }, cancellationToken: cancellationToken))).ToArray();
    }

    public async Task<IReadOnlyCollection<DecisionDomainTermDto>> GetDomainTermsAsync(Guid tenantId, string packCode, CancellationToken cancellationToken = default)
    {
        using var connection = await connectionFactory.CreateOpenConnectionAsync(cancellationToken);
        var packId = await ResolveDomainPackIdOrNullAsync(connection, tenantId, packCode, cancellationToken);
        if (packId is null)
            return [];
        return (await connection.QueryAsync<DecisionDomainTermDto>(new CommandDefinition(
            """
            WITH Ranked AS
            (
                SELECT TermText, CanonicalCode, TermKindCode, Weight,
                       ROW_NUMBER() OVER (PARTITION BY TermText, CanonicalCode
                           ORDER BY CASE WHEN TenantId = @TenantId THEN 0 ELSE 1 END) AS ScopeRank
                FROM POLOXI.Legal_DecisionDomainTerm
                WHERE IsDeleted = 0 AND IsActive = 1 AND DecisionDomainPackId = @PackId
                  AND (TenantId = @TenantId OR TenantId IS NULL)
            )
            SELECT TermText, CanonicalCode, TermKindCode, Weight
            FROM Ranked WHERE ScopeRank = 1 ORDER BY TermText;
            """, new { PackId = packId.Value, TenantId = tenantId }, cancellationToken: cancellationToken))).ToArray();
    }

    public async Task<IReadOnlyCollection<DecisionDomainSignalMapDto>> GetDomainSignalMapAsync(Guid tenantId, string packCode, CancellationToken cancellationToken = default)
    {
        using var connection = await connectionFactory.CreateOpenConnectionAsync(cancellationToken);
        var packId = await ResolveDomainPackIdOrNullAsync(connection, tenantId, packCode, cancellationToken);
        if (packId is null)
            return [];
        return (await connection.QueryAsync<DecisionDomainSignalMapDto>(new CommandDefinition(
            """
            WITH Ranked AS
            (
                SELECT EvidenceTypeCode, TargetSignalCode, RelationCode, DimensionCode, SortOrder,
                       ROW_NUMBER() OVER (PARTITION BY EvidenceTypeCode
                           ORDER BY CASE WHEN TenantId = @TenantId THEN 0 ELSE 1 END, SortOrder) AS ScopeRank
                FROM POLOXI.Legal_DecisionDomainSignalMap
                WHERE IsDeleted = 0 AND IsActive = 1 AND DecisionDomainPackId = @PackId
                  AND (TenantId = @TenantId OR TenantId IS NULL)
            )
            SELECT EvidenceTypeCode, TargetSignalCode, RelationCode, DimensionCode, SortOrder
            FROM Ranked WHERE ScopeRank = 1 ORDER BY SortOrder, EvidenceTypeCode;
            """, new { PackId = packId.Value, TenantId = tenantId }, cancellationToken: cancellationToken))).ToArray();
    }

    // ── Personal Injury Jurisdiction Rules (migration 0464; advisory reference catalog) ───────────
    // Tenant override first, then global default row per JurisdictionCode. Global seed rows immutable.
    public async Task<IReadOnlyCollection<DecisionJurisdictionRuleDto>> GetJurisdictionRulesAsync(Guid tenantId, string practiceAreaCode, CancellationToken cancellationToken = default)
    {
        using var connection = await connectionFactory.CreateOpenConnectionAsync(cancellationToken);
        return (await connection.QueryAsync<DecisionJurisdictionRuleDto>(new CommandDefinition(
            """
            WITH Ranked AS
            (
                SELECT DecisionJurisdictionRuleId, PracticeAreaCode, JurisdictionCode, JurisdictionName,
                       PersonalInjuryLimitationYears, MedicalMalpracticeLimitationYears, WrongfulDeathLimitationYears,
                       DiscoveryRuleNote, MinorsTollingNote, NegligenceRegimeCode, NegligenceRegimeNote,
                       JointSeveralLiabilityNote, DramShopNote, GovernmentClaimNoticeNote,
                       NonEconomicDamagesCapNote, PunitiveDamagesStandardNote, MedicalMalpracticeNote,
                       SourceNote, EffectiveDate, IsAdvisoryOnly, SortOrder, IsActive,
                       CAST(CASE WHEN TenantId IS NOT NULL THEN 1 ELSE 0 END AS BIT) AS IsTenantOverride,
                       ROW_NUMBER() OVER (PARTITION BY JurisdictionCode
                           ORDER BY CASE WHEN TenantId = @TenantId THEN 0 ELSE 1 END, SortOrder) AS ScopeRank
                FROM POLOXI.Legal_DecisionJurisdictionRule
                WHERE IsDeleted = 0 AND PracticeAreaCode = @PracticeAreaCode
                  AND (TenantId = @TenantId OR TenantId IS NULL)
            )
            SELECT DecisionJurisdictionRuleId, PracticeAreaCode, JurisdictionCode, JurisdictionName,
                   PersonalInjuryLimitationYears, MedicalMalpracticeLimitationYears, WrongfulDeathLimitationYears,
                   DiscoveryRuleNote, MinorsTollingNote, NegligenceRegimeCode, NegligenceRegimeNote,
                   JointSeveralLiabilityNote, DramShopNote, GovernmentClaimNoticeNote,
                   NonEconomicDamagesCapNote, PunitiveDamagesStandardNote, MedicalMalpracticeNote,
                   SourceNote, EffectiveDate, IsAdvisoryOnly, SortOrder, IsActive, IsTenantOverride
            FROM Ranked WHERE ScopeRank = 1 ORDER BY JurisdictionName;
            """,
            new { TenantId = tenantId, PracticeAreaCode = practiceAreaCode },
            cancellationToken: cancellationToken))).ToArray();
    }

    public async Task SaveJurisdictionRuleAsync(Guid tenantId, Guid actorUserId, SaveDecisionJurisdictionRuleRequest request, CancellationToken cancellationToken = default)
    {
        using var connection = await connectionFactory.CreateOpenConnectionAsync(cancellationToken);
        await connection.ExecuteAsync(new CommandDefinition(
            """
            MERGE POLOXI.Legal_DecisionJurisdictionRule AS target
            USING (SELECT @PracticeAreaCode AS PracticeAreaCode, @JurisdictionCode AS JurisdictionCode) AS source
            ON target.PracticeAreaCode = source.PracticeAreaCode AND target.JurisdictionCode = source.JurisdictionCode
               AND target.TenantId = @TenantId AND target.IsDeleted = 0
            WHEN MATCHED THEN
                UPDATE SET JurisdictionName = @JurisdictionName,
                           PersonalInjuryLimitationYears = @PersonalInjuryLimitationYears,
                           MedicalMalpracticeLimitationYears = @MedicalMalpracticeLimitationYears,
                           WrongfulDeathLimitationYears = @WrongfulDeathLimitationYears,
                           DiscoveryRuleNote = @DiscoveryRuleNote, MinorsTollingNote = @MinorsTollingNote,
                           NegligenceRegimeCode = @NegligenceRegimeCode, NegligenceRegimeNote = @NegligenceRegimeNote,
                           JointSeveralLiabilityNote = @JointSeveralLiabilityNote, DramShopNote = @DramShopNote,
                           GovernmentClaimNoticeNote = @GovernmentClaimNoticeNote,
                           NonEconomicDamagesCapNote = @NonEconomicDamagesCapNote,
                           PunitiveDamagesStandardNote = @PunitiveDamagesStandardNote,
                           MedicalMalpracticeNote = @MedicalMalpracticeNote,
                           SourceNote = @SourceNote, EffectiveDate = @EffectiveDate, IsAdvisoryOnly = @IsAdvisoryOnly,
                           SortOrder = @SortOrder, IsActive = @IsActive,
                           ModifiedDateUtc = SYSUTCDATETIME(), ModifiedByUserId = @ActorUserId
            WHEN NOT MATCHED THEN
                INSERT (PracticeAreaCode, JurisdictionCode, JurisdictionName,
                        PersonalInjuryLimitationYears, MedicalMalpracticeLimitationYears, WrongfulDeathLimitationYears,
                        DiscoveryRuleNote, MinorsTollingNote, NegligenceRegimeCode, NegligenceRegimeNote,
                        JointSeveralLiabilityNote, DramShopNote, GovernmentClaimNoticeNote,
                        NonEconomicDamagesCapNote, PunitiveDamagesStandardNote, MedicalMalpracticeNote,
                        SourceNote, EffectiveDate, IsAdvisoryOnly, SortOrder, IsActive, TenantId, CreatedByUserId)
                VALUES (@PracticeAreaCode, @JurisdictionCode, @JurisdictionName,
                        @PersonalInjuryLimitationYears, @MedicalMalpracticeLimitationYears, @WrongfulDeathLimitationYears,
                        @DiscoveryRuleNote, @MinorsTollingNote, @NegligenceRegimeCode, @NegligenceRegimeNote,
                        @JointSeveralLiabilityNote, @DramShopNote, @GovernmentClaimNoticeNote,
                        @NonEconomicDamagesCapNote, @PunitiveDamagesStandardNote, @MedicalMalpracticeNote,
                        @SourceNote, @EffectiveDate, @IsAdvisoryOnly, @SortOrder, @IsActive, @TenantId, @ActorUserId);
            """,
            new
            {
                PracticeAreaCode = string.IsNullOrWhiteSpace(request.PracticeAreaCode) ? "PERSONAL_INJURY" : request.PracticeAreaCode.Trim(),
                JurisdictionCode = request.JurisdictionCode.Trim().ToUpperInvariant(),
                JurisdictionName = request.JurisdictionName.Trim(),
                request.PersonalInjuryLimitationYears,
                request.MedicalMalpracticeLimitationYears,
                request.WrongfulDeathLimitationYears,
                DiscoveryRuleNote = Trimmed(request.DiscoveryRuleNote),
                MinorsTollingNote = Trimmed(request.MinorsTollingNote),
                NegligenceRegimeCode = request.NegligenceRegimeCode.Trim(),
                NegligenceRegimeNote = Trimmed(request.NegligenceRegimeNote),
                JointSeveralLiabilityNote = Trimmed(request.JointSeveralLiabilityNote),
                DramShopNote = Trimmed(request.DramShopNote),
                GovernmentClaimNoticeNote = Trimmed(request.GovernmentClaimNoticeNote),
                NonEconomicDamagesCapNote = Trimmed(request.NonEconomicDamagesCapNote),
                PunitiveDamagesStandardNote = Trimmed(request.PunitiveDamagesStandardNote),
                MedicalMalpracticeNote = Trimmed(request.MedicalMalpracticeNote),
                SourceNote = Trimmed(request.SourceNote),
                request.EffectiveDate,
                request.IsAdvisoryOnly,
                request.SortOrder,
                request.IsActive,
                TenantId = tenantId == Guid.Empty ? (Guid?)null : tenantId,
                ActorUserId = actorUserId == Guid.Empty ? (Guid?)null : actorUserId,
            },
            cancellationToken: cancellationToken));

        static string? Trimmed(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();
    }

    public async Task DeleteJurisdictionRuleAsync(Guid tenantId, Guid actorUserId, string practiceAreaCode, string jurisdictionCode, CancellationToken cancellationToken = default)
    {
        using var connection = await connectionFactory.CreateOpenConnectionAsync(cancellationToken);
        var affected = await connection.ExecuteAsync(new CommandDefinition(
            """
            UPDATE POLOXI.Legal_DecisionJurisdictionRule
            SET IsDeleted = 1, ModifiedDateUtc = SYSUTCDATETIME(), ModifiedByUserId = @ActorUserId
            WHERE PracticeAreaCode = @PracticeAreaCode AND JurisdictionCode = @JurisdictionCode
              AND TenantId = @TenantId AND IsDeleted = 0;
            """,
            new
            {
                PracticeAreaCode = practiceAreaCode.Trim(),
                JurisdictionCode = jurisdictionCode.Trim().ToUpperInvariant(),
                ActorUserId = actorUserId,
                TenantId = tenantId == Guid.Empty ? (Guid?)null : tenantId,
            },
            cancellationToken: cancellationToken));
        if (affected == 0)
            throw new InvalidOperationException($"Jurisdiction rule '{jurisdictionCode}' was not found for this tenant. Global seed rows cannot be deleted.");
    }

    // ── Domain Pack child CRUD (advisory configuration; upsert by business code, soft-delete) ─────
    // Resolves the effective pack id for a tenant (tenant override first, then global default row).
    private static async Task<Guid?> ResolveDomainPackIdOrNullAsync(System.Data.IDbConnection connection, Guid tenantId, string packCode, CancellationToken cancellationToken)
        => await connection.ExecuteScalarAsync<Guid?>(new CommandDefinition(
            """
            SELECT TOP 1 DecisionDomainPackId FROM POLOXI.Legal_DecisionDomainPack
            WHERE IsDeleted = 0 AND PackCode = @PackCode AND (TenantId = @TenantId OR TenantId IS NULL)
            ORDER BY CASE WHEN TenantId = @TenantId THEN 0 ELSE 1 END, SortOrder;
            """,
            new { PackCode = packCode, TenantId = tenantId },
            cancellationToken: cancellationToken));

    private static async Task<Guid> ResolveDomainPackIdAsync(System.Data.IDbConnection connection, Guid tenantId, string packCode, CancellationToken cancellationToken)
    {
        var packId = await ResolveDomainPackIdOrNullAsync(connection, tenantId, packCode, cancellationToken);
        if (packId is null)
            throw new InvalidOperationException($"Domain Pack '{packCode}' was not found.");
        return packId.Value;
    }

    public async Task SaveDomainPackDimensionAsync(Guid tenantId, Guid actorUserId, string packCode, SaveDomainPackDimensionRequest request, CancellationToken cancellationToken = default)
    {
        using var connection = await connectionFactory.CreateOpenConnectionAsync(cancellationToken);
        var packId = await ResolveDomainPackIdAsync(connection, tenantId, packCode, cancellationToken);
        await connection.ExecuteAsync(new CommandDefinition(
            """
            MERGE POLOXI.Legal_DecisionDomainPackDimension AS target
            USING (SELECT @PackId AS PackId, @DimensionCode AS DimensionCode) AS source
            ON target.DecisionDomainPackId = source.PackId AND target.DimensionCode = source.DimensionCode AND target.IsDeleted = 0
            WHEN MATCHED THEN
                UPDATE SET Name = @Name, Description = @Description, SortOrder = @SortOrder, IsActive = @IsActive,
                           PoloxiImportanceScore = @PoloxiImportanceScore,
                           ModifiedDateUtc = SYSUTCDATETIME(), ModifiedByUserId = @ActorUserId
            WHEN NOT MATCHED THEN
                INSERT (DecisionDomainPackId, DimensionCode, Name, Description, SortOrder, IsActive, PoloxiImportanceScore, TenantId, CreatedByUserId)
                VALUES (@PackId, @DimensionCode, @Name, @Description, @SortOrder, @IsActive, @PoloxiImportanceScore, @TenantId, @ActorUserId);
            """,
            new
            {
                PackId = packId,
                DimensionCode = request.DimensionCode.Trim(),
                Name = request.Name.Trim(),
                Description = string.IsNullOrWhiteSpace(request.Description) ? null : request.Description.Trim(),
                request.SortOrder,
                request.IsActive,
                request.PoloxiImportanceScore,
                TenantId = tenantId == Guid.Empty ? (Guid?)null : tenantId,
                ActorUserId = actorUserId == Guid.Empty ? (Guid?)null : actorUserId,
            },
            cancellationToken: cancellationToken));
    }

    public async Task DeleteDomainPackDimensionAsync(Guid tenantId, Guid actorUserId, string packCode, string dimensionCode, CancellationToken cancellationToken = default)
    {
        using var connection = await connectionFactory.CreateOpenConnectionAsync(cancellationToken);
        var packId = await ResolveDomainPackIdAsync(connection, tenantId, packCode, cancellationToken);
        var affected = await connection.ExecuteAsync(new CommandDefinition(
            """
            UPDATE POLOXI.Legal_DecisionDomainPackDimension
            SET IsDeleted = 1, ModifiedDateUtc = SYSUTCDATETIME(), ModifiedByUserId = @ActorUserId
            WHERE DecisionDomainPackId = @PackId AND DimensionCode = @DimensionCode AND TenantId = @TenantId AND IsDeleted = 0;
            """,
            new { PackId = packId, DimensionCode = dimensionCode.Trim(), ActorUserId = actorUserId, TenantId = tenantId == Guid.Empty ? (Guid?)null : tenantId },
            cancellationToken: cancellationToken));
        if (affected == 0)
            throw new InvalidOperationException($"Dimension '{dimensionCode}' was not found for this tenant. Global seed rows cannot be deleted.");
    }

    public async Task SaveDomainPackEvidenceTypeAsync(Guid tenantId, Guid actorUserId, string packCode, SaveDomainPackEvidenceTypeRequest request, CancellationToken cancellationToken = default)
    {
        using var connection = await connectionFactory.CreateOpenConnectionAsync(cancellationToken);
        var packId = await ResolveDomainPackIdAsync(connection, tenantId, packCode, cancellationToken);
        await connection.ExecuteAsync(new CommandDefinition(
            """
            MERGE POLOXI.Legal_DecisionDomainPackEvidenceType AS target
            USING (SELECT @PackId AS PackId, @EvidenceTypeCode AS EvidenceTypeCode) AS source
            ON target.DecisionDomainPackId = source.PackId AND target.EvidenceTypeCode = source.EvidenceTypeCode AND target.IsDeleted = 0
            WHEN MATCHED THEN
                UPDATE SET Name = @Name, DimensionCode = @DimensionCode, Description = @Description, SortOrder = @SortOrder, IsActive = @IsActive,
                           PoloxiImportanceScore = @PoloxiImportanceScore,
                           ModifiedDateUtc = SYSUTCDATETIME(), ModifiedByUserId = @ActorUserId
            WHEN NOT MATCHED THEN
                INSERT (DecisionDomainPackId, EvidenceTypeCode, Name, DimensionCode, Description, SortOrder, IsActive, PoloxiImportanceScore, TenantId, CreatedByUserId)
                VALUES (@PackId, @EvidenceTypeCode, @Name, @DimensionCode, @Description, @SortOrder, @IsActive, @PoloxiImportanceScore, @TenantId, @ActorUserId);
            """,
            new
            {
                PackId = packId,
                EvidenceTypeCode = request.EvidenceTypeCode.Trim(),
                Name = request.Name.Trim(),
                DimensionCode = string.IsNullOrWhiteSpace(request.DimensionCode) ? null : request.DimensionCode.Trim(),
                Description = string.IsNullOrWhiteSpace(request.Description) ? null : request.Description.Trim(),
                request.SortOrder,
                request.IsActive,
                request.PoloxiImportanceScore,
                TenantId = tenantId == Guid.Empty ? (Guid?)null : tenantId,
                ActorUserId = actorUserId == Guid.Empty ? (Guid?)null : actorUserId,
            },
            cancellationToken: cancellationToken));
    }

    public async Task DeleteDomainPackEvidenceTypeAsync(Guid tenantId, Guid actorUserId, string packCode, string evidenceTypeCode, CancellationToken cancellationToken = default)
    {
        using var connection = await connectionFactory.CreateOpenConnectionAsync(cancellationToken);
        var packId = await ResolveDomainPackIdAsync(connection, tenantId, packCode, cancellationToken);
        var affected = await connection.ExecuteAsync(new CommandDefinition(
            """
            UPDATE POLOXI.Legal_DecisionDomainPackEvidenceType
            SET IsDeleted = 1, ModifiedDateUtc = SYSUTCDATETIME(), ModifiedByUserId = @ActorUserId
            WHERE DecisionDomainPackId = @PackId AND EvidenceTypeCode = @EvidenceTypeCode AND TenantId = @TenantId AND IsDeleted = 0;
            """,
            new { PackId = packId, EvidenceTypeCode = evidenceTypeCode.Trim(), ActorUserId = actorUserId, TenantId = tenantId == Guid.Empty ? (Guid?)null : tenantId },
            cancellationToken: cancellationToken));
        if (affected == 0)
            throw new InvalidOperationException($"Evidence type '{evidenceTypeCode}' was not found for this tenant. Global seed rows cannot be deleted.");
    }

    public async Task SaveDomainPackVerificationProfileAsync(Guid tenantId, Guid actorUserId, string packCode, SaveDomainPackVerificationProfileRequest request, CancellationToken cancellationToken = default)
    {
        using var connection = await connectionFactory.CreateOpenConnectionAsync(cancellationToken);
        var packId = await ResolveDomainPackIdAsync(connection, tenantId, packCode, cancellationToken);
        await connection.ExecuteAsync(new CommandDefinition(
            """
            MERGE POLOXI.Legal_DecisionDomainPackVerificationProfile AS target
            USING (SELECT @PackId AS PackId, @ProfileCode AS ProfileCode) AS source
            ON target.DecisionDomainPackId = source.PackId AND target.ProfileCode = source.ProfileCode AND target.IsDeleted = 0
            WHEN MATCHED THEN
                UPDATE SET Name = @Name, EvidenceTypeCode = @EvidenceTypeCode, Description = @Description, SortOrder = @SortOrder, IsActive = @IsActive,
                           ModifiedDateUtc = SYSUTCDATETIME(), ModifiedByUserId = @ActorUserId
            WHEN NOT MATCHED THEN
                INSERT (DecisionDomainPackId, ProfileCode, Name, EvidenceTypeCode, Description, SortOrder, IsActive, TenantId, CreatedByUserId)
                VALUES (@PackId, @ProfileCode, @Name, @EvidenceTypeCode, @Description, @SortOrder, @IsActive, @TenantId, @ActorUserId);
            """,
            new
            {
                PackId = packId,
                ProfileCode = request.ProfileCode.Trim(),
                Name = request.Name.Trim(),
                EvidenceTypeCode = string.IsNullOrWhiteSpace(request.EvidenceTypeCode) ? null : request.EvidenceTypeCode.Trim(),
                Description = string.IsNullOrWhiteSpace(request.Description) ? null : request.Description.Trim(),
                request.SortOrder,
                request.IsActive,
                TenantId = tenantId == Guid.Empty ? (Guid?)null : tenantId,
                ActorUserId = actorUserId == Guid.Empty ? (Guid?)null : actorUserId,
            },
            cancellationToken: cancellationToken));
    }

    public async Task DeleteDomainPackVerificationProfileAsync(Guid tenantId, Guid actorUserId, string packCode, string profileCode, CancellationToken cancellationToken = default)
    {
        using var connection = await connectionFactory.CreateOpenConnectionAsync(cancellationToken);
        var packId = await ResolveDomainPackIdAsync(connection, tenantId, packCode, cancellationToken);
        var affected = await connection.ExecuteAsync(new CommandDefinition(
            """
            UPDATE POLOXI.Legal_DecisionDomainPackVerificationProfile
            SET IsDeleted = 1, ModifiedDateUtc = SYSUTCDATETIME(), ModifiedByUserId = @ActorUserId
            WHERE DecisionDomainPackId = @PackId AND ProfileCode = @ProfileCode AND TenantId = @TenantId AND IsDeleted = 0;
            """,
            new { PackId = packId, ProfileCode = profileCode.Trim(), ActorUserId = actorUserId, TenantId = tenantId == Guid.Empty ? (Guid?)null : tenantId },
            cancellationToken: cancellationToken));
        if (affected == 0)
            throw new InvalidOperationException($"Verification profile '{profileCode}' was not found for this tenant. Global seed rows cannot be deleted.");
    }

    public async Task SaveDomainPackMatterTypeAsync(Guid tenantId, Guid actorUserId, string packCode, SaveDomainPackMatterTypeRequest request, CancellationToken cancellationToken = default)
    {
        using var connection = await connectionFactory.CreateOpenConnectionAsync(cancellationToken);
        var packId = await ResolveDomainPackIdAsync(connection, tenantId, packCode, cancellationToken);
        // Migration 0461: pack subtype vocabulary lives in the canonical catalog, keyed by the
        // pack's broad MatterTypeCode -> Legal_MatterType.
        await connection.ExecuteAsync(new CommandDefinition(
            """
            DECLARE @BroadMatterTypeId UNIQUEIDENTIFIER =
            (
                SELECT TOP 1 t.MatterTypeId
                FROM POLOXI.Legal_MatterType t
                JOIN POLOXI.Legal_DecisionDomainPack p ON p.MatterTypeCode = t.Code AND p.IsDeleted = 0
                WHERE t.IsDeleted = 0 AND p.DecisionDomainPackId = @PackId
            );
            IF @BroadMatterTypeId IS NULL
                THROW 50001, N'The domain pack has no broad Matter Type mapping; cannot save subtype.', 1;

            MERGE POLOXI.Legal_MatterSubtype AS target
            USING (SELECT @BroadMatterTypeId AS MatterTypeId, @MatterTypeCode AS Code) AS source
            ON target.MatterTypeId = source.MatterTypeId AND target.Code = source.Code AND target.IsDeleted = 0
            WHEN MATCHED THEN
                UPDATE SET Name = @Name, Description = @Description, SortOrder = @SortOrder, IsActive = @IsActive,
                           ModifiedDateUtc = SYSUTCDATETIME(), ModifiedByUserId = @ActorUserId
            WHEN NOT MATCHED THEN
                INSERT (MatterTypeId, Code, Name, Description, SortOrder, IsActive, TenantId, CreatedByUserId)
                VALUES (@BroadMatterTypeId, @MatterTypeCode, @Name, @Description, @SortOrder, @IsActive, @TenantId, @ActorUserId);
            """,
            new
            {
                PackId = packId,
                MatterTypeCode = request.MatterTypeCode.Trim(),
                Name = request.Name.Trim(),
                Description = string.IsNullOrWhiteSpace(request.Description) ? null : request.Description.Trim(),
                request.SortOrder,
                request.IsActive,
                TenantId = tenantId == Guid.Empty ? (Guid?)null : tenantId,
                ActorUserId = actorUserId == Guid.Empty ? (Guid?)null : actorUserId,
            },
            cancellationToken: cancellationToken));
    }

    public async Task DeleteDomainPackMatterTypeAsync(Guid tenantId, Guid actorUserId, string packCode, string matterTypeCode, CancellationToken cancellationToken = default)
    {
        using var connection = await connectionFactory.CreateOpenConnectionAsync(cancellationToken);
        var packId = await ResolveDomainPackIdAsync(connection, tenantId, packCode, cancellationToken);
        // Migration 0461: soft-delete the canonical subtype row for the pack's broad Matter Type.
        var affected = await connection.ExecuteAsync(new CommandDefinition(
            """
            UPDATE s
            SET s.IsDeleted = 1, s.ModifiedDateUtc = SYSUTCDATETIME(), s.ModifiedByUserId = @ActorUserId
            FROM POLOXI.Legal_MatterSubtype s
            JOIN POLOXI.Legal_MatterType t ON t.MatterTypeId = s.MatterTypeId AND t.IsDeleted = 0
            JOIN POLOXI.Legal_DecisionDomainPack p ON p.MatterTypeCode = t.Code AND p.IsDeleted = 0
            WHERE p.DecisionDomainPackId = @PackId AND s.Code = @MatterTypeCode AND s.TenantId = @TenantId AND s.IsDeleted = 0;
            """,
            new { PackId = packId, MatterTypeCode = matterTypeCode.Trim(), ActorUserId = actorUserId, TenantId = tenantId == Guid.Empty ? (Guid?)null : tenantId },
            cancellationToken: cancellationToken));
        if (affected == 0)
            throw new InvalidOperationException($"Matter type '{matterTypeCode}' was not found for this tenant. Global seed rows cannot be deleted.");
    }

    public async Task SaveDomainPackConceptAsync(Guid tenantId, Guid actorUserId, string packCode, SaveDomainPackConceptRequest request, CancellationToken cancellationToken = default)
    {
        using var connection = await connectionFactory.CreateOpenConnectionAsync(cancellationToken);
        var packId = await ResolveDomainPackIdAsync(connection, tenantId, packCode, cancellationToken);
        await connection.ExecuteAsync(new CommandDefinition(
            """
            MERGE POLOXI.Legal_DecisionDomainConcept AS target
            USING (SELECT @PackId AS PackId, @ConceptCode AS ConceptCode) AS source
            ON target.DecisionDomainPackId = source.PackId AND target.ConceptCode = source.ConceptCode
               AND ((target.TenantId = @TenantId) OR (target.TenantId IS NULL AND @TenantId IS NULL)) AND target.IsDeleted = 0
            WHEN MATCHED THEN
                UPDATE SET DimensionCode = @DimensionCode, Name = @Name, Description = @Description, ConceptKindCode = @ConceptKindCode,
                           SourceClassCode = @SourceClassCode, VerificationProfileCode = @VerificationProfileCode,
                           JurisdictionCode = @JurisdictionCode, MatterTypeCode = @MatterTypeCode,
                           IsRequiredCoverage = @IsRequiredCoverage, IsFallbackEligible = @IsFallbackEligible,
                           SortOrder = @SortOrder, IsActive = @IsActive, VersionNumber = target.VersionNumber + 1,
                           ModifiedDateUtc = SYSUTCDATETIME(), ModifiedByUserId = @ActorUserId
            WHEN NOT MATCHED THEN
                INSERT (DecisionDomainPackId, ConceptCode, DimensionCode, Name, Description, ConceptKindCode, SourceClassCode,
                        VerificationProfileCode, JurisdictionCode, MatterTypeCode, IsRequiredCoverage, IsFallbackEligible,
                        IsActive, SortOrder, TenantId, CreatedByUserId)
                VALUES (@PackId, @ConceptCode, @DimensionCode, @Name, @Description, @ConceptKindCode, @SourceClassCode,
                        @VerificationProfileCode, @JurisdictionCode, @MatterTypeCode, @IsRequiredCoverage, @IsFallbackEligible,
                        @IsActive, @SortOrder, @TenantId, @ActorUserId);
            """,
            new
            {
                PackId = packId,
                ConceptCode = request.ConceptCode.Trim(),
                DimensionCode = request.DimensionCode.Trim(),
                Name = request.Name.Trim(),
                Description = string.IsNullOrWhiteSpace(request.Description) ? null : request.Description.Trim(),
                ConceptKindCode = request.ConceptKindCode.Trim(),
                SourceClassCode = request.SourceClassCode.Trim(),
                VerificationProfileCode = string.IsNullOrWhiteSpace(request.VerificationProfileCode) ? null : request.VerificationProfileCode.Trim(),
                JurisdictionCode = string.IsNullOrWhiteSpace(request.JurisdictionCode) ? null : request.JurisdictionCode.Trim(),
                MatterTypeCode = string.IsNullOrWhiteSpace(request.MatterTypeCode) ? null : request.MatterTypeCode.Trim(),
                request.IsRequiredCoverage,
                request.IsFallbackEligible,
                request.SortOrder,
                request.IsActive,
                TenantId = tenantId == Guid.Empty ? (Guid?)null : tenantId,
                ActorUserId = actorUserId == Guid.Empty ? (Guid?)null : actorUserId,
            },
            cancellationToken: cancellationToken));
    }

    public async Task DeleteDomainPackConceptAsync(Guid tenantId, Guid actorUserId, string packCode, string conceptCode, CancellationToken cancellationToken = default)
    {
        using var connection = await connectionFactory.CreateOpenConnectionAsync(cancellationToken);
        var packId = await ResolveDomainPackIdAsync(connection, tenantId, packCode, cancellationToken);
        var affected = await connection.ExecuteAsync(new CommandDefinition(
            """
            UPDATE POLOXI.Legal_DecisionDomainConcept
            SET IsDeleted = 1, ModifiedDateUtc = SYSUTCDATETIME(), ModifiedByUserId = @ActorUserId
            WHERE DecisionDomainPackId = @PackId AND ConceptCode = @ConceptCode AND TenantId = @TenantId AND IsDeleted = 0;
            """,
            new { PackId = packId, ConceptCode = conceptCode.Trim(), ActorUserId = actorUserId, TenantId = tenantId == Guid.Empty ? (Guid?)null : tenantId },
            cancellationToken: cancellationToken));
        if (affected == 0)
            throw new InvalidOperationException($"Concept '{conceptCode}' was not found for this tenant. Global seed rows cannot be deleted.");
    }

    public async Task SaveDomainPackConceptRelationAsync(Guid tenantId, Guid actorUserId, string packCode, SaveDomainPackConceptRelationRequest request, CancellationToken cancellationToken = default)
    {
        using var connection = await connectionFactory.CreateOpenConnectionAsync(cancellationToken);
        var packId = await ResolveDomainPackIdAsync(connection, tenantId, packCode, cancellationToken);
        var sourceCode = request.SourceConceptCode.Trim();
        var targetCode = request.TargetConceptCode.Trim();
        var sourceId = await connection.ExecuteScalarAsync<Guid?>(new CommandDefinition(
            "SELECT TOP 1 DecisionDomainConceptId FROM POLOXI.Legal_DecisionDomainConcept WHERE DecisionDomainPackId = @PackId AND ConceptCode = @Code AND IsDeleted = 0 ORDER BY CASE WHEN TenantId = @TenantId THEN 0 ELSE 1 END;",
            new { PackId = packId, Code = sourceCode, TenantId = tenantId }, cancellationToken: cancellationToken));
        var targetId = await connection.ExecuteScalarAsync<Guid?>(new CommandDefinition(
            "SELECT TOP 1 DecisionDomainConceptId FROM POLOXI.Legal_DecisionDomainConcept WHERE DecisionDomainPackId = @PackId AND ConceptCode = @Code AND IsDeleted = 0 ORDER BY CASE WHEN TenantId = @TenantId THEN 0 ELSE 1 END;",
            new { PackId = packId, Code = targetCode, TenantId = tenantId }, cancellationToken: cancellationToken));
        if (sourceId is null)
            throw new InvalidOperationException($"Source concept '{sourceCode}' was not found.");
        if (targetId is null)
            throw new InvalidOperationException($"Target concept '{targetCode}' was not found.");

        await connection.ExecuteAsync(new CommandDefinition(
            """
            MERGE POLOXI.Legal_DecisionDomainConceptRelation AS target
            USING (SELECT @PackId AS PackId, @SourceConceptCode AS SourceConceptCode, @TargetConceptCode AS TargetConceptCode, @RelationTypeCode AS RelationTypeCode) AS source
            ON target.DecisionDomainPackId = source.PackId AND target.SourceConceptCode = source.SourceConceptCode
               AND target.TargetConceptCode = source.TargetConceptCode AND target.RelationTypeCode = source.RelationTypeCode
               AND ((target.TenantId = @TenantId) OR (target.TenantId IS NULL AND @TenantId IS NULL)) AND target.IsDeleted = 0
            WHEN MATCHED THEN
                UPDATE SET SourceDecisionDomainConceptId = @SourceId, TargetDecisionDomainConceptId = @TargetId,
                           ConstraintCode = @ConstraintCode, Description = @Description, JurisdictionCode = @JurisdictionCode,
                           MatterTypeCode = @MatterTypeCode, IsHardConstraint = @IsHardConstraint, SortOrder = @SortOrder, IsActive = @IsActive,
                           ModifiedDateUtc = SYSUTCDATETIME(), ModifiedByUserId = @ActorUserId
            WHEN NOT MATCHED THEN
                INSERT (DecisionDomainPackId, SourceDecisionDomainConceptId, TargetDecisionDomainConceptId, SourceConceptCode, TargetConceptCode,
                        RelationTypeCode, ConstraintCode, Description, JurisdictionCode, MatterTypeCode, IsHardConstraint, IsActive, SortOrder, TenantId, CreatedByUserId)
                VALUES (@PackId, @SourceId, @TargetId, @SourceConceptCode, @TargetConceptCode,
                        @RelationTypeCode, @ConstraintCode, @Description, @JurisdictionCode, @MatterTypeCode, @IsHardConstraint, @IsActive, @SortOrder, @TenantId, @ActorUserId);
            """,
            new
            {
                PackId = packId,
                SourceId = sourceId.Value,
                TargetId = targetId.Value,
                SourceConceptCode = sourceCode,
                TargetConceptCode = targetCode,
                RelationTypeCode = request.RelationTypeCode.Trim(),
                ConstraintCode = string.IsNullOrWhiteSpace(request.ConstraintCode) ? null : request.ConstraintCode.Trim(),
                Description = string.IsNullOrWhiteSpace(request.Description) ? null : request.Description.Trim(),
                JurisdictionCode = string.IsNullOrWhiteSpace(request.JurisdictionCode) ? null : request.JurisdictionCode.Trim(),
                MatterTypeCode = string.IsNullOrWhiteSpace(request.MatterTypeCode) ? null : request.MatterTypeCode.Trim(),
                request.IsHardConstraint,
                request.SortOrder,
                request.IsActive,
                TenantId = tenantId == Guid.Empty ? (Guid?)null : tenantId,
                ActorUserId = actorUserId == Guid.Empty ? (Guid?)null : actorUserId,
            },
            cancellationToken: cancellationToken));
    }

    public async Task DeleteDomainPackConceptRelationAsync(Guid tenantId, Guid actorUserId, string packCode, string sourceConceptCode, string targetConceptCode, string relationTypeCode, CancellationToken cancellationToken = default)
    {
        using var connection = await connectionFactory.CreateOpenConnectionAsync(cancellationToken);
        var packId = await ResolveDomainPackIdAsync(connection, tenantId, packCode, cancellationToken);
        var affected = await connection.ExecuteAsync(new CommandDefinition(
            """
            UPDATE POLOXI.Legal_DecisionDomainConceptRelation
            SET IsDeleted = 1, ModifiedDateUtc = SYSUTCDATETIME(), ModifiedByUserId = @ActorUserId
            WHERE DecisionDomainPackId = @PackId AND SourceConceptCode = @SourceConceptCode
              AND TargetConceptCode = @TargetConceptCode AND RelationTypeCode = @RelationTypeCode AND TenantId = @TenantId AND IsDeleted = 0;
            """,
            new { PackId = packId, SourceConceptCode = sourceConceptCode.Trim(), TargetConceptCode = targetConceptCode.Trim(), RelationTypeCode = relationTypeCode.Trim(), ActorUserId = actorUserId, TenantId = tenantId == Guid.Empty ? (Guid?)null : tenantId },
            cancellationToken: cancellationToken));
        if (affected == 0)
            throw new InvalidOperationException($"Concept relation '{sourceConceptCode} → {targetConceptCode}' was not found for this tenant. Global seed rows cannot be deleted.");
    }

    public async Task SaveDomainPackOutcomeCandidateAsync(Guid tenantId, Guid actorUserId, string packCode, SaveDomainPackOutcomeCandidateRequest request, CancellationToken cancellationToken = default)
    {
        using var connection = await connectionFactory.CreateOpenConnectionAsync(cancellationToken);
        var packId = await ResolveDomainPackIdAsync(connection, tenantId, packCode, cancellationToken);
        await connection.ExecuteAsync(new CommandDefinition(
            """
            MERGE POLOXI.Legal_DecisionDomainPackOutcomeCandidate AS target
            USING (SELECT @PackId AS PackId, @OutcomeCode AS OutcomeCode) AS source
            ON target.DecisionDomainPackId = source.PackId AND target.OutcomeCode = source.OutcomeCode
               AND ((target.TenantId = @TenantId) OR (target.TenantId IS NULL AND @TenantId IS NULL)) AND target.IsDeleted = 0
            WHEN MATCHED THEN
                     UPDATE SET Name = @Name, Description = @Description, RoleCode = @RoleCode, RequiresVerification = @RequiresVerification,
                                MatterTypeCode = @MatterTypeCode, SortOrder = @SortOrder, RequiresFactualPredicate = @RequiresFactualPredicate,
                                FactualPredicateKeywords = @FactualPredicateKeywords, ArchetypeCode = @ArchetypeCode, IsActive = @IsActive,
                                ModifiedDateUtc = SYSUTCDATETIME(), ModifiedByUserId = @ActorUserId
                WHEN NOT MATCHED THEN
                    INSERT (DecisionDomainPackId, OutcomeCode, Name, Description, RoleCode, RequiresVerification, MatterTypeCode, SortOrder,
                            RequiresFactualPredicate, FactualPredicateKeywords, ArchetypeCode, IsActive, TenantId, CreatedByUserId)
                    VALUES (@PackId, @OutcomeCode, @Name, @Description, @RoleCode, @RequiresVerification, @MatterTypeCode, @SortOrder,
                            @RequiresFactualPredicate, @FactualPredicateKeywords, @ArchetypeCode, @IsActive, @TenantId, @ActorUserId);
            """,
            new
            {
                PackId = packId,
                OutcomeCode = request.OutcomeCode.Trim(),
                Name = request.Name.Trim(),
                Description = string.IsNullOrWhiteSpace(request.Description) ? null : request.Description.Trim(),
                RoleCode = request.RoleCode.Trim(),
                request.RequiresVerification,
                MatterTypeCode = string.IsNullOrWhiteSpace(request.MatterTypeCode) ? null : request.MatterTypeCode.Trim(),
                request.SortOrder,
                request.RequiresFactualPredicate,
                FactualPredicateKeywords = string.IsNullOrWhiteSpace(request.FactualPredicateKeywords) ? null : request.FactualPredicateKeywords.Trim(),
                request.IsActive,
                ArchetypeCode = string.IsNullOrWhiteSpace(request.ArchetypeCode) ? null : request.ArchetypeCode.Trim().ToUpperInvariant(),
                TenantId = tenantId == Guid.Empty ? (Guid?)null : tenantId,
                ActorUserId = actorUserId == Guid.Empty ? (Guid?)null : actorUserId,
            },
            cancellationToken: cancellationToken));
    }

    public async Task DeleteDomainPackOutcomeCandidateAsync(Guid tenantId, Guid actorUserId, string packCode, string outcomeCode, CancellationToken cancellationToken = default)
    {
        using var connection = await connectionFactory.CreateOpenConnectionAsync(cancellationToken);
        var packId = await ResolveDomainPackIdAsync(connection, tenantId, packCode, cancellationToken);
        var affected = await connection.ExecuteAsync(new CommandDefinition(
            """
            UPDATE POLOXI.Legal_DecisionDomainPackOutcomeCandidate
            SET IsDeleted = 1, ModifiedDateUtc = SYSUTCDATETIME(), ModifiedByUserId = @ActorUserId
            WHERE DecisionDomainPackId = @PackId AND OutcomeCode = @OutcomeCode AND TenantId = @TenantId AND IsDeleted = 0;
            """,
            new { PackId = packId, OutcomeCode = outcomeCode.Trim(), ActorUserId = actorUserId, TenantId = tenantId == Guid.Empty ? (Guid?)null : tenantId },
            cancellationToken: cancellationToken));
        if (affected == 0)
            throw new InvalidOperationException($"Outcome candidate '{outcomeCode}' was not found for this tenant. Global seed rows cannot be deleted.");
    }

    // Root Domain Pack upsert — tenant-scoped only. Global (TenantId NULL) seed packs are never modified.
    public async Task SaveDomainPackAsync(Guid tenantId, Guid actorUserId, SaveDomainPackRequest request, CancellationToken cancellationToken = default)
    {
        using var connection = await connectionFactory.CreateOpenConnectionAsync(cancellationToken);
        var packCode = request.PackCode.Trim();
        var existingTenantPackId = await connection.ExecuteScalarAsync<Guid?>(new CommandDefinition(
            """
            SELECT TOP 1 DecisionDomainPackId FROM POLOXI.Legal_DecisionDomainPack
            WHERE PackCode = @PackCode AND TenantId = @TenantId AND IsDeleted = 0;
            """,
            new { PackCode = packCode, TenantId = tenantId },
            cancellationToken: cancellationToken));

        if (existingTenantPackId is not null)
        {
            await connection.ExecuteAsync(new CommandDefinition(
                """
                UPDATE POLOXI.Legal_DecisionDomainPack
                SET PracticeAreaCode = @PracticeAreaCode, Name = @Name, Description = @Description,
                    SortOrder = @SortOrder, IsActive = @IsActive, ModifiedDateUtc = SYSUTCDATETIME(), ModifiedByUserId = @ActorUserId
                WHERE DecisionDomainPackId = @PackId AND TenantId = @TenantId AND IsDeleted = 0;
                """,
                new
                {
                    PackId = existingTenantPackId.Value,
                    PracticeAreaCode = request.PracticeAreaCode.Trim(),
                    Name = request.Name.Trim(),
                    Description = string.IsNullOrWhiteSpace(request.Description) ? null : request.Description.Trim(),
                    request.SortOrder,
                    request.IsActive,
                    TenantId = tenantId,
                    ActorUserId = actorUserId == Guid.Empty ? (Guid?)null : actorUserId,
                },
                cancellationToken: cancellationToken));
            return;
        }

        await connection.ExecuteAsync(new CommandDefinition(
            """
            INSERT POLOXI.Legal_DecisionDomainPack
                (DecisionDomainPackId, PackCode, PracticeAreaCode, Name, Description, IsDefault, IsActive, SortOrder, TenantId, CreatedByUserId)
            VALUES (NEWID(), @PackCode, @PracticeAreaCode, @Name, @Description, 0, @IsActive, @SortOrder, @TenantId, @ActorUserId);
            """,
            new
            {
                PackCode = packCode,
                PracticeAreaCode = request.PracticeAreaCode.Trim(),
                Name = request.Name.Trim(),
                Description = string.IsNullOrWhiteSpace(request.Description) ? null : request.Description.Trim(),
                request.IsActive,
                request.SortOrder,
                TenantId = tenantId == Guid.Empty ? (Guid?)null : tenantId,
                ActorUserId = actorUserId == Guid.Empty ? (Guid?)null : actorUserId,
            },
            cancellationToken: cancellationToken));
    }

    public async Task DeleteDomainPackAsync(Guid tenantId, Guid actorUserId, string packCode, CancellationToken cancellationToken = default)
    {
        using var connection = await connectionFactory.CreateOpenConnectionAsync(cancellationToken);
        // Only a tenant-scoped pack can be soft-deleted; global (TenantId NULL) seed packs are immutable.
        var affected = await connection.ExecuteAsync(new CommandDefinition(
            """
            UPDATE POLOXI.Legal_DecisionDomainPack
            SET IsDeleted = 1, ModifiedDateUtc = SYSUTCDATETIME(), ModifiedByUserId = @ActorUserId
            WHERE PackCode = @PackCode AND TenantId = @TenantId AND IsDeleted = 0;
            """,
            new { PackCode = packCode.Trim(), TenantId = tenantId, ActorUserId = actorUserId },
            cancellationToken: cancellationToken));
        if (affected == 0)
            throw new InvalidOperationException($"Tenant Domain Pack '{packCode}' was not found. Global seed packs cannot be deleted.");
    }

    private sealed record DomainPackRow(Guid DecisionDomainPackId, string PackCode, string PracticeAreaCode, string Name, string? Description, string? MatterTypeCode = null);

    // ── Personal Injury (Domain Pack: PERSONAL_INJURY) profile + child aggregates + options ────────
    // Selectable values are DB-backed (POLOXI.Legal_DecisionMatterOption FieldCode buckets and the
    // dedicated PI config tables). No PI options are hardcoded in code.
    public async Task<PersonalInjuryOptionsDto> GetPersonalInjuryOptionsAsync(Guid tenantId, CancellationToken cancellationToken = default)
    {
        using var connection = await connectionFactory.CreateOpenConnectionAsync(cancellationToken);
        var rows = (await connection.QueryAsync<(string FieldCode, string Value)>(new CommandDefinition(
            """
            SELECT FieldCode, Value
            FROM POLOXI.Legal_DecisionMatterOption
            WHERE IsDeleted = 0 AND IsActive = 1 AND FieldCode LIKE N'PI\_%' ESCAPE N'\'
            ORDER BY FieldCode, SortOrder, Value;
            """,
            cancellationToken: cancellationToken))).ToArray();

        string[] For(string field) => rows.Where(r => string.Equals(r.FieldCode, field, StringComparison.OrdinalIgnoreCase)).Select(r => r.Value).ToArray();
        var fields = (await connection.QueryAsync<PersonalInjuryProfileFieldDto>(new CommandDefinition("""
            SELECT FieldCode,SectionName,Name,Description,MaxLength,SortOrder FROM POLOXI.Legal_PIProfileField
            WHERE IsDeleted=0 AND (TenantId IS NULL OR TenantId=@TenantId) ORDER BY SortOrder,FieldCode;
            """, new { TenantId = tenantId }, cancellationToken: cancellationToken))).ToArray();

        return new PersonalInjuryOptionsDto
        {
            ProfileFields = fields,
            IncidentTypes = For("PI_INCIDENT_TYPE"),
            BodyAreas = For("PI_BODY_AREA"),
            InjurySeverities = For("PI_INJURY_SEVERITY"),
            CoverageTypes = For("PI_COVERAGE_TYPE"),
            CoverageStatuses = For("PI_COVERAGE_STATUS"),
            TreatmentStatuses = For("PI_TREATMENT_STATUS"),
            DamageTypes = For("PI_DAMAGE_TYPE"),
            LienTypes = For("PI_LIEN_TYPE"),
            LienStatuses = For("PI_LIEN_STATUS"),
            DemandStatuses = For("PI_DEMAND_STATUS"),
            SettlementStatuses = For("PI_SETTLEMENT_STATUS"),
            LitigationStatuses = For("PI_LITIGATION_STATUS"),
            MatterStages = For("PI_MATTER_STAGE"),
            DeadlineRuleSources = For("PI_DEADLINE_RULE_SOURCE"),
            DeadlineVerificationStates = For("PI_DEADLINE_VERIFICATION"),
            VehicleRoles = For("PI_VEHICLE_ROLE"),
            DeadlineTypes = For("PI_DEADLINE_TYPE"),
            ImpactTypes = For("PI_IMPACT_TYPE"),
            TreatmentSpecialties = For("PI_TREATMENT_SPECIALTY"),
            NegotiationSources = For("PI_NEGOTIATION_SOURCE"),
            LimitsSources = For("PI_LIMITS_SOURCE"),
            RequestStatuses = For("PI_REQUEST_STATUS"),
            DraftSourceTypes = For("PI_DRAFT_SOURCE_TYPE"),
            DraftVerificationStates = For("PI_DRAFT_VERIFICATION_STATE")
        };
    }

    public async Task<IReadOnlyCollection<PersonalInjuryDecisionTypeDto>> GetPersonalInjuryDecisionTypesAsync(Guid tenantId, CancellationToken cancellationToken = default)
    {
        using var connection = await connectionFactory.CreateOpenConnectionAsync(cancellationToken);
        var rows = await connection.QueryAsync<PersonalInjuryDecisionTypeDto>(new CommandDefinition(
            """
            SELECT DecisionTypeCode, Name, Description
            FROM POLOXI.Legal_DecisionPIDecisionType
            WHERE IsDeleted = 0 AND IsActive = 1 AND (TenantId = @TenantId OR TenantId IS NULL)
            ORDER BY SortOrder, Name;
            """,
            new { TenantId = tenantId },
            cancellationToken: cancellationToken));
        return rows.ToArray();
    }

    public async Task<IReadOnlyCollection<PersonalInjuryStageDecisionDto>> GetPersonalInjuryStageDecisionMapAsync(Guid tenantId, CancellationToken cancellationToken = default)
    {
        using var connection = await connectionFactory.CreateOpenConnectionAsync(cancellationToken);
        var rows = await connection.QueryAsync<PersonalInjuryStageDecisionDto>(new CommandDefinition(
            """
            SELECT StageCode, DefaultDecisionTypeCode
            FROM POLOXI.Legal_DecisionPIStageDecisionMap
            WHERE IsDeleted = 0 AND IsActive = 1 AND (TenantId = @TenantId OR TenantId IS NULL)
            ORDER BY SortOrder, StageCode;
            """,
            new { TenantId = tenantId },
            cancellationToken: cancellationToken));
        return rows.ToArray();
    }

    public async Task<PersonalInjuryProfileDto?> GetPersonalInjuryProfileAsync(Guid tenantId, Guid decisionMatterId, CancellationToken cancellationToken = default)
    {
        using var connection = await connectionFactory.CreateOpenConnectionAsync(cancellationToken);
        using var multi = await connection.QueryMultipleAsync(new CommandDefinition(
            """
            SELECT TOP 1 DecisionMatterId, IncidentTypeCode, IncidentDate, IncidentTime, IncidentLocation, IncidentCity,
                   IncidentCounty, IncidentState, IncidentSummary, LiabilitySummary, InjurySummary, TreatmentSummary,
                   DamagesSummary, CurrentStageCode, LitigationStatusCode, DemandStatusCode, SettlementStatusCode, SupplementalFactsJson
            FROM POLOXI.Legal_DecisionPIMatterProfile
            WHERE IsDeleted = 0 AND DecisionMatterId = @MatterId AND (TenantId = @TenantId OR TenantId IS NULL);

            SELECT DecisionPIInsurancePolicyId AS Id, Carrier, Insured, Adjuster, ClaimNumber, PolicyNumber, CoverageTypeCode,
                   BodilyInjuryLimitPerPerson, BodilyInjuryLimitPerOccur, CoverageStatusCode, LimitsSource, LimitsVerified, Notes
            FROM POLOXI.Legal_DecisionPIInsurancePolicy WHERE IsDeleted = 0 AND DecisionMatterId = @MatterId ORDER BY CreatedDateUtc;

            SELECT DecisionPIInjuryId AS Id, BodyAreaCode, InitialSymptoms, Diagnosis, IsPreexisting, ClaimedPermanency,
                   SurgeryRecommended, SurgeryPerformed, SeverityCode, Notes
            FROM POLOXI.Legal_DecisionPIInjury WHERE IsDeleted = 0 AND DecisionMatterId = @MatterId ORDER BY CreatedDateUtc;

            SELECT DecisionPITreatmentId AS Id, Provider, Specialty, FirstTreatmentDate, LastTreatmentDate, StatusCode,
                   VisitCount, RecordRequestStatus, BillRequestStatus, TreatmentGapDays, Notes
            FROM POLOXI.Legal_DecisionPITreatment WHERE IsDeleted = 0 AND DecisionMatterId = @MatterId ORDER BY CreatedDateUtc;

            SELECT DecisionPIMedicalBillId AS Id, Provider, AmountBilled, Adjustments, AmountPaid, OutstandingBalance, Payer, LienStatusCode, Notes
            FROM POLOXI.Legal_DecisionPIMedicalBill WHERE IsDeleted = 0 AND DecisionMatterId = @MatterId ORDER BY CreatedDateUtc;

            SELECT DecisionPIDamageId AS Id, DamageTypeCode, Description, ClaimedAmount, IsEconomic, Notes
            FROM POLOXI.Legal_DecisionPIDamage WHERE IsDeleted = 0 AND DecisionMatterId = @MatterId ORDER BY CreatedDateUtc;

            SELECT DecisionPILienId AS Id, Lienholder, LienTypeCode, AssertedAmount, VerifiedAmount, NegotiatedAmount, FinalPayoffAmount, StatusCode, Notes
            FROM POLOXI.Legal_DecisionPILien WHERE IsDeleted = 0 AND DecisionMatterId = @MatterId ORDER BY CreatedDateUtc;

            SELECT DecisionPIDemandId AS Id, DemandDate, DemandAmount, Recipient, ResponseDeadline, StatusCode, Notes
            FROM POLOXI.Legal_DecisionPIDemand WHERE IsDeleted = 0 AND DecisionMatterId = @MatterId ORDER BY CreatedDateUtc;

            SELECT DecisionPINegotiationId AS Id, EventDate, Amount, Source, IsOffer, Conditions, ExpirationDate, Notes
            FROM POLOXI.Legal_DecisionPINegotiation WHERE IsDeleted = 0 AND DecisionMatterId = @MatterId ORDER BY CreatedDateUtc;

            SELECT DecisionPISettlementId AS Id, GrossRecovery, Fees, Costs, Liens, NetToClient, StatusCode, SettlementDate, Notes
            FROM POLOXI.Legal_DecisionPISettlement WHERE IsDeleted = 0 AND DecisionMatterId = @MatterId ORDER BY CreatedDateUtc;

            SELECT DecisionPIDeadlineId AS Id, DeadlineTypeCode, CandidateDate, RuleSourceCode, VerificationState, Notes
            FROM POLOXI.Legal_DecisionPIDeadline WHERE IsDeleted = 0 AND DecisionMatterId = @MatterId ORDER BY CreatedDateUtc;

            SELECT DecisionPIIncidentVehicleId AS Id, RoleCode, Description, Owner, Driver, ImpactType, Citation, Notes
            FROM POLOXI.Legal_DecisionPIIncidentVehicle WHERE IsDeleted = 0 AND DecisionMatterId = @MatterId ORDER BY CreatedDateUtc;

            SELECT DecisionPIWitnessId AS Id, Name, ContactInfo, StatementSummary, SupportsClient, Notes
            FROM POLOXI.Legal_DecisionPIWitness WHERE IsDeleted = 0 AND DecisionMatterId = @MatterId ORDER BY CreatedDateUtc;
            """,
            new { TenantId = tenantId, MatterId = decisionMatterId },
            cancellationToken: cancellationToken));

        var profile = await multi.ReadSingleOrDefaultAsync<PersonalInjuryProfileRow>();
        var insurance = (await multi.ReadAsync<PersonalInjuryInsurancePolicyDto>()).ToArray();
        var injuries = (await multi.ReadAsync<PersonalInjuryInjuryDto>()).ToArray();
        var treatments = (await multi.ReadAsync<PersonalInjuryTreatmentDto>()).ToArray();
        var bills = (await multi.ReadAsync<PersonalInjuryMedicalBillDto>()).ToArray();
        var damages = (await multi.ReadAsync<PersonalInjuryDamageDto>()).ToArray();
        var liens = (await multi.ReadAsync<PersonalInjuryLienDto>()).ToArray();
        var demands = (await multi.ReadAsync<PersonalInjuryDemandDto>()).ToArray();
        var negotiations = (await multi.ReadAsync<PersonalInjuryNegotiationDto>()).ToArray();
        var settlements = (await multi.ReadAsync<PersonalInjurySettlementDto>()).ToArray();
        var deadlines = (await multi.ReadAsync<PersonalInjuryDeadlineDto>()).ToArray();
        var vehicles = (await multi.ReadAsync<PersonalInjuryIncidentVehicleDto>()).ToArray();
        var witnesses = (await multi.ReadAsync<PersonalInjuryWitnessDto>()).ToArray();

        if (profile is null &&
            insurance.Length == 0 && injuries.Length == 0 && treatments.Length == 0 && bills.Length == 0 &&
            damages.Length == 0 && liens.Length == 0 && demands.Length == 0 && negotiations.Length == 0 &&
            settlements.Length == 0 && deadlines.Length == 0 && vehicles.Length == 0 && witnesses.Length == 0)
            return null;

        return new PersonalInjuryProfileDto(decisionMatterId)
        {
            SupplementalFacts = string.IsNullOrWhiteSpace(profile?.SupplementalFactsJson) ? new Dictionary<string,string?>() : JsonSerializer.Deserialize<Dictionary<string,string?>>(profile.SupplementalFactsJson) ?? new(),
            IncidentTypeCode = profile?.IncidentTypeCode,
            IncidentDate = profile?.IncidentDate is { } dt ? DateOnly.FromDateTime(dt) : null,
            IncidentTime = profile?.IncidentTime is { } ts ? TimeOnly.FromTimeSpan(ts) : null,
            IncidentLocation = profile?.IncidentLocation,
            IncidentCity = profile?.IncidentCity,
            IncidentCounty = profile?.IncidentCounty,
            IncidentState = profile?.IncidentState,
            IncidentSummary = profile?.IncidentSummary,
            LiabilitySummary = profile?.LiabilitySummary,
            InjurySummary = profile?.InjurySummary,
            TreatmentSummary = profile?.TreatmentSummary,
            DamagesSummary = profile?.DamagesSummary,
            CurrentStageCode = profile?.CurrentStageCode,
            LitigationStatusCode = profile?.LitigationStatusCode,
            DemandStatusCode = profile?.DemandStatusCode,
            SettlementStatusCode = profile?.SettlementStatusCode,
            InsurancePolicies = insurance,
            Injuries = injuries,
            Treatments = treatments,
            MedicalBills = bills,
            Damages = damages,
            Liens = liens,
            Demands = demands,
            Negotiations = negotiations,
            Settlements = settlements,
            Deadlines = deadlines,
            IncidentVehicles = vehicles,
            Witnesses = witnesses
        };
    }

    // Full replace-on-save of the PI profile + child aggregates (soft-delete existing rows, re-insert).
    public async Task SavePersonalInjuryProfileAsync(Guid tenantId, Guid userId, Guid decisionMatterId, PersonalInjuryProfileSaveRequest request, CancellationToken cancellationToken = default)
    {
        PersonalInjurySupplementalFacts.Validate(request.SupplementalFacts, (await GetPersonalInjuryOptionsAsync(tenantId, cancellationToken)).ProfileFields);
        using var connection = await connectionFactory.CreateOpenConnectionAsync(cancellationToken);
        using var tx = connection.BeginTransaction();
        var actor = userId == Guid.Empty ? (Guid?)null : userId;
        var scopedMatter = await connection.ExecuteScalarAsync<int>(new CommandDefinition("SELECT COUNT(*) FROM POLOXI.Legal_DecisionMatter WHERE DecisionMatterId=@MatterId AND TenantId=@TenantId AND IsDeleted=0;", new { MatterId = decisionMatterId, TenantId = tenantId }, tx, cancellationToken: cancellationToken));
        if (scopedMatter != 1) throw new KeyNotFoundException("PI matter not found in the authenticated tenant.");

        // Upsert the 1:1 profile.
        await connection.ExecuteAsync(new CommandDefinition(
            """
            UPDATE POLOXI.Legal_DecisionPIMatterProfile
            SET IncidentTypeCode = @IncidentTypeCode, IncidentDate = @IncidentDate, IncidentTime = @IncidentTime,
                IncidentLocation = @IncidentLocation, IncidentCity = @IncidentCity, IncidentCounty = @IncidentCounty,
                IncidentState = @IncidentState, IncidentSummary = @IncidentSummary, LiabilitySummary = @LiabilitySummary,
                InjurySummary = @InjurySummary, TreatmentSummary = @TreatmentSummary, DamagesSummary = @DamagesSummary,
                CurrentStageCode = @CurrentStageCode, LitigationStatusCode = @LitigationStatusCode,
                DemandStatusCode = @DemandStatusCode, SettlementStatusCode = @SettlementStatusCode,
                SupplementalFactsJson = COALESCE(@SupplementalFactsJson,SupplementalFactsJson),
                ModifiedDateUtc = SYSUTCDATETIME(), ModifiedByUserId = @Actor
            WHERE IsDeleted = 0 AND DecisionMatterId = @MatterId;

            IF @@ROWCOUNT = 0
            INSERT INTO POLOXI.Legal_DecisionPIMatterProfile
                (DecisionMatterId, IncidentTypeCode, IncidentDate, IncidentTime, IncidentLocation, IncidentCity, IncidentCounty,
                 IncidentState, IncidentSummary, LiabilitySummary, InjurySummary, TreatmentSummary, DamagesSummary,
                 CurrentStageCode, LitigationStatusCode, DemandStatusCode, SettlementStatusCode, SupplementalFactsJson, TenantId, CreatedByUserId)
            VALUES
                (@MatterId, @IncidentTypeCode, @IncidentDate, @IncidentTime, @IncidentLocation, @IncidentCity, @IncidentCounty,
                 @IncidentState, @IncidentSummary, @LiabilitySummary, @InjurySummary, @TreatmentSummary, @DamagesSummary,
                 @CurrentStageCode, @LitigationStatusCode, @DemandStatusCode, @SettlementStatusCode, @SupplementalFactsJson, @TenantId, @Actor);
            """,
            new
            {
                MatterId = decisionMatterId,
                request.IncidentTypeCode,
                IncidentDate = request.IncidentDate.HasValue ? request.IncidentDate.Value.ToDateTime(TimeOnly.MinValue) : (DateTime?)null,
                IncidentTime = request.IncidentTime.HasValue ? request.IncidentTime.Value.ToTimeSpan() : (TimeSpan?)null,
                request.IncidentLocation,
                request.IncidentCity,
                request.IncidentCounty,
                request.IncidentState,
                request.IncidentSummary,
                request.LiabilitySummary,
                request.InjurySummary,
                request.TreatmentSummary,
                request.DamagesSummary,
                request.CurrentStageCode,
                request.LitigationStatusCode,
                request.DemandStatusCode,
                request.SettlementStatusCode,
                SupplementalFactsJson = request.SupplementalFacts is null ? null : JsonSerializer.Serialize(request.SupplementalFacts),
                TenantId = tenantId,
                Actor = actor
            },
            transaction: tx, cancellationToken: cancellationToken));

        // Soft-delete then re-insert all child aggregates.
        await connection.ExecuteAsync(new CommandDefinition(
            """
            UPDATE POLOXI.Legal_DecisionPIInsurancePolicy SET IsDeleted = 1, ModifiedDateUtc = SYSUTCDATETIME(), ModifiedByUserId = @Actor WHERE IsDeleted = 0 AND DecisionMatterId = @MatterId;
            UPDATE POLOXI.Legal_DecisionPIInjury          SET IsDeleted = 1, ModifiedDateUtc = SYSUTCDATETIME(), ModifiedByUserId = @Actor WHERE IsDeleted = 0 AND DecisionMatterId = @MatterId;
            UPDATE POLOXI.Legal_DecisionPITreatment       SET IsDeleted = 1, ModifiedDateUtc = SYSUTCDATETIME(), ModifiedByUserId = @Actor WHERE IsDeleted = 0 AND DecisionMatterId = @MatterId;
            UPDATE POLOXI.Legal_DecisionPIMedicalBill     SET IsDeleted = 1, ModifiedDateUtc = SYSUTCDATETIME(), ModifiedByUserId = @Actor WHERE IsDeleted = 0 AND DecisionMatterId = @MatterId;
            UPDATE POLOXI.Legal_DecisionPIDamage          SET IsDeleted = 1, ModifiedDateUtc = SYSUTCDATETIME(), ModifiedByUserId = @Actor WHERE IsDeleted = 0 AND DecisionMatterId = @MatterId;
            UPDATE POLOXI.Legal_DecisionPILien            SET IsDeleted = 1, ModifiedDateUtc = SYSUTCDATETIME(), ModifiedByUserId = @Actor WHERE IsDeleted = 0 AND DecisionMatterId = @MatterId;
            UPDATE POLOXI.Legal_DecisionPIDemand          SET IsDeleted = 1, ModifiedDateUtc = SYSUTCDATETIME(), ModifiedByUserId = @Actor WHERE IsDeleted = 0 AND DecisionMatterId = @MatterId;
            UPDATE POLOXI.Legal_DecisionPINegotiation     SET IsDeleted = 1, ModifiedDateUtc = SYSUTCDATETIME(), ModifiedByUserId = @Actor WHERE IsDeleted = 0 AND DecisionMatterId = @MatterId;
            UPDATE POLOXI.Legal_DecisionPISettlement      SET IsDeleted = 1, ModifiedDateUtc = SYSUTCDATETIME(), ModifiedByUserId = @Actor WHERE IsDeleted = 0 AND DecisionMatterId = @MatterId;
            UPDATE POLOXI.Legal_DecisionPIDeadline        SET IsDeleted = 1, ModifiedDateUtc = SYSUTCDATETIME(), ModifiedByUserId = @Actor WHERE IsDeleted = 0 AND DecisionMatterId = @MatterId;
            UPDATE POLOXI.Legal_DecisionPIIncidentVehicle SET IsDeleted = 1, ModifiedDateUtc = SYSUTCDATETIME(), ModifiedByUserId = @Actor WHERE IsDeleted = 0 AND DecisionMatterId = @MatterId;
            UPDATE POLOXI.Legal_DecisionPIWitness         SET IsDeleted = 1, ModifiedDateUtc = SYSUTCDATETIME(), ModifiedByUserId = @Actor WHERE IsDeleted = 0 AND DecisionMatterId = @MatterId;
            """,
            new { MatterId = decisionMatterId, Actor = actor },
            transaction: tx, cancellationToken: cancellationToken));

        foreach (var p in request.InsurancePolicies)
            await connection.ExecuteAsync(new CommandDefinition(
                """
                INSERT INTO POLOXI.Legal_DecisionPIInsurancePolicy
                    (DecisionMatterId, Carrier, Insured, Adjuster, ClaimNumber, PolicyNumber, CoverageTypeCode,
                     BodilyInjuryLimitPerPerson, BodilyInjuryLimitPerOccur, CoverageStatusCode, LimitsSource, LimitsVerified, Notes, TenantId, CreatedByUserId)
                VALUES (@MatterId, @Carrier, @Insured, @Adjuster, @ClaimNumber, @PolicyNumber, @CoverageTypeCode,
                     @BodilyInjuryLimitPerPerson, @BodilyInjuryLimitPerOccur, @CoverageStatusCode, @LimitsSource, @LimitsVerified, @Notes, @TenantId, @Actor);
                """,
                new { MatterId = decisionMatterId, p.Carrier, p.Insured, p.Adjuster, p.ClaimNumber, p.PolicyNumber, p.CoverageTypeCode,
                      p.BodilyInjuryLimitPerPerson, p.BodilyInjuryLimitPerOccur, p.CoverageStatusCode, p.LimitsSource, p.LimitsVerified, p.Notes, TenantId = tenantId, Actor = actor },
                transaction: tx, cancellationToken: cancellationToken));

        foreach (var i in request.Injuries)
            await connection.ExecuteAsync(new CommandDefinition(
                """
                INSERT INTO POLOXI.Legal_DecisionPIInjury
                    (DecisionMatterId, BodyAreaCode, InitialSymptoms, Diagnosis, IsPreexisting, ClaimedPermanency, SurgeryRecommended, SurgeryPerformed, SeverityCode, Notes, TenantId, CreatedByUserId)
                VALUES (@MatterId, @BodyAreaCode, @InitialSymptoms, @Diagnosis, @IsPreexisting, @ClaimedPermanency, @SurgeryRecommended, @SurgeryPerformed, @SeverityCode, @Notes, @TenantId, @Actor);
                """,
                new { MatterId = decisionMatterId, i.BodyAreaCode, i.InitialSymptoms, i.Diagnosis, i.IsPreexisting, i.ClaimedPermanency, i.SurgeryRecommended, i.SurgeryPerformed, i.SeverityCode, i.Notes, TenantId = tenantId, Actor = actor },
                transaction: tx, cancellationToken: cancellationToken));

        foreach (var t in request.Treatments)
            await connection.ExecuteAsync(new CommandDefinition(
                """
                INSERT INTO POLOXI.Legal_DecisionPITreatment
                    (DecisionMatterId, Provider, Specialty, FirstTreatmentDate, LastTreatmentDate, StatusCode, VisitCount, RecordRequestStatus, BillRequestStatus, TreatmentGapDays, Notes, TenantId, CreatedByUserId)
                VALUES (@MatterId, @Provider, @Specialty, @FirstTreatmentDate, @LastTreatmentDate, @StatusCode, @VisitCount, @RecordRequestStatus, @BillRequestStatus, @TreatmentGapDays, @Notes, @TenantId, @Actor);
                """,
                new { MatterId = decisionMatterId, t.Provider, t.Specialty,
                      FirstTreatmentDate = t.FirstTreatmentDate.HasValue ? t.FirstTreatmentDate.Value.ToDateTime(TimeOnly.MinValue) : (DateTime?)null,
                      LastTreatmentDate = t.LastTreatmentDate.HasValue ? t.LastTreatmentDate.Value.ToDateTime(TimeOnly.MinValue) : (DateTime?)null,
                      t.StatusCode, t.VisitCount, t.RecordRequestStatus, t.BillRequestStatus, t.TreatmentGapDays, t.Notes, TenantId = tenantId, Actor = actor },
                transaction: tx, cancellationToken: cancellationToken));

        foreach (var b in request.MedicalBills)
            await connection.ExecuteAsync(new CommandDefinition(
                """
                INSERT INTO POLOXI.Legal_DecisionPIMedicalBill
                    (DecisionMatterId, Provider, AmountBilled, Adjustments, AmountPaid, OutstandingBalance, Payer, LienStatusCode, Notes, TenantId, CreatedByUserId)
                VALUES (@MatterId, @Provider, @AmountBilled, @Adjustments, @AmountPaid, @OutstandingBalance, @Payer, @LienStatusCode, @Notes, @TenantId, @Actor);
                """,
                new { MatterId = decisionMatterId, b.Provider, b.AmountBilled, b.Adjustments, b.AmountPaid, b.OutstandingBalance, b.Payer, b.LienStatusCode, b.Notes, TenantId = tenantId, Actor = actor },
                transaction: tx, cancellationToken: cancellationToken));

        foreach (var d in request.Damages)
            await connection.ExecuteAsync(new CommandDefinition(
                """
                INSERT INTO POLOXI.Legal_DecisionPIDamage
                    (DecisionMatterId, DamageTypeCode, Description, ClaimedAmount, IsEconomic, Notes, TenantId, CreatedByUserId)
                VALUES (@MatterId, @DamageTypeCode, @Description, @ClaimedAmount, @IsEconomic, @Notes, @TenantId, @Actor);
                """,
                new { MatterId = decisionMatterId, d.DamageTypeCode, d.Description, d.ClaimedAmount, d.IsEconomic, d.Notes, TenantId = tenantId, Actor = actor },
                transaction: tx, cancellationToken: cancellationToken));

        foreach (var l in request.Liens)
            await connection.ExecuteAsync(new CommandDefinition(
                """
                INSERT INTO POLOXI.Legal_DecisionPILien
                    (DecisionMatterId, Lienholder, LienTypeCode, AssertedAmount, VerifiedAmount, NegotiatedAmount, FinalPayoffAmount, StatusCode, Notes, TenantId, CreatedByUserId)
                VALUES (@MatterId, @Lienholder, @LienTypeCode, @AssertedAmount, @VerifiedAmount, @NegotiatedAmount, @FinalPayoffAmount, @StatusCode, @Notes, @TenantId, @Actor);
                """,
                new { MatterId = decisionMatterId, l.Lienholder, l.LienTypeCode, l.AssertedAmount, l.VerifiedAmount, l.NegotiatedAmount, l.FinalPayoffAmount, l.StatusCode, l.Notes, TenantId = tenantId, Actor = actor },
                transaction: tx, cancellationToken: cancellationToken));

        foreach (var d in request.Demands)
            await connection.ExecuteAsync(new CommandDefinition(
                """
                INSERT INTO POLOXI.Legal_DecisionPIDemand
                    (DecisionMatterId, DemandDate, DemandAmount, Recipient, ResponseDeadline, StatusCode, Notes, TenantId, CreatedByUserId)
                VALUES (@MatterId, @DemandDate, @DemandAmount, @Recipient, @ResponseDeadline, @StatusCode, @Notes, @TenantId, @Actor);
                """,
                new { MatterId = decisionMatterId,
                      DemandDate = d.DemandDate.HasValue ? d.DemandDate.Value.ToDateTime(TimeOnly.MinValue) : (DateTime?)null,
                      d.DemandAmount, d.Recipient,
                      ResponseDeadline = d.ResponseDeadline.HasValue ? d.ResponseDeadline.Value.ToDateTime(TimeOnly.MinValue) : (DateTime?)null,
                      d.StatusCode, d.Notes, TenantId = tenantId, Actor = actor },
                transaction: tx, cancellationToken: cancellationToken));

        foreach (var n in request.Negotiations)
            await connection.ExecuteAsync(new CommandDefinition(
                """
                INSERT INTO POLOXI.Legal_DecisionPINegotiation
                    (DecisionMatterId, EventDate, Amount, Source, IsOffer, Conditions, ExpirationDate, Notes, TenantId, CreatedByUserId)
                VALUES (@MatterId, @EventDate, @Amount, @Source, @IsOffer, @Conditions, @ExpirationDate, @Notes, @TenantId, @Actor);
                """,
                new { MatterId = decisionMatterId,
                      EventDate = n.EventDate.HasValue ? n.EventDate.Value.ToDateTime(TimeOnly.MinValue) : (DateTime?)null,
                      n.Amount, n.Source, n.IsOffer, n.Conditions,
                      ExpirationDate = n.ExpirationDate.HasValue ? n.ExpirationDate.Value.ToDateTime(TimeOnly.MinValue) : (DateTime?)null,
                      n.Notes, TenantId = tenantId, Actor = actor },
                transaction: tx, cancellationToken: cancellationToken));

        foreach (var s in request.Settlements)
            await connection.ExecuteAsync(new CommandDefinition(
                """
                INSERT INTO POLOXI.Legal_DecisionPISettlement
                    (DecisionMatterId, GrossRecovery, Fees, Costs, Liens, NetToClient, StatusCode, SettlementDate, Notes, TenantId, CreatedByUserId)
                VALUES (@MatterId, @GrossRecovery, @Fees, @Costs, @Liens, @NetToClient, @StatusCode, @SettlementDate, @Notes, @TenantId, @Actor);
                """,
                new { MatterId = decisionMatterId, s.GrossRecovery, s.Fees, s.Costs, s.Liens, s.NetToClient, s.StatusCode,
                      SettlementDate = s.SettlementDate.HasValue ? s.SettlementDate.Value.ToDateTime(TimeOnly.MinValue) : (DateTime?)null,
                      s.Notes, TenantId = tenantId, Actor = actor },
                transaction: tx, cancellationToken: cancellationToken));

        foreach (var dl in request.Deadlines)
            await connection.ExecuteAsync(new CommandDefinition(
                """
                INSERT INTO POLOXI.Legal_DecisionPIDeadline
                    (DecisionMatterId, DeadlineTypeCode, CandidateDate, RuleSourceCode, VerificationState, Notes, TenantId, CreatedByUserId)
                VALUES (@MatterId, @DeadlineTypeCode, @CandidateDate, @RuleSourceCode, @VerificationState, @Notes, @TenantId, @Actor);
                """,
                new { MatterId = decisionMatterId, dl.DeadlineTypeCode,
                      CandidateDate = dl.CandidateDate.HasValue ? dl.CandidateDate.Value.ToDateTime(TimeOnly.MinValue) : (DateTime?)null,
                      dl.RuleSourceCode, dl.VerificationState, dl.Notes, TenantId = tenantId, Actor = actor },
                transaction: tx, cancellationToken: cancellationToken));

        foreach (var v in request.IncidentVehicles)
            await connection.ExecuteAsync(new CommandDefinition(
                """
                INSERT INTO POLOXI.Legal_DecisionPIIncidentVehicle
                    (DecisionMatterId, RoleCode, Description, Owner, Driver, ImpactType, Citation, Notes, TenantId, CreatedByUserId)
                VALUES (@MatterId, @RoleCode, @Description, @Owner, @Driver, @ImpactType, @Citation, @Notes, @TenantId, @Actor);
                """,
                new { MatterId = decisionMatterId, v.RoleCode, v.Description, v.Owner, v.Driver, v.ImpactType, v.Citation, v.Notes, TenantId = tenantId, Actor = actor },
                transaction: tx, cancellationToken: cancellationToken));

        foreach (var w in request.Witnesses)
            await connection.ExecuteAsync(new CommandDefinition(
                """
                INSERT INTO POLOXI.Legal_DecisionPIWitness
                    (DecisionMatterId, Name, ContactInfo, StatementSummary, SupportsClient, Notes, TenantId, CreatedByUserId)
                VALUES (@MatterId, @Name, @ContactInfo, @StatementSummary, @SupportsClient, @Notes, @TenantId, @Actor);
                """,
                new { MatterId = decisionMatterId, w.Name, w.ContactInfo, w.StatementSummary, w.SupportsClient, w.Notes, TenantId = tenantId, Actor = actor },
                transaction: tx, cancellationToken: cancellationToken));

        tx.Commit();
    }

    // ── Generate-New-Matter draft / provenance persistence (extraction wired later) ──
    public async Task<Guid> CreatePersonalInjuryDraftAsync(Guid tenantId, Guid userId, PersonalInjuryMatterDraftCreateRequest request, CancellationToken cancellationToken = default)
    {
        using var connection = await connectionFactory.CreateOpenConnectionAsync(cancellationToken);
        using var tx = connection.BeginTransaction();
        var draftId = Guid.NewGuid();
        var actor = userId == Guid.Empty ? (Guid?)null : userId;

        await connection.ExecuteAsync(new CommandDefinition(
            """
            INSERT INTO POLOXI.Legal_DecisionPIMatterDraft
                (DecisionPIMatterDraftId, StatusCode, Prompt, SourceDocumentIdsJson, TenantId, CreatedByUserId)
            VALUES (@DraftId, @StatusCode, @Prompt, @SourceDocumentIdsJson, @TenantId, @Actor);
            """,
            new
            {
                DraftId = draftId,
                StatusCode = PersonalInjuryMatterDraftStatusCodes.PendingReview,
                request.Prompt,
                SourceDocumentIdsJson = request.SourceDocumentIds.Count > 0 ? JsonSerializer.Serialize(request.SourceDocumentIds) : null,
                TenantId = tenantId,
                Actor = actor
            },
            transaction: tx, cancellationToken: cancellationToken));

        var order = 0;
        foreach (var f in request.Fields)
            await connection.ExecuteAsync(new CommandDefinition(
                """
                INSERT INTO POLOXI.Legal_DecisionPIMatterDraftField
                    (DecisionPIMatterDraftId, FieldCode, ProposedValue, SourceType, SourceDocumentId, SourcePassage,
                     VerificationState, ConflictReason, ConflictsJson, SortOrder, TenantId, CreatedByUserId)
                VALUES (@DraftId, @FieldCode, @ProposedValue, @SourceType, @SourceDocumentId, @SourcePassage,
                     @VerificationState, @ConflictReason, @ConflictsJson, @SortOrder, @TenantId, @Actor);
                """,
                new
                {
                    DraftId = draftId,
                    f.FieldCode,
                    f.ProposedValue,
                    f.SourceType,
                    f.SourceDocumentId,
                    f.SourcePassage,
                    f.VerificationState,
                    f.ConflictReason,
                    ConflictsJson = f.Conflicts.Count > 0 ? JsonSerializer.Serialize(f.Conflicts) : null,
                    SortOrder = order++,
                    TenantId = tenantId,
                    Actor = actor
                },
                transaction: tx, cancellationToken: cancellationToken));

        tx.Commit();
        return draftId;
    }

    public async Task<PersonalInjuryMatterDraftDto?> GetPersonalInjuryDraftAsync(Guid tenantId, Guid decisionPIMatterDraftId, CancellationToken cancellationToken = default)
    {
        using var connection = await connectionFactory.CreateOpenConnectionAsync(cancellationToken);
        using var multi = await connection.QueryMultipleAsync(new CommandDefinition(
            """
            SELECT TOP 1 DecisionPIMatterDraftId, StatusCode, Prompt, CreatedDateUtc
            FROM POLOXI.Legal_DecisionPIMatterDraft
            WHERE IsDeleted = 0 AND DecisionPIMatterDraftId = @DraftId AND (TenantId = @TenantId OR TenantId IS NULL);

            SELECT FieldCode, ProposedValue, SourceType, SourceDocumentId, SourcePassage, VerificationState, ConflictReason, ConflictsJson
            FROM POLOXI.Legal_DecisionPIMatterDraftField
            WHERE IsDeleted = 0 AND DecisionPIMatterDraftId = @DraftId ORDER BY SortOrder;
            """,
            new { TenantId = tenantId, DraftId = decisionPIMatterDraftId },
            cancellationToken: cancellationToken));

        var draft = await multi.ReadSingleOrDefaultAsync<PersonalInjuryDraftRow>();
        if (draft is null)
            return null;
        var fieldRows = (await multi.ReadAsync<PersonalInjuryDraftFieldRow>()).ToArray();

        var fields = fieldRows.Select(r => new GeneratedMatterFieldDto(
            r.FieldCode, r.ProposedValue,
            r.SourceType ?? PersonalInjuryDraftSourceTypes.Missing,
            r.VerificationState ?? PersonalInjuryDraftVerificationStates.Missing)
        {
            SourceDocumentId = r.SourceDocumentId,
            SourcePassage = r.SourcePassage,
            ConflictReason = r.ConflictReason,
            Conflicts = string.IsNullOrWhiteSpace(r.ConflictsJson)
                ? []
                : JsonSerializer.Deserialize<List<GeneratedMatterFieldCandidateDto>>(r.ConflictsJson) ?? []
        }).ToArray();

        return new PersonalInjuryMatterDraftDto(draft.DecisionPIMatterDraftId, draft.StatusCode, draft.Prompt, draft.CreatedDateUtc)
        {
            Fields = fields
        };
    }

    public async Task<bool> MarkPersonalInjuryDraftConfirmedAsync(Guid tenantId, Guid userId, Guid decisionPIMatterDraftId, Guid confirmedMatterId, CancellationToken cancellationToken = default)
    {
        using var connection = await connectionFactory.CreateOpenConnectionAsync(cancellationToken);
        var affected = await connection.ExecuteAsync(new CommandDefinition(
            """
            UPDATE POLOXI.Legal_DecisionPIMatterDraft
            SET StatusCode = @StatusCode, ConfirmedMatterId = @ConfirmedMatterId,
                ModifiedDateUtc = SYSUTCDATETIME(), ModifiedByUserId = @Actor
            WHERE IsDeleted = 0 AND DecisionPIMatterDraftId = @DraftId AND (TenantId = @TenantId OR TenantId IS NULL);
            """,
            new
            {
                StatusCode = PersonalInjuryMatterDraftStatusCodes.Confirmed,
                ConfirmedMatterId = confirmedMatterId,
                DraftId = decisionPIMatterDraftId,
                TenantId = tenantId,
                Actor = userId == Guid.Empty ? (Guid?)null : userId
            },
            cancellationToken: cancellationToken));
        return affected > 0;
    }

    private sealed record PersonalInjuryProfileRow(
        Guid DecisionMatterId, string? IncidentTypeCode, DateTime? IncidentDate, TimeSpan? IncidentTime, string? IncidentLocation,
        string? IncidentCity, string? IncidentCounty, string? IncidentState, string? IncidentSummary, string? LiabilitySummary,
        string? InjurySummary, string? TreatmentSummary, string? DamagesSummary, string? CurrentStageCode, string? LitigationStatusCode,
        string? DemandStatusCode, string? SettlementStatusCode, string? SupplementalFactsJson);

    private sealed record PersonalInjuryDraftRow(Guid DecisionPIMatterDraftId, string StatusCode, string? Prompt, DateTime CreatedDateUtc);

    private sealed record PersonalInjuryDraftFieldRow(
        string FieldCode, string? ProposedValue, string? SourceType, Guid? SourceDocumentId, string? SourcePassage,
        string? VerificationState, string? ConflictReason, string? ConflictsJson);

    public async Task<IReadOnlyCollection<DecisionTimelineEventDto>> GetSessionTimelineAsync(Guid tenantId, Guid decisionSessionId, CancellationToken cancellationToken = default)
    {
        using var connection = await connectionFactory.CreateOpenConnectionAsync(cancellationToken);
        var rows = await connection.QueryAsync<DecisionTimelineEventDto>(new CommandDefinition(
            """
            SELECT ev.DecisionEventId, ev.SequenceNumber AS Sequence, ev.EventType, COALESCE(ev.StageCode, N'') AS StageCode, ev.PayloadJson, ev.CreatedDateUtc
            FROM POLOXI.Legal_DecisionEvent ev
            INNER JOIN POLOXI.Legal_DecisionSession s ON s.DecisionSessionId = ev.DecisionSessionId
            WHERE ev.IsDeleted = 0 AND ev.DecisionSessionId = @DecisionSessionId AND s.TenantId = @TenantId
            ORDER BY ev.SequenceNumber;
            """,
            new { TenantId = tenantId, DecisionSessionId = decisionSessionId },
            cancellationToken: cancellationToken));
        return rows.ToArray();
    }

    public async Task<IReadOnlyCollection<DecisionSessionSummaryDto>> GetMatterSessionsAsync(Guid tenantId, Guid decisionMatterId, CancellationToken cancellationToken = default)
    {
        using var connection = await connectionFactory.CreateOpenConnectionAsync(cancellationToken);
        var rows = await connection.QueryAsync<DecisionSessionSummaryDto>(new CommandDefinition(
            """
            SELECT
                s.DecisionSessionId, s.QueryText, s.StatusCode, s.TerminalStateCode,
                c.DisplayName AS CurrentOutcome, s.DecisionMargin, s.CandidateEntropy,
                s.DepthReached, s.LlmCallCount, s.DurationMs,
                (SELECT COUNT(1) FROM POLOXI.Legal_DecisionFlipPoint fp
                    WHERE fp.IsDeleted = 0 AND fp.DecisionSessionId = s.DecisionSessionId AND fp.WinnerChanges = 1) AS CriticalFlipPointCount,
                s.CreatedDateUtc
            FROM POLOXI.Legal_DecisionSession s
            LEFT JOIN POLOXI.Legal_DecisionCandidate c
                ON c.IsDeleted = 0 AND c.DecisionCandidateId = s.WinnerCandidateId
            WHERE s.IsDeleted = 0 AND s.TenantId = @TenantId AND s.MatterId = @DecisionMatterId
            ORDER BY s.CreatedDateUtc DESC;
            """,
            new { TenantId = tenantId, DecisionMatterId = decisionMatterId },
            cancellationToken: cancellationToken));
        return rows.ToArray();
    }

    // Migration 0486: one connected, tenant-scoped read of the whole matter graph. Returns the matter
    // aggregate, every run under it, and a per-result-type count of live records (plus the number of
    // distinct runs that produced them) — all reachable through the enforced MatterId relationship.
    public async Task<MatterRunHistoryBundleDto?> GetMatterRunHistoryBundleAsync(Guid tenantId, Guid decisionMatterId, CancellationToken cancellationToken = default)
    {
        var matter = await GetMatterAsync(tenantId, decisionMatterId, cancellationToken);
        if (matter is null)
            return null;

        var sessions = await GetMatterSessionsAsync(tenantId, decisionMatterId, cancellationToken);

        using var connection = await connectionFactory.CreateOpenConnectionAsync(cancellationToken);
        var counts = await connection.QueryAsync<MatterResultCountDto>(new CommandDefinition(
            """
            SELECT ResultType, COUNT(1) AS RecordCount, COUNT(DISTINCT DecisionSessionId) AS RunCount
            FROM
            (
                SELECT 'Candidate'            AS ResultType, DecisionSessionId FROM POLOXI.Legal_DecisionCandidate            WHERE IsDeleted = 0 AND TenantId = @TenantId AND MatterId = @DecisionMatterId
                UNION ALL SELECT 'Branch',               DecisionSessionId FROM POLOXI.Legal_DecisionBranch               WHERE IsDeleted = 0 AND TenantId = @TenantId AND MatterId = @DecisionMatterId
                UNION ALL SELECT 'Dependency',           DecisionSessionId FROM POLOXI.Legal_DecisionDependency           WHERE IsDeleted = 0 AND TenantId = @TenantId AND MatterId = @DecisionMatterId
                UNION ALL SELECT 'Evidence',             DecisionSessionId FROM POLOXI.Legal_DecisionEvidence             WHERE IsDeleted = 0 AND TenantId = @TenantId AND MatterId = @DecisionMatterId
                UNION ALL SELECT 'FlipPoint',            DecisionSessionId FROM POLOXI.Legal_DecisionFlipPoint            WHERE IsDeleted = 0 AND TenantId = @TenantId AND MatterId = @DecisionMatterId
                UNION ALL SELECT 'EliminationLedger',    DecisionSessionId FROM POLOXI.Legal_DecisionEliminationLedger    WHERE IsDeleted = 0 AND TenantId = @TenantId AND MatterId = @DecisionMatterId
                UNION ALL SELECT 'Event',                DecisionSessionId FROM POLOXI.Legal_DecisionEvent                WHERE IsDeleted = 0 AND TenantId = @TenantId AND MatterId = @DecisionMatterId
                UNION ALL SELECT 'FactProposition',      DecisionSessionId FROM POLOXI.Legal_DecisionFactProposition      WHERE IsDeleted = 0 AND TenantId = @TenantId AND MatterId = @DecisionMatterId
                UNION ALL SELECT 'LegalProposition',     DecisionSessionId FROM POLOXI.Legal_DecisionLegalProposition     WHERE IsDeleted = 0 AND TenantId = @TenantId AND MatterId = @DecisionMatterId
                UNION ALL SELECT 'LegalElement',         DecisionSessionId FROM POLOXI.Legal_DecisionLegalElement         WHERE IsDeleted = 0 AND TenantId = @TenantId AND MatterId = @DecisionMatterId
                UNION ALL SELECT 'ReasoningStrategy',    DecisionSessionId FROM POLOXI.Legal_DecisionReasoningStrategy    WHERE IsDeleted = 0 AND TenantId = @TenantId AND MatterId = @DecisionMatterId
                UNION ALL SELECT 'BurdenRule',           DecisionSessionId FROM POLOXI.Legal_DecisionBurdenRule           WHERE IsDeleted = 0 AND TenantId = @TenantId AND MatterId = @DecisionMatterId
                UNION ALL SELECT 'ProceduralConstraint', DecisionSessionId FROM POLOXI.Legal_DecisionProceduralConstraint WHERE IsDeleted = 0 AND TenantId = @TenantId AND MatterId = @DecisionMatterId
                UNION ALL SELECT 'GraphEdge',            DecisionSessionId FROM POLOXI.Legal_DecisionGraphEdge            WHERE IsDeleted = 0 AND TenantId = @TenantId AND MatterId = @DecisionMatterId
                UNION ALL SELECT 'DependencyEvent',      DecisionSessionId FROM POLOXI.Legal_DecisionDependencyEvent      WHERE IsDeleted = 0 AND TenantId = @TenantId AND MatterId = @DecisionMatterId
                UNION ALL SELECT 'Recompetition',        DecisionSessionId FROM POLOXI.Legal_DecisionRecompetition        WHERE IsDeleted = 0 AND TenantId = @TenantId AND MatterId = @DecisionMatterId
                UNION ALL SELECT 'ResearchNeed',         DecisionSessionId FROM POLOXI.Legal_DecisionResearchNeed         WHERE IsDeleted = 0 AND TenantId = @TenantId AND MatterId = @DecisionMatterId
                UNION ALL SELECT 'FrontierSnapshot',     DecisionSessionId FROM POLOXI.Legal_DecisionFrontierSnapshot     WHERE IsDeleted = 0 AND TenantId = @TenantId AND MatterId = @DecisionMatterId
                UNION ALL SELECT 'ClaimProposition',     DecisionSessionId FROM POLOXI.Legal_ClaimProposition             WHERE IsDeleted = 0 AND TenantId = @TenantId AND MatterId = @DecisionMatterId
            ) AS g
            GROUP BY ResultType
            HAVING COUNT(1) > 0
            ORDER BY ResultType;
            """,
            new { TenantId = tenantId, DecisionMatterId = decisionMatterId },
            cancellationToken: cancellationToken));

        return new MatterRunHistoryBundleDto(matter, sessions, counts.ToArray());
    }

    public async Task<bool> UpdateMatterAsync(Guid tenantId, Guid userId, Guid decisionMatterId, DecisionMatterUpdateRequest request, CancellationToken cancellationToken = default)
    {
        using var connection = await connectionFactory.CreateOpenConnectionAsync(cancellationToken);
        // Migration 0461: resolve the canonical subtype FK from the supplied subtype code (fail-open).
        var matterSubtypeId = await ResolveMatterSubtypeIdAsync(
            connection, tenantId, request.MatterTypeCode, request.DomainPackMatterTypeCode, cancellationToken);
        // Migration 0458: resolve the broad Matter Type lookup FK from the supplied broad code (fail-open).
        var matterTypeId = await ResolveMatterTypeIdAsync(connection, tenantId, request.MatterTypeCode, cancellationToken);
        var affected = await connection.ExecuteAsync(new CommandDefinition(
            """
            UPDATE POLOXI.Legal_DecisionMatter
            SET Title = @Title,
                MatterTypeCode = @MatterTypeCode,
                -- 0458: only overwrite the broad lookup FK when the supplied code resolved; legacy free
                -- text keeps the existing binding (fail-open).
                MatterTypeId = CASE WHEN @MatterTypeId IS NOT NULL THEN @MatterTypeId ELSE MatterTypeId END,
                Jurisdiction = @Jurisdiction,
                Posture = @Posture,
                Description = @Description,
                PracticeAreaCode = @PracticeAreaCode,
                ClaimTypeCode = @ClaimTypeCode,
                DomainPackCode = @DomainPackCode,
                -- 0461: only overwrite the canonical subtype binding when the caller supplied a code
                -- that resolved; callers that omit the field (older clients) keep the existing binding.
                MatterSubtypeId = CASE WHEN @MatterTypeCodeSupplied = 1 THEN @MatterSubtypeId ELSE MatterSubtypeId END,
                Subtype = @Subtype,
                CourtSystem = @CourtSystem,
                State = @State,
                CourtLevel = @CourtLevel,
                County = @County,
                GoverningLaw = @GoverningLaw,
                MovingParty = @MovingParty,
                RespondingParty = @RespondingParty,
                MotionTarget = @MotionTarget,
                RequestedDisposition = @RequestedDisposition,
                AdditionalNarrative = @AdditionalNarrative,
                ModifiedDateUtc = SYSUTCDATETIME(),
                ModifiedByUserId = @UserId
            WHERE IsDeleted = 0 AND TenantId = @TenantId AND DecisionMatterId = @DecisionMatterId;
            """,
            new
            {
                request.Title,
                request.MatterTypeCode,
                MatterTypeId = matterTypeId,
                request.Jurisdiction,
                request.Posture,
                request.Description,
                request.PracticeAreaCode,
                request.ClaimTypeCode,
                request.DomainPackCode,
                MatterSubtypeId = matterSubtypeId,
                MatterTypeCodeSupplied = !string.IsNullOrWhiteSpace(request.DomainPackMatterTypeCode) ? 1 : 0,
                request.Subtype,
                request.CourtSystem,
                request.State,
                request.CourtLevel,
                request.County,
                request.GoverningLaw,
                request.MovingParty,
                request.RespondingParty,
                request.MotionTarget,
                request.RequestedDisposition,
                request.AdditionalNarrative,
                TenantId = tenantId,
                DecisionMatterId = decisionMatterId,
                UserId = userId == Guid.Empty ? (Guid?)null : userId
            },
            cancellationToken: cancellationToken));
        return affected > 0;
    }

    public async Task<bool> UpdateMatterAdditionalNarrativeAsync(Guid tenantId, Guid userId, Guid decisionMatterId, string? additionalNarrative, CancellationToken cancellationToken = default)
    {
        using var connection = await connectionFactory.CreateOpenConnectionAsync(cancellationToken);
        var affected = await connection.ExecuteAsync(new CommandDefinition(
            """
            UPDATE POLOXI.Legal_DecisionMatter
            SET AdditionalNarrative = @AdditionalNarrative,
                ModifiedDateUtc = SYSUTCDATETIME(),
                ModifiedByUserId = @UserId
            WHERE IsDeleted = 0 AND TenantId = @TenantId AND DecisionMatterId = @DecisionMatterId;
            """,
            new
            {
                AdditionalNarrative = additionalNarrative,
                TenantId = tenantId,
                DecisionMatterId = decisionMatterId,
                UserId = userId == Guid.Empty ? (Guid?)null : userId
            },
            cancellationToken: cancellationToken));
        return affected > 0;
    }

    public async Task<bool> UpdateMatterScopeOutThresholdAsync(Guid tenantId, Guid userId, Guid decisionMatterId, decimal? matterScopeOutThreshold, CancellationToken cancellationToken = default)
    {
        using var connection = await connectionFactory.CreateOpenConnectionAsync(cancellationToken);
        var affected = await connection.ExecuteAsync(new CommandDefinition(
            """
            UPDATE POLOXI.Legal_DecisionMatter
            SET MatterScopeOutThreshold = @MatterScopeOutThreshold,
                ModifiedDateUtc = SYSUTCDATETIME(),
                ModifiedByUserId = @UserId
            WHERE IsDeleted = 0 AND TenantId = @TenantId AND DecisionMatterId = @DecisionMatterId;
            """,
            new
            {
                MatterScopeOutThreshold = matterScopeOutThreshold.HasValue ? Math.Clamp(matterScopeOutThreshold.Value, 0m, 1m) : (decimal?)null,
                TenantId = tenantId,
                DecisionMatterId = decisionMatterId,
                UserId = userId == Guid.Empty ? (Guid?)null : userId
            },
            cancellationToken: cancellationToken));
        return affected > 0;
    }

    public async Task<bool> UpdateMatterStatusAsync(Guid tenantId, Guid userId, Guid decisionMatterId, string statusCode, CancellationToken cancellationToken = default)
    {
        using var connection = await connectionFactory.CreateOpenConnectionAsync(cancellationToken);
        var affected = await connection.ExecuteAsync(new CommandDefinition(
            """
            UPDATE POLOXI.Legal_DecisionMatter
            SET StatusCode = @StatusCode,
                ModifiedDateUtc = SYSUTCDATETIME(),
                ModifiedByUserId = @UserId
            WHERE IsDeleted = 0 AND TenantId = @TenantId AND DecisionMatterId = @DecisionMatterId;
            """,
            new
            {
                StatusCode = statusCode,
                TenantId = tenantId,
                DecisionMatterId = decisionMatterId,
                UserId = userId == Guid.Empty ? (Guid?)null : userId
            },
            cancellationToken: cancellationToken));
        return affected > 0;
    }

    public async Task<bool> DeleteMatterAsync(Guid tenantId, Guid userId, Guid decisionMatterId, CancellationToken cancellationToken = default)
        => await DeleteMatterAsync(tenantId, userId, decisionMatterId, includeAllTenants: false, cancellationToken);

    public async Task<bool> DeleteMatterAsync(Guid tenantId, Guid userId, Guid decisionMatterId, bool includeAllTenants, CancellationToken cancellationToken = default)
    {
        using var connection = await connectionFactory.CreateOpenConnectionAsync(cancellationToken);
        var affected = await connection.ExecuteAsync(new CommandDefinition(
            $"""
            UPDATE POLOXI.Legal_DecisionMatter
            SET IsDeleted = 1,
                ModifiedDateUtc = SYSUTCDATETIME(),
                ModifiedByUserId = @UserId
            WHERE IsDeleted = 0 AND DecisionMatterId = @DecisionMatterId
                  {(includeAllTenants ? string.Empty : "AND TenantId = @TenantId")};
            """,
            new
            {
                TenantId = tenantId,
                DecisionMatterId = decisionMatterId,
                UserId = userId == Guid.Empty ? (Guid?)null : userId
            },
            cancellationToken: cancellationToken));
        return affected > 0;
    }

    public async Task<int> DeleteMattersAsync(Guid tenantId, Guid userId, IReadOnlyCollection<Guid> decisionMatterIds, bool includeAllTenants, CancellationToken cancellationToken = default)
    {
        var ids = (decisionMatterIds ?? [])
            .Where(id => id != Guid.Empty)
            .Distinct()
            .ToArray();
        if (ids.Length == 0)
            return 0;

        using var connection = await connectionFactory.CreateOpenConnectionAsync(cancellationToken);
        var affected = await connection.ExecuteAsync(new CommandDefinition(
            $"""
            UPDATE POLOXI.Legal_DecisionMatter
            SET IsDeleted = 1,
                ModifiedDateUtc = SYSUTCDATETIME(),
                ModifiedByUserId = @UserId
            WHERE IsDeleted = 0 AND DecisionMatterId IN @DecisionMatterIds
                  {(includeAllTenants ? string.Empty : "AND TenantId = @TenantId")};
            """,
            new
            {
                TenantId = tenantId,
                DecisionMatterIds = ids,
                UserId = userId == Guid.Empty ? (Guid?)null : userId
            },
            cancellationToken: cancellationToken));
        return affected;
    }

    public async Task<DecisionMatterFacetsDto> GetMatterFacetsAsync(Guid tenantId, CancellationToken cancellationToken = default)
    {
        using var connection = await connectionFactory.CreateOpenConnectionAsync(cancellationToken);
        using var multi = await connection.QueryMultipleAsync(new CommandDefinition(
            """
            SELECT Value FROM (
                SELECT o.Value, o.SortOrder AS Ord FROM POLOXI.Legal_DecisionMatterOption o
                    WHERE o.IsDeleted = 0 AND o.IsActive = 1 AND o.FieldCode = N'MATTER_TYPE'
                    AND (o.TenantId IS NULL OR o.TenantId = @TenantId)
                UNION
                SELECT LTRIM(RTRIM(m.MatterTypeCode)), 1000000 FROM POLOXI.Legal_DecisionMatter m
                    WHERE m.IsDeleted = 0 AND m.TenantId = @TenantId AND NULLIF(LTRIM(RTRIM(m.MatterTypeCode)), N'') IS NOT NULL
            ) t GROUP BY Value ORDER BY MIN(Ord), Value;
            SELECT Value FROM (
                SELECT o.Value, o.SortOrder AS Ord FROM POLOXI.Legal_DecisionMatterOption o
                    WHERE o.IsDeleted = 0 AND o.IsActive = 1 AND o.FieldCode = N'JURISDICTION'
                    AND (o.TenantId IS NULL OR o.TenantId = @TenantId)
                UNION
                SELECT LTRIM(RTRIM(m.Jurisdiction)), 1000000 FROM POLOXI.Legal_DecisionMatter m
                    WHERE m.IsDeleted = 0 AND m.TenantId = @TenantId AND NULLIF(LTRIM(RTRIM(m.Jurisdiction)), N'') IS NOT NULL
            ) t GROUP BY Value ORDER BY MIN(Ord), Value;
            SELECT Value FROM (
                SELECT o.Value, o.SortOrder AS Ord FROM POLOXI.Legal_DecisionMatterOption o
                    WHERE o.IsDeleted = 0 AND o.IsActive = 1 AND o.FieldCode = N'POSTURE'
                    AND (o.TenantId IS NULL OR o.TenantId = @TenantId)
                UNION
                SELECT LTRIM(RTRIM(m.Posture)), 1000000 FROM POLOXI.Legal_DecisionMatter m
                    WHERE m.IsDeleted = 0 AND m.TenantId = @TenantId AND NULLIF(LTRIM(RTRIM(m.Posture)), N'') IS NOT NULL
            ) t GROUP BY Value ORDER BY MIN(Ord), Value;
            SELECT Value FROM (
                SELECT o.Value, o.SortOrder AS Ord FROM POLOXI.Legal_DecisionMatterOption o
                    WHERE o.IsDeleted = 0 AND o.IsActive = 1 AND o.FieldCode = N'SUBTYPE'
                    AND (o.TenantId IS NULL OR o.TenantId = @TenantId)
                UNION
                SELECT LTRIM(RTRIM(m.Subtype)), 1000000 FROM POLOXI.Legal_DecisionMatter m
                    WHERE m.IsDeleted = 0 AND m.TenantId = @TenantId AND NULLIF(LTRIM(RTRIM(m.Subtype)), N'') IS NOT NULL
            ) t GROUP BY Value ORDER BY MIN(Ord), Value;
            SELECT Value FROM (
                SELECT o.Value, o.SortOrder AS Ord FROM POLOXI.Legal_DecisionMatterOption o
                    WHERE o.IsDeleted = 0 AND o.IsActive = 1 AND o.FieldCode = N'COURT_SYSTEM'
                    AND (o.TenantId IS NULL OR o.TenantId = @TenantId)
                UNION
                SELECT LTRIM(RTRIM(m.CourtSystem)), 1000000 FROM POLOXI.Legal_DecisionMatter m
                    WHERE m.IsDeleted = 0 AND m.TenantId = @TenantId AND NULLIF(LTRIM(RTRIM(m.CourtSystem)), N'') IS NOT NULL
            ) t GROUP BY Value ORDER BY MIN(Ord), Value;
            SELECT Value FROM (
                SELECT o.Value, o.SortOrder AS Ord FROM POLOXI.Legal_DecisionMatterOption o
                    WHERE o.IsDeleted = 0 AND o.IsActive = 1 AND o.FieldCode = N'STATE'
                    AND (o.TenantId IS NULL OR o.TenantId = @TenantId)
                UNION
                SELECT LTRIM(RTRIM(m.State)), 1000000 FROM POLOXI.Legal_DecisionMatter m
                    WHERE m.IsDeleted = 0 AND m.TenantId = @TenantId AND NULLIF(LTRIM(RTRIM(m.State)), N'') IS NOT NULL
            ) t GROUP BY Value ORDER BY MIN(Ord), Value;
            SELECT Value FROM (
                SELECT o.Value, o.SortOrder AS Ord FROM POLOXI.Legal_DecisionMatterOption o
                    WHERE o.IsDeleted = 0 AND o.IsActive = 1 AND o.FieldCode = N'COURT_LEVEL'
                    AND (o.TenantId IS NULL OR o.TenantId = @TenantId)
                UNION
                SELECT LTRIM(RTRIM(m.CourtLevel)), 1000000 FROM POLOXI.Legal_DecisionMatter m
                    WHERE m.IsDeleted = 0 AND m.TenantId = @TenantId AND NULLIF(LTRIM(RTRIM(m.CourtLevel)), N'') IS NOT NULL
            ) t GROUP BY Value ORDER BY MIN(Ord), Value;
            SELECT Value FROM (
                SELECT o.Value, o.SortOrder AS Ord FROM POLOXI.Legal_DecisionMatterOption o
                    WHERE o.IsDeleted = 0 AND o.IsActive = 1 AND o.FieldCode = N'GOVERNING_LAW'
                    AND (o.TenantId IS NULL OR o.TenantId = @TenantId)
                UNION
                SELECT LTRIM(RTRIM(m.GoverningLaw)), 1000000 FROM POLOXI.Legal_DecisionMatter m
                    WHERE m.IsDeleted = 0 AND m.TenantId = @TenantId AND NULLIF(LTRIM(RTRIM(m.GoverningLaw)), N'') IS NOT NULL
            ) t GROUP BY Value ORDER BY MIN(Ord), Value;
            SELECT Value FROM (
                SELECT o.Value, o.SortOrder AS Ord FROM POLOXI.Legal_DecisionMatterOption o
                    WHERE o.IsDeleted = 0 AND o.IsActive = 1 AND o.FieldCode = N'COUNTY'
                    AND (o.TenantId IS NULL OR o.TenantId = @TenantId)
                UNION
                SELECT LTRIM(RTRIM(m.County)), 1000000 FROM POLOXI.Legal_DecisionMatter m
                    WHERE m.IsDeleted = 0 AND m.TenantId = @TenantId AND NULLIF(LTRIM(RTRIM(m.County)), N'') IS NOT NULL
            ) t GROUP BY Value ORDER BY MIN(Ord), Value;
            SELECT o.Value FROM POLOXI.Legal_DecisionMatterOption o
                WHERE o.IsDeleted = 0 AND o.IsActive = 1 AND o.FieldCode = N'PRACTICE_AREA'
                AND (o.TenantId IS NULL OR o.TenantId = @TenantId)
                GROUP BY o.Value, o.SortOrder ORDER BY o.SortOrder, o.Value;
            SELECT Value FROM (
                SELECT o.Value, o.SortOrder AS Ord FROM POLOXI.Legal_DecisionMatterOption o
                    WHERE o.IsDeleted = 0 AND o.IsActive = 1 AND o.FieldCode = N'PI_MATTER_TYPE'
                    AND (o.TenantId IS NULL OR o.TenantId = @TenantId)
                UNION
                SELECT LTRIM(RTRIM(m.MatterTypeCode)), 1000000 FROM POLOXI.Legal_DecisionMatter m
                    WHERE m.IsDeleted = 0 AND m.TenantId = @TenantId AND m.PracticeAreaCode = N'PERSONAL_INJURY'
                    AND NULLIF(LTRIM(RTRIM(m.MatterTypeCode)), N'') IS NOT NULL
            ) t GROUP BY Value ORDER BY MIN(Ord), Value;
            SELECT Value FROM (
                SELECT o.Value, o.SortOrder AS Ord FROM POLOXI.Legal_DecisionMatterOption o
                    WHERE o.IsDeleted = 0 AND o.IsActive = 1 AND o.FieldCode = N'PI_CLAIM_TYPE'
                    AND (o.TenantId IS NULL OR o.TenantId = @TenantId)
                UNION
                SELECT LTRIM(RTRIM(m.ClaimTypeCode)), 1000000 FROM POLOXI.Legal_DecisionMatter m
                    WHERE m.IsDeleted = 0 AND m.TenantId = @TenantId AND m.PracticeAreaCode = N'PERSONAL_INJURY'
                    AND NULLIF(LTRIM(RTRIM(m.ClaimTypeCode)), N'') IS NOT NULL
            ) t GROUP BY Value ORDER BY MIN(Ord), Value;
            """,
            new { TenantId = tenantId },
            cancellationToken: cancellationToken));
        var matterTypes = (await multi.ReadAsync<string>()).ToArray();
        var jurisdictions = (await multi.ReadAsync<string>()).ToArray();
        var postures = (await multi.ReadAsync<string>()).ToArray();
        var subtypes = (await multi.ReadAsync<string>()).ToArray();
        var courtSystems = (await multi.ReadAsync<string>()).ToArray();
        var states = (await multi.ReadAsync<string>()).ToArray();
        var courtLevels = (await multi.ReadAsync<string>()).ToArray();
        var governingLaws = (await multi.ReadAsync<string>()).ToArray();
        var counties = (await multi.ReadAsync<string>()).ToArray();
        var practiceAreas = (await multi.ReadAsync<string>()).ToArray();
        var piMatterTypes = (await multi.ReadAsync<string>()).ToArray();
        var piClaimTypes = (await multi.ReadAsync<string>()).ToArray();
        return new DecisionMatterFacetsDto(matterTypes, jurisdictions, postures)
        {
            Subtypes = subtypes,
            CourtSystems = courtSystems,
            States = states,
            CourtLevels = courtLevels,
            Counties = counties,
            GoverningLaws = governingLaws,
            PracticeAreas = practiceAreas,
            PiMatterTypes = piMatterTypes,
            PiClaimTypes = piClaimTypes
        };
    }

    private static DecisionMatterDto MapMatter(MatterRow r) => new(
        r.DecisionMatterId, r.Title, r.MatterTypeCode, r.Jurisdiction, r.Posture, r.Description, r.StatusCode,
        r.CreatedDateUtc, r.ModifiedDateUtc)
    {
        PracticeAreaCode = r.PracticeAreaCode,
        ClaimTypeCode = r.ClaimTypeCode,
        DomainPackCode = r.DomainPackCode,
        Subtype = r.Subtype,
        CourtSystem = r.CourtSystem,
        State = r.State,
        CourtLevel = r.CourtLevel,
        County = r.County,
        GoverningLaw = r.GoverningLaw,
        MovingParty = r.MovingParty,
        RespondingParty = r.RespondingParty,
        MotionTarget = r.MotionTarget,
        RequestedDisposition = r.RequestedDisposition,
        AdditionalNarrative = r.AdditionalNarrative,
        MatterScopeOutThreshold = r.MatterScopeOutThreshold,
        MatterSubtypeId = r.MatterSubtypeId,
        DomainPackMatterTypeCode = r.DomainPackMatterTypeCode,
        DomainPackMatterTypeName = r.DomainPackMatterTypeName,
        MatterTypeId = r.MatterTypeId,
        MatterTypeName = r.MatterTypeName,
        LatestSessionId = r.LatestSessionId,
        CurrentOutcome = r.CurrentOutcome,
        DecisionStatusCode = r.DecisionStatusCode,
        CriticalFlipPointCount = r.CriticalFlipPointCount,
        LastDecidedUtc = r.LastDecidedUtc
    };

    // ── POLOXI Legal V2 — dependency-aware decision graph persistence ────────────────────────────
    public async Task PersistGraphAsync(DecisionGraphPersistence graph, CancellationToken cancellationToken = default)
    {
        using var connection = await connectionFactory.CreateOpenConnectionAsync(cancellationToken);
        using var transaction = connection.BeginTransaction();

        foreach (var n in graph.Nodes)
        {
            var sql = n.NodeKind switch
            {
                DecisionGraphNodeKinds.Fact => """
                    INSERT INTO POLOXI.Legal_DecisionFactProposition
                        (DecisionFactPropositionId, DecisionSessionId, NodeCode, Statement, Support, VerificationStatus, SortOrder,
                         SourceBranchId, SourceCandidateId, SourceEvidenceId, SourceAuthorityId, MatterId, TenantId, CreatedByUserId)
                    VALUES (@NodeId, @SessionId, @NodeCode, @Statement, @Support, @VerificationStatus, @SortOrder,
                         @SourceBranchId, @SourceCandidateId, @SourceEvidenceId, @SourceAuthorityId, @MatterId, @TenantId, @ActorUserId);
                    """,
                DecisionGraphNodeKinds.Proposition => """
                    INSERT INTO POLOXI.Legal_DecisionLegalProposition
                        (DecisionLegalPropositionId, DecisionSessionId, NodeCode, Statement, AuthorityRef, Support, VerificationStatus, SortOrder,
                         SourceBranchId, SourceCandidateId, SourceEvidenceId, SourceAuthorityId, MatterId, TenantId, CreatedByUserId)
                    VALUES (@NodeId, @SessionId, @NodeCode, @Statement, @AuthorityRef, @Support, @VerificationStatus, @SortOrder,
                         @SourceBranchId, @SourceCandidateId, @SourceEvidenceId, @SourceAuthorityId, @MatterId, @TenantId, @ActorUserId);
                    """,
                DecisionGraphNodeKinds.Element => """
                    INSERT INTO POLOXI.Legal_DecisionLegalElement
                        (DecisionLegalElementId, DecisionSessionId, NodeCode, DisplayName, Statement, IsEssential, IsSatisfied, Support, VerificationStatus, SortOrder,
                         SourceBranchId, SourceCandidateId, SourceEvidenceId, SourceAuthorityId, MatterId, TenantId, CreatedByUserId)
                    VALUES (@NodeId, @SessionId, @NodeCode, @DisplayName, @Statement, @IsEssential, @IsSatisfied, @Support, @VerificationStatus, @SortOrder,
                         @SourceBranchId, @SourceCandidateId, @SourceEvidenceId, @SourceAuthorityId, @MatterId, @TenantId, @ActorUserId);
                    """,
                DecisionGraphNodeKinds.Strategy => """
                    INSERT INTO POLOXI.Legal_DecisionReasoningStrategy
                        (DecisionReasoningStrategyId, DecisionSessionId, DecisionCandidateId, NodeCode, DisplayName, Rationale, Support, VerificationStatus, SortOrder,
                         SourceBranchId, SourceCandidateId, SourceEvidenceId, SourceAuthorityId, MatterId, TenantId, CreatedByUserId)
                    VALUES (@NodeId, @SessionId, @CandidateId, @NodeCode, @DisplayName, @Statement, @Support, @VerificationStatus, @SortOrder,
                         @SourceBranchId, @SourceCandidateId, @SourceEvidenceId, @SourceAuthorityId, @MatterId, @TenantId, @ActorUserId);
                    """,
                DecisionGraphNodeKinds.Burden => """
                    INSERT INTO POLOXI.Legal_DecisionBurdenRule
                        (DecisionBurdenRuleId, DecisionSessionId, NodeCode, BurdenedParty, StandardOfProof, Statement, IsSatisfied, VerificationStatus, SortOrder, TenantId, CreatedByUserId)
                    VALUES (@NodeId, @SessionId, @NodeCode, @BurdenedParty, @StandardOfProof, @Statement, @IsSatisfied, @VerificationStatus, @SortOrder, @TenantId, @ActorUserId);
                    """,
                DecisionGraphNodeKinds.Procedure => """
                    INSERT INTO POLOXI.Legal_DecisionProceduralConstraint
                        (DecisionProceduralConstraintId, DecisionSessionId, NodeCode, DisplayName, Statement, IsSatisfied, IsDispositive, VerificationStatus, SortOrder, TenantId, CreatedByUserId)
                    VALUES (@NodeId, @SessionId, @NodeCode, @DisplayName, @Statement, @IsSatisfied, @IsDispositive, @VerificationStatus, @SortOrder, @TenantId, @ActorUserId);
                    """,
                _ => null
            };
            if (sql is null)
                continue;

            // Persistence-boundary backstop for bounded local failure: a Burden rule requires a
            // BurdenedParty (NOT NULL). If a malformed node slipped past the proposal validator,
            // skip just this node instead of throwing and aborting the whole graph transaction.
            if (n.NodeKind == DecisionGraphNodeKinds.Burden && string.IsNullOrWhiteSpace(n.BurdenedParty))
                continue;

            await connection.ExecuteAsync(new CommandDefinition(sql, new
            {
                NodeId = n.NodeId,
                SessionId = graph.DecisionSessionId,
                n.NodeCode,
                n.DisplayName,
                n.Statement,
                n.Support,
                n.IsEssential,
                n.IsSatisfied,
                n.IsDispositive,
                n.VerificationStatus,
                n.SortOrder,
                n.AuthorityRef,
                n.BurdenedParty,
                n.StandardOfProof,
                CandidateId = n.CandidateId,
                n.SourceBranchId,
                n.SourceCandidateId,
                n.SourceEvidenceId,
                n.SourceAuthorityId,
                n.MatterId,
                graph.TenantId,
                graph.ActorUserId
            }, transaction, cancellationToken: cancellationToken));
        }

        foreach (var e in graph.Edges)
        {
            await connection.ExecuteAsync(new CommandDefinition("""
                INSERT INTO POLOXI.Legal_DecisionGraphEdge
                    (DecisionGraphEdgeId, DecisionSessionId, RelationCode, SourceNodeKind, SourceNodeId, TargetNodeKind, TargetNodeId,
                     SupportWeight, Materiality, IsEssential, IsDispositive, VerificationStatus, VerificationNotes, PropagatedStateCode,
                     SourceBranchId, SourceCandidateId, SourceEvidenceId, SourceAuthorityId, MatterId, AlternativePathAllowed,
                     PropagationPolicy, RowVersionNo, TenantId, CreatedByUserId)
                VALUES (@EdgeId, @SessionId, @RelationCode, @SourceNodeKind, @SourceNodeId, @TargetNodeKind, @TargetNodeId,
                     @SupportWeight, @Materiality, @IsEssential, @IsDispositive, @VerificationStatus, @VerificationNotes, @PropagatedStateCode,
                     @SourceBranchId, @SourceCandidateId, @SourceEvidenceId, @SourceAuthorityId, @MatterId, @AlternativePathAllowed,
                     @PropagationPolicy, @RowVersionNo, @TenantId, @ActorUserId);
                """, new
            {
                EdgeId = e.EdgeId,
                SessionId = graph.DecisionSessionId,
                e.RelationCode,
                e.SourceNodeKind,
                e.SourceNodeId,
                e.TargetNodeKind,
                e.TargetNodeId,
                e.SupportWeight,
                e.Materiality,
                e.IsEssential,
                e.IsDispositive,
                e.VerificationStatus,
                e.VerificationNotes,
                e.PropagatedStateCode,
                e.SourceBranchId,
                e.SourceCandidateId,
                e.SourceEvidenceId,
                e.SourceAuthorityId,
                e.MatterId,
                e.AlternativePathAllowed,
                e.PropagationPolicy,
                e.RowVersionNo,
                graph.TenantId,
                graph.ActorUserId
            }, transaction, cancellationToken: cancellationToken));
        }

        if (graph.LosingSideTest is { } lst)
            await connection.ExecuteAsync(new CommandDefinition("""
                INSERT INTO POLOXI.Legal_DecisionLosingSideTest
                    (DecisionLosingSideTestId, DecisionSessionId, WinnerCandidateId, ChallengerCandidateId, StrongestCaseSummary,
                     ChallengerStrength, WinnerStrength, WinnerSurvived, TenantId, CreatedByUserId)
                VALUES (@Id, @SessionId, @WinnerCandidateId, @ChallengerCandidateId, @StrongestCaseSummary,
                     @ChallengerStrength, @WinnerStrength, @WinnerSurvived, @TenantId, @ActorUserId);
                """, new
            {
                Id = lst.DecisionLosingSideTestId,
                SessionId = graph.DecisionSessionId,
                lst.WinnerCandidateId,
                lst.ChallengerCandidateId,
                lst.StrongestCaseSummary,
                lst.ChallengerStrength,
                lst.WinnerStrength,
                lst.WinnerSurvived,
                graph.TenantId,
                graph.ActorUserId
            }, transaction, cancellationToken: cancellationToken));

        await connection.ExecuteAsync(new CommandDefinition("""
            UPDATE POLOXI.Legal_DecisionSession
               SET ReadinessSatisfied = @ReadinessSatisfied,
                   ReadinessBlockersJson = @ReadinessBlockersJson,
                   ModifiedDateUtc = SYSUTCDATETIME(),
                   ModifiedByUserId = @ActorUserId
             WHERE DecisionSessionId = @SessionId AND TenantId = @TenantId;
            """, new
        {
            SessionId = graph.DecisionSessionId,
            graph.TenantId,
            graph.ActorUserId,
            graph.ReadinessSatisfied,
            graph.ReadinessBlockersJson
        }, transaction, cancellationToken: cancellationToken));

        transaction.Commit();
    }

    public async Task<DecisionGraphPersistence?> GetGraphAsync(Guid tenantId, Guid decisionSessionId, CancellationToken cancellationToken = default)
    {
        using var connection = await connectionFactory.CreateOpenConnectionAsync(cancellationToken);

        var nodes = new List<DecisionGraphNodePersistence>();

        var facts = await connection.QueryAsync<GraphNodeRow>(new CommandDefinition("""
            SELECT DecisionFactPropositionId AS NodeId, NodeCode, N'' AS DisplayName, Statement, Support, CAST(0 AS BIT) AS IsEssential,
                   CAST(0 AS BIT) AS IsSatisfied, CAST(0 AS BIT) AS IsDispositive, VerificationStatus, SortOrder, CAST(NULL AS NVARCHAR(256)) AS AuthorityRef, CAST(NULL AS NVARCHAR(256)) AS BurdenedParty, CAST(NULL AS NVARCHAR(256)) AS StandardOfProof, CAST(NULL AS UNIQUEIDENTIFIER) AS CandidateId
            FROM POLOXI.Legal_DecisionFactProposition WHERE DecisionSessionId = @SessionId AND TenantId = @TenantId AND IsDeleted = 0;
            """, new { SessionId = decisionSessionId, TenantId = tenantId }, cancellationToken: cancellationToken));
        nodes.AddRange(facts.Select(r => Map(r, DecisionGraphNodeKinds.Fact)));

        var props = await connection.QueryAsync<GraphNodeRow>(new CommandDefinition("""
            SELECT DecisionLegalPropositionId AS NodeId, NodeCode, N'' AS DisplayName, Statement, Support, CAST(0 AS BIT) AS IsEssential,
                   CAST(0 AS BIT) AS IsSatisfied, CAST(0 AS BIT) AS IsDispositive, VerificationStatus, SortOrder, AuthorityRef, CAST(NULL AS NVARCHAR(256)) AS BurdenedParty, CAST(NULL AS NVARCHAR(256)) AS StandardOfProof, CAST(NULL AS UNIQUEIDENTIFIER) AS CandidateId
            FROM POLOXI.Legal_DecisionLegalProposition WHERE DecisionSessionId = @SessionId AND TenantId = @TenantId AND IsDeleted = 0;
            """, new { SessionId = decisionSessionId, TenantId = tenantId }, cancellationToken: cancellationToken));
        nodes.AddRange(props.Select(r => Map(r, DecisionGraphNodeKinds.Proposition)));

        var elems = await connection.QueryAsync<GraphNodeRow>(new CommandDefinition("""
            SELECT DecisionLegalElementId AS NodeId, NodeCode, DisplayName, Statement, Support, IsEssential,
                   IsSatisfied, CAST(0 AS BIT) AS IsDispositive, VerificationStatus, SortOrder, CAST(NULL AS NVARCHAR(256)) AS AuthorityRef, CAST(NULL AS NVARCHAR(256)) AS BurdenedParty, CAST(NULL AS NVARCHAR(256)) AS StandardOfProof, CAST(NULL AS UNIQUEIDENTIFIER) AS CandidateId
            FROM POLOXI.Legal_DecisionLegalElement WHERE DecisionSessionId = @SessionId AND TenantId = @TenantId AND IsDeleted = 0;
            """, new { SessionId = decisionSessionId, TenantId = tenantId }, cancellationToken: cancellationToken));
        nodes.AddRange(elems.Select(r => Map(r, DecisionGraphNodeKinds.Element)));

        var strategies = await connection.QueryAsync<GraphNodeRow>(new CommandDefinition("""
            SELECT DecisionReasoningStrategyId AS NodeId, NodeCode, DisplayName, Rationale AS Statement, Support, CAST(0 AS BIT) AS IsEssential,
                   IsViable AS IsSatisfied, CAST(0 AS BIT) AS IsDispositive, VerificationStatus, SortOrder, CAST(NULL AS NVARCHAR(256)) AS AuthorityRef, CAST(NULL AS NVARCHAR(256)) AS BurdenedParty, CAST(NULL AS NVARCHAR(256)) AS StandardOfProof, DecisionCandidateId AS CandidateId
            FROM POLOXI.Legal_DecisionReasoningStrategy WHERE DecisionSessionId = @SessionId AND TenantId = @TenantId AND IsDeleted = 0;
            """, new { SessionId = decisionSessionId, TenantId = tenantId }, cancellationToken: cancellationToken));
        nodes.AddRange(strategies.Select(r => Map(r, DecisionGraphNodeKinds.Strategy)));

        var burdens = await connection.QueryAsync<GraphNodeRow>(new CommandDefinition("""
            SELECT DecisionBurdenRuleId AS NodeId, NodeCode, BurdenedParty AS DisplayName, Statement, CAST(0 AS DECIMAL(5,4)) AS Support, CAST(0 AS BIT) AS IsEssential,
                   IsSatisfied, CAST(0 AS BIT) AS IsDispositive, VerificationStatus, SortOrder, CAST(NULL AS NVARCHAR(256)) AS AuthorityRef, BurdenedParty, StandardOfProof, CAST(NULL AS UNIQUEIDENTIFIER) AS CandidateId
            FROM POLOXI.Legal_DecisionBurdenRule WHERE DecisionSessionId = @SessionId AND TenantId = @TenantId AND IsDeleted = 0;
            """, new { SessionId = decisionSessionId, TenantId = tenantId }, cancellationToken: cancellationToken));
        nodes.AddRange(burdens.Select(r => Map(r, DecisionGraphNodeKinds.Burden)));

        var procs = await connection.QueryAsync<GraphNodeRow>(new CommandDefinition("""
            SELECT DecisionProceduralConstraintId AS NodeId, NodeCode, DisplayName, Statement, CAST(0 AS DECIMAL(5,4)) AS Support, CAST(0 AS BIT) AS IsEssential,
                   IsSatisfied, IsDispositive, VerificationStatus, SortOrder, CAST(NULL AS NVARCHAR(256)) AS AuthorityRef, CAST(NULL AS NVARCHAR(256)) AS BurdenedParty, CAST(NULL AS NVARCHAR(256)) AS StandardOfProof, CAST(NULL AS UNIQUEIDENTIFIER) AS CandidateId
            FROM POLOXI.Legal_DecisionProceduralConstraint WHERE DecisionSessionId = @SessionId AND TenantId = @TenantId AND IsDeleted = 0;
            """, new { SessionId = decisionSessionId, TenantId = tenantId }, cancellationToken: cancellationToken));
        nodes.AddRange(procs.Select(r => Map(r, DecisionGraphNodeKinds.Procedure)));

        var edgeRows = await connection.QueryAsync<GraphEdgeRow>(new CommandDefinition("""
            SELECT DecisionGraphEdgeId AS EdgeId, RelationCode, SourceNodeKind, SourceNodeId, TargetNodeKind, TargetNodeId,
                   SupportWeight, Materiality, IsEssential, IsDispositive, VerificationStatus, VerificationNotes, PropagatedStateCode,
                   SourceBranchId, SourceCandidateId, SourceEvidenceId, SourceAuthorityId, MatterId,
                   AlternativePathAllowed, PropagationPolicy, RowVersionNo
            FROM POLOXI.Legal_DecisionGraphEdge WHERE DecisionSessionId = @SessionId AND TenantId = @TenantId AND IsDeleted = 0;
            """, new { SessionId = decisionSessionId, TenantId = tenantId }, cancellationToken: cancellationToken));
        var edges = edgeRows.Select(Map).ToArray();

        var losing = await connection.QuerySingleOrDefaultAsync<DecisionLosingSideTestPersistence>(new CommandDefinition("""
            SELECT TOP 1 DecisionLosingSideTestId, WinnerCandidateId, ChallengerCandidateId, StrongestCaseSummary,
                   ChallengerStrength, WinnerStrength, WinnerSurvived
            FROM POLOXI.Legal_DecisionLosingSideTest WHERE DecisionSessionId = @SessionId AND TenantId = @TenantId AND IsDeleted = 0
            ORDER BY CreatedDateUtc DESC;
            """, new { SessionId = decisionSessionId, TenantId = tenantId }, cancellationToken: cancellationToken));

        var session = await connection.QuerySingleOrDefaultAsync<(bool? ReadinessSatisfied, string? ReadinessBlockersJson)>(new CommandDefinition("""
            SELECT ReadinessSatisfied, ReadinessBlockersJson FROM POLOXI.Legal_DecisionSession
            WHERE DecisionSessionId = @SessionId AND TenantId = @TenantId;
            """, new { SessionId = decisionSessionId, TenantId = tenantId }, cancellationToken: cancellationToken));

        if (nodes.Count == 0 && edges.Length == 0 && losing is null)
            return null;

        return new DecisionGraphPersistence(
            decisionSessionId, tenantId, null,
            session.ReadinessSatisfied ?? false, session.ReadinessBlockersJson,
            nodes, edges, losing);
    }

    public async Task UpdateEdgeVerificationAsync(Guid tenantId, Guid userId, Guid decisionSessionId, IReadOnlyCollection<DecisionGraphEdgePersistence> edges, CancellationToken cancellationToken = default)
    {
        using var connection = await connectionFactory.CreateOpenConnectionAsync(cancellationToken);
        using var transaction = connection.BeginTransaction();

        foreach (var e in edges)
            await connection.ExecuteAsync(new CommandDefinition("""
                UPDATE POLOXI.Legal_DecisionGraphEdge
                   SET VerificationStatus = @VerificationStatus,
                       VerificationNotes = @VerificationNotes,
                       PropagatedStateCode = @PropagatedStateCode,
                       ModifiedDateUtc = SYSUTCDATETIME(),
                       ModifiedByUserId = @UserId
                 WHERE DecisionGraphEdgeId = @EdgeId AND DecisionSessionId = @SessionId AND TenantId = @TenantId;
                """, new
            {
                e.EdgeId,
                e.VerificationStatus,
                e.VerificationNotes,
                e.PropagatedStateCode,
                SessionId = decisionSessionId,
                TenantId = tenantId,
                UserId = userId
            }, transaction, cancellationToken: cancellationToken));

        transaction.Commit();
    }

    // ── POLOXI Legal V2.1 — closed-loop persistence ─────────────────────────────────────────────

    public async Task<DecisionV21Settings> GetV21SettingsAsync(CancellationToken cancellationToken = default)
    {
        using var connection = await connectionFactory.CreateOpenConnectionAsync(cancellationToken);
        var rows = await connection.QueryAsync<(string SettingKey, string SettingValue)>(new CommandDefinition(
            "SELECT SettingKey, SettingValue FROM POLOXI.Legal_DecisionSetting WHERE IsDeleted = 0;",
            cancellationToken: cancellationToken));
        var map = rows.ToDictionary(r => r.SettingKey, r => r.SettingValue, StringComparer.OrdinalIgnoreCase);

        bool B(string key, bool fallback) => map.TryGetValue(key, out var v) && bool.TryParse(v, out var b) ? b : fallback;
        int I(string key, int fallback) => map.TryGetValue(key, out var v) && int.TryParse(v, NumberStyles.Any, CultureInfo.InvariantCulture, out var i) ? i : fallback;
        double D(string key, double fallback) => map.TryGetValue(key, out var v) && double.TryParse(v, NumberStyles.Any, CultureInfo.InvariantCulture, out var d) ? d : fallback;

        return new DecisionV21Settings(
            B("Decision.V2.UseDependencyPropagation", true),
            B("Decision.V2.UseGraphDrivenRecompetition", true),
            B("Decision.V2.UseGraphFrontierSignals", true),
            I("Decision.V2.Loop.MaxReopensPerBranch", 3),
            I("Decision.V2.Loop.MaxResearchActions", 8),
            D("Decision.V2.Loop.NoInformationGainEpsilon", 0.01),
            B("Decision.V2.Benchmark.Enabled", true));
    }

    public async Task<DecisionResearchLoopSettings> GetResearchLoopSettingsAsync(CancellationToken cancellationToken = default)
    {
        using var connection = await connectionFactory.CreateOpenConnectionAsync(cancellationToken);
        var rows = await connection.QueryAsync<(string SettingKey, string SettingValue)>(new CommandDefinition(
            "SELECT SettingKey, SettingValue FROM POLOXI.Legal_DecisionSetting WHERE IsDeleted = 0;",
            cancellationToken: cancellationToken));
        var map = rows.ToDictionary(r => r.SettingKey, r => r.SettingValue, StringComparer.OrdinalIgnoreCase);

        bool B(string key, bool fallback) => map.TryGetValue(key, out var v) && bool.TryParse(v, out var b) ? b : fallback;
        int I(string key, int fallback) => map.TryGetValue(key, out var v) && int.TryParse(v, NumberStyles.Any, CultureInfo.InvariantCulture, out var i) ? i : fallback;
        double D(string key, double fallback) => map.TryGetValue(key, out var v) && double.TryParse(v, NumberStyles.Any, CultureInfo.InvariantCulture, out var d) ? d : fallback;

        // Default OFF: the bounded research loop stays disabled until validated end to end, preserving
        // the shadow baseline. Budgets are conservative so an accidental enable can never run away.
        return new DecisionResearchLoopSettings(
            B("Decision.ResearchLoop.Enabled", false),
            I("Decision.ResearchLoop.MaxRounds", 4),
            I("Decision.ResearchLoop.MaxRetrievals", 12),
            D("Decision.ResearchLoop.MinFrontierInformationValue", 0.15),
            D("Decision.ResearchLoop.NoStateChangeEpsilon", 0.01),
            B("Decision.ResearchLoop.UseSeedRetriever", false));
    }

    public async Task<DecisionDependencyEventPersistence?> GetDependencyEventAsync(Guid tenantId, Guid decisionSessionId, string idempotencyKey, CancellationToken cancellationToken = default)
    {
        using var connection = await connectionFactory.CreateOpenConnectionAsync(cancellationToken);
        return await connection.QuerySingleOrDefaultAsync<DecisionDependencyEventPersistence>(new CommandDefinition("""
            SELECT DecisionDependencyEventId, DecisionSessionId, TenantId, CreatedByUserId AS ActorUserId, MatterId,
                   DecisionGraphEdgeId, IdempotencyKey, PreviousStatus, NewStatus, ImpactJson,
                   AffectedBranchCount, AffectedCandidateCount, RecompetitionTriggered
            FROM POLOXI.Legal_DecisionDependencyEvent
            WHERE DecisionSessionId = @SessionId AND TenantId = @TenantId AND IdempotencyKey = @IdempotencyKey AND IsDeleted = 0;
            """, new { SessionId = decisionSessionId, TenantId = tenantId, IdempotencyKey = idempotencyKey }, cancellationToken: cancellationToken));
    }

    public async Task PersistDependencyEventAsync(DecisionDependencyEventPersistence dependencyEvent, CancellationToken cancellationToken = default)
    {
        using var connection = await connectionFactory.CreateOpenConnectionAsync(cancellationToken);
        await connection.ExecuteAsync(new CommandDefinition("""
            INSERT INTO POLOXI.Legal_DecisionDependencyEvent
                (DecisionDependencyEventId, DecisionSessionId, MatterId, DecisionGraphEdgeId, IdempotencyKey, PreviousStatus,
                 NewStatus, ImpactJson, AffectedBranchCount, AffectedCandidateCount, RecompetitionTriggered, TenantId, CreatedByUserId)
            VALUES
                (@DecisionDependencyEventId, @DecisionSessionId, @MatterId, @DecisionGraphEdgeId, @IdempotencyKey, @PreviousStatus,
                 @NewStatus, @ImpactJson, @AffectedBranchCount, @AffectedCandidateCount, @RecompetitionTriggered, @TenantId, @ActorUserId);
            """, dependencyEvent, cancellationToken: cancellationToken));
    }

    public async Task PersistRecompetitionAsync(DecisionRecompetitionPersistence recompetition, CancellationToken cancellationToken = default)
    {
        using var connection = await connectionFactory.CreateOpenConnectionAsync(cancellationToken);
        await connection.ExecuteAsync(new CommandDefinition("""
            INSERT INTO POLOXI.Legal_DecisionRecompetition
                (DecisionRecompetitionId, DecisionSessionId, DecisionDependencyEventId, PreviousWinnerCandidateId, CurrentWinnerCandidateId,
                 WinnerChanged, PreviousEntropy, CurrentEntropy, PreviousMargin, CurrentMargin, ReopenedBranchCount,
                 PreviousRankingJson, CurrentRankingJson, ReasonCode, TenantId, CreatedByUserId)
            VALUES
                (@DecisionRecompetitionId, @DecisionSessionId, @DecisionDependencyEventId, @PreviousWinnerCandidateId, @CurrentWinnerCandidateId,
                 @WinnerChanged, @PreviousEntropy, @CurrentEntropy, @PreviousMargin, @CurrentMargin, @ReopenedBranchCount,
                 @PreviousRankingJson, @CurrentRankingJson, @ReasonCode, @TenantId, @ActorUserId);
            """, recompetition, cancellationToken: cancellationToken));
    }

    public async Task PersistResearchNeedAsync(DecisionResearchNeedPersistence researchNeed, CancellationToken cancellationToken = default)
    {
        using var connection = await connectionFactory.CreateOpenConnectionAsync(cancellationToken);
        var persistedNeed = researchNeed with
        {
            AtomicPropositionId = researchNeed.AtomicPropositionId == Guid.Empty
                ? researchNeed.DecisionResearchNeedId
                : researchNeed.AtomicPropositionId,
        };
        await connection.ExecuteAsync(new CommandDefinition("""
            INSERT INTO POLOXI.Legal_DecisionResearchNeed
                (DecisionResearchNeedId, DecisionSessionId, MatterId, DecisionBranchId, DecisionDependencyEventId, IssueLabel,
                 PropositionToResolve, ResearchNeedTypeCode, AuthorityKind, RequiredEvidenceKind, WhyDecisionRelevant, ExpectedDiscrimination,
                 CurrentUncertainty, InformationValue, FalsificationCondition, StatusCode, TenantId, CreatedByUserId,
                  SourceClassCode, IsResearchable, ResearchKey, ResearchQuestion, SearchQuery, SearchConceptsJson,
                  AuthorityKindsJson, ApplicationDeferred, ParentResearchKey, RequiredResearchKeysJson,
                  CandidateDiscriminationJson, SemanticProposalStatusCode, SemanticProposalReasonCode, AtomicPropositionId,
                   MatterJurisdiction, GoverningLaw, CourtOrForum, AuthorityCutoffDate, AuthorityScopeJson)
            VALUES
                (@DecisionResearchNeedId, @DecisionSessionId, @MatterId, @DecisionBranchId, @DecisionDependencyEventId, @IssueLabel,
                 @PropositionToResolve, @ResearchNeedTypeCode, @AuthorityKind, @RequiredEvidenceKind, @WhyDecisionRelevant, @ExpectedDiscrimination,
                 @CurrentUncertainty, @InformationValue, @FalsificationCondition, @StatusCode, @TenantId, @ActorUserId,
                  @SourceClassCode, @IsResearchable, @ResearchKey, @ResearchQuestion, @SearchQuery, @SearchConceptsJson,
                  @AuthorityKindsJson, @ApplicationDeferred, @ParentResearchKey, @RequiredResearchKeysJson,
                  @CandidateDiscriminationJson, @SemanticProposalStatusCode, @SemanticProposalReasonCode, @AtomicPropositionId,
                   @MatterJurisdiction, @GoverningLaw, @CourtOrForum, @AuthorityCutoffDate, @AuthorityScopeJson);
            """, new
            {
                persistedNeed.DecisionResearchNeedId,
                persistedNeed.DecisionSessionId,
                persistedNeed.MatterId,
                persistedNeed.DecisionBranchId,
                persistedNeed.DecisionDependencyEventId,
                persistedNeed.IssueLabel,
                persistedNeed.PropositionToResolve,
                persistedNeed.ResearchNeedTypeCode,
                persistedNeed.AuthorityKind,
                persistedNeed.RequiredEvidenceKind,
                persistedNeed.WhyDecisionRelevant,
                persistedNeed.ExpectedDiscrimination,
                persistedNeed.CurrentUncertainty,
                persistedNeed.InformationValue,
                persistedNeed.FalsificationCondition,
                persistedNeed.StatusCode,
                persistedNeed.TenantId,
                persistedNeed.ActorUserId,
                persistedNeed.SourceClassCode,
                persistedNeed.IsResearchable,
                persistedNeed.ResearchKey,
                persistedNeed.ResearchQuestion,
                persistedNeed.SearchQuery,
                persistedNeed.SearchConceptsJson,
                persistedNeed.AuthorityKindsJson,
                persistedNeed.ApplicationDeferred,
                persistedNeed.ParentResearchKey,
                persistedNeed.RequiredResearchKeysJson,
                persistedNeed.CandidateDiscriminationJson,
                persistedNeed.SemanticProposalStatusCode,
                persistedNeed.SemanticProposalReasonCode,
                persistedNeed.AtomicPropositionId,
                persistedNeed.MatterJurisdiction,
                persistedNeed.GoverningLaw,
                persistedNeed.CourtOrForum,
                AuthorityCutoffDate = persistedNeed.AuthorityCutoffDate?.ToDateTime(TimeOnly.MinValue),
                AuthorityScopeJson=persistedNeed.AuthorityScope is null?null:JsonSerializer.Serialize(persistedNeed.AuthorityScope),
            }, cancellationToken: cancellationToken));
    }

    public async Task PersistEvidenceAttachmentsAsync(
        IReadOnlyCollection<DecisionEvidenceAttachmentPersistence> attachments,
        CancellationToken cancellationToken = default)
    {
        if (attachments.Count == 0)
            return;

        using var connection = await connectionFactory.CreateOpenConnectionAsync(cancellationToken);
        await connection.ExecuteAsync(new CommandDefinition("""
            INSERT INTO POLOXI.Legal_DecisionEvidenceAttachment
                (DecisionEvidenceAttachmentId, DecisionSessionId, DecisionResearchNeedId, DecisionBranchId,
                 DecisionEvidenceId, PropositionToResolve, SupportStateCode, AffectedGraphEdgeId,
                 IsAuthoritative, AssessmentReason, MatterId, TenantId, CreatedByUserId,
                  DecisionEvidenceVerificationId, SourceSnapshotId, PassageRef, AtomicPropositionId,
                  LegalSearchPlanId, NormalizedAuthorityId, PropositionSelectionScore, PropositionSelectionRank)
            VALUES
                (@DecisionEvidenceAttachmentId, @DecisionSessionId, @DecisionResearchNeedId, @DecisionBranchId,
                 @DecisionEvidenceId, @PropositionToResolve, @SupportStateCode, @AffectedGraphEdgeId,
                 @IsAuthoritative, @AssessmentReason, @MatterId, @TenantId, @ActorUserId,
                  @DecisionEvidenceVerificationId, @SourceSnapshotId, @PassageRef, @AtomicPropositionId,
                  @LegalSearchPlanId,
                  COALESCE(@NormalizedAuthorityId, (SELECT NormalizedAuthorityId FROM POLOXI.Legal_NormalizedAuthority WHERE AuthorityIdentity = @NormalizedAuthorityIdentity)),
                  @PropositionSelectionScore, @PropositionSelectionRank);
            """, attachments, cancellationToken: cancellationToken));
    }

    public async Task UpdateEvidenceAttachmentsAsync(
        IReadOnlyCollection<DecisionEvidenceAttachmentPersistence> attachments,
        CancellationToken cancellationToken = default)
    {
        if (attachments.Count == 0)
            return;

        using var connection = await connectionFactory.CreateOpenConnectionAsync(cancellationToken);
        await connection.ExecuteAsync(new CommandDefinition("""
            UPDATE POLOXI.Legal_DecisionEvidenceAttachment
               SET SupportStateCode = @SupportStateCode,
                   AffectedGraphEdgeId = @AffectedGraphEdgeId,
                   IsAuthoritative = @IsAuthoritative,
                   AssessmentReason = @AssessmentReason,
                    DecisionEvidenceVerificationId = @DecisionEvidenceVerificationId,
                    SourceSnapshotId = @SourceSnapshotId,
                    PassageRef = @PassageRef,
                    AtomicPropositionId = @AtomicPropositionId,
                    LegalSearchPlanId = @LegalSearchPlanId,
                    NormalizedAuthorityId = COALESCE(@NormalizedAuthorityId, NormalizedAuthorityId,
                        (SELECT NormalizedAuthorityId FROM POLOXI.Legal_NormalizedAuthority WHERE AuthorityIdentity = @NormalizedAuthorityIdentity)),
                    PropositionSelectionScore = @PropositionSelectionScore,
                    PropositionSelectionRank = @PropositionSelectionRank,
                   ModifiedDateUtc = SYSUTCDATETIME(),
                   ModifiedByUserId = @ActorUserId
             WHERE DecisionEvidenceAttachmentId = @DecisionEvidenceAttachmentId
               AND DecisionSessionId = @DecisionSessionId
               AND TenantId = @TenantId
               AND IsDeleted = 0;
            """, attachments, cancellationToken: cancellationToken));
    }

    public async Task PersistFrontierSnapshotAsync(DecisionFrontierSnapshotPersistence snapshot, CancellationToken cancellationToken = default)
    {
        using var connection = await connectionFactory.CreateOpenConnectionAsync(cancellationToken);
        await connection.ExecuteAsync(new CommandDefinition("""
            INSERT INTO POLOXI.Legal_DecisionFrontierSnapshot
                (DecisionFrontierSnapshotId, DecisionSessionId, DecisionRecompetitionId, Entropy, Margin, OpenFrontierCount,
                 TopBranchId, TopBranchInformationValue, FrontierJson, TenantId, CreatedByUserId)
            VALUES
                (@DecisionFrontierSnapshotId, @DecisionSessionId, @DecisionRecompetitionId, @Entropy, @Margin, @OpenFrontierCount,
                 @TopBranchId, @TopBranchInformationValue, @FrontierJson, @TenantId, @ActorUserId);
            """, snapshot, cancellationToken: cancellationToken));
    }

    public async Task<int> CountBranchReopensAsync(Guid tenantId, Guid decisionSessionId, Guid decisionBranchId, CancellationToken cancellationToken = default)
    {
        using var connection = await connectionFactory.CreateOpenConnectionAsync(cancellationToken);
        return await connection.ExecuteScalarAsync<int>(new CommandDefinition("""
            SELECT COUNT(1) FROM POLOXI.Legal_DecisionResearchNeed
            WHERE DecisionSessionId = @SessionId AND TenantId = @TenantId AND DecisionBranchId = @BranchId AND IsDeleted = 0;
            """, new { SessionId = decisionSessionId, TenantId = tenantId, BranchId = decisionBranchId }, cancellationToken: cancellationToken));
    }

    public async Task<int> CountResearchNeedsAsync(Guid tenantId, Guid decisionSessionId, CancellationToken cancellationToken = default)
    {
        using var connection = await connectionFactory.CreateOpenConnectionAsync(cancellationToken);
        return await connection.ExecuteScalarAsync<int>(new CommandDefinition("""
            SELECT COUNT(1) FROM POLOXI.Legal_DecisionResearchNeed
            WHERE DecisionSessionId = @SessionId AND TenantId = @TenantId AND StatusCode = N'OPEN' AND IsDeleted = 0;
            """, new { SessionId = decisionSessionId, TenantId = tenantId }, cancellationToken: cancellationToken));
    }

    public async Task<DecisionRecompetitionPersistence?> GetLatestRecompetitionAsync(Guid tenantId, Guid decisionSessionId, CancellationToken cancellationToken = default)
    {
        using var connection = await connectionFactory.CreateOpenConnectionAsync(cancellationToken);
        return await connection.QuerySingleOrDefaultAsync<DecisionRecompetitionPersistence>(new CommandDefinition("""
            SELECT TOP 1 DecisionRecompetitionId, DecisionSessionId, TenantId, CreatedByUserId AS ActorUserId, DecisionDependencyEventId,
                   PreviousWinnerCandidateId, CurrentWinnerCandidateId, WinnerChanged, PreviousEntropy, CurrentEntropy,
                   PreviousMargin, CurrentMargin, ReopenedBranchCount, PreviousRankingJson, CurrentRankingJson, ReasonCode
            FROM POLOXI.Legal_DecisionRecompetition
            WHERE DecisionSessionId = @SessionId AND TenantId = @TenantId AND IsDeleted = 0
            ORDER BY CreatedDateUtc DESC;
            """, new { SessionId = decisionSessionId, TenantId = tenantId }, cancellationToken: cancellationToken));
    }

    public async Task<DecisionResearchNeedPersistence?> GetLatestOpenResearchNeedAsync(Guid tenantId, Guid decisionSessionId, CancellationToken cancellationToken = default)
    {
        using var connection = await connectionFactory.CreateOpenConnectionAsync(cancellationToken);
        var row = await connection.QuerySingleOrDefaultAsync<DecisionResearchNeedRow>(new CommandDefinition("""
            SELECT TOP 1 DecisionResearchNeedId, DecisionSessionId, TenantId, CreatedByUserId AS ActorUserId, MatterId, DecisionBranchId,
                   DecisionDependencyEventId, IssueLabel, PropositionToResolve, AuthorityKind, RequiredEvidenceKind, WhyDecisionRelevant,
                   ExpectedDiscrimination, CurrentUncertainty, InformationValue, FalsificationCondition, StatusCode, ResearchNeedTypeCode,
                    SourceClassCode, IsResearchable, ResearchKey, ResearchQuestion, SearchQuery, SearchConceptsJson,
                    AuthorityKindsJson, ApplicationDeferred, ParentResearchKey, RequiredResearchKeysJson,
                    CandidateDiscriminationJson, SemanticProposalStatusCode, SemanticProposalReasonCode, AtomicPropositionId,
                    MatterJurisdiction, GoverningLaw, CourtOrForum, AuthorityCutoffDate, AuthorityScopeJson
            FROM POLOXI.Legal_DecisionResearchNeed
            WHERE DecisionSessionId = @SessionId AND TenantId = @TenantId AND StatusCode = N'OPEN' AND IsDeleted = 0
            ORDER BY InformationValue DESC, CreatedDateUtc DESC;
            """, new { SessionId = decisionSessionId, TenantId = tenantId }, cancellationToken: cancellationToken));

        return row is null
            ? null
            : new DecisionResearchNeedPersistence(
                row.DecisionResearchNeedId, row.DecisionSessionId, row.TenantId, row.ActorUserId,
                row.MatterId, row.DecisionBranchId, row.DecisionDependencyEventId, row.IssueLabel,
                row.PropositionToResolve, row.AuthorityKind, row.RequiredEvidenceKind, row.WhyDecisionRelevant,
                row.ExpectedDiscrimination, row.CurrentUncertainty, row.InformationValue,
                row.FalsificationCondition, row.StatusCode)
            {
                ResearchNeedTypeCode = row.ResearchNeedTypeCode,
                SourceClassCode = row.SourceClassCode,
                IsResearchable = row.IsResearchable,
                ResearchKey = row.ResearchKey,
                ResearchQuestion = row.ResearchQuestion,
                SearchQuery = row.SearchQuery,
                SearchConceptsJson = row.SearchConceptsJson,
                AuthorityKindsJson = row.AuthorityKindsJson,
                ApplicationDeferred = row.ApplicationDeferred,
                ParentResearchKey = row.ParentResearchKey,
                RequiredResearchKeysJson = row.RequiredResearchKeysJson,
                CandidateDiscriminationJson = row.CandidateDiscriminationJson,
                SemanticProposalStatusCode = row.SemanticProposalStatusCode,
                SemanticProposalReasonCode = row.SemanticProposalReasonCode,
                AtomicPropositionId = row.AtomicPropositionId,
                MatterJurisdiction = row.MatterJurisdiction,
                GoverningLaw = row.GoverningLaw,
                CourtOrForum = row.CourtOrForum,
                AuthorityCutoffDate = row.AuthorityCutoffDate is { } cutoff ? DateOnly.FromDateTime(cutoff) : null,
                AuthorityScope = DeserializeAuthorityScope(row.AuthorityScopeJson),
            };
    }

    public async Task UpdateSessionOutcomeAsync(Guid tenantId, Guid userId, Guid decisionSessionId, string statusCode, decimal entropy, decimal margin, Guid? winnerCandidateId, CancellationToken cancellationToken = default)
    {
        using var connection = await connectionFactory.CreateOpenConnectionAsync(cancellationToken);
        await connection.ExecuteAsync(new CommandDefinition("""
            UPDATE POLOXI.Legal_DecisionSession
               SET StatusCode = @StatusCode,
                   CandidateEntropy = @Entropy,
                   DecisionMargin = @Margin,
                   WinnerCandidateId = @WinnerCandidateId,
                   ModifiedDateUtc = SYSUTCDATETIME(),
                   ModifiedByUserId = @UserId
             WHERE DecisionSessionId = @SessionId AND TenantId = @TenantId;
            """, new { StatusCode = statusCode, Entropy = entropy, Margin = margin, WinnerCandidateId = winnerCandidateId, SessionId = decisionSessionId, TenantId = tenantId, UserId = userId }, cancellationToken: cancellationToken));
    }

    public async Task UpdateSessionAnswerAsync(Guid tenantId, Guid userId, Guid decisionSessionId, string? finalAnswer, CancellationToken cancellationToken = default)
    {
        using var connection = await connectionFactory.CreateOpenConnectionAsync(cancellationToken);
        await connection.ExecuteAsync(new CommandDefinition("""
            UPDATE POLOXI.Legal_DecisionSession
               SET FinalAnswer = @FinalAnswer,
                   ModifiedDateUtc = SYSUTCDATETIME(),
                   ModifiedByUserId = @UserId
             WHERE DecisionSessionId = @SessionId AND TenantId = @TenantId;
            """, new { FinalAnswer = finalAnswer, SessionId = decisionSessionId, TenantId = tenantId, UserId = userId }, cancellationToken: cancellationToken));
    }

    public async Task ReplaceBranchesAsync(Guid tenantId, Guid userId, Guid decisionSessionId, IReadOnlyCollection<DecisionBranchPersistence> branches, CancellationToken cancellationToken = default)
    {
        using var connection = await connectionFactory.CreateOpenConnectionAsync(cancellationToken);
        foreach (var b in branches)
            await connection.ExecuteAsync(new CommandDefinition("""
                UPDATE POLOXI.Legal_DecisionBranch
                   SET BranchStateCode = @BranchStateCode,
                       InformationValue = @InformationValue,
                       DecisionRelevance = @DecisionRelevance,
                       FlipPotential = @FlipPotential,
                       EvidenceAvailability = @EvidenceAvailability,
                       AdvScore = @AdvScore,
                       Cost = @Cost,
                       IsOnFrontier = @IsOnFrontier,
                       StopReason = @StopReason,
                       ModifiedDateUtc = SYSUTCDATETIME(),
                       ModifiedByUserId = @UserId
                 WHERE DecisionBranchId = @DecisionBranchId AND DecisionSessionId = @SessionId AND TenantId = @TenantId;
                """, new
            {
                b.BranchStateCode, b.InformationValue, b.DecisionRelevance, b.FlipPotential, b.EvidenceAvailability,
                b.AdvScore, b.Cost, b.IsOnFrontier, b.StopReason, b.DecisionBranchId,
                SessionId = decisionSessionId, TenantId = tenantId, UserId = userId
            }, cancellationToken: cancellationToken));
    }

    public async Task ReplaceCandidatesAsync(Guid tenantId, Guid userId, Guid decisionSessionId, IReadOnlyCollection<DecisionCandidatePersistence> candidates, CancellationToken cancellationToken = default)
    {
        using var connection = await connectionFactory.CreateOpenConnectionAsync(cancellationToken);
        foreach (var c in candidates)
            await connection.ExecuteAsync(new CommandDefinition("""
                UPDATE POLOXI.Legal_DecisionCandidate
                   SET EvidenceSupport = @EvidenceSupport,
                       AuthoritySupport = @AuthoritySupport,
                       VerificationScore = @Verification,
                       Uncertainty = @Uncertainty,
                       CompositeScore = @CompositeScore,
                       DecisionSupportCeiling = @DecisionSupportCeiling,
                       RankOrder = @RankOrder,
                       IsWinner = @IsWinner,
                       IsEliminated = @IsEliminated,
                       ModifiedDateUtc = SYSUTCDATETIME(),
                       ModifiedByUserId = @UserId
                 WHERE DecisionCandidateId = @DecisionCandidateId AND DecisionSessionId = @SessionId AND TenantId = @TenantId;
                """, new
            {
                c.EvidenceSupport, c.AuthoritySupport, c.Verification, c.Uncertainty, c.CompositeScore,
                c.DecisionSupportCeiling, c.RankOrder, c.IsWinner, c.IsEliminated, c.DecisionCandidateId,
                SessionId = decisionSessionId, TenantId = tenantId, UserId = userId
            }, cancellationToken: cancellationToken));
    }

    private static DecisionGraphNodePersistence Map(GraphNodeRow r, string kind) => new(
        r.NodeId, kind, r.NodeCode, r.DisplayName ?? "", r.Statement, r.Support,
        r.IsEssential, r.IsSatisfied, r.VerificationStatus, r.SortOrder)
    {
        AuthorityRef = r.AuthorityRef,
        BurdenedParty = r.BurdenedParty,
        StandardOfProof = r.StandardOfProof,
        CandidateId = r.CandidateId,
        IsDispositive = r.IsDispositive
    };

    private static DecisionEvidencePersistence Map(DecisionEvidenceRow r) => new(
        r.DecisionEvidenceId, r.DecisionBranchId, r.SourceRef, r.SourceTitle, r.Snippet,
        r.IdentityFactor, r.CitationFactor, r.HoldingFactor, r.WeightFactor,
        r.PropositionFit, r.VerificationValue, r.VerificationStatus)
    {
        SupportedObjective = r.SupportedObjective,
        SupportingPassage = r.SupportingPassage,
        LifecycleState = r.LifecycleState
    };

    private static DecisionGraphEdgePersistence Map(GraphEdgeRow r) => new(
        r.EdgeId, r.RelationCode, r.SourceNodeKind, r.SourceNodeId, r.TargetNodeKind, r.TargetNodeId,
        r.SupportWeight, r.Materiality, r.IsEssential, r.IsDispositive, r.VerificationStatus,
        r.VerificationNotes, r.PropagatedStateCode)
    {
        SourceBranchId = r.SourceBranchId,
        SourceCandidateId = r.SourceCandidateId,
        SourceEvidenceId = r.SourceEvidenceId,
        SourceAuthorityId = r.SourceAuthorityId,
        MatterId = r.MatterId,
        AlternativePathAllowed = r.AlternativePathAllowed,
        PropagationPolicy = r.PropagationPolicy,
        RowVersionNo = r.RowVersionNo
    };

    private sealed record GraphEdgeRow(
        Guid EdgeId, string RelationCode, string SourceNodeKind, Guid SourceNodeId,
        string TargetNodeKind, Guid TargetNodeId, decimal SupportWeight, decimal Materiality,
        bool IsEssential, bool IsDispositive, string VerificationStatus, string? VerificationNotes,
        string? PropagatedStateCode, Guid? SourceBranchId, Guid? SourceCandidateId,
        Guid? SourceEvidenceId, string? SourceAuthorityId, Guid? MatterId,
        bool AlternativePathAllowed, string PropagationPolicy, int RowVersionNo);

    private sealed record DecisionEvidenceRow(
        Guid DecisionEvidenceId,
        Guid? DecisionBranchId,
        string? SourceRef,
        string? SourceTitle,
        string? Snippet,
        decimal IdentityFactor,
        decimal CitationFactor,
        decimal HoldingFactor,
        decimal WeightFactor,
        decimal PropositionFit,
        decimal VerificationValue,
        string VerificationStatus,
        string? LifecycleState,
        string? SupportedObjective,
        string? SupportingPassage);

    private sealed record DecisionEvidenceVerificationRow(
        Guid DecisionEvidenceVerificationId, Guid DecisionEvidenceId, Guid DecisionSessionId,
        Guid? DecisionBranchId, string SourceTypeCode, string ProfileCode, string DispositionCode,
        bool IsVerified, bool IsDecisionAuthorized, string? BlockingReasonsJson, Guid? MatterId,
        Guid TenantId, Guid? ActorUserId, DateTime EvaluatedDateUtc,
        int MechanicalVerificationCount, int SemanticVerificationCount, int PoloxiDeepeningCount,
        int CacheHitCount, int InputTokenCount, int OutputTokenCount, long LatencyMilliseconds,
        Guid? SourceSnapshotId, int ProfileVersion, int VerificationVersion,
        int RetrievedCount, int PreScreenRejectedCount);

    private sealed record DecisionEvidenceVerificationFactorRow(
        Guid DecisionEvidenceVerificationFactorId, Guid DecisionEvidenceVerificationId,
        string FactorCode, string StateCode, string ReasonCode, string? Reason, string? VerifiedValue,
        string? SourceRef, string? SupportingPassage, string VerificationMethod,
        string? SupportedComponentsJson, string? UnsupportedComponentsJson, DateTime EvaluatedDateUtc,
        string? PassageRef, string? VerifierId, string? VerifierVersion);

    private sealed class DecisionFlipPointRow
    {
        public Guid DecisionFlipPointId { get; init; }
        public Guid? DecisionBranchId { get; init; }
        public string Description { get; init; } = string.Empty;
        public decimal ChangeCost { get; init; }
        public bool WinnerChanges { get; init; }
        public int RankDelta { get; init; }
        public Guid? TargetCandidateId { get; init; }
        public string? TargetCandidateCode { get; init; }
        public string? PolarityCode { get; init; }
    }

    private sealed class DecisionResearchNeedRow
    {
        public Guid DecisionResearchNeedId { get; init; }
        public Guid DecisionSessionId { get; init; }
        public Guid TenantId { get; init; }
        public Guid? ActorUserId { get; init; }
        public Guid? MatterId { get; init; }
        public Guid? DecisionBranchId { get; init; }
        public Guid? DecisionDependencyEventId { get; init; }
        public string? IssueLabel { get; init; }
        public string? PropositionToResolve { get; init; }
        public string? AuthorityKind { get; init; }
        public string? RequiredEvidenceKind { get; init; }
        public string? WhyDecisionRelevant { get; init; }
        public decimal ExpectedDiscrimination { get; init; }
        public decimal CurrentUncertainty { get; init; }
        public decimal InformationValue { get; init; }
        public string? FalsificationCondition { get; init; }
        public string StatusCode { get; init; } = string.Empty;
        public string ResearchNeedTypeCode { get; init; } = string.Empty;
        public string SourceClassCode { get; init; } = DecisionResearchSourceClasses.LegalAuthority;
        public bool IsResearchable { get; init; } = true;
        public string? ResearchKey { get; init; }
        public string? ResearchQuestion { get; init; }
        public string? SearchQuery { get; init; }
        public string? SearchConceptsJson { get; init; }
        public string? AuthorityKindsJson { get; init; }
        public bool ApplicationDeferred { get; init; }
        public string? ParentResearchKey { get; init; }
        public string? RequiredResearchKeysJson { get; init; }
        public string? CandidateDiscriminationJson { get; init; }
        public string? SemanticProposalStatusCode { get; init; }
        public string? SemanticProposalReasonCode { get; init; }
        public Guid AtomicPropositionId { get; init; }
        public string? MatterJurisdiction { get; init; }
        public string? GoverningLaw { get; init; }
        public string? CourtOrForum { get; init; }
        public DateTime? AuthorityCutoffDate { get; init; }
        public string? AuthorityScopeJson { get; init; }
    }

    private static LegalAuthorityScope? DeserializeAuthorityScope(string? json)
    {
        if(string.IsNullOrWhiteSpace(json))return null;
        try{return JsonSerializer.Deserialize<LegalAuthorityScope>(json);}
        catch(JsonException){return null;}
    }

    private sealed record GraphNodeRow(
        Guid NodeId, string NodeCode, string? DisplayName, string? Statement, decimal Support, bool IsEssential,
        bool IsSatisfied, bool IsDispositive, string VerificationStatus, int SortOrder,
        string? AuthorityRef, string? BurdenedParty, string? StandardOfProof, Guid? CandidateId);

    private sealed record MatterRow(
        Guid DecisionMatterId, string Title, string? MatterTypeCode, string? Jurisdiction, string? Posture, string? Description,
        string StatusCode,
        string? PracticeAreaCode, string? ClaimTypeCode, string? DomainPackCode,
        string? Subtype, string? CourtSystem, string? State, string? CourtLevel, string? County, string? GoverningLaw,
        string? MovingParty, string? RespondingParty, string? MotionTarget, string? RequestedDisposition, string? AdditionalNarrative,
        decimal? MatterScopeOutThreshold,
        Guid? MatterSubtypeId, string? DomainPackMatterTypeCode, string? DomainPackMatterTypeName,
        Guid? MatterTypeId, string? MatterTypeName,
        DateTime CreatedDateUtc, DateTime? ModifiedDateUtc, Guid? LatestSessionId, string? CurrentOutcome,
        string? DecisionStatusCode, DateTime? LastDecidedUtc, int CriticalFlipPointCount);

    private sealed record SessionRow(
        Guid DecisionSessionId, Guid TenantId, Guid? ActorUserId, string QueryText, string? ContextCode, string? ModelCode,
        bool UsePoloxiEngine, string StatusCode, string? TerminalStateCode, string TerminationReason, Guid? WinnerCandidateId,
        decimal ContractCompleteness, decimal CandidateEntropy, decimal DecisionMargin, int DepthReached, int LlmCallCount,
        long DurationMs, string? FinalAnswer, string? ClarificationQuestion, string? ClarificationTarget, string? CorrelationId,
        Guid? MatterId, string? NextBestActionText, string? NextBestActionImpactCode, string? NextBestActionRationale,
        string? ResearchStatusCode, string? ResearchFailureDetail, Guid? ParentDecisionSessionId,
        string? MatterJurisdiction, string? GoverningLaw, string? CourtOrForum, DateTime? AuthorityCutoffDate, string? AuthorityScopeJson,
        string? ModeCode = null);
}
