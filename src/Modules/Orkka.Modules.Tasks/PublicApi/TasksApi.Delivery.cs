namespace Orkka.Modules.Tasks.PublicApi;

using Microsoft.EntityFrameworkCore;
using Orkka.Modules.Tasks.Contracts;
using TaskStatus = Orkka.Modules.Tasks.Contracts.TaskStatus;

public sealed partial class TasksApi
{
    public async Task<bool> HasReviewCapacityAsync(Ulid project, int? plans, int? reviews, CancellationToken ct)
    {
        var tasks = _db.Tasks.AsNoTracking().Where(t => t.ProjectId == project && !t.IsArchived && !t.TrialPlan);
        if (plans is { } maxPlans && await tasks.CountAsync(t => t.Status == TaskStatus.WaitingPlanApproval, ct) >= maxPlans)
            return false;
        return reviews is not { } maxReviews || await tasks.CountAsync(t =>
            t.Status == TaskStatus.WaitingCodeReview || t.Status == TaskStatus.WaitingQaReview ||
            t.Status == TaskStatus.WaitingUserVerification || t.ForgeFeedback != null && t.AddressedFeedback == null, ct) < maxReviews;
    }

    public Task<bool> HasExternalWriteHoldAsync(Ulid taskId, CancellationToken ct) =>
        _db.Tasks.AsNoTracking().IgnoreQueryFilters().AnyAsync(t => t.Id == taskId &&
            (t.IsArchived || t.OwnershipLost || t.LocalOnly || t.PendingSpec != null || t.TrialPlan ||
             t.HoldExternal && t.ExternalBlockedBy != null), ct);

    public async Task SaveVerificationAsync(Ulid taskId, string resultJson, CancellationToken ct)
    {
        var task = await _db.Tasks.FirstOrDefaultAsync(t => t.Id == taskId, ct);
        if (task == null) return;
        task.VerificationJson = resultJson;
        await _db.SaveChangesAsync(ct);
    }
}
