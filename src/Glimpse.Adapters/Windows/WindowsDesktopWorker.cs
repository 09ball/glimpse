namespace Glimpse.Adapters.Windows;

internal enum WorkKind
{
    Capture,
    Click,
}

/// <summary>
/// Owns the only thread that calls Win32. Work runs one item at a time in FIFO order. A queued item can be
/// cancelled or drained; an item that has started runs to completion and cannot be interrupted. Task
/// continuations never run on the worker thread.
/// </summary>
internal sealed class WindowsDesktopWorker : IDisposable
{
    private static readonly nint PerMonitorAwareV2 = -4;

    private readonly IWindowsDesktopNative _native;
    private readonly object _gate = new();
    private readonly LinkedList<WorkItem> _queue = new();
    private readonly Thread _thread;
    private readonly ManualResetEventSlim _started = new();
    private bool _disposed;
    private WindowsDesktopException? _sessionFault;
    private WindowsDesktopException? _inputFault;
    private WindowsDesktopException? _startupError;
    private int _registrations;

    internal WindowsDesktopWorker(IWindowsDesktopNative native)
    {
        _native = native;
        _thread = new Thread(Run) { IsBackground = true, Name = "Glimpse.WindowsDesktop" };
        _thread.Start();
        _started.Wait();
        if (_startupError is { } error)
        {
            _thread.Join();
            throw error;
        }
    }

    internal Action<WorkKind>? AfterDequeue { get; set; }

    internal Action? BeforeRegister { get; set; }

    internal Exception? ExitError { get; private set; }

    internal int ThreadId => _thread.ManagedThreadId;

    internal int ActiveRegistrations
    {
        get
        {
            lock (_gate)
            {
                return _registrations;
            }
        }
    }

    internal bool IsExited => !_thread.IsAlive;

    internal Task<T> RunAsync<T>(WorkKind kind, Func<IWindowsDesktopNative, T> operation, CancellationToken cancellationToken)
    {
        var item = new WorkItem<T>(this, kind, operation, cancellationToken);
        lock (_gate)
        {
            if (_disposed)
            {
                return Task.FromException<T>(new ObjectDisposedException(nameof(WindowsDesktopSession)));
            }

            if (_sessionFault is { } session)
            {
                return Task.FromException<T>(SessionFaulted(session));
            }

            if (kind == WorkKind.Click && _inputFault is { } input)
            {
                return Task.FromException<T>(InputFaulted(input));
            }

            if (cancellationToken.IsCancellationRequested)
            {
                return Task.FromCanceled<T>(cancellationToken);
            }

            item.Node = _queue.AddLast(item);
            Monitor.Pulse(_gate);
        }

        if (cancellationToken.CanBeCanceled)
        {
            BeforeRegister?.Invoke();
            CancellationTokenRegistration registration = cancellationToken.Register(static state =>
            {
                var target = (WorkItem)state!;
                target.Owner.OnCancelled(target);
            }, item);
            lock (_gate)
            {
                if (item.Detached)
                {
                    registration.Unregister();
                }
                else
                {
                    item.Registration = registration;
                    item.HasRegistration = true;
                    _registrations++;
                }
            }
        }

        return item.Task;
    }

    public void Dispose()
    {
        lock (_gate)
        {
            if (!_disposed)
            {
                _disposed = true;
                DrainWhere(static _ => true, static () => new ObjectDisposedException(nameof(WindowsDesktopSession)));
                Monitor.PulseAll(_gate);
            }
        }

        if (Environment.CurrentManagedThreadId != _thread.ManagedThreadId)
        {
            _thread.Join();
        }
    }

    private void OnCancelled(WorkItem item)
    {
        lock (_gate)
        {
            if (item.Detached)
            {
                return;
            }

            _queue.Remove(item.Node!);
            Detach(item);
            item.Cancel();
        }
    }

    private void Detach(WorkItem item)
    {
        item.Detached = true;
        item.Node = null;
        if (item.HasRegistration)
        {
            item.Registration.Unregister();
            item.HasRegistration = false;
            _registrations--;
        }
    }

    private void DrainWhere(Func<WorkItem, bool> predicate, Func<Exception> error)
    {
        for (LinkedListNode<WorkItem>? node = _queue.First; node is not null;)
        {
            LinkedListNode<WorkItem>? next = node.Next;
            if (predicate(node.Value))
            {
                _queue.Remove(node);
                Detach(node.Value);
                node.Value.Fail(error());
            }

            node = next;
        }
    }

    private void FaultSession(WindowsDesktopException fault)
    {
        _sessionFault ??= fault;
        DrainWhere(static _ => true, () => SessionFaulted(fault));
    }

    private void FaultInput(WindowsDesktopException fault)
    {
        _inputFault ??= fault;
        DrainWhere(static item => item.Kind == WorkKind.Click, () => InputFaulted(fault));
    }

    private static WindowsDesktopException SessionFaulted(WindowsDesktopException cause) =>
        new(WindowsDesktopFailure.SessionFaulted, "the Windows desktop session is faulted and no longer accepts work", cause);

    private static WindowsDesktopException InputFaulted(WindowsDesktopException cause) =>
        new(WindowsDesktopFailure.InputFaulted, "mouse input is disabled for this session because a button release was not confirmed", cause);

    private void Run()
    {
        nint saved = 0;
        bool contextChanged = false;
        try
        {
            StartDpiContext(out saved, out contextChanged);
        }
        catch (Exception e)
        {
            WindowsDesktopException failure = e as WindowsDesktopException
                ?? new WindowsDesktopException(WindowsDesktopFailure.StartupFailed, $"per-monitor DPI setup failed: {e.Message}", e);
            if (contextChanged && saved != 0 && TryRestore(saved) is { } restoreError)
            {
                failure.AttachCleanupErrors([restoreError]);
            }

            _startupError = failure;
            _started.Set();
            return;
        }

        _started.Set();
        try
        {
            Loop();
        }
        catch (Exception e)
        {
            lock (_gate)
            {
                FaultSession(new WindowsDesktopException(WindowsDesktopFailure.WorkerFaulted, $"the worker failed: {e.Message}", e));
            }
        }
        finally
        {
            ExitError = TryRestore(saved);
        }
    }

    private void StartDpiContext(out nint saved, out bool changed)
    {
        saved = 0;
        changed = false;
        _native.ProbeDpiApis();
        saved = _native.GetThreadDpiContext();
        if (saved == 0)
        {
            throw new WindowsDesktopException(WindowsDesktopFailure.StartupFailed, "the thread DPI awareness context could not be read");
        }

        changed = true;
        if (_native.SetThreadDpiContext(PerMonitorAwareV2) == 0)
        {
            changed = false;
            throw new WindowsDesktopException(WindowsDesktopFailure.StartupFailed, "per-monitor DPI awareness v2 could not be set on the worker thread");
        }

        if (!_native.AreDpiContextsEqual(_native.GetThreadDpiContext(), PerMonitorAwareV2))
        {
            throw new WindowsDesktopException(WindowsDesktopFailure.StartupFailed, "per-monitor DPI awareness v2 is not active on the worker thread");
        }
    }

    private Exception? TryRestore(nint saved)
    {
        try
        {
            return _native.SetThreadDpiContext(saved) == 0
                ? new WindowsDesktopException(WindowsDesktopFailure.StartupFailed, "the previous thread DPI context could not be restored")
                : null;
        }
        catch (Exception e)
        {
            return e;
        }
    }

    private void Loop()
    {
        while (true)
        {
            WorkItem item;
            lock (_gate)
            {
                WorkItem? next = null;
                while (next is null)
                {
                    while (_queue.Count == 0 && !_disposed && _sessionFault is null)
                    {
                        Monitor.Wait(_gate);
                    }

                    if (_queue.Count == 0)
                    {
                        return;
                    }

                    WorkItem candidate = _queue.First!.Value;
                    _queue.RemoveFirst();
                    Detach(candidate);
                    if (candidate.Kind == WorkKind.Click && _inputFault is { } fault)
                    {
                        candidate.Fail(InputFaulted(fault));
                        continue;
                    }

                    next = candidate;
                }

                item = next;
            }

            item.Execute(_native, AfterDequeue is { } hook ? () => hook(item.Kind) : null);
            Exception? error = item.Error;
            if (error is not null)
            {
                lock (_gate)
                {
                    error = Classify(error);
                }
            }

            item.Complete(error);
        }
    }

    private Exception Classify(Exception error)
    {
        switch (error)
        {
            case OperationCanceledException:
                return error;
            case WindowsDesktopException { FaultScope: WindowsDesktopFaultScope.Session } session:
                FaultSession(session);
                return error;
            case WindowsDesktopException { FaultScope: WindowsDesktopFaultScope.Input } input:
                FaultInput(input);
                return error;
            case WindowsDesktopException:
                return error;
            default:
                var wrapped = new WindowsDesktopException(WindowsDesktopFailure.WorkerFaulted, $"a native operation failed unexpectedly: {error.Message}", error);
                FaultSession(wrapped);
                return wrapped;
        }
    }

    private abstract class WorkItem(WindowsDesktopWorker owner, WorkKind kind)
    {
        public WindowsDesktopWorker Owner { get; } = owner;

        public WorkKind Kind { get; } = kind;

        public LinkedListNode<WorkItem>? Node { get; set; }

        public bool Detached { get; set; }

        public CancellationTokenRegistration Registration { get; set; }

        public bool HasRegistration { get; set; }

        public Exception? Error { get; protected set; }

        public abstract void Execute(IWindowsDesktopNative native, Action? beforeOperation);

        public abstract void Complete(Exception? error);

        public abstract void Fail(Exception error);

        public abstract void Cancel();
    }

    private sealed class WorkItem<T>(WindowsDesktopWorker owner, WorkKind kind, Func<IWindowsDesktopNative, T> operation, CancellationToken token)
        : WorkItem(owner, kind)
    {
        private readonly TaskCompletionSource<T> _completion = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private T? _result;

        public Task<T> Task => _completion.Task;

        public override void Execute(IWindowsDesktopNative native, Action? beforeOperation)
        {
            try
            {
                beforeOperation?.Invoke();
                _result = operation(native);
            }
            catch (Exception e)
            {
                Error = e;
            }
        }

        public override void Complete(Exception? error)
        {
            if (error is OperationCanceledException cancelled)
            {
                _completion.TrySetCanceled(cancelled.CancellationToken.IsCancellationRequested ? cancelled.CancellationToken : token);
            }
            else if (error is not null)
            {
                _completion.TrySetException(error);
            }
            else
            {
                _completion.TrySetResult(_result!);
            }
        }

        public override void Fail(Exception error) => _completion.TrySetException(error);

        public override void Cancel() => _completion.TrySetCanceled(token);
    }
}
