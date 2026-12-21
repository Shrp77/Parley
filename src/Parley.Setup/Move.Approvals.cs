using System.Text.Json;
using System.Text.Json.Nodes;
using Parley.Configuration;

namespace Parley.Setup;

/// <summary>
/// The move's renaming of Claude Code's server approvals: an approval or a refusal recorded for an old entry
/// (<c>parley-acme</c>) becomes one for the one entry (<c>parley</c>).
/// </summary>
/// <remarks>
/// <para>
/// <b>Why the move touches a client's files at all</b> (the owner, 2026-12-01). Claude Code records which of a
/// repository's <c>.mcp.json</c> servers a person approved, by name, in <c>enabledMcpjsonServers</c>, and which they turned
/// down in <c>disabledMcpjsonServers</c>. The move renames every entry to <c>parley</c>, so without this the person would
/// be asked to approve a server they already approved, on every repository at once.
/// </para>
/// <para>
/// <b>Two places hold them</b>: the repository's own <c>.claude/settings.local.json</c>, and this folder's entry under
/// <c>projects</c> in the person's <c>~/.claude.json</c> (<c>CLAUDE_CONFIG_DIR</c>'s, when set). Both are found by
/// paths passed in, never read from the environment here, so a test never reaches the real ones.
/// </para>
/// <para>
/// <b>Only a rename, never a grant.</b> <c>parley</c> is approved only where an old name was; it is refused instead where
/// an old name was refused, which wins over an approval, because a refusal is the person saying no. Where <c>parley</c>
/// is already in either list the person has decided about it, and only the old names are taken out. Permission rules
/// (<c>permissions</c>) are what an agent may do, and are still reported and never edited.
/// </para>
/// <para>
/// <b>A file that cannot be read cleanly is not changed</b>, and the move says so: a file over the size Parley reads, one
/// that is not strict JSON, a link, or one another program holds. Unknown keys, byte-order mark and line endings are kept,
/// and the file is replaced whole, by writing a sibling and renaming it over. Claude Code rewrites <c>~/.claude.json</c>
/// while it runs, so a session open during the move can write its own copy back; the worst that does is ask the person to
/// approve <c>parley</c> again.
/// </para>
/// <para>
/// <b>A lost update, the other way round, is possible and accepted</b> (review, PR #122). Claude Code takes no lock this
/// can share, so a write it makes to <c>~/.claude.json</c> between the move reading the file and renaming the new one
/// over it, a window of a few milliseconds, is lost: the file holds the move's copy, without that write. It is recorded
/// here and in the upgrade guide rather than prevented, because nothing short of Claude Code's own cooperation could.
/// </para>
/// </remarks>
internal static partial class Move
{
    private const string Enabled = "enabledMcpjsonServers";

    private const string Disabled = "disabledMcpjsonServers";

    /// <summary>The repository's own settings file that Claude Code records approvals in.</summary>
    internal static readonly string LocalSettings = Path.Combine(".claude", "settings.local.json");

    /// <summary>One file holding a checkout's approvals, and where in it.</summary>
    /// <param name="Path">The file.</param>
    /// <param name="Shown">How to name it to the person.</param>
    /// <param name="InProjects">True when the approvals are in this folder's entry under <c>projects</c>, false when at the top.</param>
    private sealed record ApprovalFile(string Path, string Shown, bool InProjects);

    /// <summary>Where a checkout's approvals may be.</summary>
    /// <param name="workspace">The checkout.</param>
    /// <param name="clientState">The person's <c>~/.claude.json</c>, or null to look at none.</param>
    /// <returns>Each file, whether or not it is there.</returns>
    private static IEnumerable<ApprovalFile> ApprovalFiles(string workspace, string? clientState)
    {
        yield return new ApprovalFile(Path.Combine(workspace, LocalSettings), LocalSettings, InProjects: false);

        if (!string.IsNullOrWhiteSpace(clientState))
        {
            yield return new ApprovalFile(clientState, $"{Quoting.Flat(clientState)} (this folder's entry)", InProjects: true);
        }
    }

    /// <summary>What the move would do to a checkout's approvals, one line each, changing nothing.</summary>
    /// <param name="workspace">The checkout.</param>
    /// <param name="clientState">The person's <c>~/.claude.json</c>, or null.</param>
    /// <returns>Each change, or why a file is left as it is.</returns>
    internal static IReadOnlyList<string> DescribeApprovals(string workspace, string? clientState)
    {
        var lines = new List<string>();

        foreach (var file in ApprovalFiles(workspace, clientState))
        {
            string? text;

            try
            {
                var (status, read) = LocalOpen.ReadText(file.Path, json: true);

                if (status == LocalOpenStatus.Missing || string.IsNullOrWhiteSpace(read))
                {
                    continue;
                }

                text = status == LocalOpenStatus.Opened ? read : null;
            }
            catch (Exception unreadable) when (unreadable is IOException or UnauthorizedAccessException or JsonException)
            {
                text = null;
            }

            if (Approved(text, file, workspace, out var said) is not { } changed)
            {
                if (said is not null)
                {
                    lines.Add(said);
                }

                continue;
            }

            lines.AddRange(changed.Select(change => $"will edit: {file.Shown}, {change}"));
        }

        return lines;
    }

    /// <summary>Renames a checkout's approvals in each file that holds them, after its entries were renamed.</summary>
    /// <param name="workspace">The checkout.</param>
    /// <param name="clientState">The person's <c>~/.claude.json</c>, or null.</param>
    /// <param name="cancellationToken">Stops the waiting for a held file.</param>
    /// <returns>What was done, or why a file was left as it is, one line each.</returns>
    /// <remarks>
    /// After the launch file, and never a reason the move failed: the entries are moved either way, and an approval left
    /// under its old name only means the person is asked once more.
    /// </remarks>
    internal static async Task<IReadOnlyList<string>> RenameApprovalsAsync(
        string workspace, string? clientState, CancellationToken cancellationToken)
    {
        var lines = new List<string>();

        foreach (var file in ApprovalFiles(workspace, clientState))
        {
            try
            {
                using var held = await HoldAsync(file.Path, cancellationToken).ConfigureAwait(false);

                if (held is null)
                {
                    continue;
                }

                string? text;

                try
                {
                    text = await Enrolment.ReadHeldAsync(held, cancellationToken).ConfigureAwait(false);
                }
                catch (Exception unreadable) when (unreadable is InvalidDataException or JsonException)
                {
                    text = null;
                }

                if (string.IsNullOrWhiteSpace(text) && text is not null)
                {
                    continue;
                }

                if (Approved(text, file, workspace, out var said, out var root) is not { } changed)
                {
                    if (said is not null)
                    {
                        lines.Add(said);
                    }

                    continue;
                }

                var written = root!.ToJsonString(Written);

                if (text!.EndsWith('\n'))
                {
                    written += "\n";
                }

                ReplaceWhole(held, file.Path, Shaped(written, text), Enrolment.HeldHasByteOrderMark(held));
                lines.AddRange(changed.Select(change => $"edited: {file.Shown}, {change}"));
            }
            catch (Exception failed)
                when (failed is IOException or UnauthorizedAccessException or InvalidDataException or JsonException)
            {
                lines.Add(LeftAlone(file, OneSentence(failed.Message)));
            }
        }

        return lines;
    }

    /// <inheritdoc cref="Approved(string?, ApprovalFile, string, out string?, out JsonObject?)"/>
    private static IReadOnlyList<string>? Approved(string? text, ApprovalFile file, string workspace, out string? said) =>
        Approved(text, file, workspace, out said, out _);

    /// <summary>Renames the approvals one file holds for a checkout, in memory.</summary>
    /// <param name="text">The file's text, or null when it could not be read.</param>
    /// <param name="file">Which file, and where in it.</param>
    /// <param name="workspace">The checkout.</param>
    /// <param name="said">Why it is left as it is, or null when there is nothing to say.</param>
    /// <param name="root">The file with the change made, when there is one.</param>
    /// <returns>Each change, or null when there is none.</returns>
    private static IReadOnlyList<string>? Approved(
        string? text, ApprovalFile file, string workspace, out string? said, out JsonObject? root)
    {
        said = null;
        root = null;

        if (text is null)
        {
            said = LeftAlone(file, "it could not be read.");

            return null;
        }

        try
        {
            root = StrictJson.Parse(text) as JsonObject;
        }
        catch (JsonException)
        {
            root = null;
        }

        if (root is null)
        {
            said = LeftAlone(file, "it is not a JSON object Parley can read cleanly.");

            return null;
        }

        JsonObject? holder = root;

        if (file.InProjects)
        {
            holder = null;

            if (root["projects"] is JsonObject projects)
            {
                var matches = projects.Where(pair => LocalFolder.Same(pair.Key, workspace)).ToList();

                if (matches.Count > 1)
                {
                    said = LeftAlone(file, "it has more than one entry for this folder.");

                    return null;
                }

                holder = matches.Count == 1 ? matches[0].Value as JsonObject : null;
            }
        }

        if (holder is null)
        {
            return null;
        }

        if ((holder[Enabled] is not null and not JsonArray) || (holder[Disabled] is not null and not JsonArray))
        {
            said = LeftAlone(file, $"its {Enabled} or {Disabled} is not a list.");

            return null;
        }

        var changes = RenameApprovals(holder);

        return changes.Count == 0 ? null : changes;
    }

    /// <summary>Said of a folder where the person had turned Parley down, so it stays turned down.</summary>
    private const string StillTurnedDown = "still turned down";

    /// <summary>Whether what was done to approvals leaves Claude Code refusing Parley in that folder.</summary>
    /// <param name="approvals">What <see cref="RenameApprovalsAsync"/> said.</param>
    /// <returns>True when starting the agent would start it without Parley.</returns>
    internal static bool TurnedDown(IReadOnlyList<string> approvals) =>
        approvals.Any(line => line.Contains(StillTurnedDown, StringComparison.Ordinal));

    /// <summary>Renames old entries' approvals and refusals in one object that holds both lists.</summary>
    /// <param name="holder">The object, changed in place.</param>
    /// <returns>Each change, in words, empty when there was none.</returns>
    internal static IReadOnlyList<string> RenameApprovals(JsonObject holder)
    {
        ArgumentNullException.ThrowIfNull(holder);

        var enabled = holder[Enabled] as JsonArray;
        var disabled = holder[Disabled] as JsonArray;
        var wasEnabled = TakeOld(enabled);
        var wasDisabled = TakeOld(disabled);

        if (wasEnabled.Count == 0 && wasDisabled.Count == 0)
        {
            return [];
        }

        var decided = Holds(enabled, LaunchConfiguration.EntryKey) || Holds(disabled, LaunchConfiguration.EntryKey);
        var changes = new List<string>();

        // A refusal wins: an old name turned down means the person said no to Parley in this folder.
        if (!decided && wasDisabled.Count > 0)
        {
            disabled!.Add(LaunchConfiguration.EntryKey);
        }
        else if (!decided && wasEnabled.Count > 0)
        {
            enabled!.Add(LaunchConfiguration.EntryKey);
        }

        if (wasEnabled.Count > 0)
        {
            changes.Add(
                $"{Enabled}: {Names(wasEnabled)} -> "
                + (!decided && wasDisabled.Count == 0 ? LaunchConfiguration.EntryKey : "taken out"));
        }

        if (wasDisabled.Count > 0)
        {
            changes.Add(
                $"{Disabled}: {Names(wasDisabled)} -> "
                + (decided ? "taken out" : $"{LaunchConfiguration.EntryKey}, {StillTurnedDown}"));
        }

        if (decided)
        {
            changes.Add($"{LaunchConfiguration.EntryKey} is left as you set it");
        }

        return changes;
    }

    /// <summary>Takes every old entry's name out of a list.</summary>
    /// <param name="list">The list, or null.</param>
    /// <returns>The names taken out, in the list's order.</returns>
    private static List<string> TakeOld(JsonArray? list)
    {
        var taken = new List<string>();

        if (list is null)
        {
            return taken;
        }

        for (var at = list.Count - 1; at >= 0; at--)
        {
            if (list[at] is JsonValue value && value.TryGetValue<string>(out var name)
                && LaunchConfiguration.ProjectOfOldKey(name) is not null)
            {
                taken.Insert(0, name);
                list.RemoveAt(at);
            }
        }

        return taken;
    }

    private static bool Holds(JsonArray? list, string name) =>
        list is not null
        && list.Any(item => item is JsonValue value && value.TryGetValue<string>(out var held)
            && string.Equals(held, name, StringComparison.Ordinal));

    private static string Names(IEnumerable<string> names) => string.Join(", ", names.Select(Quoting.Flat));

    private static string LeftAlone(ApprovalFile file, string why) =>
        $"left as it is: {file.Shown}, because {why.TrimEnd('.')}. Approve the {LaunchConfiguration.EntryKey} server "
        + "there yourself if Claude Code asks";
}
