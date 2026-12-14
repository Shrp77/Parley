using Xunit;

namespace Parley.Cli.Tests;

/// <summary>That a supervisor's tool is found through PATH and never in the folder a person typed the command in.</summary>
[Integration]
public sealed class SupervisorToolsComeFromThePathTests : IDisposable
{
    private readonly string _folder = Directory.CreateTempSubdirectory("parley-path-").FullName;

    /// <inheritdoc/>
    public void Dispose() => Directory.Delete(_folder, recursive: true);

    [Fact]
    public void It_is_found_in_a_folder_path_names_in_full()
    {
        var tool = Place(_folder, runnable: true);

        Assert.Equal(tool, AutostartCommand.OnPath("systemctl", string.Join(Path.PathSeparator, Path.Combine(_folder, "none"), _folder)));
    }

    [Fact]
    public void An_empty_or_relative_entry_is_passed_over()
    {
        // Relative to this process's own folder, so the file is there to be found by a lookup that took either.
        var here = Path.GetRelativePath(Environment.CurrentDirectory, _folder);

        Assert.SkipWhen(Path.IsPathFullyQualified(here), "The temporary folder is on another drive, so it has no relative path.");
        _ = Place(_folder, runnable: true);

        Assert.True(File.Exists(Path.Combine(here, "systemctl")));
        Assert.Null(AutostartCommand.OnPath("systemctl", string.Join(Path.PathSeparator, string.Empty, here, ".")));
        Assert.Null(AutostartCommand.OnPath("systemctl", null));
    }

    [Fact]
    public void One_nobody_may_run_is_passed_over()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "Windows has no such bit.");
        _ = Place(_folder, runnable: false);
        var second = Directory.CreateDirectory(Path.Combine(_folder, "second")).FullName;
        var tool = Place(second, runnable: true);

        Assert.Equal(tool, AutostartCommand.OnPath("systemctl", string.Join(Path.PathSeparator, _folder, second)));
    }

    [Fact]
    public void A_link_to_a_file_that_has_gone_is_passed_over()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "Making a link on Windows needs a privilege.");
        _ = File.CreateSymbolicLink(Path.Combine(_folder, "systemctl"), Path.Combine(_folder, "gone"));
        var second = Directory.CreateDirectory(Path.Combine(_folder, "second")).FullName;
        var tool = Place(second, runnable: true);

        Assert.Equal(tool, AutostartCommand.OnPath("systemctl", string.Join(Path.PathSeparator, _folder, second)));
    }

    [Fact]
    public async Task One_that_is_not_there_is_said_to_be_missing()
    {
        var (exitCode, said) = await AutostartCommand.RunAsync(
            "parley-no-such-tool", [], TestContext.Current.CancellationToken);

        Assert.NotEqual(0, exitCode);
        Assert.Contains("parley-no-such-tool is not on this machine's PATH", said, StringComparison.Ordinal);
    }

    [Fact]
    public async Task One_in_the_folder_the_command_is_typed_in_is_never_run()
    {
        // What .NET does with a bare name on Linux and macOS: this folder first, and PATH only after it.
        var name = "parley-planted-" + Guid.NewGuid().ToString("N");
        var planted = Path.Combine(Environment.CurrentDirectory, name);
        File.Move(Place(_folder, runnable: true), planted);

        try
        {
            var (exitCode, said) = await AutostartCommand.RunAsync(name, [], TestContext.Current.CancellationToken);

            Assert.NotEqual(0, exitCode);
            Assert.Contains("is not on this machine's PATH", said, StringComparison.Ordinal);
        }
        finally
        {
            File.Delete(planted);
        }
    }

    private static string Place(string folder, bool runnable)
    {
        var file = Path.Combine(folder, "systemctl");
        File.WriteAllText(file, "#!/bin/sh\nexit 0\n");

        if (!OperatingSystem.IsWindows())
        {
            File.SetUnixFileMode(file, UnixFileMode.UserRead | UnixFileMode.UserWrite | (runnable ? UnixFileMode.UserExecute : 0));
        }

        return file;
    }
}
