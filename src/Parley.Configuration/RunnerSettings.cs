using System.Globalization;
using System.Text.Json;
using Parley.Core;

namespace Parley.Configuration;

/// <summary>Whether the settings a person keeps for an agent's runner hold, where the runner drops them all without a word.</summary>
/// <remarks>
/// <para>
/// Antigravity keeps a person's permission rules, and the mode an agent starts in, in one file for the whole machine. A file it
/// cannot read as JSON it ignores whole and says nothing of it to a session nobody watches, which then runs on its defaults:
/// no rules, and the mode that approves by itself where the machine has it. One whose permission rules have the wrong shape loses
/// every rule, what the person refuses too. So no agent is started on either (SPEC.md §11.6).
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
            var (status, text) = LocalOpen.ReadText(file, json: true);

            if (status != LocalOpenStatus.Opened)
            {
                return (null, status == LocalOpenStatus.Missing && !saysItself);
            }

            using var settings = JsonDocument.Parse(text!);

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
                : "it is not written as JSON"), false);
        }
        catch (InvalidOperationException)
        {
            // Half a character written as an escape, such as "\uD800", which the runtime refuses only once it is read. Uncaught it ended
            // the node, and every agent there, over one file any program can write.
            return (Dropped("a name or text in it is not valid Unicode"), false);
        }
        catch (Exception unreadable) when (unreadable is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            return (CheckoutSetup.InUse(file)
                ? SetupProblem.Create(SetupProblemKind.FileHeld, file, calledThere: calledThere)
                : Dropped(unreadable.Message), false);
        }
    }

    // Null is let through: what the runner makes of it is not known, and a file held for no reason stops work.
    private static string? Misshapen(JsonElement settings)
    {
        if (!settings.TryGetProperty(Rules, out var rules) || rules.ValueKind == JsonValueKind.Null)
        {
            return null;
        }

        if (rules.ValueKind != JsonValueKind.Object)
        {
            return $"\"{Rules}\" has to be a group in {{ }}";
        }

        return Lists.FirstOrDefault(name =>
            rules.TryGetProperty(name, out var list) && list.ValueKind is not (JsonValueKind.Array or JsonValueKind.Null)) is { } wrong
            ? $"\"{wrong}\" under \"{Rules}\" has to be a list in [ ]"
            : null;
    }

    // Empty is request review, which the runner's own menu saves so. Left out, it is the mode that approves by itself.
    private static bool AsksFirst(JsonElement settings) =>
        settings.TryGetProperty(Mode, out var mode) && mode.ValueKind == JsonValueKind.String && mode.GetString() is { Length: 0 };
}
