using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Ventrail.Models;
using Ventrail.Services.Contracts;
using Ventrail.Services.Implementations.Dht;
using Ventrail.Services.Implementations.Security;

namespace Ventrail.Services.Implementations;

/// <summary>
/// Pairing: two computers agree, once, to trust each other's certificate. Both screens show the
/// same 6-digit code (PairingCode) and both people confirm it. Over the encrypted connection:
///
///   receiver → PAIR &lt;hash of its random number&gt; &lt;peer id&gt; &lt;name&gt;
///   sender   → NONCE &lt;random number&gt;
///   receiver → REVEAL &lt;random number&gt;             (both sides can now show the code)
///   sender   → WAIT ... then PAIRED, or ERROR DECLINED &lt;message&gt;
///   receiver → CONFIRM                              (only if its user also confirmed the code)
///   sender   → OK
///
/// Each side saves the other's certificate fingerprint only after both people confirmed.
/// </summary>
public partial class NetworkNodeCoordinator
{
    private const string NotPairedWord = "NOT-PAIRED";
    private const string DeclinedWord = "DECLINED";
    private static readonly TimeSpan HandshakeTimeout = TimeSpan.FromSeconds(15);
    private static readonly TimeSpan PairingWait = TimeSpan.FromMinutes(3);   // time for the people to compare codes

    private readonly Lazy<NodeIdentity> _identity;
    private readonly TrustedPeerStore _trust;

    private NodeIdentity Identity => _identity.Value;

    public string Fingerprint => Identity.Fingerprint;

    public Func<PairingRequest, CancellationToken, Task<bool>>? PairingApprover { get; set; }

    public event EventHandler<PairingRequest>? PeerPaired;

    public bool IsPaired(string peerId)
    {
        return _trust.FingerprintFor(peerId) != null;
    }

    public bool Unpair(string peerId)
    {
        bool removed = _trust.Remove(peerId);
        if (removed)
        {
            PeersChanged?.Invoke(this, EventArgs.Empty);
        }

        return removed;
    }

    // ---------- the computer that asks to pair ----------

    public bool PairWith(string peerId, Func<string, CancellationToken, Task<bool>> confirmCode)
    {
        RequireListening();
        return Run(async () =>
        {
            using var overall = new CancellationTokenSource(PairingWait + TimeSpan.FromSeconds(30));
            using var session = await OpenSessionAsync(peerId, overall.Token, forPairing: true);

            byte[] ownNonce = PairingCode.NewNonce();
            await session.SendAsync($"PAIR {PairingCode.Commit(ownNonce)} {LocalPeerId} {DisplayName}", overall.Token);
            string[] w = Words(await ReadAnswerAsync(session, overall.Token));
            if (w.Length >= 2 && w[0] == "ERROR")
            {
                throw AnswerError(session.Peer, w);
            }

            if (w.Length != 2 || w[0] != "NONCE" || !PairingCode.TryParseHex(w[1], PairingCode.NonceBytes, out byte[] theirNonce))
            {
                throw ProtocolError(session.Peer, w);
            }

            await session.SendAsync($"REVEAL {Convert.ToHexString(ownNonce).ToLowerInvariant()}", overall.Token);
            string code = PairingCode.Compute(session.RemoteFingerprint, Identity.Fingerprint, theirNonce, ownNonce);

            // Both people decide at the same time; whoever says no first ends it.
            using var closeQuestion = new CancellationTokenSource();
            Task<bool> mine = confirmCode(code, closeQuestion.Token);
            Task<string?> theirs = ReadAnswerAsync(session, overall.Token);
            _ = theirs.ContinueWith(t => t.Exception, TaskContinuationOptions.OnlyOnFaulted);   // observed if we stop early

            if (await Task.WhenAny(mine, theirs) == theirs && !IsPairedAnswer(theirs))
            {
                closeQuestion.Cancel();   // the other computer declined or went away: close the question here
                await IgnoreAsync(mine);
                string[] answer;
                try
                {
                    answer = Words(await theirs);
                }
                catch (Exception ex) when (ex is IOException or System.Net.Sockets.SocketException)
                {
                    throw new VentrailException($"{session.Peer.Title} stopped answering, so pairing was cancelled.");
                }

                throw answer.Length >= 2 && answer[0] == "ERROR" ? AnswerError(session.Peer, answer) : ProtocolError(session.Peer, answer);
            }

            bool confirmed;
            try
            {
                confirmed = await mine;
            }
            catch (OperationCanceledException)
            {
                confirmed = false;
            }

            if (!confirmed)
            {
                return false;   // disposing the session tells the other computer
            }

            string[] reply = Words(await theirs);
            if (reply.Length >= 2 && reply[0] == "ERROR")
            {
                throw AnswerError(session.Peer, reply);
            }

            if (reply is not ["PAIRED"])
            {
                throw ProtocolError(session.Peer, reply);
            }

            await session.SendAsync("CONFIRM", overall.Token);
            string[] ack = Words(await ReadAnswerAsync(session, overall.Token));
            if (ack is not ["OK"])
            {
                throw ProtocolError(session.Peer, ack);
            }

            _trust.Add(peerId, session.Peer.Title, session.RemoteFingerprint);
            await session.SendAsync("BYE", overall.Token);
            PeerPaired?.Invoke(this, new PairingRequest
            {
                PeerId = peerId, Name = session.Peer.Title, IPAddress = session.Peer.IPAddress, Code = code
            });
            PeersChanged?.Invoke(this, EventArgs.Empty);
            return true;
        });

        static bool IsPairedAnswer(Task<string?> answer)
        {
            return answer.IsCompletedSuccessfully && answer.Result?.Trim() == "PAIRED";
        }
    }

    private static async Task IgnoreAsync(Task task)
    {
        try
        {
            await task;
        }
        catch (Exception) { }
    }

    // ---------- the computer that is asked ----------

    // Answers one PAIR request. True when both people confirmed and the other computer is now trusted.
    private async Task<bool> ServePairingAsync(Session session, string commit, string peerId, string name, CancellationToken stop)
    {
        if (!PairingCode.TryParseHex(commit, 32, out byte[] commitBytes) || !peerId.StartsWith("vt-") ||
            !DhtKey.IsValid(peerId) || peerId == LocalPeerId)
        {
            await session.SendAsync("ERROR Unknown request.", stop);
            return false;
        }

        var approver = PairingApprover;
        if (approver is null)
        {
            await session.SendAsync($"ERROR {DeclinedWord} {DisplayName} is not accepting pairing requests right now.", stop);
            return false;
        }

        byte[] ownNonce = PairingCode.NewNonce();
        await session.SendAsync($"NONCE {Convert.ToHexString(ownNonce).ToLowerInvariant()}", stop);

        string[] reveal;
        using (var wait = CancellationTokenSource.CreateLinkedTokenSource(stop))
        {
            wait.CancelAfter(HandshakeTimeout);
            reveal = Words(await session.ReadLineAsync(wait.Token));
        }

        // The random number must be the one promised in PAIR, or the code could have been chosen.
        if (reveal.Length != 2 || reveal[0] != "REVEAL" ||
            !PairingCode.TryParseHex(reveal[1], PairingCode.NonceBytes, out byte[] theirNonce) ||
            !System.Security.Cryptography.CryptographicOperations.FixedTimeEquals(
                System.Security.Cryptography.SHA256.HashData(theirNonce), commitBytes))
        {
            await session.SendAsync("ERROR Pairing failed: the other computer's answer did not match.", stop);
            return false;
        }

        var request = new PairingRequest
        {
            PeerId = peerId,
            Name = DiscoveryMessage.CleanName(name),
            IPAddress = session.Peer.IPAddress,
            Code = PairingCode.Compute(Identity.Fingerprint, session.RemoteFingerprint, ownNonce, theirNonce)
        };

        // Ask this computer's user, saying "WAIT" every 2 s so the other computer keeps waiting.
        bool allowed = false;
        using (var question = CancellationTokenSource.CreateLinkedTokenSource(stop))
        {
            question.CancelAfter(PairingWait);
            Task<bool> ask = approver(request, question.Token);
            try
            {
                while (await Task.WhenAny(ask, Task.Delay(KeepAliveEvery, question.Token)) != ask)
                {
                    await session.SendAsync("WAIT", stop);
                }

                allowed = await ask;
            }
            catch (OperationCanceledException) when (!stop.IsCancellationRequested)
            {
                allowed = false;   // nobody answered in time
            }
            catch (Exception ex) when (ex is IOException or ObjectDisposedException)
            {
                question.Cancel();   // the other computer cancelled: close the question here
                throw;
            }
        }

        if (!allowed)
        {
            await session.SendAsync($"ERROR {DeclinedWord} Pairing was not allowed on {DisplayName}.", stop);
            return false;
        }

        await session.SendAsync("PAIRED", stop);
        string[] confirm;
        using (var wait = CancellationTokenSource.CreateLinkedTokenSource(stop))
        {
            wait.CancelAfter(PairingWait);   // the other person may still be comparing the code
            confirm = Words(await session.ReadLineAsync(wait.Token));
        }

        if (confirm is not ["CONFIRM"])
        {
            return false;   // cancelled on the other computer
        }

        _trust.Add(peerId, request.Name, session.RemoteFingerprint);
        await session.SendAsync("OK", stop);
        PeerPaired?.Invoke(this, request);
        PeersChanged?.Invoke(this, EventArgs.Empty);
        return true;
    }
}
