using System.Globalization;
using System.Text.Json;
using Parley.Core;

namespace Parley.Configuration;

/// <summary>Whether the settings a person keeps for an agent's runner hold, where the runner drops them all without a word.</summary>
/// <remarks>
/// <para>
/// Antigravity keeps a person's permission rules, and the mode an agent starts in, in one file for the whole machine. A file it
/// cannot read as JSON it ignores whole and says nothing of it to a session nobody watches, which then runs on its defaults:
/// no rules, and the mode that approves by itself where the machine has it. One whose permission rules have the wrong shape, or
/// their name another capital, loses every rule, what the person refuses too. So no agent is started on either (SPEC.md §11.6).
/// Each case here was tried on the real one, 1.6.4 on Windows.
/// </para>
/// <para>Parley reads that file and never writes it: it is the person's.</para>
/// </remarks>
public static class RunnerSettings
{
    private const string Mode = "agentMode";
    private const string Rules = "permissions";

    // One of these that is no list costs the person the other two as well.
    private static readonly string[] Lists = ["allow", "deny", "ask"];

    /// <summary>The home folder a runner started from here would look in.</summary>
    /// <returns>The folder, or null when this account has none.</returns>
    /// <remarks>The variable first, because that is what the runner is given and reads.</remarks>
    public static string? Home()
    {
        var given = Environment.GetEnvironmentVariable(OperatingSystem.IsWindows() ? "USERPROFILE" : "HOME");
        var home = string.IsNullOrWhiteSpace(given) ? Environment.GetFolderPath(Environment.SpecialFolder.UserProfile) : given;

        return string.IsNullOrWhiteSpace(home) ? null : home;
    }

    /// <summary>The file an agent's runner keeps a person's settings in, when what it holds matters to starting one.</summary>
    /// <param name="command">The agent's launch command, or null for the usual one.</param>
    /// <param name="home">The home folder, as <see cref="Home"/> gives it.</param>
    /// <returns>The file's path, or null when there is nothing to look at.</returns>
    public static string? FileOf(string? command, string? home) =>
        home is not null && AgentRunner.IsAntigravityCommand(command)
            ? Path.Combine(home, ".gemini", "antigravity-cli", "settings.json")
            : null;

    /// <summary>Reads the settings.</summary>
    /// <param name="file">The path <see cref="FileOf"/> gave.</param>
    /// <param name="command">The agent's launch command.</param>
    /// <param name="calledThere">What this machine calls the agent.</param>
    /// <returns>Why the runner would drop them, or null; and whether an agent may start in a mode that approves by itself.</returns>
    /// <remarks>
    /// No file is no fault: a runner nobody has set up runs on its defaults, which is what the person has. One that leads to
    /// another machine is not looked up, and nothing is known to be wrong with it.
    /// </remarks>
    public static (SetupProblem? Problem, bool MayApproveItself) Read(string file, string? command = null, string? calledThere = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(file);

        SetupProblem Dropped(string why) =>
            SetupProblem.Create(SetupProblemKind.RunnerSettingsUnreadable, file, why, calledThere: calledThere);

        // The command's own mode or settings go before the file's, so the file does not say how this agent starts.
        var arguments = AgentRunner.Split(command ?? string.Empty);
        var saysItself = AgentRunner.Names(arguments, "--mode") || AgentRunner.Names(arguments, "--settings");

        try
        {
            var (status, bytes) = LocalOpen.ReadJsonBytes(file);

            if (status != LocalOpenStatus.Opened)
            {
                return (null, status == LocalOpenStatus.Missing && !saysItself);
            }

            // The runner reads UTF-8 and nothing else, with or without a mark. Windows PowerShell's own > writes UTF-16.
            if (bytes is [0xFF, 0xFE, ..] or [0xFE, 0xFF, ..])
            {
                return (Dropped("it is not saved as UTF-8, and has to be"), false);
            }

            var marked = bytes is [0xEF, 0xBB, 0xBF, ..];
            using var settings = JsonDocument.Parse(bytes.AsMemory(marked ? 3 : 0));

            if (settings.RootElement.ValueKind != JsonValueKind.Object)
            {
                return (Dropped("it holds no settings"), false);
            }

            return Misshapen(settings.RootElement) is { } why
                ? (Dropped(why), false)
                : (null, !saysItself && !AsksFirst(settings.RootElement));
        }
        catch (JsonException mistake)
        {
            return (Dropped(mistake.LineNumber is { } line
                ? string.Create(CultureInfo.InvariantCulture, $"the mistake is on line {line + 1} or just before it")
                : "it holds more than 1 MiB, which is more than Parley reads"), false);
        }
        catch (InvalidOperationException)
        {
            // A name with half a character written as an escape, such as "\uD800", which the runtime refuses only once it is read.
            // Uncaught it ended the node, and every agent there, over one file any program can write.
            return (Dropped("a name in it is not valid Unicode"), false);
        }
        catch (Exception unreadable) when (unreadable is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            return (CheckoutSetup.InUse(file)
                ? SetupProblem.Create(SetupProblemKind.FileHeld, file, calledThere: calledThere)
                : Dropped(unreadable.Message), false);
        }
    }

    // Null is let through: it is no rules, as a file without them is, and nobody loses one.
    private static string? Misshapen(JsonElement settings)
    {
        // The runner tells capitals apart here, and says nothing of a name it does not know: what stands under it is lost, whether
        // or not the right name is there too.
        if (settings.EnumerateObject().Any(member =>
                member.Name != Rules && string.Equals(member.Name, Rules, StringComparison.OrdinalIgnoreCase) && !SaysNothing(member.Value)))
        {
            return $"\"{Rules}\" has to be written in small letters";
        }

        if (!settings.TryGetProperty(Rules, out var rules) || rules.ValueKind == JsonValueKind.Null)
        {
            return null;
        }

        if (rules.ValueKind != JsonValueKind.Object)
        {
            return $"\"{Rules}\" has to be a group in {{ }}";
        }

        // And here it does not: "Deny" is its deny list.
        return Lists.FirstOrDefault(name => rules.EnumerateObject().Any(member =>
                string.Equals(member.Name, name, StringComparison.OrdinalIgnoreCase) && !HoldsTexts(member.Value))) is { } wrong
            ? $"\"{wrong}\" under \"{Rules}\" has to be a list in [ ] of texts in quotes"
            : null;
    }

    private static bool SaysNothing(JsonElement rules) =>
        rules.ValueKind == JsonValueKind.Null || (rules.ValueKind == JsonValueKind.Object && !rules.EnumerateObject().Any());

    private static bool HoldsTexts(JsonElement list) =>
        list.ValueKind == JsonValueKind.Null
        || (list.ValueKind == JsonValueKind.Array && list.EnumerateArray().All(rule => rule.ValueKind == JsonValueKind.String));

    // Empty is request review, which the runner's own menu saves so. Left out, or a word it does not know, it is the mode that
    // approves by itself. Compared as it is written, because half a character in it cannot be read as text.
    private static bool AsksFirst(JsonElement settings) =>
        settings.TryGetProperty(Mode, out var mode) && mode.GetRawText() == "\"\"";
}
