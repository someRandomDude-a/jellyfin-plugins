using System.Text.Json;
using AccountHub.Api;
using DeletionQueue.Core;
using DeletionQueue.Core.Workflows;
using System.Security.Cryptography;
using System.Text;

namespace Jellyfin.Plugin.DeletionQueue;

// Live caller-specific controls. Never put a recipient's vote or snapshot in the shared event.
public sealed class NotificationCommands(QueueRuntime runtime, TargetResolver targets, LiveIdentity identity, TimeProvider clock, RequestWorkflowService? workflows = null)
{
    public Task<string> DispatchAsync(Guid user, string eventJson, string? commandJson, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var entry = JsonSerializer.Deserialize<NotificationEvent>(eventJson, Contract.Json)!;
        if (!Guid.TryParse(entry.Metadata?.GetValueOrDefault("proposalId"), out var id)) throw new QueueException("NotFound");
        var caller = identity.Account(user);
        if (!caller.Enabled) throw new QueueException("AccessDenied");
        var state = runtime.Read(); var p = QueueRules.Find(state, id);
        if (!targets.Accessible(user, p)) throw new QueueException("NotFound");
        if (entry.Metadata?.ContainsKey("workflowNotificationId") == true)
            return Task.FromResult(WorkflowCommands(state, p, caller, entry, commandJson));
        if (commandJson is not null) {
            var command = JsonSerializer.Deserialize<NotificationCommandRequest>(commandJson, Contract.Json)!;
            runtime.Write(command.CommandId, user.ToString(), "NotificationAction", current => {
                var proposal = QueueRules.Find(current, id);
                var account = identity.Account(user);
                if (!account.Enabled || !targets.Accessible(user, proposal.Target)) throw new QueueException("NotFound");
                if (command.Id == "undo") QueueRules.Undo(current, id, user, command.Revision, clock.GetUtcNow());
                else if (command.Id is "allow" or "keep") QueueRules.Consent(current, id, account, command.Revision, command.Snapshot, command.Id == "allow" ? Answer.Yes : Answer.No, true, clock.GetUtcNow());
                else throw new QueueException("InvalidAction");
                return true;
            });
            state = runtime.Read(); p = QueueRules.Find(state, id);
        }
        var projection = QueueRules.Project(state, p, user, clock.GetUtcNow());
        if (p.Terminal || p.Claim is not null) return Task.FromResult("[]");
        var commands = new List<NotificationCommand> {
            new("allow", "Allow", projection.Revision, projection.OwnSnapshot) { Selected = projection.OwnAnswer == Answer.Yes },
            new("keep", "Keep", projection.Revision, projection.OwnSnapshot) { Selected = projection.OwnAnswer == Answer.No }
        };
        if (!projection.CanConsent || entry.Type == "removal.playback_reset") commands.Clear();
        if (projection.CanUndo) commands.Add(new("undo", entry.Type == "removal.playback_reset" ? "Cancel request" : "Undo", projection.Revision, projection.OwnSnapshot));
        return Task.FromResult(Contract.Serialize(commands));
    }

    private string WorkflowCommands(QueueState state, Proposal proposal, Account caller, NotificationEvent entry, string? json)
    {
        if (workflows is null || !Guid.TryParse(entry.Metadata?.GetValueOrDefault("workflowNotificationId"), out var noticeId) ||
            entry.Source != "deletion-queue" || entry.Type != "proposal.workflow" || entry.EventId != noticeId) throw new QueueException("NotFound");
        WorkflowNotificationIntent Require(QueueState current, Proposal p)
        {
            var intent = p.Workflow?.Runtime.Notifications.GetValueOrDefault(noticeId.ToString("D"));
            if (intent is null || intent.UserId != caller.Id || !identity.Account(caller.Id).Enabled || !workflows.RecipientCurrent(current, p, intent)) throw new QueueException("WorkflowNotificationUnavailable");
            return intent;
        }
        string Snapshot(QueueState current, Proposal p) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes($"{p.Id:D}|{noticeId:D}|{caller.Id:D}|{p.Target.Fingerprint}|{p.Revision}|{WorkflowGraphRules.ExecutionFingerprint(workflows.Handler(current,p)!.Graph)}")));
        var notice = proposal.Workflow?.Runtime.Notifications.GetValueOrDefault(noticeId.ToString("D"));
        if (notice is null || notice.UserId != caller.Id) throw new QueueException("WorkflowNotificationUnavailable");
        if (!workflows.RecipientCurrent(state, proposal, notice))
        {
            if (json is not null) throw new QueueException("WorkflowNotificationUnavailable");
            return "[]";
        }
        if (notice.Kind != WorkflowNoticeKind.Consent || notice.InboxCreatedAt is null)
        {
            if (json is not null) throw new QueueException("WorkflowNotificationUnavailable");
            return "[]";
        }
        if (json is not null)
        {
            var command = JsonSerializer.Deserialize<NotificationCommandRequest>(json, Contract.Json) ?? throw new QueueException("InvalidAction");
            runtime.Write(command.CommandId, caller.Id.ToString("D"), "WorkflowNotificationAction", current =>
            {
                var p = QueueRules.Find(current, proposal.Id); _ = Require(current, p);
                if (command.Revision != p.Revision || command.Snapshot != Snapshot(current, p)) throw new QueueException("SnapshotChanged");
                if (command.Id is not ("allow" or "keep")) throw new QueueException("InvalidAction");
                WorkflowNotifications.Respond(p.Workflow!.Runtime, workflows.Context(current, p), noticeId, caller.Id, command.Id == "allow" ? Answer.Yes : Answer.No);
                p.Revision++; workflows.Evaluate(current, p); return true;
            });
            state = runtime.Read(); proposal = QueueRules.Find(state, proposal.Id); notice = Require(state, proposal);
        }
        var answer = proposal.Workflow!.Runtime.Consents[notice.ConsentBlockId!].Recipients[caller.Id].Answer;
        return Contract.Serialize(new NotificationCommand[] {
            new("allow", "Allow", proposal.Revision, Snapshot(state, proposal)) { Selected = answer == Answer.Yes },
            new("keep", "Keep", proposal.Revision, Snapshot(state, proposal)) { Selected = answer == Answer.No }
        });
    }
}
