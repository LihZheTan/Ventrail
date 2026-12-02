using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Authentication;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using LibGit2Sharp;
using Ventrail.Models;
using TransferProgress = Ventrail.Models.TransferProgress;
using Ventrail.Services.Contracts;
using Ventrail.Services.Implementations.Dht;
using Ventrail.Services.Implementations.Security;
using Ventrail.Services.Implementations.Transfer;

namespace Ventrail.Services.Implementations;

/// <summary>
/// Sends versions between computers over TCP 4001, in blocks checked by their hash. Every
/// connection is encrypted with TLS first; then the sending computer says hello and the receiving
/// computer sends one request per line:
///
///   PAIR ...                 → pairing (see NetworkNodeCoordinator.Pairing.cs)
///   LIST                     → REPOS n, then n lines "key head branch name"
///   MANIFEST &lt;repo key&gt;      → MANIFEST hash size blockSize blockCount head branch name,
///                              then one SHA-256 per 1 MB block
///   BLOCK &lt;hash&gt; &lt;index&gt;     → DATA index length, then exactly that many bytes
///   BYE
///
/// LIST, MANIFEST and BLOCK are only answered for computers this one has paired with
/// ("ERROR NOT-PAIRED" otherwise).
/// Any problem is answered with "ERROR &lt;message&gt;". The receiver checks every block against the
/// manifest as it arrives (a damaged block is asked for again), keeps finished blocks on disk so an
/// interrupted download resumes, checks the whole package at the end, and Git then checks every
/// version inside it (RepositoryManager.ImportVersionPackage).
/// </summary>
public partial class NetworkNodeCoordinator
{
    private const long MaxPackageBytes = 16L * 1024 * 1024 * 1024;
    private const int MaxBlockAttempts = 3;
    // Each line and block has its own adaptive wait (PeerLink); these are only outer limits.
    private static readonly TimeSpan IdleTimeout = TimeSpan.FromSeconds(60);
    private static readonly TimeSpan MaxRequestTime = TimeSpan.FromMinutes(2);
    private static readonly TimeSpan ManifestWait = TimeSpan.FromMinutes(15);   // a huge repository takes a while to pack
    private static readonly TimeSpan KeepAliveEvery = TimeSpan.FromSeconds(2);   // "WAIT" while packing

    private record Offer(string Path, string Name);
    private record CachedPackage(PackageInfo Info, List<string> BlockHashes);

    private readonly string _dataFolder;
    private readonly Dictionary<string, CachedPackage> _packages = new();        // by repository key
    private readonly Dictionary<string, TransferManifest> _manifests = new();    // by package hash (receiving side)
    private readonly SemaphoreSlim _packing = new(1, 1);
    private long _bytesSent;

    /// <summary>Bytes of version data this computer has sent to others since it started.</summary>
    public long BytesSent => Interlocked.Read(ref _bytesSent);

    /// <summary>
    /// For tests only: lets a test damage blocks on their way out, to prove the receiver notices.
    /// Gets the block index and its bytes, returns the bytes to send.
    /// </summary>
    public Func<int, byte[], byte[]>? TestBlockFilter { get; set; }

    /// <summary>
    /// For tests only: gets a copy of every byte this computer sends or receives on its outgoing
    /// connections, as they travel on the network (after encryption), to prove nothing is readable.
    /// </summary>
    public Action<byte[]>? TestWireTap { get; set; }

    private string Outbox => Path.Combine(_dataFolder, "outbox");
    private string Inbox => Path.Combine(_dataFolder, "inbox");

    // ---------- receiving side ----------

    /// <summary>The repositories a peer currently shares, with its latest version of each.</summary>
    public List<OfferedRepository> ListRepositories(string peerId)
    {
        return Run(async () =>
    {
        using var timeout = new CancellationTokenSource(MaxRequestTime);
        using var session = await OpenSessionAsync(peerId, timeout.Token);
        await session.SendAsync("LIST", timeout.Token);
        string[] head = Words(await ReadAnswerAsync(session, timeout.Token));
        if (head.Length >= 2 && head[0] == "ERROR")
        {
            throw AnswerError(session.Peer, head);
        }

        if (head.Length != 2 || head[0] != "REPOS" || !int.TryParse(head[1], out int count) || count is < 0 or > 100)
        {
            throw ProtocolError(session.Peer, head);
        }

        var list = new List<OfferedRepository>();
        for (int i = 0; i < count; i++)
        {
            string[] w = Words(await ReadAnswerAsync(session, timeout.Token), 4);
            if (w.Length == 4 && DhtKey.IsValid(w[0]) && w[0].StartsWith("rp-") && IsCommitHash(w[1]))
            {
                list.Add(new OfferedRepository
                {
                    PeerId = peerId,
                    PeerName = session.Peer.Title,
                    Key = w[0],
                    HeadHash = w[1],
                    Branch = w[2],
                    Name = OfferedRepository.SafeFolderName(w[3])
                });
            }
        }
        await session.SendAsync("BYE", timeout.Token);
        return list;
    });
    }

    /// <summary>Asks the peer to prepare its latest version of a repository and describe it (no data yet).</summary>
    public TransferManifest RequestVersion(string peerId, string repositoryKey)
    {
        return Run(async () =>
    {
        using var timeout = new CancellationTokenSource(ManifestWait);
        using var session = await OpenSessionAsync(peerId, timeout.Token);
        await session.SendAsync($"MANIFEST {repositoryKey}", timeout.Token);
        string[] w = Words(await ReadAnswerAsync(session, timeout.Token), 8);
        if (w.Length >= 2 && w[0] == "ERROR")
        {
            throw AnswerError(session.Peer, Words(string.Join(' ', w)));
        }

        if (w.Length != 8 || w[0] != "MANIFEST" || !BlockHashing.IsHash(w[1]) ||
            !long.TryParse(w[2], out long size) || size <= 0 || size > MaxPackageBytes ||
            !int.TryParse(w[3], out int blockSize) || blockSize != BlockHashing.BlockSize ||
            !int.TryParse(w[4], out int blocks) || blocks != (int)((size + blockSize - 1) / blockSize) ||
            !IsCommitHash(w[5]))
        {
            throw ProtocolError(session.Peer, w);
        }

        var manifest = new TransferManifest
        {
            PeerId = peerId,
            RepositoryKey = repositoryKey,
            PackageHash = w[1],
            Size = size,
            BlockSize = blockSize,
            HeadHash = w[5],
            Branch = w[6],
            Name = OfferedRepository.SafeFolderName(w[7])
        };
        for (int i = 0; i < blocks; i++)
        {
            string? line = (await ReadAnswerAsync(session, timeout.Token))?.Trim();
            if (!BlockHashing.IsHash(line))
            {
                throw ProtocolError(session.Peer, new[] { line ?? "" });
            }

            manifest.BlockHashes.Add(line!);
        }
        await session.SendAsync("BYE", timeout.Token);
        lock (_gate)
        {
            _manifests[manifest.PackageHash] = manifest;
        }

        return manifest;
    });
    }

    /// <summary>Downloads a package described earlier by RequestVersion.</summary>
    public bool TransferData(string peerId, string dataHash)
    {
        TransferManifest? manifest;
        lock (_gate)
        {
            _manifests.TryGetValue(dataHash, out manifest);
        }

        if (manifest is null || manifest.PeerId != peerId)
        {
            throw new VentrailException("Ask that computer for its latest version first.");
        }

        DownloadPackage(manifest, null, CancellationToken.None);
        return true;
    }

    /// <summary>
    /// Streams the package block by block and returns the path of the verified file (in the inbox).
    /// Blocks already on disk from an interrupted download are checked and kept.
    /// </summary>
    public string DownloadPackage(TransferManifest manifest, IProgress<TransferProgress>? progress, CancellationToken cancel)
    {
        Directory.CreateDirectory(Inbox);
        string final = Path.Combine(Inbox, manifest.PackageHash + ".vtpk");
        if (File.Exists(final) && BlockHashing.FileSha256(final) == manifest.PackageHash)
        {
            return final;
        }

        string part = final + ".part";

        return Run(async () =>
        {
            int count = manifest.BlockCount, done = 0, resumed = 0, retried = 0, stalled = 0;
            long bytesDone = 0, fetched = 0;
            var started = System.Diagnostics.Stopwatch.StartNew();
            var missing = new List<int>();
            using (var file = new FileStream(part, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None))
            {
                bool resuming = file.Length == manifest.Size;
                file.SetLength(manifest.Size);
                var buffer = new byte[manifest.BlockSize];
                for (int i = 0; i < count; i++)
                {
                    int length = BlockLength(manifest, i);
                    if (resuming)
                    {
                        file.Position = (long)i * manifest.BlockSize;
                        if (BlockHashing.ReadFull(file, buffer) >= length &&
                            BlockHashing.Sha256(buffer.AsSpan(0, length)) == manifest.BlockHashes[i])
                        {
                            done++;
                            resumed++;
                            bytesDone += length;
                            continue;
                        }
                    }
                    missing.Add(i);
                }
                Report();

                Session? session = null;
                var link = Link(manifest.PeerId);
                try
                {
                    foreach (int i in missing)
                    {
                        int length = BlockLength(manifest, i);
                        TimeSpan waited = TimeSpan.Zero;
                        for (int attempt = 1; ; attempt++)
                        {
                            cancel.ThrowIfCancellationRequested();
                            try
                            {
                                session ??= await OpenSessionAsync(manifest.PeerId, cancel);
                                // The wait follows this peer's measured speed, doubled on every retry.
                                using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancel);
                                waited = link.BlockTimeout(length) * (1 << (attempt - 1));
                                timeout.CancelAfter(waited);
                                var clock = System.Diagnostics.Stopwatch.StartNew();
                                byte[]? data = await FetchBlockAsync(session, manifest.PackageHash, i, length, timeout.Token);
                                if (data != null && BlockHashing.Sha256(data) == manifest.BlockHashes[i])
                                {
                                    link.Throughput.Observe(length, clock.Elapsed);
                                    fetched += length;
                                    file.Position = (long)i * manifest.BlockSize;
                                    await file.WriteAsync(data, cancel);
                                    break;
                                }
                            }
                            catch (Exception ex) when (ex is IOException or SocketException ||
                                                       ex is OperationCanceledException && !cancel.IsCancellationRequested)
                            {
                                if (ex is OperationCanceledException)
                                {
                                    stalled++;
                                    link.Throughput.TimedOut(length, waited);
                                }
                                session?.Dispose();   // broken or silent connection: open a new one
                                session = null;
                            }
                            retried++;
                            if (attempt >= MaxBlockAttempts)
                            {
                                throw new VentrailException(stalled >= MaxBlockAttempts
                                    ? $"{manifest.Name}: the other computer stopped sending (block {i + 1} of {count}), so the " +
                                      "download stopped. The blocks received so far are kept; try again to continue."
                                    : $"Block {i + 1} of {count} kept arriving damaged or not at all, so the download " +
                                      "stopped. The blocks received so far are kept; try again to continue.");
                            }
                        }
                        done++;
                        bytesDone += length;
                        Report();
                    }
                    if (session != null)
                    {
                        await session.SendAsync("BYE", cancel);
                    }
                }
                finally
                {
                    session?.Dispose();
                }
            }

            if (BlockHashing.FileSha256(part) != manifest.PackageHash)
            {
                File.Delete(part);
                throw new VentrailException("The downloaded version package didn't match its fingerprint, so it was thrown away.");
            }
            File.Move(part, final, overwrite: true);
            return final;

            void Report()
            {
                progress?.Report(new TransferProgress
                {
                    BlocksDone = done,
                    BlockCount = count,
                    BytesDone = bytesDone,
                    TotalBytes = manifest.Size,
                    BlocksResumed = resumed,
                    BlocksRetried = retried,
                    BytesPerSecond = fetched > 0 ? fetched / Math.Max(0.001, started.Elapsed.TotalSeconds) : 0
                });
            }
        });
    }

    // One block, or null if the answer was wrong (it is then asked for again).
    private static async Task<byte[]?> FetchBlockAsync(Session session, string packageHash, int index, int length,
                                                       CancellationToken cancel)
    {
        await session.SendAsync($"BLOCK {packageHash} {index}", cancel);
        string[] w = Words(await session.ReadLineAsync(cancel));
        if (w.Length == 3 && w[0] == "DATA" && w[1] == index.ToString() && int.TryParse(w[2], out int n) && n == length)
        {
            var data = new byte[length];
            await session.ReadExactlyAsync(data, cancel);
            return data;
        }
        if (w.Length > 0 && w[0] == "ERROR")
        {
            throw AnswerError(session.Peer, w);
        }

        throw new IOException("Unexpected answer");   // out of step: reconnect
    }

    private static int BlockLength(TransferManifest m, int index)
    {
        return (int)Math.Min(m.BlockSize, m.Size - (long)index * m.BlockSize);
    }

    /// <summary>
    /// Connects to a peer, encrypts the connection (TLS) and checks its hello: the computer that
    /// answers must have the peer id discovery promised, so a wrong or reused address is noticed.
    /// Unless the connection is for pairing, the peer must also show the certificate saved when the
    /// two computers paired; otherwise nothing is sent and NotPairedException is thrown.
    /// </summary>
    private async Task<Session> OpenSessionAsync(string peerId, CancellationToken cancel, bool forPairing = false)
    {
        var peer = _table.Find(peerId)
                   ?? throw new VentrailException("Ventrail no longer knows this computer. Search for peers again.");
        var certificate = Identity.Certificate;   // made before the clock starts (the first time takes a moment)
        var client = new TcpClient(AddressFamily.InterNetwork);
        var session = new Session(client, peer) { WireTap = TestWireTap };
        var link = Link(peerId);
        string? hello;
        bool encryptionFailed = false;
        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancel);
            timeout.CancelAfter(link.ConnectTimeout);   // from this peer's round-trip time
            // The TLS handshake doesn't always stop when its token is cancelled; closing the socket does.
            using var abort = timeout.Token.Register(client.Dispose);
            var clock = System.Diagnostics.Stopwatch.StartNew();
            await client.ConnectAsync(IPAddress.Parse(peer.IPAddress), peer.Port, timeout.Token);
            await session.StartAsClientAsync(certificate, timeout.Token);
            hello = await session.ReadLineAsync(timeout.Token);
            if (hello != null)
            {
                link.Rtt.Observe(clock.Elapsed / 3);   // connect + TLS handshake + hello = about three round trips
            }
        }
        catch (AuthenticationException)
        {
            hello = null;
            encryptionFailed = true;
        }
        catch (Exception ex) when (ex is SocketException or IOException ||
                                   ex is OperationCanceledException or ObjectDisposedException && !cancel.IsCancellationRequested)
        {
            hello = null;
        }
        catch
        {
            session.Dispose();
            throw;
        }

        if (hello is null)
        {
            session.Dispose();
            cancel.ThrowIfCancellationRequested();
            throw new VentrailException(encryptionFailed
                ? $"Could not set up an encrypted connection with {peer.Title}. Both computers need the same Ventrail version."
                : $"{peer.Title} didn't answer on port {peer.Port}. Check that sharing is " +
                  "switched on there and that its firewall allows Ventrail.");
        }
        if (hello.Trim() != $"{HelloPrefix} {peerId}")
        {
            session.Dispose();
            _table.Remove(peerId);
            PeersChanged?.Invoke(this, EventArgs.Empty);
            throw new VentrailException($"The computer at {peer.IPAddress} is no longer {peer.Title}. " +
                                        "Search for peers again.");
        }

        if (!forPairing)
        {
            string? expected = _trust.FingerprintFor(peerId);
            if (expected != session.RemoteFingerprint)
            {
                session.Dispose();
                throw expected is null
                    ? new NotPairedException(peerId, $"Pair with {peer.Title} first. Both screens show the same code, " +
                                                     "and you only have to do this once.")
                    : new NotPairedException(peerId, $"{peer.Title} is not the computer you paired with before: its " +
                                                     "security certificate changed. If Ventrail was reinstalled there, pair " +
                                                     "again; if not, don't trust it.", identityChanged: true);
            }
        }
        return session;
    }

    // "ERROR ..." from the other computer, as a message for the user.
    private static VentrailException AnswerError(PeerNode peer, string[] words)
    {
        if (words.Length >= 2 && words[1] == NotPairedWord)
        {
            return new NotPairedException(peer.PeerId, $"{peer.Title} has not paired with this computer, or has " +
                                                       "forgotten it. Pair again to continue.");
        }
        if (words.Length >= 3 && words[1] == DeclinedWord)
        {
            return new VentrailException(string.Join(' ', words[2..]));
        }

        return new VentrailException($"{peer.Title}: {string.Join(' ', words.Skip(1))}");
    }

    /// <summary>
    /// Reads one answer line, waiting as long as this peer's round-trip time suggests. A busy
    /// sender says "WAIT" every 2 s (e.g. while packing a big repository), which restarts the wait, so
    /// a slow sender is given time but a frozen one is noticed within seconds.
    /// </summary>
    private async Task<string?> ReadAnswerAsync(Session session, CancellationToken overall)
    {
        var link = Link(session.Peer.PeerId);
        while (true)
        {
            using var wait = CancellationTokenSource.CreateLinkedTokenSource(overall);
            wait.CancelAfter(link.LineTimeout);
            string? line;
            try
            {
                line = await session.ReadLineAsync(wait.Token);
            }
            catch (OperationCanceledException) when (!overall.IsCancellationRequested)
            {
                link.Rtt.Backoff();
                throw new VentrailException($"{session.Peer.Title} stopped answering. Try again in a moment.");
            }
            catch (OperationCanceledException)
            {
                throw new VentrailException($"{session.Peer.Title} is taking too long to answer. Try again later.");
            }
            if (line?.Trim() == "WAIT")
            {
                continue;
            }

            return line;
        }
    }

    private static VentrailException ProtocolError(PeerNode peer, string[] words)
    {
        return new($"{peer.Title} sent an answer Ventrail doesn't understand ({string.Join(' ', words).Truncate(60)}). " +
            "Both computers may need the same Ventrail version.");
    }

    private static bool IsCommitHash(string s)
    {
        return s.Length == 40 && s.All(c => c is >= '0' and <= '9' or >= 'a' and <= 'f');
    }

    // Splits a line into at most max words; the last word keeps any spaces (used for names).
    private static string[] Words(string? line, int max = int.MaxValue)
    {
        return line is null ? Array.Empty<string>() : line.Trim().Split(' ', max, StringSplitOptions.RemoveEmptyEntries);
    }

    // ---------- sending side ----------

    private async Task ServeAsync(TcpClient client, CancellationToken stop)
    {
        var from = (client.Client.RemoteEndPoint as IPEndPoint)?.Address.MapToIPv4().ToString() ?? "";
        using var session = new Session(client, new PeerNode { IPAddress = from });
        try
        {
            await ActLikeTestNetworkAsync(stop);
            using (var handshake = CancellationTokenSource.CreateLinkedTokenSource(stop))
            using (handshake.Token.Register(client.Dispose))   // a computer that never finishes the handshake
            {
                handshake.CancelAfter(HandshakeTimeout);
                await session.StartAsServerAsync(Identity.Certificate, handshake.Token);
            }
            // Only paired computers may see or download what this computer shares.
            bool paired = _trust.IsTrustedFingerprint(session.RemoteFingerprint);
            await session.SendAsync($"{HelloPrefix} {LocalPeerId}", stop);
            while (true)
            {
                using var idle = CancellationTokenSource.CreateLinkedTokenSource(stop);
                idle.CancelAfter(IdleTimeout);
                string? line = await session.ReadLineAsync(idle.Token);
                string[] w = Words(line);
                if (w.Length == 0 || w[0] == "BYE")
                {
                    return;
                }

                await ActLikeTestNetworkAsync(stop);
                switch (w[0])
                {
                    case "PAIR" when Words(line, 4) is { Length: 4 } pair:
                        if (!await ServePairingAsync(session, pair[1], pair[2], pair[3], stop))
                        {
                            return;
                        }

                        paired = true;
                        break;
                    case "LIST" or "MANIFEST" or "BLOCK" when !paired:
                        await session.SendAsync($"ERROR {NotPairedWord} This computer has not been paired with yours.", stop);
                        break;
                    case "LIST":
                        await SendListAsync(session, stop);
                        break;
                    case "MANIFEST" when w.Length == 2:
                        await SendManifestAsync(session, w[1], stop);
                        break;
                    case "BLOCK" when w.Length == 3 && int.TryParse(w[2], out int index):
                        await SendBlockAsync(session, w[1], index, stop);
                        break;
                    default:
                        await session.SendAsync("ERROR Unknown request.", stop);
                        return;
                }
            }
        }
        catch (Exception ex) when (ex is IOException or SocketException or OperationCanceledException or
                                       ObjectDisposedException or AuthenticationException)
        {
            // The other computer went away, was silent too long, could not set up encryption,
            // or sharing was switched off.
        }
    }

    private async Task SendListAsync(Session session, CancellationToken stop)
    {
        KeyValuePair<string, Offer>[] offers;
        lock (_gate)
        {
            offers = _provided.ToArray();
        }

        var lines = new List<string>();
        foreach (var (key, offer) in offers)
        {
            try
            {
                using var repo = new Repository(offer.Path);
                if (repo.Head.Tip is { } tip)
                {
                    lines.Add($"{key} {tip.Sha} {SafeWord(repo.Head.FriendlyName)} {offer.Name}");
                }
            }
            catch (Exception ex) when (ex is LibGit2SharpException or IOException) { }   // folder moved or deleted
        }
        await session.SendAsync($"REPOS {lines.Count}", stop);
        foreach (string line in lines)
        {
            await session.SendAsync(line, stop);
        }
    }

    private async Task SendManifestAsync(Session session, string key, CancellationToken stop)
    {
        Offer? offer;
        lock (_gate)
        {
            _provided.TryGetValue(key, out offer);
        }

        if (offer is null)
        {
            await session.SendAsync("ERROR This repository is not shared from this computer.", stop);
            return;
        }

        CachedPackage package;
        try
        {
            // Say "WAIT" every 2 s while packing, so the receiver knows we are alive.
            var prepare = PreparePackageAsync(key, offer, stop);
            while (await Task.WhenAny(prepare, Task.Delay(KeepAliveEvery, stop)) != prepare)
            {
                await session.SendAsync("WAIT", stop);
            }

            package = await prepare;
        }
        catch (Exception ex) when (ex is VentrailException or LibGit2SharpException or IOException or UnauthorizedAccessException)
        {
            await session.SendAsync("ERROR Could not prepare the versions: " + OneLine(ex.Message), stop);
            return;
        }
        var info = package.Info;
        await session.SendAsync($"MANIFEST {info.Sha256} {info.Size} {BlockHashing.BlockSize} {package.BlockHashes.Count} " +
                                $"{info.HeadHash} {SafeWord(info.Branch)} {offer.Name}", stop);
        foreach (string hash in package.BlockHashes)
        {
            await session.SendAsync(hash, stop);
        }
    }

    private async Task SendBlockAsync(Session session, string packageHash, int index, CancellationToken stop)
    {
        CachedPackage? package;
        lock (_gate)
        {
            package = _packages.Values.FirstOrDefault(p => p.Info.Sha256 == packageHash);
        }

        if (package is null || index < 0 || index >= package.BlockHashes.Count)
        {
            await session.SendAsync("ERROR That version is no longer offered. Ask for the latest version again.", stop);
            return;
        }

        int length = (int)Math.Min(BlockHashing.BlockSize, package.Info.Size - (long)index * BlockHashing.BlockSize);
        var data = new byte[length];
        await using (var file = new FileStream(package.Info.FilePath, FileMode.Open, FileAccess.Read, FileShare.Read))
        {
            file.Position = (long)index * BlockHashing.BlockSize;
            await file.ReadExactlyAsync(data, stop);
        }
        data = TestBlockFilter?.Invoke(index, data) ?? data;
        await session.SendAsync($"DATA {index} {data.Length}", stop, flush: false);
        await session.WriteAsync(data, stop, TestConditions?.BytesPerSecond ?? 0);
        Interlocked.Add(ref _bytesSent, data.Length);
    }

    // Packs the repository once per latest version; later requests reuse the same package.
    private async Task<CachedPackage> PreparePackageAsync(string key, Offer offer, CancellationToken stop)
    {
        await _packing.WaitAsync(stop);
        try
        {
            string head;
            using (var repo = new Repository(offer.Path))
            {
                head = repo.Head.Tip?.Sha ?? throw new VentrailException("Nothing has been saved yet.");
            }

            CachedPackage? cached;
            lock (_gate)
            {
                _packages.TryGetValue(key, out cached);
            }

            if (cached != null && cached.Info.HeadHash == head && File.Exists(cached.Info.FilePath))
            {
                return cached;
            }

            if (TestConditions is { ExtraPackingTime: var extra } && extra > TimeSpan.Zero)
            {
                await Task.Delay(extra, stop);
            }

            var package = await Task.Run(() =>
            {
                var info = VersionPackage.Create(offer.Path, Outbox);
                return new CachedPackage(info, BlockHashing.BlockHashes(info.FilePath));
            }, stop);
            lock (_gate)
            {
                _packages[key] = package;
            }

            if (cached != null && cached.Info.FilePath != package.Info.FilePath)
            {
                TryDelete(cached.Info.FilePath);   // our own outdated package in the outbox
            }

            return package;
        }
        finally
        {
            _packing.Release();
        }
    }

    private static void TryDelete(string path)
    {
        try
        {
            File.Delete(path);
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }

    // Tests only (NetworkConditions): a frozen peer never answers; a slow one answers late.
    private async Task ActLikeTestNetworkAsync(CancellationToken stop)
    {
        if (TestConditions is not { } c)
        {
            return;
        }

        if (c.Stall)
        {
            await Task.Delay(Timeout.Infinite, stop);
        }

        if (c.Latency > TimeSpan.Zero)
        {
            await Task.Delay(c.Latency, stop);
        }
    }

    private static string SafeWord(string s)
    {
        return string.IsNullOrWhiteSpace(s) ? "main" : s.Replace(' ', '-');
    }

    private static string OneLine(string s)
    {
        return s.Replace('\r', ' ').Replace('\n', ' ');
    }

    /// <summary>
    /// One TCP connection, encrypted with TLS: text lines and raw block bytes over the same
    /// buffered stream. Both computers show their own certificate (mutual TLS), so each side knows
    /// exactly which computer is on the other end (RemoteFingerprint).
    /// </summary>
    private sealed class Session : IDisposable
    {
        private const int MaxLine = 4096;
        private const string TlsHostName = "ventrail";
        private readonly TcpClient _client;
        private SslStream? _tls;
        private BufferedStream? _io;

        public PeerNode Peer { get; }

        /// <summary>SHA-256 of the other computer's certificate (empty before the handshake).</summary>
        public string RemoteFingerprint { get; private set; } = string.Empty;

        public Session(TcpClient client, PeerNode peer)
        {
            _client = client;
            Peer = peer;
        }

        // The certificates are self-signed, so Windows can't vouch for them: any certificate is
        // accepted here, and Ventrail decides who to trust by its fingerprint (pairing).
        private static bool HasCertificate(object sender, X509Certificate? certificate, X509Chain? chain, SslPolicyErrors errors)
        {
            return certificate != null;
        }

        public Action<byte[]>? WireTap { get; init; }   // tests only

        public async Task StartAsClientAsync(X509Certificate2 own, CancellationToken cancel)
        {
            _client.NoDelay = true;
            Stream wire = WireTap is { } tap ? new TappedStream(_client.GetStream(), tap) : _client.GetStream();
            _tls = new SslStream(wire, leaveInnerStreamOpen: false);
            await _tls.AuthenticateAsClientAsync(new SslClientAuthenticationOptions
            {
                TargetHost = TlsHostName,
                ClientCertificates = new X509CertificateCollection { own },
                LocalCertificateSelectionCallback = (_, _, _, _, _) => own,
                RemoteCertificateValidationCallback = HasCertificate,
                CertificateRevocationCheckMode = X509RevocationMode.NoCheck,
                AllowRenegotiation = false
            }, cancel);
            Finish();
        }

        public async Task StartAsServerAsync(X509Certificate2 own, CancellationToken cancel)
        {
            _client.NoDelay = true;
            _tls = new SslStream(_client.GetStream(), leaveInnerStreamOpen: false);
            await _tls.AuthenticateAsServerAsync(new SslServerAuthenticationOptions
            {
                ServerCertificate = own,
                ClientCertificateRequired = true,
                RemoteCertificateValidationCallback = HasCertificate,
                CertificateRevocationCheckMode = X509RevocationMode.NoCheck,
                AllowRenegotiation = false
            }, cancel);
            Finish();
        }

        private void Finish()
        {
            var remote = _tls!.RemoteCertificate ?? throw new AuthenticationException("No certificate from the other computer");
            RemoteFingerprint = NodeIdentity.FingerprintOf(remote);
            _io = new BufferedStream(_tls, 64 * 1024);
        }

        private BufferedStream Io => _io ?? throw new IOException("Not connected");

        public async Task SendAsync(string line, CancellationToken cancel, bool flush = true)
        {
            await Io.WriteAsync(Encoding.UTF8.GetBytes(line + "\n"), cancel);
            if (flush)
            {
                await Io.FlushAsync(cancel);
            }
        }

        // bytesPerSecond > 0 only in tests (NetworkConditions): sends in small pieces at that speed.
        public async Task WriteAsync(byte[] data, CancellationToken cancel, long bytesPerSecond = 0)
        {
            if (bytesPerSecond <= 0)
            {
                await Io.WriteAsync(data, cancel);
                await Io.FlushAsync(cancel);
                return;
            }
            const int piece = 16 * 1024;
            for (int offset = 0; offset < data.Length; offset += piece)
            {
                int n = Math.Min(piece, data.Length - offset);
                await Io.WriteAsync(data.AsMemory(offset, n), cancel);
                await Io.FlushAsync(cancel);
                await Task.Delay(TimeSpan.FromSeconds((double)n / bytesPerSecond), cancel);
            }
        }

        // Null when the other side closed the connection.
        public async Task<string?> ReadLineAsync(CancellationToken cancel)
        {
            var bytes = new List<byte>(80);
            var one = new byte[1];
            while (true)
            {
                if (await Io.ReadAsync(one, cancel) == 0)
                {
                    return bytes.Count == 0 ? null : throw new IOException("Connection closed mid-line");
                }

                if (one[0] == '\n')
                {
                    return Encoding.UTF8.GetString(bytes.ToArray());
                }

                bytes.Add(one[0]);
                if (bytes.Count > MaxLine)
                {
                    throw new IOException("Line too long");
                }
            }
        }

        public Task ReadExactlyAsync(byte[] buffer, CancellationToken cancel)
        {
            return Io.ReadExactlyAsync(buffer, cancel).AsTask();
        }

        public void Dispose()
        {
            try
            {
                _io?.Dispose();
                _tls?.Dispose();
            }
            catch (Exception ex) when (ex is IOException or ObjectDisposedException)
            {
                // The connection was already broken; there is nothing left to flush.
            }

            _client.Dispose();
        }
    }
}

// Tests only: passes everything through, and hands a copy of each piece to a callback.
internal sealed class TappedStream(Stream inner, Action<byte[]> tap) : Stream
{
    public override bool CanRead => inner.CanRead;
    public override bool CanSeek => false;
    public override bool CanWrite => inner.CanWrite;
    public override long Length => throw new NotSupportedException();
    public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }

    public override int Read(byte[] buffer, int offset, int count)
    {
        int n = inner.Read(buffer, offset, count);
        tap(buffer.AsSpan(offset, n).ToArray());
        return n;
    }

    public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancel = default)
    {
        int n = await inner.ReadAsync(buffer, cancel);
        tap(buffer[..n].ToArray());
        return n;
    }

    public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancel)
    {
        return ReadAsync(buffer.AsMemory(offset, count), cancel).AsTask();
    }

    public override void Write(byte[] buffer, int offset, int count)
    {
        tap(buffer.AsSpan(offset, count).ToArray());
        inner.Write(buffer, offset, count);
    }

    public override ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken cancel = default)
    {
        tap(buffer.ToArray());
        return inner.WriteAsync(buffer, cancel);
    }

    public override Task WriteAsync(byte[] buffer, int offset, int count, CancellationToken cancel)
    {
        return WriteAsync(buffer.AsMemory(offset, count), cancel).AsTask();
    }

    public override void Flush()
    {
        inner.Flush();
    }

    public override Task FlushAsync(CancellationToken cancel)
    {
        return inner.FlushAsync(cancel);
    }

    public override long Seek(long offset, SeekOrigin origin)
    {
        throw new NotSupportedException();
    }

    public override void SetLength(long value)
    {
        throw new NotSupportedException();
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            inner.Dispose();
        }

        base.Dispose(disposing);
    }
}

internal static class StringExtensions
{
    public static string Truncate(this string s, int max)
    {
        return s.Length <= max ? s : s[..max] + "...";
    }
}
