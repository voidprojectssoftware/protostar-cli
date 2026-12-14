using System.Diagnostics;
using Protostar.Cli.Capture;
using Protostar.Cli.Commands;
using Protostar.Cli.Harness;
using Protostar.Cli.Infrastructure;
using Protostar.Cli.Sessions;
using Xunit;

namespace Protostar.Cli.Unit;

/// <summary>What a hook's root span says it did, and when a hook's push says it was skipped (ADR 0006).</summary>
[Collection(nameof(HookTelemetryTests))]
public sealed class HookTelemetryTests : IDisposable
{
    private readonly Activity _root = new Activity("protostar").SetIdFormat(ActivityIdFormat.W3C).Start();

    public HookTelemetryTests() => CliActivity.Root = _root;

    public void Dispose()
    {
        CliActivity.Root = null;
        _root.Dispose();
    }

    [Fact]
    public void A_skill_backup_names_the_event_the_action_and_the_skill()
    {
        CliActivity.HookHandled("PostToolUse", CaptureCommand.ActionName(CaptureAction.SkillBackedUp), "code-review");

        Assert.Equal("PostToolUse", _root.GetTagItem(CliAttributes.HookEvent));
        Assert.Equal("skill-backed-up", _root.GetTagItem(CliAttributes.CaptureAction));
        Assert.Equal("skill", _root.GetTagItem(CliAttributes.ResourceKind));
        Assert.Equal("code-review", _root.GetTagItem(CliAttributes.ResourceName));
    }

    [Fact]
    public void A_session_hand_off_names_no_resource()
    {
        CliActivity.HookHandled("SessionEnd", CaptureCommand.ActionName(CaptureAction.SessionHandedOff), null);

        Assert.Equal("session-handed-off", _root.GetTagItem(CliAttributes.CaptureAction));
        Assert.Null(_root.GetTagItem(CliAttributes.ResourceName));
    }

    [Theory]
    [InlineData("/home/me/secret")]
    [InlineData("")]
    [InlineData("stop now")]
    public void An_event_that_is_not_an_event_name_is_not_recorded_as_given(string hookEvent)
    {
        CliActivity.HookHandled(hookEvent, "ignored", null);

        Assert.Equal("unknown", _root.GetTagItem(CliAttributes.HookEvent));
    }

    [Theory]
    [InlineData(CaptureAction.Ignored, "ignored")]
    [InlineData(CaptureAction.SkillBackedUp, "skill-backed-up")]
    [InlineData(CaptureAction.SessionHandedOff, "session-handed-off")]
    [InlineData(CaptureAction.ChangesHandedOff, "changes-handed-off")]
    [InlineData(CaptureAction.Failed, "failed")]
    internal void Each_action_has_its_name(CaptureAction action, string name) =>
        Assert.Equal(name, CaptureCommand.ActionName(action));

    [Fact]
    public void A_push_its_throttle_skipped_says_skipped()
    {
        var transcript = new LocalTranscript("claude-code", "s", TranscriptKind.Session, null, "/t/s.jsonl", null);
        var throttled = new SessionSyncResult(SessionSyncFailure.None, null, null,
            [new TranscriptSyncOutcome(transcript, TranscriptSyncStatus.Skipped, 0, 10, false, SessionSyncService.ThrottledMessage)]);
        var busy = throttled with
        {
            Transcripts = [new TranscriptSyncOutcome(transcript, TranscriptSyncStatus.Skipped, 0, 10, false, "Another protostar process is uploading it.")],
        };
        var retried = throttled with { Retried = [new TranscriptSyncOutcome(transcript, TranscriptSyncStatus.Uploaded, 10, 0, false, null)] };

        Assert.True(throttled.Throttled);
        Assert.False(busy.Throttled);
        Assert.False(retried.Throttled);

        CliActivity.Skipped();
        Assert.Equal("skipped", _root.GetTagItem(CliAttributes.Outcome));
    }
    // cli#296: the process exits 0, so the root span is where the failure shows.
    [Fact]
    public void A_hook_record_that_failed_marks_the_root_failed_with_its_reason()
    {
        var path = Path.Combine(Path.GetTempPath(), $"protostar-unit-{Guid.NewGuid():N}", "capture-records.jsonl");
        try
        {
            CaptureRecords.AppendFromHook(path, new CaptureRecord(DateTimeOffset.UtcNow, CaptureKind.Sessions, false, null, 1,
                Reason: CaptureFailure.RegistryUnreachable, Error: "the registry could not be reached."));

            Assert.Equal(ActivityStatusCode.Error, _root.Status);
            Assert.Equal("RegistryUnreachable", _root.GetTagItem(CliAttributes.ErrorType));
            Assert.Equal("failed", _root.GetTagItem(CliAttributes.Outcome));
            Assert.False(Assert.Single(CaptureRecords.Read(path)).Ok);
        }
        finally
        {
            Directory.Delete(Path.GetDirectoryName(path)!, recursive: true);
        }
    }

    [Fact]
    public void A_hook_record_that_worked_leaves_the_root_alone()
    {
        var path = Path.Combine(Path.GetTempPath(), $"protostar-unit-{Guid.NewGuid():N}", "capture-records.jsonl");
        try
        {
            CaptureRecords.AppendFromHook(path, new CaptureRecord(DateTimeOffset.UtcNow, CaptureKind.Sessions, true, null, 1, 10));

            Assert.Equal(ActivityStatusCode.Unset, _root.Status);
            Assert.Null(_root.GetTagItem(CliAttributes.ErrorType));
            Assert.Null(_root.GetTagItem(CliAttributes.Outcome));
        }
        finally
        {
            Directory.Delete(Path.GetDirectoryName(path)!, recursive: true);
        }
    }

    // The capture hook's own failure (a skill it could not back up) goes through the same record.
    [Fact]
    public void A_capture_hook_that_could_not_back_up_a_skill_marks_the_root_failed()
    {
        var path = Path.Combine(Path.GetTempPath(), $"protostar-unit-{Guid.NewGuid():N}", "capture-records.jsonl");
        try
        {
            var exit = CapturePresenter.Render("PostToolUse", new CaptureResult(CaptureAction.Failed, "deploy", null, "Timed out backing up the skill."),
                TextWriter.Null, _ => { }, record => CaptureRecords.AppendFromHook(path, record));

            Assert.Equal(0, exit);
            Assert.Equal(ActivityStatusCode.Error, _root.Status);
            Assert.Equal("Other", _root.GetTagItem(CliAttributes.ErrorType));
        }
        finally
        {
            Directory.Delete(Path.GetDirectoryName(path)!, recursive: true);
        }
    }

    [Fact]
    public void A_failure_with_no_root_does_nothing()
    {
        CliActivity.Root = null;
        CliActivity.BackupFailed("Other");
        Assert.Equal(ActivityStatusCode.Unset, _root.Status);
    }
}
