using System;
using System.Threading;
using System.Threading.Tasks;

namespace DesktopPet.Core.Actions;

/// <summary>
/// Executes allowlisted desktop tools on Windows after verifying safety tiers and user settings.
/// </summary>
public interface IDesktopActionExecutor
{
    bool CommandsEnabled { get; }

    Task<DesktopActionResult> ExecuteAsync(
        DesktopAction action,
        Func<ActionConfirmationRequest, Task<bool>>? confirmAsync,
        CancellationToken token);

    string GetProgressLabel(DesktopAction action);
}
