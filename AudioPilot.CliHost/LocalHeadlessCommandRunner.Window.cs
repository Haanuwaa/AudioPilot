using AudioPilot.Cli;
using AudioPilot.Services.UI;

namespace AudioPilot.CliHost;

internal sealed partial class LocalHeadlessCommandRunner
{
    private readonly Func<WindowPlacementStore>? _createWindowPlacement;
    private WindowPlacementStore? _windowPlacement;

    public async Task<CliExecutionResult> ExecuteWindowLayoutAsync(CliCommand command)
    {
        WindowPlacementStore placement = _windowPlacement ??= _createWindowPlacement?.Invoke()
            ?? new WindowPlacementStore(AppDataPaths.GetWindowPlacementPath(), _logger);
        CancellationToken lifetimeToken = GetLifetimeToken();
        var layout = command.Action == CliAction.WindowStatus
            ? await placement.GetHeadlessLayoutAsync(cancellationToken: lifetimeToken)
            : await placement.ChangeHeadlessLayoutAsync(command.Action == CliAction.WindowReset ? new(Reset: true) : command.WindowLayout ?? new(), cancellationToken: lifetimeToken);
        return CliOutputFormatter.FormatWindowLayout(layout, command.Action, command.JsonOutput);
    }
}
