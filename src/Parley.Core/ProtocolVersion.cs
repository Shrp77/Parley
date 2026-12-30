namespace Parley.Core;

/// <summary>
/// Which version of the Parley protocol this implementation speaks.
/// </summary>
/// <remarks>
/// <para>
/// Not the version of these packages. SPEC.md is what another implementation builds against, so a fix
/// to the operator's command-line tool ships a new package and must not suggest that the wire contract
/// moved. Three numbers, three lifetimes: the package version in <c>Directory.Build.props</c>, this, and
/// the storage schema's own in <c>user_version</c>.
/// </para>
/// <para>
/// Major and minor only, because a protocol has no patch level: a change is either visible to something
/// on the other side of the boundary or it is not a protocol change at all. While the major is zero the
/// minor carries breaking changes.
/// </para>
/// <para>
/// A person's line to an agent is a Request, and the agent replying names, in <c>settles</c>, its own
/// questions to the person that the words settled; the broker closes them as <c>settled</c>. A Request
/// carries one ask and its conversation, and a Result answers the exchange whole under the item
/// <c>request</c>. Files cross between repositories through the broker, which computes each file's
/// SHA-256; what crosses about a file is a bounded name and a hash, never its contents in a model's
/// context, and a placed file is never changed: a new version is a new name. An agent may propose a
/// roadmap, which only a person confirms, edits or declines; it opens no exchange, and the agent is told
/// only what became of its proposal. A person may stop or restart an agent its node started, which the
/// node does once the agent's turn is over. A node reports how many background tasks an agent has running,
/// and a turn the agent begins on its own when one finishes. A person may end a process a node that is gone left
/// running, which no node now holds; the adapter says which process hosts it, and a node ends it after checking it is the
/// agent's own kind. A node lists each background task by its runner's id and label, and an agent may give a task of its
/// own a name, a description and a link, which only the person sees. The broker never asks a node to restart an agent
/// for its ownership line: a line accepted reaches peers when the agent's adapter next attaches.
/// The answer to how much is waiting also counts the open exchanges whose next word is the agent's, so a session
/// about to end its turn can be told it still owes one, and the notices of exchanges of the agent's that the person
/// moved, so a collection across projects can say how many wait in a project it did not drain.
/// A Result may hand the person things to do, one line each, and the broker opens each as its own exchange from the
/// agent to the person. A node says when an agent's runner cannot take turns at all, why, and when it can again, which only
/// the person sees. It says too when an agent's checkout is not set up, so its tools would have no name, and the answer to a
/// person's start carries that reason. It says where each of its agents is and whether it has a process of it, so a person who
/// moves an agent's repository is told when the folder is free, and the move ends when the agent is found in another folder.
/// An agent whose own Request the person replied on may close it with a closing note, a Clarify that sets
/// <c>accept_reply</c>; the exchange ends <c>accepted</c> and nothing goes back to the person. One that waits on them
/// it may take back with a Clarify that sets <c>withdraw</c> and says why; the exchange ends <c>withdrawn</c>. An agent
/// handed a message, or handing the person something, is shown its own Requests still waiting on them in that conversation.
/// A collection names every exchange its caller has collected and still owes the next word on, even when it carries no message.
/// A Result may say its to-dos come in order: the broker opens the first, holds the rest under it, and opens each when the one
/// before it is done; an agent whose step ended another way is told which were not handed over.
/// A listing of conversations says who is at work on each and whether it waits on the person, and may be asked for only those being
/// worked on. Archiving takes several conversations or every closed one, leaves those an agent is at work on and says which. A node
/// says when no turn is still to read what an agent's background work came to.
/// A question whether a heavy command may start says when a sub-agent asks, which never takes the place kept for its agent, and what kind of command it is.
/// A person may ask how a machine's memory stands, and have it forget what it learnt of a kind of command.
/// A person may find an exchange by its number, or conversations and messages by words.
/// A node says when the settings a person keeps for an agent's runner cannot be read, which the runner would drop.
/// </para>
/// <para>
/// Kept here rather than read from the document at run time, so an implementation that ships without
/// SPEC.md beside it can still say what it speaks. A test binds the two.
/// </para>
/// </remarks>
public static class ProtocolVersion
{
    /// <summary>The protocol version, as SPEC.md declares it.</summary>
    public const string Current = "0.42";
}
