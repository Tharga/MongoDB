using System;
using System.Threading.Tasks;

namespace Tharga.MongoDB.Internals;

/// <summary>
/// The index assurance state of one collection in this process. The first assurance (and the first one after
/// <see cref="Reset"/>) is shared: every caller waits for it, so no write runs before the declared indexes exist.
/// </summary>
internal sealed class IndexAssurance
{
    private readonly object _sync = new();
    private Task _assurance;
    private bool _recheckRequested;

    public async Task<bool> RunAsync(Func<Task> assure, bool force)
    {
        if (force) return await RunForcedAsync(assure);

        TaskCompletionSource owned = null;
        Task pending;
        var recheck = false;
        lock (_sync)
        {
            if (_assurance == null)
            {
                owned = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                _assurance = owned.Task;
            }
            else if (_recheckRequested && _assurance.IsCompleted)
            {
                _recheckRequested = false;
                recheck = true;
            }

            pending = _assurance;
        }

        if (recheck)
        {
            await assure();
            return true;
        }

        if (owned == null)
        {
            await pending;
            return false;
        }

        try
        {
            await assure();
            owned.SetResult();
            return true;
        }
        catch (Exception e)
        {
            lock (_sync)
            {
                if (_assurance == owned.Task) _assurance = null;
            }

            owned.SetException(e);
            _ = owned.Task.Exception;
            throw;
        }
    }

    public void RequestRecheck()
    {
        lock (_sync)
        {
            if (_assurance != null) _recheckRequested = true;
        }
    }

    public void Reset()
    {
        lock (_sync)
        {
            _assurance = null;
            _recheckRequested = false;
        }
    }

    private async Task<bool> RunForcedAsync(Func<Task> assure)
    {
        Task pending;
        lock (_sync)
        {
            pending = _assurance;
        }

        if (pending is { IsCompleted: false })
        {
            try
            {
                await pending;
            }
            catch
            {
                //NOTE: The shared assurance reports its own failure; a forced run goes ahead regardless.
            }
        }

        await assure();
        return true;
    }
}
