using System.Globalization;
using Parley.Core;
using Parley.Store;
using Wire = Parley.Transport;

namespace Parley.Server;

/// <summary>
/// Translates between the domain types and the wire contract of <c>proto/parley.proto</c>.
/// </summary>
/// <remarks>
/// <para>
/// One direction only for most types. The broker's vocabulary is richer than the wire's — an
/// <see cref="Exchange"/> carries a version and two thresholds no client has any use for — and
/// translating outward while refusing to translate back keeps it that way: an exchange a client can
/// author is an exchange a client can lie about.
/// </para>
/// <para>
/// <b>Every enum is converted by an explicit arm that throws on anything unrecognised.</b> The obvious
/// alternative is arithmetic, because each proto member is its domain counterpart plus one; that is true
/// today, guaranteed by nothing, and would silently turn a member added in the middle of one enum into a
/// different member of the other.
/// </para>
/// <para>
/// Timestamps go through <see cref="ExchangeRow.FormatTimestamp"/>: the store's representation is the
/// canonical one and the wire carries exactly it.
/// </para>
/// </remarks>
internal static class Conversions
{
    /// <summary>Formats an instant for the wire, or the empty string for none.</summary>
    /// <param name="value">The instant, or <see langword="null"/>.</param>
    /// <returns>The round-trip representation, or an empty string.</returns>
    public static string Stamp(DateTimeOffset? value) =>
        value is { } present ? ExchangeRow.FormatTimestamp(present) : string.Empty;

    /// <summary>Converts a tier for the wire.</summary>
    /// <param name="tier">The tier.</param>
    /// <returns>The wire value.</returns>
    /// <exception cref="ArgumentOutOfRangeException">The tier is not a defined member.</exception>
    public static Wire.AgentTier Out(AgentTier tier) => tier switch
    {
        AgentTier.Full => Wire.AgentTier.Full,
        AgentTier.Pull => Wire.AgentTier.Pull,
        AgentTier.Headless => Wire.AgentTier.Headless,
        _ => throw new ArgumentOutOfRangeException(nameof(tier), tier, "Not a defined tier.")
    };

    /// <summary>Reads a tier from the wire.</summary>
    /// <param name="tier">The wire value.</param>
    /// <returns>The tier.</returns>
    /// <exception cref="ArgumentOutOfRangeException">The value is unspecified or unknown.</exception>
    public static AgentTier In(Wire.AgentTier tier) => tier switch
    {
        Wire.AgentTier.Full => AgentTier.Full,
        Wire.AgentTier.Pull => AgentTier.Pull,
        Wire.AgentTier.Headless => AgentTier.Headless,
        _ => throw new ArgumentOutOfRangeException(nameof(tier), tier, "Not a defined tier.")
    };

    /// <summary>Converts a registration status for the wire.</summary>
    /// <param name="status">The status.</param>
    /// <returns>The wire value.</returns>
    /// <exception cref="ArgumentOutOfRangeException">The status is not a defined member.</exception>
    public static Wire.AgentStatus Out(AgentStatus status) => status switch
    {
        AgentStatus.Active => Wire.AgentStatus.Active,
        AgentStatus.Retired => Wire.AgentStatus.Retired,
        _ => throw new ArgumentOutOfRangeException(nameof(status), status, "Not a defined status.")
    };

    /// <summary>Converts a presence for the wire.</summary>
    /// <param name="presence">The presence.</param>
    /// <returns>The wire value.</returns>
    /// <exception cref="ArgumentOutOfRangeException">The presence is not a defined member.</exception>
    public static Wire.AgentPresence Out(AgentPresence presence) => presence switch
    {
        AgentPresence.Stranded => Wire.AgentPresence.Stranded,
        AgentPresence.Startable => Wire.AgentPresence.Startable,
        AgentPresence.Running => Wire.AgentPresence.Running,
        AgentPresence.Here => Wire.AgentPresence.Here,
        AgentPresence.Away => Wire.AgentPresence.Away,
        _ => throw new ArgumentOutOfRangeException(nameof(presence), presence, "Not a defined presence.")
    };

    /// <summary>Converts a background task's kind for the wire.</summary>
    /// <param name="kind">The kind.</param>
    /// <returns>The wire value; any kind this broker does not know travels as other.</returns>
    public static Wire.TaskKind Out(TaskKind kind) => kind switch
    {
        TaskKind.Agent => Wire.TaskKind.Agent,
        TaskKind.Command => Wire.TaskKind.Command,
        _ => Wire.TaskKind.Other,
    };

    /// <summary>Reads a background task's kind off the wire.</summary>
    /// <param name="kind">The wire value.</param>
    /// <returns>The kind; a value this broker does not know reads as other, since a node names what its runner said.</returns>
    public static TaskKind In(Wire.TaskKind kind) => kind switch
    {
        Wire.TaskKind.Agent => TaskKind.Agent,
        Wire.TaskKind.Command => TaskKind.Command,
        _ => TaskKind.Other,
    };

    /// <summary>Reads why a runner could not take a turn off the wire.</summary>
    /// <param name="kind">The wire value.</param>
    /// <returns>The reason, or null for one this broker does not know, which is no problem it can name.</returns>
    public static RunnerProblemKind? In(Wire.RunnerProblemKind kind) => kind switch
    {
        Wire.RunnerProblemKind.SignedOut => RunnerProblemKind.SignedOut,
        Wire.RunnerProblemKind.OutOfCredit => RunnerProblemKind.OutOfCredit,
        Wire.RunnerProblemKind.UsageLimit => RunnerProblemKind.UsageLimit,
        _ => null,
    };

    /// <summary>Reads why a checkout is not set up off the wire.</summary>
    /// <param name="kind">The wire value.</param>
    /// <returns>The reason, or null for one this broker does not know, which is no problem it can name.</returns>
    public static SetupProblemKind? In(Wire.SetupProblemKind kind) => kind switch
    {
        Wire.SetupProblemKind.OldFormat => SetupProblemKind.OldFormat,
        Wire.SetupProblemKind.FileMissing => SetupProblemKind.FileMissing,
        Wire.SetupProblemKind.FileUnreadable => SetupProblemKind.FileUnreadable,
        Wire.SetupProblemKind.RefusedSetting => SetupProblemKind.RefusedSetting,
        Wire.SetupProblemKind.SettingTwice => SetupProblemKind.SettingTwice,
        Wire.SetupProblemKind.NoIdentity => SetupProblemKind.NoIdentity,
        Wire.SetupProblemKind.RegistryUnreadable => SetupProblemKind.RegistryUnreadable,
        Wire.SetupProblemKind.NotEnrolled => SetupProblemKind.NotEnrolled,
        Wire.SetupProblemKind.OtherFolder => SetupProblemKind.OtherFolder,
        Wire.SetupProblemKind.FolderMissing => SetupProblemKind.FolderMissing,
        Wire.SetupProblemKind.FileHeld => SetupProblemKind.FileHeld,
        Wire.SetupProblemKind.FolderUnreadable => SetupProblemKind.FolderUnreadable,
        Wire.SetupProblemKind.RunnerSettingsUnreadable => SetupProblemKind.RunnerSettingsUnreadable,
        _ => null,
    };

    /// <summary>Converts a move that stands for the registry row.</summary>
    /// <param name="move">The move.</param>
    /// <returns>The wire message.</returns>
    /// <exception cref="ArgumentOutOfRangeException">The step is not a defined member.</exception>
    public static Wire.AgentMove Out(AgentMove move)
    {
        ArgumentNullException.ThrowIfNull(move);

        return new Wire.AgentMove
        {
            StartedUtc = Stamp(move.Started),
            From = move.From,
            Step = move.Step switch
            {
                MoveStep.Stopping => Wire.MoveStep.Stopping,
                MoveStep.OpenOutside => Wire.MoveStep.OpenOutside,
                MoveStep.LeftRunning => Wire.MoveStep.LeftRunning,
                MoveStep.NoNode => Wire.MoveStep.NoNode,
                MoveStep.Safe => Wire.MoveStep.Safe,
                _ => throw new ArgumentOutOfRangeException(nameof(move), move.Step, "Not a defined step."),
            },
            StoppedUtc = move.Stopped is { } stopped ? Stamp(stopped) : string.Empty,
            StaysStopped = move.StaysStopped,
        };
    }

    /// <summary>Converts why a checkout is not set up for the registry row and a start's reply.</summary>
    /// <param name="problem">The problem, already held to its rules.</param>
    /// <returns>The wire message.</returns>
    /// <exception cref="ArgumentOutOfRangeException">The reason is not a defined member.</exception>
    public static Wire.SetupProblem Out(SetupProblem problem)
    {
        ArgumentNullException.ThrowIfNull(problem);

        return new Wire.SetupProblem
        {
            Kind = problem.Kind switch
            {
                SetupProblemKind.OldFormat => Wire.SetupProblemKind.OldFormat,
                SetupProblemKind.FileMissing => Wire.SetupProblemKind.FileMissing,
                SetupProblemKind.FileUnreadable => Wire.SetupProblemKind.FileUnreadable,
                SetupProblemKind.RefusedSetting => Wire.SetupProblemKind.RefusedSetting,
                SetupProblemKind.SettingTwice => Wire.SetupProblemKind.SettingTwice,
                SetupProblemKind.NoIdentity => Wire.SetupProblemKind.NoIdentity,
                SetupProblemKind.RegistryUnreadable => Wire.SetupProblemKind.RegistryUnreadable,
                SetupProblemKind.NotEnrolled => Wire.SetupProblemKind.NotEnrolled,
                SetupProblemKind.OtherFolder => Wire.SetupProblemKind.OtherFolder,
                SetupProblemKind.FolderMissing => Wire.SetupProblemKind.FolderMissing,
                SetupProblemKind.FileHeld => Wire.SetupProblemKind.FileHeld,
                SetupProblemKind.FolderUnreadable => Wire.SetupProblemKind.FolderUnreadable,
                SetupProblemKind.RunnerSettingsUnreadable => Wire.SetupProblemKind.RunnerSettingsUnreadable,
                _ => throw new ArgumentOutOfRangeException(nameof(problem), problem.Kind, "Not a defined reason."),
            },
            Path = problem.Path,
            Detail = problem.Detail,
            SinceUtc = problem.Since is { } since ? Stamp(since) : string.Empty,
            CalledThere = problem.CalledThere,
        };
    }

    /// <summary>Converts why a runner cannot take turns for the registry row.</summary>
    /// <param name="problem">The problem, already held to its rules.</param>
    /// <returns>The wire message.</returns>
    /// <exception cref="ArgumentOutOfRangeException">The reason is not a defined member.</exception>
    public static Wire.RunnerProblem Out(RunnerProblem problem)
    {
        ArgumentNullException.ThrowIfNull(problem);

        return new Wire.RunnerProblem
        {
            Kind = problem.Kind switch
            {
                RunnerProblemKind.SignedOut => Wire.RunnerProblemKind.SignedOut,
                RunnerProblemKind.OutOfCredit => Wire.RunnerProblemKind.OutOfCredit,
                RunnerProblemKind.UsageLimit => Wire.RunnerProblemKind.UsageLimit,
                _ => throw new ArgumentOutOfRangeException(nameof(problem), problem.Kind, "Not a defined reason."),
            },
            Message = problem.Message,
            ResetsUtc = problem.Resets is { } resets ? Stamp(resets) : string.Empty,
            SinceUtc = problem.Since is { } since ? Stamp(since) : string.Empty,
        };
    }

    /// <summary>Converts a running background task for the registry row.</summary>
    /// <param name="task">The task, its words already held to their bounds.</param>
    /// <returns>The wire row; its link in its one spelling.</returns>
    public static Wire.BackgroundTaskRow Out(BackgroundTask task)
    {
        ArgumentNullException.ThrowIfNull(task);

        return new Wire.BackgroundTaskRow
        {
            Id = task.Id,
            Kind = Out(task.Kind),
            Name = task.Name,
            Description = task.Description,
            Link = task.Link?.Written ?? string.Empty,
            Said = task.Said,
        };
    }

    /// <summary>Converts linked work that ended for the registry row.</summary>
    /// <param name="work">The work.</param>
    /// <returns>The wire row; its link in its one spelling.</returns>
    public static Wire.LinkedWork Out(LinkedWork work)
    {
        ArgumentNullException.ThrowIfNull(work);

        return new Wire.LinkedWork
        {
            Link = work.Link.Written,
            BeganUtc = Stamp(work.Began),
            StoppedUtc = work.Stopped is { } stopped ? Stamp(stopped) : string.Empty,
        };
    }

    /// <summary>Converts a message type for the wire.</summary>
    /// <param name="type">The type.</param>
    /// <returns>The wire value.</returns>
    /// <exception cref="ArgumentOutOfRangeException">The type is not a defined member.</exception>
    public static Wire.MessageType Out(MessageType type) => type switch
    {
        MessageType.Request => Wire.MessageType.Request,
        MessageType.Clarify => Wire.MessageType.Clarify,
        MessageType.Result => Wire.MessageType.Result,
        _ => throw new ArgumentOutOfRangeException(nameof(type), type, "Not a defined type.")
    };

    /// <summary>Reads a message type from the wire.</summary>
    /// <param name="type">The wire value.</param>
    /// <returns>The type.</returns>
    /// <exception cref="ArgumentOutOfRangeException">The value is unspecified or unknown.</exception>
    public static MessageType In(Wire.MessageType type) => type switch
    {
        Wire.MessageType.Request => MessageType.Request,
        Wire.MessageType.Clarify => MessageType.Clarify,
        Wire.MessageType.Result => MessageType.Result,
        _ => throw new ArgumentOutOfRangeException(nameof(type), type, "Not a defined type.")
    };

    /// <summary>Converts an exchange state for the wire.</summary>
    /// <param name="state">The state.</param>
    /// <returns>The wire value.</returns>
    /// <exception cref="ArgumentOutOfRangeException">The state is not a defined member.</exception>
    public static Wire.ExchangeState Out(ExchangeState state) => state switch
    {
        ExchangeState.Open => Wire.ExchangeState.Open,
        ExchangeState.Closed => Wire.ExchangeState.Closed,
        _ => throw new ArgumentOutOfRangeException(nameof(state), state, "Not a defined state.")
    };

    /// <summary>Converts an exchange's rolled-up outcome for the wire.</summary>
    /// <param name="outcome">The outcome, or <see langword="null"/> for an open exchange.</param>
    /// <returns>The wire value, or <c>Unspecified</c> when there is none.</returns>
    /// <exception cref="ArgumentOutOfRangeException">The outcome is not a defined member.</exception>
    /// <remarks>
    /// One of the few places <c>UNSPECIFIED</c> is a legitimate value rather than a refusal: an open
    /// exchange genuinely has no outcome, and proto3 offers no other way to say so for an enum.
    /// </remarks>
    public static Wire.ExchangeOutcome Out(ExchangeOutcome? outcome) => outcome switch
    {
        null => Wire.ExchangeOutcome.Unspecified,
        ExchangeOutcome.Complete => Wire.ExchangeOutcome.Complete,
        ExchangeOutcome.Blocked => Wire.ExchangeOutcome.Blocked,
        ExchangeOutcome.Closed => Wire.ExchangeOutcome.Closed,
        ExchangeOutcome.Settled => Wire.ExchangeOutcome.Settled,
        ExchangeOutcome.Accepted => Wire.ExchangeOutcome.Accepted,
        ExchangeOutcome.Withdrawn => Wire.ExchangeOutcome.Withdrawn,
        _ => throw new ArgumentOutOfRangeException(nameof(outcome), outcome, "Not a defined outcome.")
    };

    /// <summary>Converts why an exchange could not be settled for the wire (SPEC.md §5.6).</summary>
    /// <param name="problem">The problem.</param>
    /// <returns>The wire value.</returns>
    /// <exception cref="ArgumentOutOfRangeException">The problem is not a defined member.</exception>
    public static Wire.SettleProblem Out(SettleProblem problem) => problem switch
    {
        SettleProblem.NotFromThePerson => Wire.SettleProblem.NotFromThePerson,
        SettleProblem.OtherConversation => Wire.SettleProblem.OtherConversation,
        SettleProblem.NotOpen => Wire.SettleProblem.NotOpen,
        SettleProblem.NotBetweenYou => Wire.SettleProblem.NotBetweenYou,
        SettleProblem.NotTheirMove => Wire.SettleProblem.NotTheirMove,
        _ => throw new ArgumentOutOfRangeException(nameof(problem), problem, "Not a defined problem.")
    };

    /// <summary>Converts why a closing note or a withdrawal could not close its exchange for the wire (SPEC.md §5.6).</summary>
    /// <param name="problem">The problem, or <see langword="null"/> for none.</param>
    /// <returns>The wire value; <c>UNSPECIFIED</c> for none.</returns>
    /// <exception cref="ArgumentOutOfRangeException">The problem is not a defined member.</exception>
    public static Wire.AcceptProblem Out(AcceptProblem? problem) => problem switch
    {
        null => Wire.AcceptProblem.Unspecified,
        AcceptProblem.NotYourRequest => Wire.AcceptProblem.NotYourRequest,
        AcceptProblem.NotToThePerson => Wire.AcceptProblem.NotToThePerson,
        AcceptProblem.WithSettles => Wire.AcceptProblem.WithSettles,
        AcceptProblem.Replied => Wire.AcceptProblem.Replied,
        AcceptProblem.Both => Wire.AcceptProblem.Both,
        _ => throw new ArgumentOutOfRangeException(nameof(problem), problem, "Not a defined problem.")
    };

    /// <summary>Converts an item outcome for the wire.</summary>
    /// <param name="outcome">The outcome.</param>
    /// <returns>The wire value.</returns>
    /// <exception cref="ArgumentOutOfRangeException">The outcome is not a defined member.</exception>
    public static Wire.Outcome Out(Outcome outcome) => outcome switch
    {
        Outcome.Done => Wire.Outcome.Done,
        Outcome.Answered => Wire.Outcome.Answered,
        Outcome.Acknowledged => Wire.Outcome.Acknowledged,
        Outcome.Blocked => Wire.Outcome.Blocked,
        Outcome.Closed => Wire.Outcome.Closed,
        _ => throw new ArgumentOutOfRangeException(nameof(outcome), outcome, "Not a defined outcome.")
    };

    /// <summary>Converts a blocker kind for the wire.</summary>
    /// <param name="kind">The kind.</param>
    /// <returns>The wire value.</returns>
    /// <exception cref="ArgumentOutOfRangeException">The kind is not a defined member.</exception>
    public static Wire.BlockerKind Out(BlockerKind kind) => kind switch
    {
        BlockerKind.MissingInformation => Wire.BlockerKind.MissingInformation,
        BlockerKind.Conflict => Wire.BlockerKind.Conflict,
        BlockerKind.Permission => Wire.BlockerKind.Permission,
        _ => throw new ArgumentOutOfRangeException(nameof(kind), kind, "Not a defined blocker.")
    };

    /// <summary>Converts how a person arrived at an ownership line, for the wire.</summary>
    /// <param name="source">Which of the four routes produced it.</param>
    /// <returns>The wire value.</returns>
    public static Wire.OwnershipSource Out(OwnershipSource source) => source switch
    {
        OwnershipSource.Proposed => Wire.OwnershipSource.Proposed,
        OwnershipSource.Edited => Wire.OwnershipSource.Edited,
        OwnershipSource.Composed => Wire.OwnershipSource.Composed,
        OwnershipSource.Automatic => Wire.OwnershipSource.Automatic,
        _ => throw new ArgumentOutOfRangeException(nameof(source), source, "Not a defined source.")
    };

    /// <summary>Reads how a person arrived at an ownership line, off the wire.</summary>
    /// <param name="source">The wire value.</param>
    /// <returns>The domain value.</returns>
    /// <remarks>
    /// <c>Unspecified</c> is refused rather than defaulted. It is what an unset field arrives as, and
    /// guessing <see cref="OwnershipSource.Proposed"/> would attribute a line to an agent that may
    /// never have written one — which is the one thing the values exist to keep apart.
    /// </remarks>
    public static OwnershipSource In(Wire.OwnershipSource source) => source switch
    {
        Wire.OwnershipSource.Proposed => OwnershipSource.Proposed,
        Wire.OwnershipSource.Edited => OwnershipSource.Edited,
        Wire.OwnershipSource.Composed => OwnershipSource.Composed,
        Wire.OwnershipSource.Automatic => OwnershipSource.Automatic,
        _ => throw new ArgumentOutOfRangeException(nameof(source), source, "Not a defined source.")
    };

    /// <summary>Converts who closed a conversation for the wire.</summary>
    /// <param name="closer">Who closed it, or <see langword="null"/> where nothing recorded it.</param>
    /// <returns>The wire value, or <c>Unspecified</c>.</returns>
    /// <exception cref="ArgumentOutOfRangeException">The value is not a defined member.</exception>
    public static Wire.ConversationCloser Out(ConversationCloser? closer) => closer switch
    {
        null => Wire.ConversationCloser.Unspecified,
        ConversationCloser.Consensus => Wire.ConversationCloser.Consensus,
        ConversationCloser.Person => Wire.ConversationCloser.Person,
        _ => throw new ArgumentOutOfRangeException(nameof(closer), closer, "Not a defined closer.")
    };

    /// <summary>Converts a flag kind for the wire.</summary>
    /// <param name="kind">The kind.</param>
    /// <returns>The wire value.</returns>
    /// <exception cref="ArgumentOutOfRangeException">The kind is not a defined member.</exception>
    public static Wire.FlagKind Out(FlagKind kind) => kind switch
    {
        FlagKind.NotCollected => Wire.FlagKind.NotCollected,
        FlagKind.NoProgress => Wire.FlagKind.NoProgress,
        FlagKind.Retired => Wire.FlagKind.Retired,
        FlagKind.NotVoted => Wire.FlagKind.NotVoted,
        FlagKind.PermissionRefused => Wire.FlagKind.PermissionRefused,
        _ => throw new ArgumentOutOfRangeException(nameof(kind), kind, "Not a defined flag.")
    };

    /// <summary>Converts a closure vote for the wire.</summary>
    /// <param name="vote">The vote.</param>
    /// <returns>The wire value.</returns>
    /// <exception cref="ArgumentOutOfRangeException">The vote is not a defined member.</exception>
    public static Wire.Vote Out(Vote vote) => vote switch
    {
        Vote.Done => Wire.Vote.Done,
        Vote.NotDone => Wire.Vote.NotDone,
        _ => throw new ArgumentOutOfRangeException(nameof(vote), vote, "Not a defined vote.")
    };

    /// <summary>Reads a closure vote from the wire.</summary>
    /// <param name="vote">The wire value.</param>
    /// <returns>The vote.</returns>
    /// <exception cref="ArgumentOutOfRangeException">The value is unspecified or unknown.</exception>
    /// <remarks>
    /// An unset vote is refused rather than read as either answer: a call that said nothing must not be
    /// recorded as a participant having said something.
    /// </remarks>
    public static Vote In(Wire.Vote vote) => vote switch
    {
        Wire.Vote.Done => Vote.Done,
        Wire.Vote.NotDone => Vote.NotDone,
        _ => throw new ArgumentOutOfRangeException(nameof(vote), vote, "Not a defined vote.")
    };

    /// <summary>Converts a Request refusal for the wire.</summary>
    /// <param name="rejection">The refusal.</param>
    /// <returns>The wire value.</returns>
    /// <exception cref="ArgumentOutOfRangeException">The refusal is not a defined member.</exception>
    public static Wire.RequestRejection Out(RequestRejection rejection) => rejection switch
    {
        RequestRejection.None => Wire.RequestRejection.None,
        RequestRejection.Saturated => Wire.RequestRejection.Saturated,
        RequestRejection.Duplicate => Wire.RequestRejection.Duplicate,
        RequestRejection.ReceiverNotRegistered => Wire.RequestRejection.ReceiverNotRegistered,
        RequestRejection.ReceiverRetired => Wire.RequestRejection.ReceiverRetired,
        RequestRejection.SenderRetired => Wire.RequestRejection.SenderRetired,
        RequestRejection.ConversationClosed => Wire.RequestRejection.ConversationClosed,
        RequestRejection.ConversationNotAssignable => Wire.RequestRejection.ConversationNotAssignable,
        RequestRejection.NoSuchRole => Wire.RequestRejection.NoSuchRole,
        RequestRejection.ReceiverIsTheFacilitator => Wire.RequestRejection.ReceiverIsTheFacilitator,
        _ => throw new ArgumentOutOfRangeException(nameof(rejection), rejection, "Not a defined rejection.")
    };

    /// <summary>Converts a purge verdict for the wire.</summary>
    /// <param name="verdict">The verdict.</param>
    /// <returns>The wire value.</returns>
    /// <exception cref="ArgumentOutOfRangeException">The verdict is not a defined member.</exception>
    public static Wire.PurgeVerdict Out(PurgeVerdict verdict) => verdict switch
    {
        PurgeVerdict.NotRegistered => Wire.PurgeVerdict.NotRegistered,
        PurgeVerdict.Gone => Wire.PurgeVerdict.Gone,
        _ => throw new ArgumentOutOfRangeException(nameof(verdict), verdict, "Not a defined verdict.")
    };

    /// <summary>Writes a destroy's verdict to the wire.</summary>
    /// <param name="verdict">The domain value.</param>
    /// <returns>The wire value.</returns>
    /// <exception cref="ArgumentOutOfRangeException">The value is not one this build knows.</exception>
    public static Wire.DestroyVerdict Out(DestroyVerdict verdict) => verdict switch
    {
        DestroyVerdict.NoSuchConversation => Wire.DestroyVerdict.NoSuchConversation,
        DestroyVerdict.Gone => Wire.DestroyVerdict.Gone,
        _ => throw new ArgumentOutOfRangeException(nameof(verdict), verdict, "Not a defined verdict.")
    };

    /// <summary>Reads a destroy's verdict from the wire.</summary>
    /// <param name="verdict">The wire value.</param>
    /// <returns>The domain value.</returns>
    /// <exception cref="ArgumentOutOfRangeException">The value is not one this build knows.</exception>
    public static DestroyVerdict In(Wire.DestroyVerdict verdict) => verdict switch
    {
        Wire.DestroyVerdict.NoSuchConversation => DestroyVerdict.NoSuchConversation,
        Wire.DestroyVerdict.Gone => DestroyVerdict.Gone,
        _ => throw new ArgumentOutOfRangeException(nameof(verdict), verdict, "Not a defined verdict.")
    };

    /// <summary>Converts a refused move for the wire.</summary>
    /// <param name="error">The refusal, or <see langword="null"/> when the move succeeded.</param>
    /// <returns>The wire value.</returns>
    /// <exception cref="ArgumentOutOfRangeException">The refusal is not a defined member.</exception>
    public static Wire.TransitionError Out(TransitionError? error) => error switch
    {
        null or TransitionError.None => Wire.TransitionError.None,
        TransitionError.ExchangeNotOpen => Wire.TransitionError.ExchangeNotOpen,
        TransitionError.NotAParticipant => Wire.TransitionError.NotAParticipant,
        TransitionError.NotYourTurn => Wire.TransitionError.NotYourTurn,
        TransitionError.OnlyReceiverSendsResult => Wire.TransitionError.OnlyReceiverSendsResult,
        TransitionError.ClarifyDepthExceeded => Wire.TransitionError.ClarifyDepthExceeded,
        TransitionError.ClosedIsTheBrokers => Wire.TransitionError.ClosedIsTheBrokers,
        TransitionError.CannotSettle => Wire.TransitionError.CannotSettle,
        TransitionError.CannotAccept => Wire.TransitionError.CannotAccept,
        _ => throw new ArgumentOutOfRangeException(nameof(error), error, "Not a defined error.")
    };

    /// <summary>Converts what became of a receiver for the wire.</summary>
    /// <param name="outcome">What became of it.</param>
    /// <returns>The wire value.</returns>
    /// <exception cref="ArgumentOutOfRangeException">The outcome is not a defined member.</exception>
    public static Wire.WakeOutcome Out(Core.WakeOutcome outcome) => outcome switch
    {
        Core.WakeOutcome.Started => Wire.WakeOutcome.Started,
        Core.WakeOutcome.AlreadyRunning => Wire.WakeOutcome.AlreadyRunning,
        Core.WakeOutcome.AlreadyComing => Wire.WakeOutcome.AlreadyComing,
        Core.WakeOutcome.Unreachable => Wire.WakeOutcome.Unreachable,
        Core.WakeOutcome.WithThePerson => Wire.WakeOutcome.WithThePerson,
        Core.WakeOutcome.OpenOutside => Wire.WakeOutcome.OpenOutside,
        Core.WakeOutcome.Stopped => Wire.WakeOutcome.Stopped,
        Core.WakeOutcome.LeftRunning => Wire.WakeOutcome.LeftRunning,
        Core.WakeOutcome.BeingMoved => Wire.WakeOutcome.BeingMoved,
        Core.WakeOutcome.Restarting => Wire.WakeOutcome.Restarting,
        _ => throw new ArgumentOutOfRangeException(nameof(outcome), outcome, "Not a defined wake outcome.")
    };

    /// <summary>Converts a refused conclusion for the wire.</summary>
    /// <param name="error">The refusal.</param>
    /// <returns>The wire value.</returns>
    /// <exception cref="ArgumentOutOfRangeException">The refusal is not a defined member.</exception>
    public static Wire.ClosureError Out(Parley.Broker.ClosureError error) => error switch
    {
        Parley.Broker.ClosureError.None => Wire.ClosureError.None,
        Parley.Broker.ClosureError.NotAParticipant => Wire.ClosureError.NotAParticipant,
        Parley.Broker.ClosureError.PersonCloses => Wire.ClosureError.PersonCloses,
        _ => throw new ArgumentOutOfRangeException(nameof(error), error, "Not a defined error.")
    };

    /// <summary>Converts what became of one Request for the wire.</summary>
    /// <param name="outcome">The outcome.</param>
    /// <param name="wake">What became of the receiver, when the Request was admitted.</param>
    /// <returns>The wire outcome.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="outcome"/> is null.</exception>
    public static Wire.RequestOutcome Out(Parley.Broker.RequestOutcome outcome, Core.WakeOutcome? wake)
    {
        ArgumentNullException.ThrowIfNull(outcome);

        var reply = new Wire.RequestOutcome
        {
            Ok = outcome.Succeeded,
            Rejection = Out(outcome.Rejection),
            ExchangeId = outcome.Exchange?.Id ?? 0,
            Receiver = outcome.Exchange?.Receiver.Value ?? string.Empty,
            RequestGroup = outcome.RequestGroup ?? string.Empty,
            ConversationId = outcome.Request?.ConversationId ?? string.Empty,
            ClosedBy = Out(outcome.Admission.ClosedBy),
            StillWaiting = Out(outcome.Waiting)
        };

        reply.OpenExchanges.AddRange(outcome.Admission.Outstanding.Select(e => e.Id));
        reply.AssignableConversations.AddRange(outcome.Admission.Assignable);
        reply.Cycle.AddRange(outcome.Admission.CyclePath.Select(a => a.Value));

        if (wake is { } woken)
        {
            reply.Wake = Out(woken);
        }

        return reply;
    }

    /// <summary>Converts a stored message for the wire.</summary>
    /// <param name="message">The message.</param>
    /// <returns>The wire message.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="message"/> is null.</exception>
    public static Wire.Message Out(Message message)
    {
        ArgumentNullException.ThrowIfNull(message);

        return new Wire.Message
        {
            Id = message.Id,
            ExchangeId = message.ExchangeId,
            Type = Out(message.Type),
            From = message.From.Value,
            To = message.To.Value,
            ResponderModel = message.ResponderModel,
            PayloadJson = message.PayloadJson,
            ConversationId = message.ConversationId,
            CreatedUtc = Stamp(message.CreatedUtc),
            DeliveredUtc = Stamp(message.DeliveredUtc)
        };
    }

    /// <summary>Converts a message and its envelope for the wire.</summary>
    /// <param name="delivered">The message as the inbox produced it.</param>
    /// <returns>The wire message.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="delivered"/> is null.</exception>
    public static Wire.DeliveredMessage Out(DeliveredMessage delivered)
    {
        ArgumentNullException.ThrowIfNull(delivered);

        var wire = new Wire.DeliveredMessage
        {
            Message = Out(delivered.Message),
            Envelope = delivered.Envelope,
            SettleableLeftOut = delivered.SettleableLeftOut
        };

        wire.Settleable.AddRange((delivered.Settleable ?? []).Select(Out));

        wire.Since.AddRange((delivered.Since ?? []).Select(a => new Wire.AnswerSince
        {
            ExchangeId = a.ExchangeId,
            SentUtc = Stamp(a.SentUtc),
            Envelope = a.Envelope
        }));

        if (delivered.RoleRequest is { } role)
        {
            wire.RoleRequest = new Wire.RoleRequestProgress { Asked = role.Asked, Answered = role.Answered };
        }

        if (delivered.Steps is { } steps)
        {
            wire.Steps = Out(steps);
        }

        return wire;
    }

    /// <summary>Converts one of an agent's open questions to the person for the wire (SPEC.md §5.6).</summary>
    /// <param name="question">The question.</param>
    /// <returns>The wire question.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="question"/> is null.</exception>
    public static Wire.SettleableQuestion Out(SettleableQuestion question)
    {
        ArgumentNullException.ThrowIfNull(question);

        return new Wire.SettleableQuestion
        {
            ExchangeId = question.ExchangeId,
            OpenedUtc = Stamp(question.OpenedUtc),
            Asked = question.Asked,
            HeldSteps = { question.HeldSteps },
            HeldLeftOut = question.HeldLeftOut
        };
    }

    /// <summary>Converts what became of the steps held under an exchange that ended for the wire (SPEC.md §5.3).</summary>
    /// <param name="steps">What became of them.</param>
    /// <returns>The wire message.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="steps"/> is null.</exception>
    public static Wire.StepsAfter Out(StepsAfter steps)
    {
        ArgumentNullException.ThrowIfNull(steps);

        return new Wire.StepsAfter
        {
            ExchangeId = steps.ExchangeId,
            NextExchange = steps.NextExchange ?? 0,
            NextLine = steps.NextLine ?? string.Empty,
            NotHandedOver = { steps.NotHandedOver },
            LeftOut = steps.LeftOut
        };
    }

    /// <summary>Converts an agent's Requests still waiting on the person for the wire (SPEC.md §5.6).</summary>
    /// <param name="waiting">The Requests.</param>
    /// <returns>The wire list, or <see langword="null"/> when there are none, so the field is absent.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="waiting"/> is null.</exception>
    public static Wire.StillWaiting? Out(StillWaiting waiting)
    {
        ArgumentNullException.ThrowIfNull(waiting);

        if (waiting.Requests.Count == 0)
        {
            return null;
        }

        var wire = new Wire.StillWaiting { LeftOut = waiting.LeftOut };
        wire.Requests.AddRange(waiting.Requests.Select(Out));

        return wire;
    }

    /// <summary>Converts a closure poll for the wire.</summary>
    /// <param name="poll">The poll.</param>
    /// <returns>The wire poll.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="poll"/> is null.</exception>
    public static Wire.ClosurePoll Out(ClosurePoll poll)
    {
        ArgumentNullException.ThrowIfNull(poll);

        return new Wire.ClosurePoll { ConversationId = poll.ConversationId, PolledUtc = Stamp(poll.PolledUtc) };
    }

    /// <summary>Converts an agent summary for the wire.</summary>
    /// <param name="summary">The summary.</param>
    /// <returns>The wire summary.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="summary"/> is null.</exception>
    public static Wire.AgentSummary Out(AgentSummary summary)
    {
        ArgumentNullException.ThrowIfNull(summary);

        return new Wire.AgentSummary
        {
            Name = summary.Name.Value,
            Adapter = summary.Adapter,
            Tier = Out(summary.Tier),
            Presence = Out(summary.Presence),
            Owns = summary.Owns ?? string.Empty
        };
    }

    /// <summary>Converts one of Parley's questions for the wire (§10.2 <c>facilitation</c>).</summary>
    /// <param name="question">The question.</param>
    /// <returns>The wire question.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="question"/> is null.</exception>
    public static Wire.OwnershipQuestion Out(OwnershipQuestion question)
    {
        ArgumentNullException.ThrowIfNull(question);

        return new Wire.OwnershipQuestion
        {
            Agent = question.Agent.Value,
            ConversationId = question.Conversation,
            ExchangeId = question.Exchange,
            State = question.State switch
            {
                QuestionState.Asked => Wire.QuestionState.Asked,
                QuestionState.AskedBack => Wire.QuestionState.AskedBack,
                QuestionState.Answered => Wire.QuestionState.Answered,
                QuestionState.Waiting => Wire.QuestionState.Waiting,
                QuestionState.Accepted => Wire.QuestionState.Accepted,
                QuestionState.Discarded => Wire.QuestionState.Discarded,
                _ => throw new ArgumentOutOfRangeException(nameof(question), question.State, "Not a defined state.")
            },
            Answer = question.Answer ?? string.Empty,
            Flattened = question.Flattened ?? string.Empty,
            WaitingBecause = question.WaitingBecause ?? string.Empty,
            AskedUtc = question.AskedUtc.ToString("O", CultureInfo.InvariantCulture),
            SettledUtc = question.SettledUtc?.ToString("O", CultureInfo.InvariantCulture) ?? string.Empty
        };
    }

    /// <summary>Converts a registry row for the wire.</summary>
    /// <param name="record">The registration.</param>
    /// <returns>The wire row.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="record"/> is null.</exception>
    /// <remarks>
    /// This one carries the workspace and the session handle, which <see cref="Out(AgentSummary)"/>
    /// deliberately does not: it is reached through the operator service only.
    /// </remarks>
    public static Wire.RegistryRow Out(AgentRecord record)
    {
        ArgumentNullException.ThrowIfNull(record);

        return new Wire.RegistryRow
        {
            Name = record.Name.Value,
            Adapter = record.Adapter,
            Tier = Out(record.Tier),
            Status = Out(record.Status),
            Presence = Out(record.Presence),
            Workspace = record.Workspace ?? string.Empty,
            SessionRef = record.SessionRef ?? string.Empty,
            Owns = record.Owns ?? string.Empty,
            Connected = record.Connected,

            // **Both halves travel rather than a `pending` flag.** A surface says the line is pending
            // by comparing what a person accepted with what peers read, so it can also show the two
            // side by side and say which is which -- a flag would carry the comparison and lose the
            // thing being compared.
            OwnsAccepted = record.OwnsAccepted ?? string.Empty,
            OwnsSource = record.OwnsSource is { } source ? Out(source) : Wire.OwnershipSource.Unspecified,

            // The turn standing (SPEC.md §11.6). Absent means nobody read it, which travels as unreported.
            TurnsReported = record.Turns?.Reported ?? false,
            TurnRunningSinceUtc = record.Turns?.RunningSince is { } running ? Stamp(running) : string.Empty,
            LastTurnEndedUtc = record.Turns?.LastEnded is { } ended ? Stamp(ended) : string.Empty,
            LastTurnClean = record.Turns?.LastClean ?? false,
            LastTurnPermissionDenials = record.Turns?.LastPermissionDenials ?? 0,
            BackgroundTasks = record.Turns?.BackgroundTasks ?? 0,
            RunningTasks = { (record.Turns?.Named ?? []).Select(Out) },
            RunnerProblem = record.Turns?.Problem is { } problem ? Out(problem) : null,
            SetupProblem = record.Turns?.Setup is { } setup ? Out(setup) : null,
            SetupRight = record.Turns?.SetupRight ?? false,
            MemoryWait = record.Turns?.Memory is { } memory ? Out(memory) : null,
            OpenOutside = record.OpenOutside,
            Unsupervised = record.Unsupervised,
            HeldUtc = record.HeldUtc is { } held ? Stamp(held) : string.Empty,
            HeldFor = record.HeldFor switch
            {
                null => Wire.HoldReason.Unspecified,
                HoldReason.Person => Wire.HoldReason.Person,
                HoldReason.Restart => Wire.HoldReason.Restart,
                _ => Wire.HoldReason.Move,
            },
            Identity = record.Identity.Known ? record.Identity.ToString() : string.Empty,
            Move = record.Move is { } move ? Out(move) : null,
            NotStartedHere = record.NotStartedHere,
            MessagesWaiting = record.MessagesWaiting,
            LinkedWork = { (record.Turns?.Ended ?? []).Select(Out) },
        };
    }

    /// <summary>Converts a wait for memory for the wire.</summary>
    /// <param name="wait">The wait.</param>
    /// <returns>The wire value.</returns>
    public static Wire.MemoryWait Out(MemoryWait wait)
    {
        ArgumentNullException.ThrowIfNull(wait);

        return new Wire.MemoryWait { SinceUtc = Stamp(wait.Since), FreeBytes = wait.FreeBytes, NeedsBytes = wait.NeedsBytes, Opened = wait.Opened };
    }

    /// <summary>Converts a file operation's refusal reason for the wire.</summary>
    /// <param name="rejection">The reason.</param>
    /// <returns>The wire value.</returns>
    /// <exception cref="ArgumentOutOfRangeException">The reason is not a defined member.</exception>
    public static Wire.FileRejection Out(FileRejection rejection) => rejection switch
    {
        FileRejection.None => Wire.FileRejection.None,
        FileRejection.BadName => Wire.FileRejection.BadName,
        FileRejection.NamePlacedByAnother => Wire.FileRejection.NamePlacedByAnother,
        FileRejection.NoSuchFile => Wire.FileRejection.NoSuchFile,
        FileRejection.AmbiguousName => Wire.FileRejection.AmbiguousName,
        FileRejection.ConversationNotAssignable => Wire.FileRejection.ConversationNotAssignable,
        FileRejection.ConversationClosed => Wire.FileRejection.ConversationClosed,
        FileRejection.Changed => Wire.FileRejection.Changed,
        FileRejection.NoSpace => Wire.FileRejection.NoSpace,
        FileRejection.ExtensionNotAllowed => Wire.FileRejection.ExtensionNotAllowed,
        FileRejection.NotFetched => Wire.FileRejection.NotFetched,
        FileRejection.TooManyNames => Wire.FileRejection.TooManyNames,
        FileRejection.SafeNameTaken => Wire.FileRejection.SafeNameTaken,
        FileRejection.NameHoldsOtherContent => Wire.FileRejection.NameHoldsOtherContent,
        FileRejection.Tampered => Wire.FileRejection.Tampered,
        _ => throw new ArgumentOutOfRangeException(nameof(rejection), rejection, "Not a defined file rejection.")
    };

    /// <summary>Converts what a placement came to for the wire.</summary>
    /// <param name="outcome">The outcome.</param>
    /// <returns>The wire value.</returns>
    /// <exception cref="ArgumentOutOfRangeException">The outcome is not a defined member.</exception>
    public static Wire.PlaceOutcome Out(PlaceOutcome outcome) => outcome switch
    {
        PlaceOutcome.Placed => Wire.PlaceOutcome.Placed,
        PlaceOutcome.AlreadyCurrent => Wire.PlaceOutcome.AlreadyCurrent,
        PlaceOutcome.PlacedByAnother => Wire.PlaceOutcome.PlacedByAnother,
        PlaceOutcome.DoesNotFit => Wire.PlaceOutcome.DoesNotFit,
        PlaceOutcome.HoldsOtherContent => Wire.PlaceOutcome.HoldsOtherContent,
        _ => throw new ArgumentOutOfRangeException(nameof(outcome), outcome, "Not a defined place outcome.")
    };

    /// <summary>Converts a shared file for the wire: what it is, never what is in it.</summary>
    /// <param name="file">The file.</param>
    /// <returns>The wire view.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="file"/> is null.</exception>
    public static Wire.SharedFileView Out(SharedFile file)
    {
        ArgumentNullException.ThrowIfNull(file);

        return new Wire.SharedFileView
        {
            ConversationId = file.ConversationId,
            Name = file.Name.Value,
            SizeBytes = file.SizeBytes,
            Sha256 = file.Sha256.Value,
            PlacedBy = file.PlacedBy?.Value ?? string.Empty,
            PlacedUtc = Stamp(file.PlacedUtc),
            Folder = file.Folder
        };
    }

    /// <summary>Converts a page of the file location for the wire.</summary>
    /// <param name="page">The page.</param>
    /// <param name="placements">Placement counts, for the Operators service only; <see langword="null"/> for an agent.</param>
    /// <returns>The reply.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="page"/> is null.</exception>
    /// <remarks>
    /// Placement counts are the person's evidence for a size limit and are not an agent's business, so an agent's
    /// reply leaves the field empty rather than carrying them.
    /// </remarks>
    public static Wire.FilesReply Out(SharedFilePage page, IReadOnlyList<FilePlacementCount>? placements)
    {
        ArgumentNullException.ThrowIfNull(page);

        var reply = new Wire.FilesReply
        {
            TotalBytes = page.TotalBytes,
            TotalFiles = page.TotalFiles,
            NextPageToken = page.NextPageToken ?? string.Empty
        };

        reply.Files.AddRange(page.Files.Select(Out));
        reply.Totals.AddRange(page.Totals.Select(t => new Wire.ConversationFilesTotal
        {
            ConversationId = t.ConversationId,
            Files = t.Files,
            Bytes = t.Bytes
        }));

        if (placements is not null)
        {
            reply.Placements.AddRange(placements.Select(p => new Wire.FilePlacementCount
            {
                Agent = p.Agent,
                Placements = p.Placements,
                Bytes = p.Bytes,
                LastUtc = Stamp(p.LastUtc)
            }));
        }

        return reply;
    }

    /// <summary>Converts a gone notice for the wire.</summary>
    /// <param name="notice">The notice.</param>
    /// <returns>The wire notice.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="notice"/> is null.</exception>
    public static Wire.FileNotice Out(FileNotice notice)
    {
        ArgumentNullException.ThrowIfNull(notice);

        return new Wire.FileNotice
        {
            ConversationId = notice.ConversationId,
            Name = notice.Name,
            Sha256Had = notice.Had.Value,
            GoneUtc = Stamp(notice.GoneUtc),
            Sha256Found = notice.Found?.Value ?? string.Empty,
        };
    }

    /// <summary>Converts a problem with the file location for the wire.</summary>
    /// <param name="problem">The problem.</param>
    /// <returns>The wire view.</returns>
    public static Wire.FileProblemView Out(FileProblem problem)
    {
        ArgumentNullException.ThrowIfNull(problem);

        return new Wire.FileProblemView
        {
            Id = problem.Id,
            Kind = problem.Kind == FileProblemKind.Quarantined ? Wire.FileProblemKind.Quarantined : Wire.FileProblemKind.Locked,
            ConversationId = problem.ConversationId ?? string.Empty,
            Path = problem.Path,
            Sha256Placed = problem.PlacedSha256?.Value ?? string.Empty,
            Sha256Found = problem.FoundSha256?.Value ?? string.Empty,
            MovedTo = problem.MovedTo ?? string.Empty,
            Detail = problem.Detail,
            RaisedUtc = Stamp(problem.RaisedUtc),
            DismissedUtc = problem.DismissedUtc is { } dismissed ? Stamp(dismissed) : string.Empty,
        };
    }

    /// <summary>Converts a file reference for the wire.</summary>
    /// <param name="reference">The reference.</param>
    /// <returns>The wire reference.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="reference"/> is null.</exception>
    public static Wire.FileRef Out(FileRef reference)
    {
        ArgumentNullException.ThrowIfNull(reference);

        return new Wire.FileRef { ConversationId = reference.ConversationId ?? string.Empty, Name = reference.Name };
    }

    /// <summary>Reads a file reference from the wire.</summary>
    /// <param name="reference">The wire reference.</param>
    /// <returns>The reference; an empty conversation means one was not named.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="reference"/> is null.</exception>
    public static FileRef In(Wire.FileRef reference)
    {
        ArgumentNullException.ThrowIfNull(reference);

        return new FileRef(string.IsNullOrEmpty(reference.ConversationId) ? null : reference.ConversationId, reference.Name);
    }

    /// <summary>Converts a refusal of one file for the wire.</summary>
    /// <param name="refusal">The refusal.</param>
    /// <param name="detail">The rule in words, when there is one to say.</param>
    /// <param name="sha256Now">The hash the location holds, on a refusal for changed content.</param>
    /// <returns>The wire refusal.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="refusal"/> is null.</exception>
    public static Wire.FileRefusal Out(FileRefusal refusal, string? detail = null, ContentHash? sha256Now = null)
    {
        ArgumentNullException.ThrowIfNull(refusal);

        var wire = new Wire.FileRefusal
        {
            File = Out(refusal.File),
            Rejection = Out(refusal.Rejection),
            PlacedBy = refusal.PlacedBy ?? string.Empty,
            ConversationsMore = refusal.ConversationsMore,
            Sha256Now = sha256Now?.Value ?? string.Empty,
            Detail = detail ?? string.Empty
        };

        wire.Conversations.AddRange(refusal.Conversations);

        return wire;
    }

    // ---- roadmaps (SPEC.md section 5.7)

    /// <summary>Converts a proposal's state for the wire.</summary>
    /// <param name="state">The state.</param>
    /// <returns>The wire value.</returns>
    /// <exception cref="ArgumentOutOfRangeException">The state is not a defined member.</exception>
    public static Wire.ProposalState Out(ProposalState state) => state switch
    {
        ProposalState.Waiting => Wire.ProposalState.Waiting,
        ProposalState.Confirmed => Wire.ProposalState.Confirmed,
        ProposalState.Declined => Wire.ProposalState.Declined,
        ProposalState.Superseded => Wire.ProposalState.Superseded,
        _ => throw new ArgumentOutOfRangeException(nameof(state), state, "Not a proposal state."),
    };

    /// <summary>Converts a proposal state a client asked for, where unspecified means every state.</summary>
    /// <param name="state">The wire value.</param>
    /// <returns>The state, or <see langword="null"/> for every one.</returns>
    /// <exception cref="ArgumentOutOfRangeException">The value is not a defined member.</exception>
    public static ProposalState? In(Wire.ProposalState state) => state switch
    {
        Wire.ProposalState.Unspecified => null,
        Wire.ProposalState.Waiting => ProposalState.Waiting,
        Wire.ProposalState.Confirmed => ProposalState.Confirmed,
        Wire.ProposalState.Declined => ProposalState.Declined,
        Wire.ProposalState.Superseded => ProposalState.Superseded,
        _ => throw new ArgumentOutOfRangeException(nameof(state), state, "Not a proposal state."),
    };

    /// <summary>Converts how a roadmap began, for the wire.</summary>
    /// <param name="origin">The origin.</param>
    /// <returns>The wire value.</returns>
    /// <exception cref="ArgumentOutOfRangeException">The origin is not a defined member.</exception>
    public static Wire.RoadmapOrigin Out(RoadmapOrigin origin) => origin switch
    {
        RoadmapOrigin.Proposed => Wire.RoadmapOrigin.Proposed,
        RoadmapOrigin.Edited => Wire.RoadmapOrigin.Edited,
        _ => throw new ArgumentOutOfRangeException(nameof(origin), origin, "Not a roadmap origin."),
    };

    /// <summary>Reads a roadmap's content a client sent.</summary>
    /// <param name="content">The wire content.</param>
    /// <returns>The domain content.</returns>
    /// <exception cref="Grpc.Core.RpcException">An intended agent is not an agent name.</exception>
    /// <remarks>
    /// Shape only. Whether the content is whole is the broker's judgement (<see cref="RoadmapRules"/>), made where a
    /// refusal can be a sentence a person reads rather than a status code.
    /// </remarks>
    public static RoadmapContent In(Wire.RoadmapContent content)
    {
        ArgumentNullException.ThrowIfNull(content);

        return new RoadmapContent(
            content.Title,
            [
                .. content.Items.Select(i => new RoadmapItemDraft(
                    i.Number == 0 ? null : i.Number,
                    i.Text,
                    string.IsNullOrEmpty(i.IntendedAgent)
                        ? null
                        : AgentName.TryCreate(i.IntendedAgent, out var agent)
                            ? agent
                            : throw new Grpc.Core.RpcException(new Grpc.Core.Status(
                                Grpc.Core.StatusCode.InvalidArgument,
                                $"'{i.IntendedAgent}' is not an agent name. Names are role@machine (SPEC.md §4.1.1).")),
                    [.. i.Needs])),
            ]);
    }

    /// <summary>Converts a roadmap's content for the wire.</summary>
    /// <param name="content">The content.</param>
    /// <returns>The wire content.</returns>
    public static Wire.RoadmapContent Out(RoadmapContent content)
    {
        ArgumentNullException.ThrowIfNull(content);

        var wire = new Wire.RoadmapContent { Title = content.Title };

        foreach (var item in content.Items)
        {
            var draft = new Wire.RoadmapItemDraft
            {
                Number = item.Number ?? 0,
                Text = item.Text,
                IntendedAgent = item.IntendedAgent?.Value ?? string.Empty,
            };

            draft.Needs.AddRange(item.Needs);
            wire.Items.Add(draft);
        }

        return wire;
    }

    /// <summary>Converts a proposal for the wire.</summary>
    /// <param name="proposal">The proposal.</param>
    /// <returns>The wire proposal.</returns>
    public static Wire.ProposalDetail Out(RoadmapProposal proposal)
    {
        ArgumentNullException.ThrowIfNull(proposal);

        return new Wire.ProposalDetail
        {
            Id = proposal.Id,
            Proposer = proposal.Proposer.Value,
            SourceConversation = proposal.SourceConversation ?? string.Empty,
            TargetTitle = proposal.TargetTitle ?? string.Empty,
            Content = Out(proposal.Content),
            Size = proposal.Size,
            State = Out(proposal.State),
            CreatedUtc = Stamp(proposal.CreatedUtc),
            DecidedUtc = Stamp(proposal.DecidedUtc),
            ItemCount = proposal.ItemCount ?? proposal.Content.Items.Count,
        };
    }

    /// <summary>Converts a roadmap summary for the wire.</summary>
    /// <param name="summary">The summary.</param>
    /// <returns>The wire summary.</returns>
    public static Wire.RoadmapSummary Out(RoadmapSummary summary)
    {
        ArgumentNullException.ThrowIfNull(summary);

        return new Wire.RoadmapSummary
        {
            Id = summary.Id,
            Number = summary.Number,
            Title = summary.Title,
            Revision = summary.Revision,
            LiveItems = summary.LiveItems,
            StartedItems = summary.StartedItems,
            ArchivedUtc = Stamp(summary.ArchivedUtc),
        };
    }

    /// <summary>Converts the facts about an item's conversation for the wire.</summary>
    /// <param name="facts">The facts.</param>
    /// <returns>The wire facts.</returns>
    public static Wire.ItemFacts Out(ItemFacts facts)
    {
        ArgumentNullException.ThrowIfNull(facts);

        var wire = new Wire.ItemFacts
        {
            ConversationExists = facts.ConversationExists,
            OpenExchanges = facts.OpenExchanges,
            Collected = facts.Collected,
            CompleteExchanges = facts.CompleteExchanges,
            BlockedExchanges = facts.BlockedExchanges,
            ClosedExchanges = facts.ClosedExchanges,
            Blocker = facts.Blocker ?? string.Empty,
            ClosedBy = facts.ClosedBy ?? string.Empty,
            Destroyed = facts.Destroyed,
            TextEditedSinceStarted = facts.TextEditedSinceStarted,
        };

        wire.OpenExchangeIds.AddRange(facts.OpenIds);

        return wire;
    }

    /// <summary>Converts a roadmap for the wire.</summary>
    /// <param name="roadmap">The roadmap.</param>
    /// <returns>The wire roadmap.</returns>
    public static Wire.RoadmapDetail Out(Roadmap roadmap)
    {
        ArgumentNullException.ThrowIfNull(roadmap);

        var wire = new Wire.RoadmapDetail
        {
            Id = roadmap.Id,
            Number = roadmap.Number,
            Title = roadmap.Title,
            Origin = Out(roadmap.Origin),
            Proposer = roadmap.Proposer ?? string.Empty,
            Revision = roadmap.Revision,
            ArchivedUtc = Stamp(roadmap.ArchivedUtc),
        };

        foreach (var item in roadmap.Items)
        {
            var row = new Wire.RoadmapItemDetail
            {
                Id = item.Id,
                Number = item.Number,
                Position = item.Position,
                Text = item.Text,
                IntendedAgent = item.IntendedAgent?.Value ?? string.Empty,
                ConversationName = item.ConversationName,
                RemovedRevision = item.RemovedRevision ?? 0,
            };

            row.Needs.AddRange(item.Needs);

            if (item.Facts is { } facts)
            {
                row.Facts = Out(facts);
            }

            wire.Items.Add(row);
        }

        return wire;
    }

    /// <summary>Converts what a change to a roadmap came to, for the wire.</summary>
    /// <param name="change">The outcome.</param>
    /// <returns>The wire reply.</returns>
    public static Wire.RoadmapChangeReply Out(RoadmapChange change)
    {
        ArgumentNullException.ThrowIfNull(change);

        return new Wire.RoadmapChangeReply
        {
            Done = change.Done,
            Problem = change.Problem ?? string.Empty,
            RoadmapId = change.RoadmapId ?? 0,
            Revision = change.Revision ?? 0,
            Origin = change.Origin is { } origin ? Out(origin) : Wire.RoadmapOrigin.Unspecified,
        };
    }

    /// <summary>Converts what became of an agent's proposal, for the wire.</summary>
    /// <param name="notice">The notice.</param>
    /// <returns>The wire notice.</returns>
    public static Wire.RoadmapNotice Out(RoadmapNotice notice)
    {
        ArgumentNullException.ThrowIfNull(notice);

        return new Wire.RoadmapNotice
        {
            ProposalId = notice.ProposalId,
            Title = notice.Title,
            Outcome = Out(notice.Outcome),
            CreatedUtc = Stamp(notice.CreatedUtc),
        };
    }

    /// <summary>Converts the roadmap item a conversation belongs to, for the wire.</summary>
    /// <param name="item">The reference.</param>
    /// <returns>The wire reference.</returns>
    public static Wire.RoadmapItemRef Out(RoadmapItemRef item)
    {
        ArgumentNullException.ThrowIfNull(item);

        return new Wire.RoadmapItemRef
        {
            RoadmapId = item.RoadmapId,
            RoadmapNumber = item.RoadmapNumber,
            Title = item.Title,
            ItemNumber = item.ItemNumber,
            Removed = item.Removed,
        };
    }
}
