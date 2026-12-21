using AudioPilot.Cli;

namespace AudioPilot.Tests.Cli;

public sealed class CliShellCompletionGeneratorTests
{
    [Fact]
    public void GetScript_PowerShell_IncludesRegistrationAndCoreCommands()
    {
        string script = CliShellCompletionGenerator.GetScript("powershell");

        Assert.Contains("Register-ArgumentCompleter -Native", script, StringComparison.Ordinal);
        Assert.Contains("AudioPilot.Cli.exe", script, StringComparison.Ordinal);
        Assert.Contains("'completion'", script, StringComparison.Ordinal);
        Assert.Contains("'diagnostics'", script, StringComparison.Ordinal);
        Assert.Contains("'--json'", script, StringComparison.Ordinal);
        Assert.Contains("summary", script, StringComparison.Ordinal);
        Assert.Contains("manifest", script, StringComparison.Ordinal);
    }

    [Fact]
    public void GetScript_Bash_IncludesCompletionFunctionAndCoreCommands()
    {
        string script = CliShellCompletionGenerator.GetScript("bash");

        Assert.Contains("_audiopilot_complete()", script, StringComparison.Ordinal);
        Assert.Contains("complete -F _audiopilot_complete AudioPilot.Cli.exe audio-pilot", script, StringComparison.Ordinal);
        Assert.Contains("completion", script, StringComparison.Ordinal);
        Assert.Contains("diagnostics", script, StringComparison.Ordinal);
        Assert.Contains("--detail", script, StringComparison.Ordinal);
        Assert.Contains("summary manifest", script, StringComparison.Ordinal);
        Assert.Contains("'media seek') printf '%s' 'backward cycle forward reset step'", script, StringComparison.Ordinal);
        Assert.Contains("if [[ $item == \"$needle\" ]]; then", script, StringComparison.Ordinal);
    }

    [Fact]
    public void GetScript_PowerShell_TreatsRequiredFlagsAsFlagsAndSkipsOptionalPlaceholders()
    {
        string script = CliShellCompletionGenerator.GetScript("powershell");

        Assert.DoesNotContain("'wait --wait-for-device'", script, StringComparison.Ordinal);
        Assert.DoesNotContain("'update apply --version'", script, StringComparison.Ordinal);
        Assert.DoesNotContain("'routine pause' = @{ Children = @('minutes')", script, StringComparison.Ordinal);
        Assert.Contains("'media seek' = @('backward', 'cycle', 'forward', 'reset', 'step')", script, StringComparison.Ordinal);
        Assert.DoesNotContain("'media seek forward' = @('duration')", script, StringComparison.Ordinal);
    }
}
