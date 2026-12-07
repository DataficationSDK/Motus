using Motus.Abstractions;

namespace Motus;

internal sealed class LifecycleHookCollection
{
    private readonly List<ILifecycleHook> _hooks = [];
    private readonly IMotusLogger? _logger;

    internal LifecycleHookCollection(IMotusLogger? logger = null) => _logger = logger;

    internal void Add(ILifecycleHook hook)
    {
        lock (_hooks)
            _hooks.Add(hook);
    }

    private ILifecycleHook[] Snapshot()
    {
        lock (_hooks)
            return [.. _hooks];
    }

    internal Task FireBeforeNavigationAsync(IPage page, string url) =>
        FireAsync(hook => hook.BeforeNavigationAsync(page, url), nameof(ILifecycleHook.BeforeNavigationAsync));

    internal Task FireAfterNavigationAsync(IPage page, IResponse? response) =>
        FireAsync(hook => hook.AfterNavigationAsync(page, response), nameof(ILifecycleHook.AfterNavigationAsync));

    internal Task FireBeforeActionAsync(IPage page, string action) =>
        FireAsync(hook => hook.BeforeActionAsync(page, action), nameof(ILifecycleHook.BeforeActionAsync));

    internal Task FireAfterActionAsync(IPage page, string action, ActionResult result) =>
        FireAsync(hook => hook.AfterActionAsync(page, action, result), nameof(ILifecycleHook.AfterActionAsync));

    internal Task FireOnPageCreatedAsync(IPage page) =>
        FireAsync(hook => hook.OnPageCreatedAsync(page), nameof(ILifecycleHook.OnPageCreatedAsync));

    internal Task FireOnPageClosedAsync(IPage page) =>
        FireAsync(hook => hook.OnPageClosedAsync(page), nameof(ILifecycleHook.OnPageClosedAsync));

    internal Task FireOnConsoleMessageAsync(IPage page, ConsoleMessageEventArgs args) =>
        FireAsync(hook => hook.OnConsoleMessageAsync(page, args), nameof(ILifecycleHook.OnConsoleMessageAsync));

    internal Task FireOnPageErrorAsync(IPage page, PageErrorEventArgs args) =>
        FireAsync(hook => hook.OnPageErrorAsync(page, args), nameof(ILifecycleHook.OnPageErrorAsync));

    /// <summary>
    /// Calls every hook in registration order. A hook that throws is logged and skipped: a hook
    /// observes the page and must not fail the navigation or action it was told about, nor keep
    /// the hooks after it from being called.
    /// </summary>
    private async Task FireAsync(Func<ILifecycleHook, Task> call, string method)
    {
        foreach (var hook in Snapshot())
        {
            try
            {
                await call(hook).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                _logger?.LogError($"Lifecycle hook {hook.GetType().FullName} threw from {method}.", ex);
            }
        }
    }
}
