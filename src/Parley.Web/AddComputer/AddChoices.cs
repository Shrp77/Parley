using System.Text.RegularExpressions;
using Parley.Setup;

namespace Parley.Web.AddComputer;

/// <summary>The system of a computer.</summary>
public enum ComputerSystem
{
    /// <summary>Windows.</summary>
    Windows,

    /// <summary>macOS.</summary>
    Mac,

    /// <summary>Linux.</summary>
    Linux,
}

/// <summary>What the person has chosen on the page for adding a computer, all of it read from the address (feature 083).</summary>
/// <remarks>
/// <b>Every value is checked here, once, because most of them go into a command that a person then pastes</b>, and a link can be written by
/// anybody. One that is not taken is left out, and <see cref="Step"/> is then the step that asks for it. Nothing else reads the query.
/// </remarks>
public sealed partial record AddChoices
{
    /// <summary>The first step with the kind of computer and the projects.</summary>
    public const int Choose = 1;

    /// <summary>The step for the agent types.</summary>
    public const int Types = 2;

    /// <summary>The step that turns SSH on.</summary>
    public const int Prepare = 3;

    /// <summary>The step that installs Parley.</summary>
    public const int Install = 4;

    /// <summary>The step that connects.</summary>
    public const int Connect = 5;

    /// <summary>The step for Antigravity's settings, only when that is chosen.</summary>
    public const int SetUp = 6;

    /// <summary>The last step.</summary>
    public const int AddAgent = 7;

    /// <summary>The field that names a project. Not <c>project</c>, by which the frame knows the one that a page is in.</summary>
    public const string ProjectField = "into";

    private const int LongestTyped = 1000;

    private AddChoices()
    {
    }

    /// <summary>The step to show.</summary>
    public int Step { get; private init; } = Choose;

    /// <summary>Why it is not the step that was asked for, or what in it can't be used; or null.</summary>
    public string? Problem { get; private init; }

    /// <summary>The new computer's system.</summary>
    public ComputerSystem System { get; private init; }

    /// <summary>The projects to give the lines for.</summary>
    public IReadOnlyList<string> Projects { get; private init; } = [];

    /// <summary>The computers that were connected when the person began.</summary>
    public IReadOnlyList<string> Had { get; private init; } = [];

    /// <summary>The computers that Parley knew then and did not reach. One that wakes is not the new one.</summary>
    public IReadOnlyList<string> Away { get; private init; } = [];

    /// <summary>The projects that did not answer then, so that nothing is known of their computers.</summary>
    public IReadOnlyList<string> Missed { get; private init; } = [];

    /// <summary>The agent types, in the order they are offered.</summary>
    public IReadOnlyList<AgentType> Agents { get; private init; } = [];

    /// <summary>The account on this computer that the new one signs in to, or empty when it is not one SSH takes.</summary>
    public string Account { get; private init; } = string.Empty;

    /// <summary>The name of this computer on the network.</summary>
    public string Host { get; private init; } = string.Empty;

    /// <summary>What is in the two fields: what the person typed, also where it can't be used.</summary>
    public (string Account, string Host) Typed { get; private init; }

    /// <summary>Whether the two fields are open.</summary>
    public bool Change { get; private init; }

    /// <summary>The folder of the repository on the new computer, or null.</summary>
    public string? Folder { get; private init; }

    /// <summary>What was typed for it.</summary>
    public string FolderTyped { get; private init; } = string.Empty;

    /// <summary>Why the folder can't be used, or null.</summary>
    public string? FolderProblem { get; private init; }

    /// <summary>What the repository is made with.</summary>
    public IReadOnlyList<BuildTool> Tools { get; private init; } = [];

    /// <summary>Other commands, each of which can go into a rule.</summary>
    public IReadOnlyList<string> Other { get; private init; } = [];

    /// <summary>What was typed for them.</summary>
    public string OtherTyped { get; private init; } = string.Empty;

    /// <summary>Why they can't be used, or null.</summary>
    public string? OtherProblem { get; private init; }

    /// <summary>The type of the agent that the last step adds.</summary>
    public AgentType Use { get; init; } = AgentType.Claude;

    /// <summary>A computer that is connected, and gets one more agent; or null.</summary>
    public string? Again { get; init; }

    /// <summary>Whether two minutes have passed.</summary>
    public bool Late { get; private init; }

    /// <summary>Whether Antigravity is among the types, which takes a step more.</summary>
    public bool Seven => Agents.Contains(AgentType.Antigravity);

    /// <summary>Whether the address gives another account or name than this computer has. Somebody else may have written it.</summary>
    public bool Changed { get; private init; }

    /// <summary>Whether the rule for commands can be written for the new computer.</summary>
    /// <remarks>Google says that rules match in another way on macOS and Linux, and none was tried there.</remarks>
    public bool CommandRules => System == ComputerSystem.Windows;

    /// <summary>Reads the address.</summary>
    /// <param name="query">What is in it.</param>
    /// <param name="projects">The projects this console serves.</param>
    /// <param name="here">This computer.</param>
    /// <param name="reached">What the projects say of their computers now.</param>
    /// <returns>The choices.</returns>
    public static AddChoices Read(IQueryCollection query, IReadOnlyCollection<string> projects, ThisComputer here, Reached reached)
    {
        ArgumentNullException.ThrowIfNull(query);
        ArgumentNullException.ThrowIfNull(projects);
        ArgumentNullException.ThrowIfNull(here);
        ArgumentNullException.ThrowIfNull(reached);

        var step = int.TryParse(query["step"], out var asked) && asked is >= Choose and <= AddAgent ? asked : Choose;
        ComputerSystem? system = (string?)query["os"] switch { "windows" => ComputerSystem.Windows, "mac" => ComputerSystem.Mac, "linux" => ComputerSystem.Linux, _ => null };
        List<string> chosen = [.. projects.Where(project => query[ProjectField].Contains(project, StringComparer.Ordinal))];
        List<AgentType> agents = [.. AgentType.All.Where(type => query["agent"].Contains(type.Key, StringComparer.Ordinal))];
        List<BuildTool> tools = [.. AntigravityRules.Tools.Where(tool => query["tool"].Contains(tool.Key, StringComparer.Ordinal))];
        var (account, host) = (Short(query["account"]), Short(query["host"]));
        (account, host) = (account.Length > 0 ? account : here.Account, host.Length > 0 ? host : here.Host);
        var changed = account != here.Account || !string.Equals(host, here.Host, StringComparison.OrdinalIgnoreCase);
        var named = Connections.TryReadTarget($"{account}@{host}", out var readAccount, out var readHost) && readAccount == account && readHost == host;
        // Never this computer: the steps would then say to type here what is for the other one.
        var again = GivenAccess.IsComputer(query["again"]) && !string.Equals(query["again"], here.Name, StringComparison.OrdinalIgnoreCase) ? (string?)query["again"] : null;

        // A link without these was not made by step 1. Whoever is here already is then not the new one.
        var began = query.ContainsKey("had");
        var had = began ? Computers(query["had"]) : Computers([.. reached.Connected.Select(computer => computer.Name), here.Name]);

        string? problem = null;

        // The first step that lacks something is the one to show.
        if (step > Choose && (system is null || chosen.Count == 0))
        {
            (step, problem) = (Choose, system is null ? "Choose what kind of computer the new one is." : "Choose at least one project.");
        }
        else if (step > Types && agents.Count == 0)
        {
            (step, problem) = (Types, "Choose at least one agent type.");
        }
        else if (step >= Connect && !named)
        {
            (step, problem) = (Connect, BadName);
        }
        else if (step == SetUp && !agents.Contains(AgentType.Antigravity))
        {
            step = AddAgent;
        }

        if (step == Choose && chosen.Count == 0 && projects.Count == 1 && problem is null)
        {
            chosen = [.. projects];
        }

        if (step <= Types && agents.Count == 0 && problem is null)
        {
            agents = [AgentType.Claude];
        }

        var folderTyped = Short(query["folder"]);
        var folder = ReadFolder(folderTyped, system ?? ComputerSystem.Windows, out var folderProblem);
        var typed = query["other"].ToString();
        typed = typed.Length > LongestTyped ? typed[..LongestTyped] : typed;
        _ = AntigravityRules.TryRead(typed, out var other, out var otherProblem);

        return new AddChoices
        {
            Step = step,
            Problem = problem,
            System = system ?? ComputerSystem.Windows,
            Projects = chosen,
            Had = had,
            Away = [.. Computers(began ? query["away"] : [.. reached.Away]).Except(had, StringComparer.OrdinalIgnoreCase)],
            Missed = [.. projects.Where(project => began ? query["missed"].Contains(project, StringComparer.Ordinal) : reached.Unread.Contains(project, StringComparer.Ordinal))],
            Agents = agents,
            Account = named ? account : string.Empty,
            Host = named ? host : string.Empty,
            Typed = (account, host),
            Changed = named && changed,
            Change = query["change"] == "1" || !named,
            Folder = folder,
            FolderTyped = folderTyped,
            FolderProblem = folderProblem,
            Tools = tools,
            Other = other,
            OtherTyped = typed,
            OtherProblem = otherProblem,
            Use = agents.FirstOrDefault(type => type.Key == query["use"]) ?? (agents.Count > 0 ? agents[0] : AgentType.Claude),
            Again = again,
            Late = query["late"] == "1",
        };
    }

    /// <summary>Whether a computer that is connected now was not when the person began.</summary>
    /// <param name="computer">The computer.</param>
    /// <returns>True for the new one, for one that woke meanwhile, and for one that nothing was known of.</returns>
    public bool Came(ComputerThere computer)
    {
        ArgumentNullException.ThrowIfNull(computer);

        return !Had.Contains(computer.Name, StringComparer.OrdinalIgnoreCase);
    }

    /// <summary>Whether a computer that came may be one the person had before.</summary>
    /// <param name="computer">The computer.</param>
    /// <returns>True when Parley knew it, or could not know.</returns>
    public bool MayBeOld(ComputerThere computer)
    {
        ArgumentNullException.ThrowIfNull(computer);

        return Away.Contains(computer.Name, StringComparer.OrdinalIgnoreCase) || computer.Agents.All(there => Missed.Contains(there.Project, StringComparer.Ordinal));
    }

    /// <summary>The address of a step with what is chosen now.</summary>
    /// <param name="step">The step.</param>
    /// <param name="also">Fields to add.</param>
    /// <returns>The address, from the root.</returns>
    public string Address(int step, params (string Name, string Value)[] also)
    {
        ArgumentNullException.ThrowIfNull(also);

        return Path + string.Concat(Fields(step, [.. also.Select(field => field.Name)]).Concat(also)
            .Select((field, at) => $"{(at == 0 ? '?' : '&')}{field.Name}={Uri.EscapeDataString(field.Value)}"));
    }

    /// <summary>Where the page is.</summary>
    public const string Path = "/Computers/Add";

    /// <summary>Everything chosen, as fields of the address: for a link, and for the hidden fields of a form.</summary>
    /// <param name="step">The step to go to.</param>
    /// <param name="without">The names that the form asks for itself.</param>
    /// <returns>The fields.</returns>
    public IEnumerable<(string Name, string Value)> Fields(int step, params string[] without)
    {
        IEnumerable<(string Name, string Value)> all =
        [
            ("step", $"{step}"),
            ("os", System.ToString().ToLowerInvariant()),
            .. Projects.Select(project => (ProjectField, project)),
            .. Had.Count == 0 ? [("had", string.Empty)] : Had.Select(name => ("had", name)),
            .. Away.Select(name => ("away", name)),
            .. Missed.Select(project => ("missed", project)),
            .. Agents.Select(type => ("agent", type.Key)),
            .. Changed ? [("account", Account), ("host", Host)] : Array.Empty<(string, string)>(),
            .. Folder is { } folder ? [("folder", folder)] : Array.Empty<(string, string)>(),
            .. Tools.Select(tool => ("tool", tool.Key)),
            .. Other.Count > 0 ? [("other", string.Join('\n', Other))] : Array.Empty<(string, string)>(),
            .. Agents.Count > 1 ? [("use", Use.Key)] : Array.Empty<(string, string)>(),
            .. Again is { } again ? [("again", again)] : Array.Empty<(string, string)>(),
        ];

        return all.Where(field => !without.Contains(field.Name, StringComparer.Ordinal));
    }

    /// <summary>What is said of an account or a name that SSH would not take.</summary>
    public const string BadName = "One of these two can’t go into the command. Give the account as you sign in with it, and the computer’s name or its number. Neither begins with a hyphen.";

    private const string WholeFolder = "Give the folder of one repository. The agent may change every file in it.";

    private const string SystemFolder = "This folder holds settings or programs. Give the folder of one repository, somewhere else.";

    private static IReadOnlyList<string> Computers(IEnumerable<string?> names) =>
        [.. names.OfType<string>().Where(GivenAccess.IsComputer).Distinct(StringComparer.OrdinalIgnoreCase).Take(100)];

    private static string Short(string? value) => value?.Trim() is { Length: <= LongestTyped } said ? said : string.Empty;

    private static string? ReadFolder(string typed, ComputerSystem system, out string? problem)
    {
        problem = null;

        if (typed.Length == 0)
        {
            return null;
        }

        var windows = system == ComputerSystem.Windows;
        var folder = windows ? typed.Replace('/', '\\') : typed;
        folder = folder.TrimEnd(windows ? '\\' : '/');

        if (folder.Length == 0 || (windows && Drive().IsMatch(folder)) || (windows ? WindowsHome() : UnixHome()).IsMatch(folder))
        {
            problem = WholeFolder;

            return null;
        }

        if ((windows ? WindowsSystem() : UnixSystem()).IsMatch(folder))
        {
            problem = SystemFolder;

            return null;
        }

        // Windows leaves out the dots and spaces at the end of a name, so that one of dots alone is the folder above it.
        if (!(windows ? WindowsFolder() : UnixFolder()).IsMatch(folder)
            || folder.Split(windows ? '\\' : '/').Any(part => part is "." or ".." || (windows && part.Length > 0 && part[^1] is '.' or ' ')))
        {
            problem = $"Give the full path, such as {(windows ? @"C:\src\orders" : system == ComputerSystem.Mac ? "/Users/you/src/orders" : "/home/you/src/orders")}, without quotes or brackets.";

            return null;
        }

        if (windows && folder.Split('\\').Any(part => ShortName().IsMatch(part)))
        {
            problem = "This looks like one of Windows’ short names, which can stand for another folder. Give the folder’s full name.";

            return null;
        }

        return folder;
    }

    // Names with letters of any language, spaces and a few signs. No quote, bracket, star or control sign: the path goes into a rule. Nor a
    // letter or mark that is drawn as nothing, so that the folder is the one that is seen.
    private const string FolderName = @"[\p{L}\p{M}\p{Nd}._+@&#,~=! \--[\u034F\u115F\u1160\u17B4\u17B5\u180B-\u180F\u3164\uFE00-\uFE0F\uFFA0]]{1,255}";

    [GeneratedRegex(@"\A[A-Za-z]:(?:\\" + FolderName + @"){1,40}\z", RegexOptions.CultureInvariant)]
    private static partial Regex WindowsFolder();

    [GeneratedRegex(@"\A(?:/" + FolderName + @"){1,40}\z", RegexOptions.CultureInvariant)]
    private static partial Regex UnixFolder();

    [GeneratedRegex(@"~[0-9]+(?:\.[^.]*)?\z", RegexOptions.CultureInvariant)]
    private static partial Regex ShortName();

    [GeneratedRegex(@"\A[A-Za-z]:\z", RegexOptions.CultureInvariant)]
    private static partial Regex Drive();

    [GeneratedRegex(@"\A[A-Za-z]:\\+(?:Windows|Users(?:\\+[^\\]*)?)\z", RegexOptions.CultureInvariant | RegexOptions.IgnoreCase)]
    private static partial Regex WindowsHome();

    // The folders of the system, and all in them: no repository is there, and what is changed there changes the computer. So it is with the
    // folders beginning with a dot in somebody's own, such as .ssh, and with those that programs keep there. A Mac does not tell large letters from small ones.
    [GeneratedRegex(@"\A[A-Za-z]:\\+(?:(?:Windows|Program Files(?: \(x86\))?|ProgramData)(?:\\|\z)|Users\\+[^\\]+\\+(?:\.|AppData(?:\\|\z)))", RegexOptions.CultureInvariant | RegexOptions.IgnoreCase)]
    private static partial Regex WindowsSystem();

    [GeneratedRegex(@"\A/+(?:(?:etc|private/+etc|bin|sbin|lib|lib64|boot|dev|proc|sys|System|Library(?!/+WebServer/+Documents/)|Applications/+[^/]*\.app)(?:/|\z)|(?:usr(?:/+(?:bin|sbin|lib|lib64))?|private|var|opt|mnt/+[A-Za-z]|var/+root|Applications(?:/+[^/]*)?)\z|mnt/+[A-Za-z]/+(?:Windows|Program Files(?: \(x86\))?|ProgramData)(?:/|\z)|(?:root|(?:mnt/+[A-Za-z]/+|var/+)?(?:home|Users)/+[^/]+)/+\.|(?:mnt/+[A-Za-z]/+)?Users/+[^/]+/+(?:Library|AppData)(?:/|\z))", RegexOptions.CultureInvariant | RegexOptions.IgnoreCase)]
    private static partial Regex UnixSystem();

    [GeneratedRegex(@"\A/+(?:root|(?:(?:var/+)?home|Users|mnt/+[A-Za-z]/+Users)(?:/+[^/]*)?)\z", RegexOptions.CultureInvariant | RegexOptions.IgnoreCase)]
    private static partial Regex UnixHome();
}
