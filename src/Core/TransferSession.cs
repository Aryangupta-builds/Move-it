using System.Net.Sockets;

namespace MoveIt;

// Discovered -> Selected -> Pairing -> Connected -> AwaitingApproval -> Transferring -> Completed / Cancelled / Failed.
// Steps a protocol does not have are skipped. The order only goes forward, except Transferring -> Connected (a lost link that came back).
public enum SessionState { Discovered, Selected, Pairing, Connected, AwaitingApproval, Transferring, Completed, Cancelled, Failed }
public enum PairingState { NotStarted, InProgress, Paired, Failed }
public enum PermissionState { NotAsked, Waiting, Allowed, Denied }
public enum SessionErrorKind { Unreachable, PairingRefused, PermissionDenied, Disconnected, LocalFile, Other }

public sealed record SessionError(SessionErrorKind Kind, string Message);
public sealed record TransferState(long Done, long Total, string File, int Index, int Count);
public sealed record SessionSnapshot(SessionState State, PairingState Pairing, PermissionState Permission, TransferState? Transfer, SessionError? Error)
{
    public bool Finished => State is SessionState.Completed or SessionState.Cancelled or SessionState.Failed;
}

// The record of one transfer with one device. It moves no data: the existing engines do, and tell it what happened.
// Every method returns false when the step is not allowed from the present state. Changed may be raised on a worker thread; read Now.
public sealed class TransferSession
{
    readonly object gate = new();
    readonly CancellationTokenSource cts = new();   // no timer and no links, so nothing needs disposing
    SessionSnapshot now = new(SessionState.Discovered, PairingState.NotStarted, PermissionState.NotAsked, null, null);

    public Guid Id { get; } = Guid.NewGuid();
    public DiscoveredDevice Device { get; }
    public bool Incoming { get; }   // this laptop is the receiving side (Receive radar); false = this laptop sends
    public SessionSnapshot Now { get { lock (gate) return now; } }
    public CancellationToken Token => cts.Token;   // give this to the engine that does the work
    public event Action<TransferSession>? Changed;

    public TransferSession(DiscoveredDevice device, bool incoming = false) { Device = device; Incoming = incoming; }

    public bool Select() => Apply(s => s.State == SessionState.Discovered ? s with { State = SessionState.Selected } : null);

    public bool BeginPairing() => Apply(s => s.State == SessionState.Selected ? s with { State = SessionState.Pairing, Pairing = PairingState.InProgress } : null);

    // from Selected: a device that was paired before; from Transferring: reconnected
    public bool Connected() => Apply(s => s.State is SessionState.Selected or SessionState.Pairing or SessionState.Transferring
        ? s with { State = SessionState.Connected, Pairing = PairingState.Paired } : null);

    public bool AwaitApproval() => Apply(s => s.State == SessionState.Connected && s.Permission != PermissionState.Allowed
        ? s with { State = SessionState.AwaitingApproval, Permission = PermissionState.Waiting } : null);

    // the answer of the person on the receiving side; "no" ends the session
    public bool Decide(bool allowed) => Apply(s => s.State != SessionState.AwaitingApproval || s.Permission != PermissionState.Waiting ? null
        : allowed ? s with { Permission = PermissionState.Allowed }
        : s with { State = SessionState.Failed, Permission = PermissionState.Denied, Error = new(SessionErrorKind.PermissionDenied, "The other device did not allow the transfer.") });

    public bool Report(Prog p) => Progress(new(p.Done, p.Total, p.File, p.Index, p.Count));
    public bool Report(PhoneProgress p) => Progress(new(p.Done, p.Total, p.File, p.Index, p.Count));

    // nothing moves before the device is connected, or while an asked approval is still open
    bool Progress(TransferState t) => Apply(s => s.State is SessionState.Connected or SessionState.Transferring
        || (s.State == SessionState.AwaitingApproval && s.Permission == PermissionState.Allowed)
        ? s with { State = SessionState.Transferring, Transfer = t } : null);

    // from Connected too: a transfer that was over before any progress report (very small files)
    public bool Complete() => Apply(s => s.State is SessionState.Transferring or SessionState.Connected ? s with { State = SessionState.Completed } : null);

    public bool Cancel() => Apply(s => s.Finished ? null : s with { State = SessionState.Cancelled });

    public bool Fail(SessionErrorKind kind, string message) => Apply(s => s.Finished ? null
        : s with { State = SessionState.Failed, Pairing = s.State == SessionState.Pairing ? PairingState.Failed : s.Pairing, Error = new(kind, message) });

    public bool Fail(Exception ex) => ex switch
    {
        RemoteCancelledException => Cancel(),
        OperationCanceledException when cts.IsCancellationRequested => Cancel(),
        OperationCanceledException => Fail(SessionErrorKind.Disconnected, "The other device did not answer in time."),
        FileNotFoundException or DirectoryNotFoundException or UnauthorizedAccessException => Fail(SessionErrorKind.LocalFile, ex.Message),
        SocketException => Fail(SessionErrorKind.Unreachable, ex.Message),
        IOException => Fail(SessionErrorKind.Disconnected, ex.Message),
        _ => Fail(SessionErrorKind.Other, ex.Message),
    };

    bool Apply(Func<SessionSnapshot, SessionSnapshot?> step)
    {
        SessionSnapshot? next;
        lock (gate) { next = step(now); if (next != null) now = next; }
        if (next == null) return false;
        if (next.State is SessionState.Cancelled or SessionState.Failed) { try { cts.Cancel(); } catch (AggregateException) { } }   // stops the engine's work
        try { Changed?.Invoke(this); } catch { }   // a page that fails to redraw must not break the transfer
        return true;
    }
}
