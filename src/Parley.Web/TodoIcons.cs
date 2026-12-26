using Parley.Client.Rendering;

namespace Parley.Web;

/// <summary>The outlines a to-do's buttons and its ended state draw (SPEC.md §5.3), as SVG path data.</summary>
/// <remarks>
/// SVG for the reason <see cref="FileIcons"/> gives: the icon font carries only the icons it already used. Material Symbols'
/// outlines, on a 960 unit grid whose top is -960, the ones the approved mockups used (exchange #251).
/// </remarks>
public static class TodoIcons
{
    /// <summary>A tick: Mark done.</summary>
    public const string Check = "M382-240 154-468l57-57 171 171 367-367 57 57-424 424Z";

    /// <summary>A circle with a tick: done.</summary>
    public const string Done = "m424-296 282-282-56-56-226 226-114-114-56 56 170 170Zm56 216q-83 0-156-31.5T197-197q-54-54-85.5-127T80-480q0-83 31.5-156T197-763q54-54 127-85.5T480-880q83 0 156 31.5T763-763q54 54 85.5 127T880-480q0 83-31.5 156T763-197q-54 54-127 85.5T480-80Zm0-80q134 0 227-93t93-227q0-134-93-227t-227-93q-134 0-227 93t-93 227q0 134 93 227t227 93Zm0-320Z";

    /// <summary>A circle with a bar: Close, and closed.</summary>
    public const string Closed = "M280-440h400v-80H280v80ZM480-80q-83 0-156-31.5T197-197q-54-54-85.5-127T80-480q0-83 31.5-156T197-763q54-54 127-85.5T480-880q83 0 156 31.5T763-763q54 54 85.5 127T880-480q0 83-31.5 156T763-197q-54 54-127 85.5T480-80Zm0-80q134 0 227-93t93-227q0-134-93-227t-227-93q-134 0-227 93t-93 227q0 134 93 227t227 93Zm0-320Z";

    /// <summary>A padlock: closed with the conversation.</summary>
    public const string Lock = "M240-80q-33 0-56.5-23.5T160-160v-400q0-33 23.5-56.5T240-640h40v-80q0-83 58.5-141.5T480-920q83 0 141.5 58.5T680-720v80h40q33 0 56.5 23.5T800-560v400q0 33-23.5 56.5T720-80H240Zm0-80h480v-400H240v400Zm240-120q33 0 56.5-23.5T560-360q0-33-23.5-56.5T480-440q-33 0-56.5 23.5T400-360q0 33 23.5 56.5T480-280ZM360-640h240v-80q0-50-35-85t-85-35q-50 0-85 35t-35 85v80ZM240-160v-400 400Z";

    /// <summary>A circle with an i: settled, answered, acknowledged, or anything else.</summary>
    public const string Info = "M480-80q-83 0-156-31.5T197-197q-54-54-85.5-127T80-480q0-83 31.5-156T197-763q54-54 127-85.5T480-880q83 0 156 31.5T763-763q54 54 85.5 127T880-480q0 83-31.5 156T763-197q-54 54-127 85.5T480-80Zm0-80q134 0 227-93t93-227q0-134-93-227t-227-93q-134 0-227 93t-93 227q0 134 93 227t227 93Zm-40-160h80v-160h-80v160Zm0-240h80v-80h-80v80Z";

    /// <summary>An arrow turning back: withdrawn by the agent that asked (SPEC.md §5.6).</summary>
    public const string Undo = "M280-200v-80h284q63 0 109.5-40T720-420q0-60-46.5-100T564-560H312l104 104-56 56-200-200 200-200 56 56-104 104h252q97 0 166.5 63T800-420q0 94-69.5 157T564-200H280Z";

    /// <summary>The outline for how a to-do ended.</summary>
    /// <param name="kind">How it ended.</param>
    /// <returns>The path data.</returns>
    public static string For(TodoEndKind kind) => kind switch
    {
        TodoEndKind.Done or TodoEndKind.Accepted => Done,
        TodoEndKind.Closed => Closed,
        TodoEndKind.ClosedWithConversation => Lock,
        TodoEndKind.Withdrawn => Undo,
        _ => Info,
    };
}
