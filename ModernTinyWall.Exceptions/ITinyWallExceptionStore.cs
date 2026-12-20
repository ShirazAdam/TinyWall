using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using ModernTinyWall.TinyWall;

namespace ModernTinyWall.Exceptions;

public interface ITinyWallExceptionStore
{
    Task<IReadOnlyList<ExceptionRow>> GetExceptionsAsync(ExceptionQuery query, CancellationToken cancellationToken = default);
    Task<ExceptionMutationResult> AddExceptionAsync(ExceptionEditRequest request, CancellationToken cancellationToken = default);
    Task<ExceptionMutationResult> AddExecutableExceptionsAsync(string executablePath, CancellationToken cancellationToken = default);
    Task<ExceptionMutationResult> AddServiceExceptionAsync(string executablePath, string serviceName, CancellationToken cancellationToken = default);
    Task<ExceptionMutationResult> AddPackageExceptionAsync(string packageSid, string displayName, string publisherId, string publisher, CancellationToken cancellationToken = default);
    Task<ExceptionActionResult> PrepareEntryActionAsync(ExceptionEntryActionRequest request, CancellationToken cancellationToken = default);
    Task<ExceptionMutationResult> ApplyEntryActionAsync(ExceptionEntryActionRequest request, bool replaceExisting, CancellationToken cancellationToken = default);
    Task<ExceptionMutationResult> UpdateExceptionAsync(Guid exceptionId, ExceptionEditRequest request, CancellationToken cancellationToken = default);
    Task<ExceptionMutationResult> RemoveExceptionAsync(Guid exceptionId, CancellationToken cancellationToken = default);
    Task<ExceptionMutationResult> RemoveExceptionsAsync(IReadOnlyCollection<Guid> exceptionIds, CancellationToken cancellationToken = default);
    Task<ExceptionMutationResult> RemoveAllExceptionsAsync(CancellationToken cancellationToken = default);
    Task<ExceptionMutationResult> ApplyFirewallPromptDecisionAsync(FirewallLogEntry entry, FirewallPromptDecision decision, CancellationToken cancellationToken = default);
    Task<ExceptionMutationResult> ApplyFirewallPromptDecisionAsync(FirewallLogEntry entry, FirewallPromptDecision decision, AppExceptionTimer temporaryDuration, CancellationToken cancellationToken = default);
    Task<IReadOnlyList<RuleChangeRecord>> GetRuleChangeHistoryAsync(CancellationToken cancellationToken = default);
    Task<ExceptionMutationResult> UndoRuleChangeAsync(Guid changeId, CancellationToken cancellationToken = default);
    Task<RuleBackupExportResult> ExportRuleBackupAsync(IReadOnlyCollection<Guid> exceptionIds, IReadOnlyDictionary<Guid, string> tags, string filePath, CancellationToken cancellationToken = default);
    Task<RuleImportPreview> PreviewRuleImportAsync(string filePath, CancellationToken cancellationToken = default);
    Task<RuleImportResult> ApplyRuleImportAsync(RuleImportPreview preview, bool replaceConflicts, CancellationToken cancellationToken = default);
}
