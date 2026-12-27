namespace Parley.Core;

/// <summary>
/// What became of the attempt to put a message in front of the agent it was addressed to.
/// </summary>
/// <remarks>
/// <para>
/// <b>None of these is a refusal, and that distinction is the whole reason the type exists.</b> A
/// message is stored before any of this is decided, so every member here describes the
/// <em>recipient</em> rather than the send. SPEC.md section 17 question 1 requires that whatever
/// bounds wake traffic "must not make an event undeliverable"; a surface that rendered
/// <see cref="Unreachable"/> as a failure would tell somebody their contract change had not been
/// sent when it had.
/// </para>
/// <para>
/// It exists because a sender told only that the message was stored cannot tell delivery from
/// silence: a message to an agent nobody has open would report "Sent.", which is true, and leave
/// the person believing a peer was reading it.
/// </para>
/// <para>
/// An enum rather than a sentence, deliberately. Everything crossing between agents is charged
/// against the working memory of whoever receives it, and a field that can hold a paragraph
/// eventually holds one. The wire carries the fact; the words belong to the surface that shows
/// them.
/// </para>
/// </remarks>
public enum WakeOutcome
{
    /// <summary>The recipient was not running, and its machine was asked to start it.</summary>
    Started = 0,

    /// <summary>
    /// The recipient was already attached, and was asked to take a turn.
    /// </summary>
    /// <remarks>
    /// Asking is not the same as its happening. A node gives a turn only to a resident of its own,
    /// so an agent attached through somebody's editor window is left alone — nothing can make a
    /// person's window take a turn.
    /// </remarks>
    AlreadyRunning = 1,

    /// <summary>
    /// Attention was already pending for the recipient, so nothing further was asked.
    /// </summary>
    /// <remarks>
    /// The coalescing bound, seen from the sender's side. It is not a failure and not a delay: the
    /// turn already coming will collect this message along with everything else pending, because
    /// a turn collects until nothing is waiting, and a collection that leaves some asks again (SPEC.md §5.4).
    /// One turn for sixty messages is the correct number rather than a rationed one.
    /// </remarks>
    AlreadyComing = 2,

    /// <summary>
    /// Nothing here can start the recipient: its machine has no node, or that node does not name
    /// the role among what it can launch.
    /// </summary>
    /// <remarks>
    /// Ordinary rather than an error, and the case SPEC.md section 5.5 designs for rather than
    /// around: the message waits, and is collected whenever the agent next runs for any reason.
    /// Said out loud because the alternative is a send that looks identical to one that has
    /// reached somebody.
    /// </remarks>
    Unreachable = 3,

    /// <summary>
    /// The recipient is the person (SPEC.md §12.3): they have it and will answer, here or away.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>Not <see cref="AlreadyComing"/>, though that is the nearest.</b> Nothing is coming by itself: a person has to
    /// decide, and an agent told a turn is on its way would wait for something no machine will do. And never
    /// <see cref="Unreachable"/>: no node can start the person, and an agent told "unreachable" behaves as if its
    /// question will never be read, when it waits in the person's mail for as long as it takes.
    /// </para>
    /// <para>
    /// The same whether the person is here or away. What changes with presence is only whether a surface is
    /// told something arrived, which is the ordinary notice every attached adapter gets.
    /// </para>
    /// </remarks>
    WithThePerson = 4,

    /// <summary>
    /// The recipient is running only as a process Parley did not start (SPEC.md §11.7): nobody was asked, and it reads the
    /// message when somebody prompts it.
    /// </summary>
    /// <remarks>
    /// Not <see cref="AlreadyRunning"/>: asking the node for a turn it cannot give would mark one as coming and
    /// suppress every wake after it, while the sender was told its receiver was running. Somebody opened that
    /// repository in an editor, and only they can make it read.
    /// </remarks>
    OpenOutside = 5,

    /// <summary>
    /// The recipient is stopped (SPEC.md §14): nobody was asked to start it, and the work waits in its mail until the person
    /// starts it.
    /// </summary>
    /// <remarks>
    /// Not <see cref="Unreachable"/>, which says nothing can run it now and the machine may be off: this is a decision a
    /// person made and can reverse, and the work is not lost. Not <see cref="WithThePerson"/> either, since nobody is deciding
    /// the work itself.
    /// </remarks>
    Stopped = 6,

    /// <summary>
    /// The recipient is running only as a process a node that is gone left running (SPEC.md §11.1): nobody was asked, and it
    /// is started for the message once that process has gone, unless a person ends it first, or had stopped the agent.
    /// </summary>
    /// <remarks>
    /// Not <see cref="OpenOutside"/>, which tells the sender somebody will prompt the agent in an editor. Nobody has a left
    /// process open: it finishes the turn it was on when its node went, finds its input ended and exits, and nothing could
    /// prompt it meanwhile. What the sender is owed is the start the broker asks for when it goes.
    /// </remarks>
    LeftRunning = 7,

    /// <summary>
    /// A person is moving the recipient's repository to another folder (SPEC.md §14): nobody was asked to start it, and the work
    /// waits in its mail until the move ends.
    /// </summary>
    /// <remarks>Not <see cref="Stopped"/>, which the person ends by starting it: a move ends by itself, in the new folder.</remarks>
    BeingMoved = 8,

    /// <summary>
    /// Parley is restarting and lets each agent finish first (SPEC.md §14): nobody was asked to start the recipient, and it is
    /// started for the message once Parley is back.
    /// </summary>
    /// <remarks>Not <see cref="Stopped"/>, which the person ends by starting it: this hold ends by itself, at the broker's next start.</remarks>
    Restarting = 9
}
