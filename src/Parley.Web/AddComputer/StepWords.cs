using Parley.Core;
using Parley.Setup;

namespace Parley.Web.AddComputer;

/// <summary>What each step of adding a computer says, for what was chosen (feature 083). The page and the file of steps both take it from here.</summary>
/// <param name="choices">What was chosen.</param>
/// <param name="here">This computer.</param>
/// <param name="version">This Parley's version.</param>
public sealed class StepWords(AddChoices choices, ThisComputer here, string version)
{
    /// <summary>The name an example gives the new computer, which has none yet.</summary>
    private const string Example = "laptop";

    private const string Elevated = "Terminal (Admin)";

    /// <summary>The steps by name, and where each is done. Six of them without Antigravity.</summary>
    public IReadOnlyList<(int Step, string Name, string Where)> All =>
    [
        (AddChoices.Choose, "Choose", "here"),
        (AddChoices.Types, "Agent type", "here"),
        (AddChoices.Prepare, $"Prepare {here.Name}", $"on {here.Name}"),
        (AddChoices.Install, "Install Parley", "on the new computer"),
        (AddChoices.Connect, "Connect", "on the new computer"),
        .. choices.Seven ? [(AddChoices.SetUp, "Set up Antigravity", "on the new computer")] : Array.Empty<(int, string, string)>(),
        (AddChoices.AddAgent, "Add an agent", "on the new computer"),
    ];

    /// <summary>The program commands are pasted in on the new computer.</summary>
    public string Program => choices.System == ComputerSystem.Windows ? "PowerShell" : "Terminal";

    /// <summary>The new computer's system, by name.</summary>
    public string SystemName => choices.System switch { ComputerSystem.Windows => "Windows", ComputerSystem.Mac => "Mac", _ => "Linux" };

    /// <summary>The program for a command on this computer that changes who may sign in.</summary>
    private string ProgramHere => here.KeysNeedAdministrator ? Elevated : here.System == ComputerSystem.Windows ? "PowerShell" : "Terminal";

    /// <summary>The folder before a tool's name on this computer: a terminal on Linux or a Mac may not know the one of .NET's tools, and nothing here has the person see to that.</summary>
    private string ToolsHere => here.System == ComputerSystem.Windows ? string.Empty : "~/.dotnet/tools/";

    /// <summary>The program that step 3 opens.</summary>
    public string ProgramToPrepare => here.System == ComputerSystem.Windows ? Elevated : "Terminal";

    /// <summary>The step after another.</summary>
    /// <param name="step">The step.</param>
    /// <returns>Its number and name.</returns>
    public (int Step, string Name, string Where) After(int step) => All.First(one => one.Step > step);

    /// <summary>The step before another.</summary>
    /// <param name="step">The step.</param>
    /// <returns>Its number and name.</returns>
    public (int Step, string Name, string Where) Before(int step) => All.Last(one => one.Step < step);

    /// <summary>The place of a step among those that are shown.</summary>
    /// <param name="step">The step.</param>
    /// <returns>The number the person sees.</returns>
    public int Shown(int step) => All.Count(one => one.Step <= step);

    /// <summary>Step 3: SSH on this computer.</summary>
    /// <param name="state">Whether it is on.</param>
    /// <returns>The words.</returns>
    public StepText Prepare(SshState state)
    {
        const string Why = "The new computer has to reach Parley on {0}. It does that with SSH, a way to sign in to one computer from another. Everything SSH sends "
            + "is scrambled, so nobody on the way can read it.";
        Says opens = new(
            $"**What this opens.** With SSH on, computers on your network can ask to sign in to {here.Name}. They get in only with the password of an account on "
            + $"{here.Name}, or with a key that you gave it. Parley itself stays closed to the network. Use it only on a network you trust, such as at home or at work.");
        var why = Why.Replace("{0}", here.Name, StringComparison.Ordinal);

        if (state == SshState.On)
        {
            return new($"Prepare {here.Name}", true, [], [new SshIs(state), opens, OffAgain()]);
        }

        var part = here.System switch
        {
            ComputerSystem.Windows => new Part(
                "Turn on SSH",
                [why, $"On {here.Name}, right-click the Start button, choose **{Elevated}**, and answer **Yes**. Paste this and press Enter. It can take a few minutes."],
                [
                    new Typed(true, Elevated, "turn on SSH", [
                        "Add-WindowsCapability -Online -Name OpenSSH.Server~~~~0.0.1.0", "Set-Service -Name sshd -StartupType Automatic", "Start-Service sshd"]),
                    .. state == SshState.Unclear
                        ? [new Typed(true, Elevated, "look whether SSH is on", ["Get-Service sshd"]), new RightWhen("it says **Running**.")]
                        : Array.Empty<Block>(),
                    new SshIs(state),
                ]),
            ComputerSystem.Mac => new Part(
                "Turn on SSH", [why, $"On {here.Name}, open **System Settings**, **General**, **Sharing**, and turn on **Remote Login**."], [new SshIs(state)]),
            _ => new Part(
                "Turn on SSH",
                [why, $"On {here.Name}, open a terminal. Paste this and press Enter. It is for Debian and Ubuntu; on another Linux, install its OpenSSH server.", "It asks for your password, and whether to continue: type **Y** and press Enter."],
                [new Typed(true, "Terminal", "turn on SSH", ["sudo apt install openssh-server && sudo systemctl enable --now ssh"]), new SshIs(state)]),
        };

        return new($"Prepare {here.Name}", true, [part], [
            opens,
            .. here.System == ComputerSystem.Windows
                ? [
                    new Folded("It does not work", [
                        new Trouble($"{Elevated} is not in the list.", "It has another name there", "Choose **Windows PowerShell (Admin)**."),
                        new Trouble("It says that you have no rights, or that it needs elevation.", "The window was not opened as administrator", $"Close it, and open **{Elevated}** as above."),
                    ]),
                ]
                : Array.Empty<Block>(),
            OffAgain(),
        ]);
    }

    /// <summary>The way back from step 3.</summary>
    private Folded OffAgain() => new("How to turn SSH off again", [
        .. here.System switch
        {
            ComputerSystem.Windows => new Block[]
            {
                new Says($"On {here.Name}, right-click the Start button, choose **{Elevated}**, and answer **Yes**. Paste this and press Enter."),
                new Typed(true, Elevated, "turn SSH off", ["Stop-Service sshd", "Set-Service -Name sshd -StartupType Disabled"]),
            },
            ComputerSystem.Mac => [new Says($"On {here.Name}, open **System Settings**, **General**, **Sharing**, and turn off **Remote Login**.")],
            _ =>
            [
                new Says($"On {here.Name}, open a terminal and paste this. It is for Debian and Ubuntu. It may say that ssh.socket is still active. That one is turned off as well."),
                new Typed(true, "Terminal", "turn SSH off", ["sudo systemctl disable --now ssh.socket ssh.service"]),
            ],
        },
        new Says($"Then restart {here.Name}: a computer that is connected now stays connected until then. After that, computers that you connected can no longer reach "
            + $"Parley on {here.Name}, and nobody can sign in to it with SSH."),
    ]);

    /// <summary>The command that shows this computer's fingerprints: one for each kind of key, as an older SSH asks for another kind than a newer one.</summary>
    private Typed Fingerprint() => new(true, here.System == ComputerSystem.Windows ? "PowerShell" : "Terminal", $"show the fingerprint of {here.Name}", [
        here.System == ComputerSystem.Windows
            ? @"Get-ChildItem $env:ProgramData\ssh\ssh_host_*_key.pub | ForEach-Object { ssh-keygen -lf $_.FullName }"
            : "for key in /etc/ssh/ssh_host_*_key.pub; do ssh-keygen -lf $key; done"]);

    /// <summary>Step 4: Parley on the new computer.</summary>
    /// <returns>The words.</returns>
    public StepText Install()
    {
        var names = And([.. choices.Agents.Select(type => type.Name)]);
        var several = choices.Agents.Count > 1;
        var count = choices.Agents.Count == 1 ? "three" : "four";
        var links = Or(["[Get Git](https://git-scm.com/downloads)", "[Get the .NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0)", .. choices.Agents.Select(type => $"[Get {type.Name}]({type.Get})")]);
        var newer = choices.Agents.FirstOrDefault(type => type.AtLeast is not null);

        List<Block> signIn = [];

        if (choices.Agents.Contains(AgentType.Claude))
        {
            signIn.AddRange([
                new Says("Start Claude Code once and sign in, if you have not yet. Then close it." + (choices.Seven ? $" You sign in to Antigravity in step {Shown(AddChoices.SetUp)}." : string.Empty)),
                New("start Claude Code", ["claude"]),
            ]);
        }
        else if (choices.Seven)
        {
            signIn.Add(new Says($"You sign in to Antigravity in step {Shown(AddChoices.SetUp)}."));
        }

        return new("Install Parley", false, [
            new Part(
                $"Look for the {count} programs it needs",
                [
                    "**Git and .NET 10** are there to install Parley itself. Your own projects need not use them.",
                    $"**{names}** {(several ? "are the agents" : "is the agent")} you chose.",
                    "Paste this and press Enter.",
                    $"Missing one? {links}. Then close the window, open a new one and paste this again.",
                ],
                [
                    New("look for the programs", ["git --version", "dotnet --version", .. choices.Agents.Select(type => $"{type.Key} --version")]),
                    new RightWhen($"you see {count} version numbers. The one for .NET begins with **10**{(newer is null ? "." : $", and the last one is **{newer.AtLeast}** or higher.")}"),
                    .. signIn,
                ]),
            .. choices.Agents.Contains(AgentType.Claude) ? [AllowClaude()] : Array.Empty<Part>(),
            new Part(
                "Install Parley",
                [
                    "**Is Parley on that computer already?** Then leave this part out and look at its version, as the next part says. Only if the two cannot work together, install it again: **It does not work**, below, says how.",
                    "This fetches Parley and builds it. It takes a few minutes. It installs only what a computer with agents needs.",
                ],
                [
                    New("install Parley", choices.System == ComputerSystem.Windows
                        ? ["git clone https://github.com/Shrp77/Parley", "cd Parley", "Set-ExecutionPolicy -Scope Process RemoteSigned -Force", "./install.ps1 -AgentOnly"]
                        : ["git clone https://github.com/Shrp77/Parley && cd Parley && ./install.sh --agent-only"]),
                    new RightWhen($"near the end it says **This machine runs agents and has no broker.** That is as it should be: the broker is the part that runs on {here.Name}. The commands it gives after that come in the next steps."),
                ]),
            choices.System == ComputerSystem.Windows
                ? new Part("Check that both have the same Parley", ["Close the window and open a new one, so that it finds Parley. Then paste this."], [New("say Parley's version", ["parley --version"]), SameProtocol()])
                : new Part(
                    "Check that both have the same Parley",
                    ["The first line lets every new window find Parley. Paste it. Then close the window, open a new one, and paste the second."],
                    [New("let new windows find Parley", [Findable]), New("say Parley's version", ["parley --version"]), SameProtocol()]),
        ], [
            new Folded("It does not work", [
                new Trouble("fatal: destination path 'Parley' already exists, or Parley is there and is too old", "It was fetched before", choices.System == ComputerSystem.Windows
                    ? "Type `cd Parley`, then `git pull`, and then the last two lines above again."
                    : "Type `cd Parley && git pull && ./install.sh --agent-only`."),
                new Trouble("This machine has a broker of its own", "Parley is there already, with a part that serves projects of its own", "Leave this install out: nothing was changed. If the version is too old, install Parley the way you did it there before."),
                new Trouble("parley is not found, or not recognized", "This window was open before the install", "Close it, open a new one and paste the line again."
                    + (choices.System == ComputerSystem.Windows ? string.Empty : " If that does not help, your terminal uses another shell: add `~/.dotnet/tools` to its PATH.")),
            ]),
        ]);
    }

    /// <summary>What Claude Code may do when Parley starts it. Started that way it asks nobody, and refuses what no rule allows (<c>claude -p</c>).</summary>
    /// <remarks>The rule is for the person's own settings, since every repository needs it. A window shows <em>Auto</em> as the mode from the start, and that one does not hold for a start by Parley.</remarks>
    private Part AllowClaude() => new(
        LetClaude,
        [
            "Nobody is there to say yes when an agent works by itself. Claude Code then refuses what you have not allowed, **Parley’s own tools too**. So allow them once. It holds for every use of Claude Code on that computer, your own too.",
            "Start Claude Code. If it asks whether you trust the folder, that is your own folder: choose **Yes**. Then type **/permissions** and press Enter. Under **Allow**, press the down arrow once, so that **Add a new rule** is chosen, and press Enter. Paste the second line here and press Enter. Choose **User settings**, the third one.",
        ],
        [
            New("start Claude Code", ["claude"]),
            new Typed(false, AgentType.Claude.Name, "allow Parley's tools", [ParleysTools]),
            new RightWhen($"the list under **Allow** has `{ParleysTools}`."),
            new Says($"With this alone an agent can read the files of its repository and every conversation of its project. {FilesCanBeSent} It can also save text files and images that were placed in its project, and replace such a file in its repository with one of them."),
            new Says("**Add only repositories whose authors you trust.** A repository can bring programs of its own, as hooks in `.claude/settings.json` and as servers in `.mcp.json`. When Parley starts Claude Code there, those start too. Nobody is asked, and no rule is needed."),
            new Says("**May it change files too?** Press **Esc** to leave the list. Type **/config** and press Enter, go down to **Default permission mode**, and press the arrow to the right until it says **Accept edits**. It can then change almost every file of the repository it works in, and none outside it."),
            new Says("**A command needs a rule of its own,** such as the one that builds or tests. Add it as you did the first: `Bash(npm test *)`, for example. [Claude Code’s page on permissions](https://code.claude.com/docs/en/permissions) says how. A command you allow may be used with anything after it, also with a folder outside the repository, and some options run other code. And a build or a test runs code from the repository, so whoever can change that code can then run a program on the new computer."),
            new Says($"**Then close Claude Code:** press **Esc**, type **/exit** and press Enter. The next lines are for {Program} again."),
        ]);

    /// <summary>The rule that allows every tool of Parley in Claude Code.</summary>
    internal const string ParleysTools = "mcp__parley__*";

    /// <summary>What allowing Parley's tools means for the files of a repository, whatever the type of the agent.</summary>
    /// <remarks>A placed file is checked by the name it is placed under, never by what is in it, so any file can go out (SPEC.md §9.5).</remarks>
    private const string FilesCanBeSent =
        "Parley’s tools let an agent send messages, and any file of its repository, to you and to the other agents of its project. So **keep no passwords or keys in a repository that an agent works in.**";

    private const string LetClaude = "Say what Claude Code may do by itself";

    /// <summary>The usual causes of a refusal, the likeliest first, for each type of agent the new computer has.</summary>
    /// <returns>Each with its title, what to do, and the step that says how.</returns>
    public IReadOnlyList<(string Title, string Text, int Show)> WhyRefused() =>
    [
        .. choices.Agents.Contains(AgentType.Claude)
            ? [
                ("Claude Code does not allow Parley’s tools", $"This is the most common one at a first start. Type **/permissions** in Claude Code there and look for `{ParleysTools}`. If it is not in the list, do **{LetClaude}** in step {Shown(AddChoices.Install)} again.", AddChoices.Install),
                ("Claude Code does not allow a command, or a change to a file", $"Often it is the command that builds or tests. The same part of step {Shown(AddChoices.Install)} says how to allow it.", AddChoices.Install),
            ]
            : Array.Empty<(string, string, int)>(),
        .. choices.Seven
            ? [
                ("Antigravity does not allow Parley’s tools", $"This is the most common one at a first start. Look for `mcp(parley/*)` in its settings file. If it is not there, do **Put the lines in its settings** in step {Shown(AddChoices.SetUp)} again.", AddChoices.SetUp),
                ("Antigravity does not allow a command", CommandNotAllowed(), AddChoices.SetUp),
            ]
            : Array.Empty<(string, string, int)>(),
    ];

    /// <summary>What lets a new window find Parley, where the .NET tools' folder is on no path. Pasted twice it adds one line.</summary>
    /// <remarks>It begins with a line break, because some editors leave none at the end of the file, and the line would be joined to the person's last.</remarks>
    private string Findable
    {
        get
        {
            var file = choices.System == ComputerSystem.Mac ? "~/.zprofile" : "~/.bashrc";

            return $"grep -qs '.dotnet/tools' {file} || printf '\\n%s\\n' 'export PATH=\"$HOME/.local/bin:$HOME/.dotnet/tools:$PATH\"' >> {file}";
        }
    }

    /// <summary>Step 5: the connection.</summary>
    /// <param name="served">Every project the new computer will reach, which is more than those chosen.</param>
    /// <param name="saved">Whether it is for a text, which has no button to press.</param>
    /// <returns>The words.</returns>
    public StepText Connect(IReadOnlyList<string> served, bool saved = false) => new("Connect", false, [
        new Part(
            $"Connect to {here.Name}",
            [
                $"This asks {here.Name} to let the new computer in. You do it once.",
                $"The first time it shows the fingerprint of {here.Name}, a code that belongs to that computer alone. If it asks **Are you sure you want to continue connecting**, look at that code on {here.Name} too, with the second command here. Type **yes** only if one of the codes there is the same.",
                $"Then type the password you use on {here.Name}, in that window. A PIN does not work. Parley does not see it. Never type a password in this page.",
            ],
            [
                .. choices.Changed
                    ? [
                        new Mind(
                            $"**Is this {here.Name}?** This page was given another account or name than {here.Name} has: **{choices.Account}** on **{choices.Host}**. If you did not type them here yourself, do "
                            + "not use this command. Whoever has the computer it names gets the password you type."),
                    ]
                    : Array.Empty<Block>(),
                New($"connect to {here.Name}", [$"parley connect {ConnectWords.Target(choices.Account, choices.Host)}"]),
                new Says($"This shows the codes on {here.Name}, one on each line. Each begins with **SHA256**."),
                Fingerprint(),
                new Prints("When it worked, it ends like this", [ConnectWords.Connected(here.Name), .. served.Select(project => "  " + project), ConnectWords.NotKept(ConnectWords.KeepCommand)]),
            ]),
        new Part(
            "Keep it open",
            [
                "Parley on the new computer keeps the connection open. This starts it now, and each time you sign in to that computer.",
                $"Did the first command end with **{ConnectWords.Kept.TrimEnd('.')}**? Then it runs already, and you can go on.",
                "Did it end with another command than the one below? Then use that one: Parley was set up on that computer in another way.",
            ],
            [
                New("keep it open", [ConnectWords.KeepCommand]),
                new RightWhen("it says **This machine's node is running**. The node is the part of Parley that keeps the connection and starts agents."),
            ]),
    ], [
        new Says(
            $"**What this gives.** The new computer can reach Parley on {here.Name}, with every project there, also one you did not tick. The key it gets opens nothing else on "
            + $"{here.Name}. Whoever can use the new computer can use Parley as you do, so look after it as you do {here.Name}."),
        new Folded("It does not work", [
            new Trouble(ConnectWords.NotAccepted(choices.Host, choices.Account), "Wrong password, or another account", $"Try again. If your account on {here.Name} has another name, {Change(saved)}."),
            new Trouble(ConnectWords.NotFound(choices.Host, choices.Account), $"{here.Name} was not found", $"{Capital(Change(saved))}, and give its number in place of its name."),
            new Trouble(ConnectWords.NothingAnswers(choices.Host), "SSH is off, or another network", $"Is {here.Name} on, and on the same network? Then look at step {Shown(AddChoices.Prepare)}{(saved ? " on the page" : string.Empty)} again."
                + (here.System == ComputerSystem.Windows
                    ? $" Is SSH on there? Then Windows may be keeping other computers out. On {here.Name}, open **Settings**, **Network & internet**, choose your network, and set it to **Private network**. Do that only at home or at work."
                    : string.Empty),
                AddChoices.Prepare),
            new Trouble(ConnectWords.NoAnswer(choices.Host, choices.Account, version), $"Parley on {here.Name} did not answer", $"Install the newest Parley on {here.Name}, the way you did it there before. Then use the command above again."),
            new Trouble(
                ConnectWords.TwoVersions(here.Name, version, "another version"),
                "Two versions of Parley",
                $"Is the new computer the older one? Do step {Shown(AddChoices.Install)} again. Is it {here.Name}? Install the newest Parley there, the way you did it before.",
                AddChoices.Install),
        ]),
        new Folded("How to undo this", [
            new Heading("You lost the new computer, or it may no longer come in"),
            new Says($"On {here.Name}. This shows the name of each computer that may connect."),
            new Typed(true, ProgramHere, "list the computers that may connect", [$"{ToolsHere}parley connect --list"]),
            new Says($"Then this, with that name in place of **{Example}**. If it is connected at that moment, that ends when {here.Name} restarts."),
            new Typed(true, ProgramHere, "take the access away", [$"{ToolsHere}parley connect --remove {Example}"]),
            new Says($"**That takes away only the key Parley made.** Did you lose the computer, and does it have an SSH key of your own that signs in to {here.Name}? Then whoever has it can still sign in as you. The command says in which file that key is: take its line out too, before you restart {here.Name}."),
            new Heading("The new computer should stop connecting"),
            new Says($"On the new computer. Its agents can then no longer reach the projects on {here.Name}."),
            New("stop connecting", [$"parley connect --remove {here.Name}"]),
        ]),
    ]);

    private string Change(bool saved) => saved ? $"press **Change** in this step on the page, on {here.Name}" : "press **Change** at the top";

    private static string Capital(string words) => char.ToUpperInvariant(words[0]) + words[1..];

    /// <summary>Step 6: Antigravity's settings.</summary>
    /// <param name="saved">Whether it is for a text, which can ask for nothing: it has the lines, or says where to get them.</param>
    /// <returns>The words.</returns>
    public StepText SetUp(bool saved = false)
    {
        var file = choices.System switch
        {
            ComputerSystem.Windows => @"notepad $HOME\.gemini\antigravity-cli\settings.json",
            ComputerSystem.Mac => "open -t ~/.gemini/antigravity-cli/settings.json",
            _ => "xdg-open ~/.gemini/antigravity-cli/settings.json",
        };

        return new("Set up Antigravity", false, [
            new Part(
                "Sign in, and let it ask first",
                [
                    "Start Antigravity and sign in, if it asks.",
                    "Then type **/config** in it, press Enter, and choose **request review** for **Agent Mode**. Without this it can change files and run commands that you never allowed.",
                    "It holds for every use of Antigravity on that computer, your own too.",
                ],
                [New("start Antigravity", ["agy"]), new RightWhen("**Agent Mode** says **request review**. Then close that window.")]),
            .. Asked(saved),
            saved && choices.Folder is null
                ? new Part(
                    "Get the lines for its settings",
                    [
                        "Its settings say beforehand which folder it may change" + (choices.CommandRules ? ", and what it may run when nobody is there to say yes." : "."),
                        $"These lines are not in this text yet, because they depend on the folder of your repository. On the page, on {here.Name}, go to step {Shown(AddChoices.SetUp)}. Give the folder there, press **Update the lines below**, and save the steps again.",
                    ],
                    [])
                : new Part(
                    "Put the lines in its settings",
                    [
                        "This opens Antigravity’s settings on the new computer. The file is yours: **Parley never changes it.**",
                        "Keep what is in it, and add the lines that fit your file. Then save.",
                        "They hold for every Antigravity agent on that computer.",
                        FilesCanBeSent,
                    ],
                    [New("open Antigravity's settings", [file]), .. Lines()]),
            new Part(
                "Check the file",
                [
                    "One wrong comma, and Antigravity ignores the whole file without a word.",
                    "Start it again, and type **/config**. If it offers to overwrite the file, choose **Exit and fix manually**, or your rules are gone.",
                ],
                [New("start Antigravity again", ["agy"]), new RightWhen("**Agent Mode** still says **request review**, and you see the rules you added.")]),
        ], [
            new Folded("It does not work", [
                new Trouble("agy is not found, or not recognized", "This window was open before the install", "Close it, open a new one and try again."),
                new Trouble("Agent Mode is not in the list", "Your Antigravity is too old", $"It must be {AgentType.Antigravity.AtLeast} or higher. Install it again."),
                new Trouble("The rules you added are not shown", "The file has a mistake", "Look for a missing comma, or for one `\\` where two are needed."),
            ]),
        ]);
    }

    /// <summary>What step 6 asks before it can give the lines. A text asks nothing, and keeps what is only said.</summary>
    private Part[] Asked(bool saved) =>
    [
        .. saved ? Array.Empty<Part>() : [new Part(
            "Which folder may it work in?",
            [
                "In the next step you add a repository for Antigravity. Give the folder of that repository.",
                "The agent may read and change every file in it."
                    + (choices.System == ComputerSystem.Windows ? " Antigravity leaves out the letter of the drive, so a folder of the same name and place on another drive is open to it too." : string.Empty),
            ],
            [new AskFolder()])],
        .. choices.CommandRules
            ? saved ? Array.Empty<Part>() : [new Part(
                "What may it run without asking?",
                [
                    "Nobody is there to say yes when an agent works by itself. So say now which commands it may use. Tick what this repository is made with: one, more, or none.",
                    "**A build or a test runs code from the repository.** Whoever can change that code can then run a program on the new computer.",
                    "A command you allow may be used with anything after it, also with a folder outside the repository.",
                ],
                [new Mind("**If you choose nothing here,** the agent can still read and change files. But it stops, without an answer, the first time it tries to build or test."), new AskCommands()])]
            : [new Part(
                "What may it run without asking?",
                [
                    "Nobody is there to say yes when an agent works by itself. It can read and change files with the lines below. But it stops, without an answer, the first time it tries to run a command, such as a build or a test.",
                    "**A build or a test runs code from the repository.** Whoever can change that code can then run a program on the new computer.",
                ],
                [
                    new Mind(
                        $"**Not tried on {(choices.System == ComputerSystem.Mac ? "a Mac" : "a Linux computer")} yet.** Parley has been used with Antigravity only on Windows, and Google says that a rule for a "
                        + "command matches in another way here. So this page writes none. To allow a command, write its rule as [Google’s page on permissions](https://antigravity.google/docs/cli/permissions.md) says."),
                ])],
    ];

    /// <summary>Step 7: a repository.</summary>
    /// <param name="saved">Whether it is for a text, which cannot ask for the type of the repository and so has the lines for each.</param>
    /// <returns>The words.</returns>
    public StepText AddAgent(bool saved = false)
    {
        var several = choices.Agents.Count > 1;
        var each = several && saved;
        var types = each ? choices.Agents : [choices.Use];
        string Command(AgentType type) => several || type != AgentType.Claude ? $" --command {type.Key}" : string.Empty;
        var where = choices.System switch
        {
            ComputerSystem.Windows => "In File Explorer, find the folder of a repository. Right-click it and choose **Open in Terminal**.",
            ComputerSystem.Mac => "In Finder, find the folder of a repository. Control-click it, choose **Services**, then **New Terminal at Folder**.",
            _ => "In Files, find the folder of a repository. Right-click it and choose **Open in Terminal**.",
        };
        var paste = choices.Projects.Count > 1 ? "paste the line for the project it belongs to. Paste each, one after the other, if it works in more than one." : "paste the line.";
        var first = choices.Projects.Count > 0 ? choices.Projects[0] : "storefront";

        return new("Add an agent", false, [
            new Part(
                "Add a repository",
                [
                    where,
                    each ? "Then paste the line for its project and for the agent type it uses. Each repository uses one type. Paste more than one line only if it works in more than one project."
                        : several ? $"Choose its agent type. Then {paste}" : $"Then {paste}",
                    $"From then on Parley can start this agent by itself when there is work for it. Each time it works, that counts towards your {Or([.. types.Select(type => type.Account)])} use.",
                ],
                [
                    .. several && !each ? [new AskUse()] : Array.Empty<Block>(),
                    .. choices.Projects.SelectMany(project => types.SelectMany(type => new Block[]
                    {
                        new Heading(each ? $"For {project}, with {type.Name}" : $"For {project}"),
                        New($"add it to {project}", [$"parley enroll . --into {project}{Command(type)}"]),
                    })),
                    new RightWhen("it says **written and registered.**"),
                ]),
        ], [
            .. saved ? [new Says($"That was the last step. The page on {here.Name} then says that the new computer is connected.")] : Array.Empty<Block>(),
            new Folded("It does not work", [
                new Trouble(
                    $"No project named '{first}'",
                    "It does not know the project",
                    $"Then the new computer is not connected, or {first} was made on {here.Name} after that. Connect again in step {Shown(AddChoices.Connect)}. It adds what is new.",
                    AddChoices.Connect),
            ]),
        ]);
    }

    /// <summary>What to check when the new computer is not here after two minutes, in order.</summary>
    /// <returns>The causes, each with the command that tells.</returns>
    public IReadOnlyList<(Part Cause, int? Show)> NotHere() =>
    [
        (new Part($"It is not connected to {here.Name}", [$"It must say **This computer connects to {here.Name}**. If not, connect again in step {Shown(AddChoices.Connect)}."], [New("list the connections", ["parley connect --list"])]), AddChoices.Connect),
        (new Part(
            "Parley does not run there",
            [$"It must say **This machine's node starts at logon**. If not, do **Keep it open** in step {Shown(AddChoices.Connect)} again. If the computer was restarted, sign in to it first."],
            [New("say whether Parley starts there", ["parley autostart status"])]), null),
        (new Part("No repository was added", ["Without one, Parley there has nothing to do. Add it again. It does no harm to do it twice, and it says what is wrong."], []), AddChoices.AddAgent),
        (new Part(
            "Parley there does not find the agent’s program",
            [$"The last command then said that the agent was started, but had not registered. In a window where the line here works, do **Keep it open** in step {Shown(AddChoices.Connect)} again. Then restart that computer."],
            [New("say the version of the agent's program", [.. choices.Agents.Select(type => $"{type.Key} --version")])]), null),
        (new Part("The two have different versions of Parley", [$"It must say **protocol {ProtocolVersion.Current}**, as {here.Name} does. If not, install the newest Parley on both."], [New("say Parley's version", ["parley --version"])]), null),
    ];

    /// <summary>What to do about an agent whose last turn was refused something, which it may have stopped at or not. The broker keeps how often, and the node’s log the kind of tool.</summary>
    /// <param name="computer">The computer it is on.</param>
    /// <param name="runs">Whether its process still runs, and waits for work.</param>
    /// <returns>The words.</returns>
    public string WhatItTried(string computer, bool runs) =>
        $"The file `parley-node.log` on {computer} has the kind of tool it tried, in brackets after the word **refused**, and not the command itself. "
        + (choices.System == ComputerSystem.Windows
            ? "Paste `%APPDATA%\\Parley` into File Explorer’s address bar there to find the file."
            : $"The file is in `{(choices.System == ComputerSystem.Mac ? "~/Library/Application Support/Parley" : "~/.config/Parley")}`.")
        + $" Allow what it needs in the settings of {Or([.. choices.Agents.Select(type => type.Name)])} on {computer}. If it did not answer, {(runs ? "restart it" : "start it again")} then.";

    /// <summary>What to do about a command that Antigravity did not allow.</summary>
    /// <returns>The words.</returns>
    private string CommandNotAllowed() => "Often it is the one that builds or tests. " + (choices.CommandRules
        ? $"Choose it in step {Shown(AddChoices.SetUp)}, under **What may it run without asking?** Then add the new lines to the file."
        : $"This page writes no rule for a command on {(choices.System == ComputerSystem.Mac ? "a Mac" : "Linux")}. Step {Shown(AddChoices.SetUp)} has the link to Google’s page that says how to write one, under **What may it run without asking?**");

    private Typed New(string what, IReadOnlyList<string> lines) => new(false, Program, what, lines);

    private RightWhen SameProtocol() =>
        new($"it says **protocol {ProtocolVersion.Current}**, as {here.Name} does. With another number the two cannot work together: install the newest Parley on both, the way you did it there before.");

    private IEnumerable<Block> Lines()
    {
        if (choices.Folder is not { } folder)
        {
            return [new Mind("**The lines are not here yet.** Give the folder above first, and press **Update the lines below**.")];
        }

        var rules = AntigravityRules.Rules(folder, choices.Tools, choices.Other, choices.CommandRules);
        List<string> runs = [.. choices.Tools.SelectMany(tool => tool.Commands), .. choices.Other];

        return
        [
            new Allows([
                "Parley’s own tools",
                $"every file in `{folder}`",
                .. choices.CommandRules
                    ? [
                        $"{And([.. AntigravityRules.Always.Select(Code)])}, to look around",
                        runs.Count > 0 ? And([.. runs.Select(Code)]) : "no command that builds or tests",
                    ]
                    : new[] { "no command" },
            ]),
            new Heading("If the word “permissions” is not in the file"),
            new Says("Paste this on a new line right after the first **{**"),
            new IntoFile("settings.json", "for a file without permissions", AntigravityRules.WithoutPermissions(rules)),
            new Heading("If the file has rules already"),
            new Says("Paste this right after **\"allow\": [**"),
            new IntoFile("settings.json", "for a file with rules", AntigravityRules.AmongOthers(rules)),
            new Folded("My file looks different", [
                new Trouble("\"permissions\" is there, but no \"allow\"", "Make the list yourself", "Right after the { of permissions, type \"allow\": [ and paste the lines from above. Take away the last comma, and close the list with ], and a comma after it if something follows."),
                new Trouble("\"allow\": []", "The list is empty", "Paste the lines between the two brackets, and take away the comma after the last one."),
                new Trouble("\"Permissions\", with a capital letter", "Antigravity never uses it", "Change it to small letters. Do not add a second one."),
                new Trouble("The file is not there, or is empty", "It needs its own brackets", "Type {, paste the first block without its last comma, and close with }."),
            ]),
        ];
    }

    private static string Code(string command) => $"`{command}`";

    private static string And(IReadOnlyList<string> all) => Joined(all, "and");

    private static string Or(IReadOnlyList<string> all) => Joined(all, "or");

    private static string Joined(IReadOnlyList<string> all, string last) =>
        all.Count < 2 ? string.Concat(all) : $"{string.Join(", ", all.SkipLast(1))} {last} {all[^1]}";
}
