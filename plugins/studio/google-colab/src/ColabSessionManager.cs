using System.Collections.Immutable;

namespace AccessRelay.GoogleColab;

internal interface IColabWorker
{
    bool Approved(ColabJob job, ColabDevice device);
    Task<ImmutableArray<ColabArtifact>> RunAsync(
        ColabJob job,
        string ownedName,
        Action<int, decimal> report,
        CancellationToken token);
}

internal sealed record ColabSubscription(
    Guid Account,
    decimal IncludedUnits,
    bool Confirmed,
    int MinimumFreeMiB,
    TimeSpan ReuseIdleLimit = default);

internal interface IColabController : IAsyncDisposable
{
    string? CleanupInstructions { get; }
    decimal? EstimatedAccountHours { get; }
    ColabStatus GetStatus();
    ColabJobUpdate Observe(Guid sessionId, Guid jobId);
    Task<ColabStatus> RefreshAsync(CancellationToken token = default);
    Task<ColabStatus> StartAsync(ColabStartRequest request, CancellationToken cancellationToken = default);
    Task<ColabJobUpdate> SubmitTrainingAsync(ColabWorkerRequest request, CancellationToken cancellationToken);
    Task<ColabJobUpdate> CancelAsync(Guid sessionId, Guid jobId);
    Task<ColabStatus> StopAsync(Guid sessionId);
    Task<ColabStatus> ReconcileAsync(bool manualCleanupConfirmed = false);
}

internal sealed class ColabSessionManager : IColabController
{
    private static readonly TimeSpan Poll = TimeSpan.FromSeconds(30);
    private static readonly TimeSpan RefreshLimit = TimeSpan.FromSeconds(60);
    private static readonly TimeSpan SubmitCheckLimit = TimeSpan.FromSeconds(90);
    private static readonly TimeSpan Cleanup = TimeSpan.FromSeconds(120);
    private static readonly TimeSpan Headroom = Poll + RefreshLimit + Cleanup;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly CancellationTokenSource _exit = new();
    private readonly TimeProvider _clock;
    private readonly ColabLedger _ledger;
    private readonly ColabSubscription _subscription;
    private readonly ColabPolicy _policy;
    private readonly IColabRuntime _cli;
    private readonly IColabWorker _worker;
    private readonly ColabSession _session;
    private CancellationTokenSource? _lifetime, _work;
    private ColabStartRequest _request = null!;
    private ColabDevice _device = null!;
    private ColabJob? _job;
    private long _started, _sample, _idle, _jobStart;
    private decimal _estimate, _integrated, _jobBase, _rate;
    private ColabAccountUsage? _usage;
    private bool _uncertain;
    private ColabFailure _lastFailure;
    private static readonly ColabStatus Unresolved = new(
        ColabSessionState.CleanupUnconfirmed, null, null, null, ColabCleanup.Unconfirmed, ColabFailure.CleanupRequired);

    internal ColabSessionManager(
        IColabRuntime runtime,
        ColabLedger ledger,
        ColabSubscription subscription,
        ColabPolicy policy,
        IColabWorker worker,
        TimeProvider clock)
    {
        _cli = runtime;
        _ledger = ledger;
        _subscription = subscription;
        _policy = policy;
        _worker = worker;
        _clock = clock;
        _session = new(clock);
    }

    public string? CleanupInstructions => _ledger.Pending is { } pending &&
        _session.Status.State is not (ColabSessionState.Starting or ColabSessionState.Running or ColabSessionState.Stopping)
        ? $"Open Colab Manage sessions under the original account. Check {ColabNativeCli.Name(pending.Id)}. " +
          "Terminate only that runtime if identified, then reconcile here. Other notebooks may still be consuming units."
        : null;

    public decimal? EstimatedAccountHours => _usage is { UnitsPerHour: > 0 } usage && Fresh(usage)
        ? usage.Balance / usage.UnitsPerHour
        : null;

    public ColabStatus GetStatus() => Snapshot();
    public ColabJobUpdate Observe(Guid sessionId, Guid jobId) => _session.Observe(sessionId, jobId);

    private ColabStatus Snapshot()
    {
        var state = _session.Status;
        if (_ledger.Pending != null && state.SessionId == null) return Unresolved;
        return state with
        {
            AccountUsage = _usage,
            Failure = state.Failure == ColabFailure.None ? _lastFailure : state.Failure
        };
    }

    private bool Fresh(ColabAccountUsage u)
    {
        var age = _clock.GetUtcNow() - u.ObservedAt;
        return age >= TimeSpan.Zero && age <= TimeSpan.FromMinutes(1);
    }

    public async Task<ColabStatus> RefreshAsync(CancellationToken token = default)
    {
        await _gate.WaitAsync(token).ConfigureAwait(false);
        try
        {
            if (_exit.IsCancellationRequested || _ledger.Pending != null || _session.Status.SessionId != null)
                return Snapshot();
            _usage = null;
            _lastFailure = ColabFailure.None;
            using var refresh = CancellationTokenSource.CreateLinkedTokenSource(token, _exit.Token);
            refresh.CancelAfter(RefreshLimit);
            await UsageAsync(false, refresh.Token).ConfigureAwait(false);
            return _session.Connect(Access(_ledger.Remaining(_subscription.Account, _subscription.IncludedUnits)));
        }
        catch (Exception error)
        {
            _lastFailure = token.IsCancellationRequested ? ColabFailure.Cancelled : Failure(error);
            return new(ColabSessionState.Disconnected, null, null, null, ColabCleanup.None, _lastFailure);
        }
        finally { _gate.Release(); }
    }

    private async Task VerifyAccountAsync(Guid expected, CancellationToken ct)
    {
        if (expected == Guid.Empty || await _cli.IdentityAsync(ct).ConfigureAwait(false) != expected)
            throw new ColabException(ColabFailure.SignInRequired);
    }

    private async Task<ColabAccountUsage> UsageAsync(bool running, CancellationToken ct)
    {
        await VerifyAccountAsync(_subscription.Account, ct).ConfigureAwait(false);
        var u = await _cli.UsageAsync(ct).ConfigureAwait(false);
        if (!Fresh(u) || u.Balance < 0 || u.ActiveAssignments < 0 || u.UnitsPerHour < 0 ||
            (running || u.ActiveAssignments > 0) && (u.ActiveAssignments == 0 || u.UnitsPerHour == 0))
            throw new ColabException(ColabFailure.UsageUnknown);
        _usage = u;
        return u;
    }

    private ColabAccess Access(decimal remaining) =>
        new(_subscription.Account, _subscription.Confirmed, remaining, _usage);

    private static ColabFailure Failure(Exception e) => e switch
    {
        ColabException known => known.Reason,
        OperationCanceledException => ColabFailure.TimedOut,
        _ => ColabFailure.Unavailable
    };

    private static decimal Cost(decimal rate, TimeSpan interval) =>
        rate * interval.Ticks / TimeSpan.TicksPerHour;

    public async Task<ColabStatus> StartAsync(ColabStartRequest request, CancellationToken cancellationToken = default)
    {
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (_session.Status.State is ColabSessionState.Running or ColabSessionState.Starting)
                return Snapshot() with { Failure = ColabFailure.Busy };
            if (_ledger.Pending != null) return Snapshot();
            if (_exit.IsCancellationRequested ||
                _subscription.MinimumFreeMiB <= 0 || _subscription.ReuseIdleLimit < TimeSpan.Zero ||
                _subscription.ReuseIdleLimit > TimeSpan.FromMinutes(10))
                return Snapshot() with { Failure = ColabFailure.NotApproved };
            if (request.Limits is not { MaxComputeUnits: > 0 } || request.Limits.MaxDuration <= TimeSpan.Zero ||
                request.Limits.MaxDuration > TimeSpan.FromDays(1) || request.ReserveUnits < 0 ||
                request.Accelerator == ColabAccelerator.Unspecified || !Enum.IsDefined(request.Accelerator))
                return Snapshot() with { Failure = ColabFailure.InvalidRequest };

            _lastFailure = ColabFailure.None;
            _usage = null;
            _uncertain = false;
            using var setup = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, _exit.Token);
            var ct = setup.Token;
            var before = await UsageAsync(false, ct).ConfigureAwait(false);
            var access = Access(_ledger.Remaining(_subscription.Account, _subscription.IncludedUnits));
            var connected = _session.Connect(access);
            if (connected.Failure != ColabFailure.None) return connected;
            var prior = await _cli.SessionsAsync(ct).ConfigureAwait(false);
            if (prior.Length != before.ActiveAssignments) throw new ColabException(ColabFailure.UsageUnknown);
            if (Cost(before.UnitsPerHour, Headroom) >= request.Limits.MaxComputeUnits)
                throw new ColabException(ColabFailure.InsufficientUnits);

            _request = request;
            _started = _sample = _clock.GetTimestamp();
            _rate = before.UnitsPerHour;
            _estimate = _integrated = 0;
            var start = _session.BeginStart(request, access);
            if (start.State != ColabSessionState.Starting)
            {
                _lastFailure = start.Failure;
                return start;
            }
            Guid id = start.SessionId!.Value;
            string name = ColabNativeCli.Name(id);
            if (prior.Any(s => s.Name == name)) throw new ColabException(ColabFailure.WrongSession);
            _lifetime = new CancellationTokenSource(request.Limits.MaxDuration, _clock);
            using var allocation = CancellationTokenSource.CreateLinkedTokenSource(ct, _lifetime.Token);
            ct = allocation.Token;
            await VerifyAccountAsync(_subscription.Account, ct).ConfigureAwait(false);
            if (!Fresh(before)) throw new ColabException(ColabFailure.UsageUnknown);
            _ledger.Reserve(new(_subscription.Account, id, request.Limits.MaxComputeUnits, before.Balance));
            await _cli.AllocateAsync(id, request.Accelerator, ct).ConfigureAwait(false);
            await VerifyAccountAsync(_subscription.Account, ct).ConfigureAwait(false);
            var assigned = (await _cli.SessionsAsync(ct).ConfigureAwait(false)).SingleOrDefault(s => s.Name == name);
            if (assigned == null || prior.Any(s => s.Endpoint == assigned.Endpoint))
                throw new ColabException(ColabFailure.WrongSession);
            _ledger.Bind(assigned.Endpoint);
            if (assigned.Hardware != request.Accelerator.ToString())
                throw new ColabException(ColabFailure.AcceleratorUnavailable);
            _device = await _cli.ProbeAsync(id, ct).ConfigureAwait(false);
            if (_device.Accelerator != request.Accelerator || _device.FreeMiB < _subscription.MinimumFreeMiB)
                throw new ColabException(ColabFailure.AcceleratorUnavailable);
            var refreshed = await CheckBudgetAsync(ct).ConfigureAwait(false);
            ct.ThrowIfCancellationRequested();
            var ready = _session.Started(id, refreshed);
            if (ready.Failure != ColabFailure.None) throw new ColabException(ready.Failure);
            _idle = _clock.GetTimestamp();
            _ = MonitorAsync(id, _lifetime.Token);
            return Snapshot();
        }
        catch (Exception error)
        {
            _lastFailure = cancellationToken.IsCancellationRequested ? ColabFailure.Cancelled : Failure(error);
            if (_session.Status.SessionId is Guid id) return await StopLockedAsync(id).ConfigureAwait(false);
            return Snapshot() with { Failure = _lastFailure };
        }
        finally { _gate.Release(); }
    }

    private void Meter(ColabAccountUsage u)
    {
        long now = _clock.GetTimestamp();
        _integrated += Cost(Math.Max(_rate, u.UnitsPerHour), _clock.GetElapsedTime(_sample, now));
        _estimate = Math.Max(_estimate, Math.Max(_integrated, _ledger.Pending!.OpeningBalance - u.Balance));
        _rate = u.UnitsPerHour;
        _sample = now;
    }

    private async Task<ColabAccess> CheckBudgetAsync(CancellationToken ct)
    {
        using var refresh = CancellationTokenSource.CreateLinkedTokenSource(ct);
        refresh.CancelAfter(RefreshLimit);
        ct = refresh.Token;
        var owner = _ledger.Pending!;
        var u = await UsageAsync(true, ct).ConfigureAwait(false);
        var sessions = await _cli.SessionsAsync(ct).ConfigureAwait(false);
        if (!Fresh(u) || sessions.Length != u.ActiveAssignments)
            throw new ColabException(ColabFailure.UsageUnknown);
        if (sessions.Count(s => s.Name == ColabNativeCli.Name(owner.Id)) != 1 ||
            !sessions.Any(s => s.Name == ColabNativeCli.Name(owner.Id) && s.Endpoint == owner.Endpoint &&
                s.Hardware == _request.Accelerator.ToString()))
            throw new ColabException(ColabFailure.WrongSession);
        Meter(u);
        decimal remaining = Math.Min(owner.Reserved - _estimate, u.Balance - _request.ReserveUnits);
        decimal next = Cost(_rate, Headroom);
        if (remaining <= next || _job != null && _job.Limits.MaxComputeUnits <= _estimate - _jobBase + next)
            throw new ColabException(ColabFailure.InsufficientUnits);
        if (_clock.GetElapsedTime(_started) >= _request.Limits.MaxDuration ||
            _job != null && _clock.GetElapsedTime(_jobStart) >= _job.Limits.MaxDuration)
            throw new ColabException(ColabFailure.TimedOut);
        return Access(remaining);
    }

    public async Task<ColabJobUpdate> SubmitTrainingAsync(ColabWorkerRequest request, CancellationToken cancellationToken)
    {
        if (_worker is not ColabWorker worker)
            throw new ColabException(ColabFailure.NotApproved);
        worker.RegisterApproved(request with { EstimatedUnitsPerHour = _usage?.UnitsPerHour ?? request.EstimatedUnitsPerHour });
        bool accepted = false;
        try
        {
            var result = await SubmitAsync(request.Job, cancellationToken).ConfigureAwait(false);
            accepted = result.State == ColabJobState.Running;
            return result;
        }
        finally { if (!accepted) worker.Unregister(request.Job); }
    }

    internal async Task<ColabJobUpdate> SubmitAsync(ColabJob job, CancellationToken cancellationToken = default)
    {
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var current = _session.Status;
            if (current.State != ColabSessionState.Running || current.SessionId != job.SessionId)
                return ColabPolicy.Reject(job, ColabFailure.WrongSession);
            if (_session.Observe(job.SessionId, job.JobId).Failure != ColabFailure.UnknownJob)
                return ColabPolicy.Reject(job, ColabFailure.Duplicate);
            if (_job != null) return ColabPolicy.Reject(job, ColabFailure.Busy);
            var validation = _policy.Validate(job, true);
            if (validation != ColabFailure.None) return ColabPolicy.Reject(job, validation);
            using var check = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, _lifetime!.Token, _exit.Token);
            check.CancelAfter(SubmitCheckLimit);
            if (IdleExpired()) throw new ColabException(ColabFailure.TimedOut);
            var access = await CheckBudgetAsync(check.Token).ConfigureAwait(false);
            if (job.Limits.MaxComputeUnits <= Cost(_rate, Headroom))
                return ColabPolicy.Reject(job, ColabFailure.InsufficientUnits);
            _device = await _cli.ProbeAsync(job.SessionId, check.Token).ConfigureAwait(false);
            if (_device.Accelerator != _request.Accelerator || _device.FreeMiB < _subscription.MinimumFreeMiB)
                throw new ColabException(ColabFailure.AcceleratorUnavailable);
            check.Token.ThrowIfCancellationRequested();
            if (IdleExpired()) throw new ColabException(ColabFailure.TimedOut);
            var accepted = _session.Submit(job, _policy, access, _worker.Approved(job, _device));
            if (accepted.State != ColabJobState.Running) return accepted;
            _job = job;
            _jobBase = _estimate;
            _jobStart = _clock.GetTimestamp();
            // A submission request owns admission only. Its caller can go away after acceptance.
            _work = CancellationTokenSource.CreateLinkedTokenSource(_lifetime.Token, _exit.Token);
            _ = RunJobAsync(job, _work.Token);
            return accepted;
        }
        catch (Exception e)
        {
            _lastFailure = cancellationToken.IsCancellationRequested ? ColabFailure.Cancelled : Failure(e);
            await StopLockedAsync(job.SessionId).ConfigureAwait(false);
            return ColabPolicy.Reject(job, _lastFailure);
        }
        finally { _gate.Release(); }
    }

    private async Task RunJobAsync(ColabJob job, CancellationToken token)
    {
        await Task.Yield();
        using var timer = new CancellationTokenSource(job.Limits.MaxDuration, _clock);
        using var run = CancellationTokenSource.CreateLinkedTokenSource(token, timer.Token);
        var failure = ColabFailure.None;
        ImmutableArray<ColabArtifact> output = [];
        try
        {
            run.Token.ThrowIfCancellationRequested();
            output = await _worker.RunAsync(job, ColabNativeCli.Name(job.SessionId),
                (percent, estimate) => _session.Report(job.SessionId, job.JobId, percent, estimate),
                run.Token).WaitAsync(run.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            failure = timer.IsCancellationRequested ? ColabFailure.TimedOut : ColabFailure.Cancelled;
        }
        catch (ColabException error) { failure = error.Reason; }
        catch (Exception) { failure = ColabFailure.ExecutionFailed; }

        await _gate.WaitAsync().ConfigureAwait(false);
        try
        {
            if (_job != job || _session.Status.SessionId != job.SessionId) return;
            if (failure == ColabFailure.None)
            {
                try { await CheckBudgetAsync(run.Token).ConfigureAwait(false); }
                catch (Exception error) { failure = Failure(error); }
            }
            if (timer.IsCancellationRequested || _lifetime!.IsCancellationRequested) failure = ColabFailure.TimedOut;
            else if (token.IsCancellationRequested) failure = ColabFailure.Cancelled;
            var prior = _session.Observe(job.SessionId, job.JobId);
            if (failure == ColabFailure.Cancelled) _session.Cancel(job.SessionId, job.JobId);
            else _session.Finish(job.SessionId, job.JobId, output, prior.EstimatedJobUnits, failure);
            var result = _session.Observe(job.SessionId, job.JobId);
            _lastFailure = result.Failure;
            if (result.State != ColabJobState.Completed || _subscription.ReuseIdleLimit == TimeSpan.Zero)
                await StopLockedAsync(job.SessionId).ConfigureAwait(false);
            else
            {
                _idle = _clock.GetTimestamp();
                _job = null;
                _work?.Dispose();
                _work = null;
            }
        }
        finally { _gate.Release(); }
    }

    private TimeSpan IdleLimit => _subscription.ReuseIdleLimit > TimeSpan.Zero
        ? _subscription.ReuseIdleLimit : TimeSpan.FromMinutes(5);
    private bool IdleExpired() => _job == null && _clock.GetElapsedTime(_idle) >= IdleLimit;

    private async Task MonitorAsync(Guid id, CancellationToken token)
    {
        while (true)
        {
            try
            {
                var delay = Poll;
                var left = IdleLimit - _clock.GetElapsedTime(_idle);
                if (_job == null && left < delay) delay = left > TimeSpan.Zero ? left : TimeSpan.Zero;
                await Task.Delay(delay, _clock, token).ConfigureAwait(false);
            }
            catch (OperationCanceledException) { }
            if (!await PollAsync(id).ConfigureAwait(false)) return;
        }
    }

    internal async Task<bool> PollAsync(Guid id)
    {
        await _gate.WaitAsync().ConfigureAwait(false);
        try
        {
            if (_session.Status.SessionId != id || _session.Status.State != ColabSessionState.Running) return false;
            if (IdleExpired() || _lifetime!.IsCancellationRequested)
                throw new ColabException(ColabFailure.TimedOut);
            await CheckBudgetAsync(_lifetime.Token).ConfigureAwait(false);
            return true;
        }
        catch (Exception error)
        {
            _lastFailure = Failure(error);
            _usage = null;
            _uncertain = true;
            if (_job != null) _session.Finish(id, _job.JobId, [], null, _lastFailure);
            await StopLockedAsync(id).ConfigureAwait(false);
            return false;
        }
        finally { _gate.Release(); }
    }

    public async Task<ColabJobUpdate> CancelAsync(Guid sessionId, Guid jobId)
    {
        await _gate.WaitAsync().ConfigureAwait(false);
        try
        {
            var update = _session.Cancel(sessionId, jobId);
            if (_job?.JobId == jobId && _job.SessionId == sessionId)
            {
                _lastFailure = ColabFailure.Cancelled;
                await StopLockedAsync(sessionId).ConfigureAwait(false);
            }
            return update;
        }
        finally { _gate.Release(); }
    }

    public async Task<ColabStatus> StopAsync(Guid sessionId)
    {
        await _gate.WaitAsync().ConfigureAwait(false);
        try
        {
            if (_session.Status.SessionId != sessionId) return Snapshot() with { Failure = ColabFailure.WrongSession };
            return await StopLockedAsync(sessionId).ConfigureAwait(false);
        }
        finally { _gate.Release(); }
    }

    private async Task<ColabStatus> StopLockedAsync(Guid id)
    {
        _session.BeginStop(id);
        if (_lastFailure is ColabFailure.SignInRequired or ColabFailure.UsageUnknown or ColabFailure.Unavailable
            or ColabFailure.WrongSession)
        {
            _uncertain = true;
            _usage = null;
        }
        try { _work?.Cancel(); }
        catch (AggregateException) { _uncertain = true; }
        _lifetime?.Cancel();
        _work?.Dispose();
        _lifetime?.Dispose();
        _lifetime = _work = null;
        _job = null;
        bool confirmed = _ledger.Pending == null || await CleanAsync(false).ConfigureAwait(false);
        if (!confirmed)
        {
            _uncertain = true;
            _usage = null;
        }
        _session.FinishStop(id, confirmed);
        return Snapshot();
    }

    public async Task<ColabStatus> ReconcileAsync(bool manualCleanupConfirmed = false)
    {
        await _gate.WaitAsync().ConfigureAwait(false);
        try
        {
            if (_ledger.Pending == null || _session.Status.State == ColabSessionState.Running) return Snapshot();
            _uncertain = true;
            var old = _session.Status.SessionId;
            if (old is Guid id) _session.BeginStop(id);
            bool clear = await CleanAsync(manualCleanupConfirmed).ConfigureAwait(false);
            if (old is Guid generation) _session.FinishStop(generation, clear);
            if (!clear) return Snapshot();
            _lastFailure = ColabFailure.None;
            return new(ColabSessionState.Stopped, null, null, _usage, ColabCleanup.Confirmed);
        }
        finally { _gate.Release(); }
    }

    private async Task<bool> CleanAsync(bool manual)
    {
        using var timeout = new CancellationTokenSource(Cleanup);
        var ct = timeout.Token;
        var owned = _ledger.Pending!;
        try
        {
            await VerifyAccountAsync(owned.Account, ct).ConfigureAwait(false);
            var list = await _cli.SessionsAsync(ct).ConfigureAwait(false);
            string name = ColabNativeCli.Name(owned.Id);
            bool Present(ColabAssignment a) => a.Name == name || a.Endpoint == owned.Endpoint;
            if (owned.Endpoint == null && !manual) return false;
            if (list.Any(Present))
            {
                if (list.Count(Present) != 1 || !list.Any(a => a.Name == name && a.Endpoint == owned.Endpoint))
                    return false;
                await VerifyAccountAsync(owned.Account, ct).ConfigureAwait(false);
                try { await _cli.StopAsync(owned.Id, ct).ConfigureAwait(false); }
                catch (Exception) { _uncertain = true; }
                await VerifyAccountAsync(owned.Account, ct).ConfigureAwait(false);
                list = await _cli.SessionsAsync(ct).ConfigureAwait(false);
                if (list.Any(Present)) return false;
            }
            await VerifyAccountAsync(owned.Account, ct).ConfigureAwait(false);
            var u = await _cli.UsageAsync(ct).ConfigureAwait(false);
            if (!Fresh(u) || u.ActiveAssignments != list.Length) return false;
            decimal? final = null;
            _usage = null;
            if (!_uncertain && owned.Endpoint != null && _rate > 0 && u.Balance >= 0 &&
                (u.UnitsPerHour > 0 || u is { ActiveAssignments: 0, UnitsPerHour: 0 }))
            {
                Meter(u);
                _usage = u;
                final = _estimate;
            }
            _ledger.Close(final ?? Math.Max(owned.Reserved, _estimate));
            return true;
        }
        catch (Exception) { return false; }
    }

    public async ValueTask DisposeAsync()
    {
        try { await _exit.CancelAsync().ConfigureAwait(false); }
        catch (AggregateException) { _uncertain = true; }
        await _gate.WaitAsync().ConfigureAwait(false);
        try
        {
            if (_session.Status.SessionId is Guid id) await StopLockedAsync(id).ConfigureAwait(false);
            _ledger.Dispose();
        }
        finally
        {
            if (_cli is ColabNativeCli native) native.Dispose();
            _gate.Release();
        }
    }
}
