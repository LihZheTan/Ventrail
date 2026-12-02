// Pairing and encryption: every sharing connection uses TLS, and computers only list or send
// repositories to computers they have paired with (both people compare a 6-digit code once).
// Two real nodes on loopback ports 48300-48399; nothing touches the Windows Firewall.
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using LibGit2Sharp;
using Ventrail.Models;
using Ventrail.Services.Contracts;
using Ventrail.Services.Implementations;
using Ventrail.Services.Implementations.Dht;
using Ventrail.Services.Implementations.Security;
using Ventrail.Services.Mock;
using Ventrail.ViewModels;

int pass = 0, fail = 0;
void Check(string name, bool ok, string detail = "")
{
    if (ok)
    {
        pass++;
    }
    else
    {
        fail++;
    }

    Console.WriteLine($"{(ok ? "PASS" : "FAIL")}  {name} {detail}");
}
void Section(string title)
{
    Console.WriteLine($"\n--- {title} ---");
}
T? Throws<T>(string name, Action a, Func<T, bool>? ok = null) where T : Exception
{
    try
    {
        a();
        Check(name, false, "(no exception)");
        return null;
    }
    catch (T ex)
    {
        Check(name, ok?.Invoke(ex) ?? true, ex.Message);
        return ex;
    }
    catch (Exception ex)
    {
        Check(name, false, $"{ex.GetType().Name}: {ex.Message}");
        return null;
    }
}
async Task WaitFor(Func<bool> condition, int ms = 5000)
{
    var until = DateTime.UtcNow.AddMilliseconds(ms);
    while (!condition() && DateTime.UtcNow < until)
    {
        await Task.Delay(25);
    }
}

string root = Path.Combine(Path.GetTempPath(), "vpair-" + Guid.NewGuid().ToString("N")[..6]);
Directory.CreateDirectory(root);

// ================= 1. this computer's certificate =================
Section("identity (certificate)");
string idFolder = Path.Combine(root, "id");
string fp1;
using (var id = NodeIdentity.LoadOrCreate(idFolder, "vt-aaaaaaaaaaaa"))
{
    fp1 = id.Fingerprint;
    Check("certificate made, fingerprint is SHA-256 hex", Regex.IsMatch(fp1, "^[0-9a-f]{64}$") && id.Certificate.HasPrivateKey, fp1[..16]);
    Check("certificate names the peer id", id.Certificate.Subject.Contains("vt-aaaaaaaaaaaa"), id.Certificate.Subject);
}
byte[] saved = File.ReadAllBytes(Path.Combine(idFolder, "node-identity.bin"));
bool readable;
try
{
    using var plain = new System.Security.Cryptography.X509Certificates.X509Certificate2(saved);
    readable = true;
}
catch (CryptographicException)
{
    readable = false;
}
Check("saved file is encrypted for this Windows user (not a readable certificate file)", !readable);
using (var again = NodeIdentity.LoadOrCreate(idFolder, "vt-aaaaaaaaaaaa"))
{
    Check("same certificate after a restart", again.Fingerprint == fp1);
}
File.WriteAllBytes(Path.Combine(idFolder, "node-identity.bin"), new byte[] { 1, 2, 3 });
using (var fresh = NodeIdentity.LoadOrCreate(idFolder, "vt-aaaaaaaaaaaa"))
{
    Check("damaged file -> a new certificate (pairing needed again)", fresh.Fingerprint != fp1);
}

// ================= 2. trusted computers list =================
Section("trusted computers");
string trustFolder = Path.Combine(root, "trust");
var store = new TrustedPeerStore(trustFolder);
string fpX = new('1', 64), fpY = new('2', 64);
Check("empty at first", store.FingerprintFor("vt-111111111111") is null && !store.IsTrustedFingerprint(fpX));
store.Add("vt-111111111111", "LAB-PC-02", fpX);
store.Add("vt-222222222222", "LAB-PC-03", fpY);
Check("added", store.FingerprintFor("vt-111111111111") == fpX && store.IsTrustedFingerprint(fpY));
store.Add("vt-111111111111", "LAB-PC-02", fpY);
Check("pairing again replaces the old certificate", store.FingerprintFor("vt-111111111111") == fpY && store.All().Count == 2);
Check("kept after a restart", new TrustedPeerStore(trustFolder).FingerprintFor("vt-222222222222") == fpY);
Check("forget", store.Remove("vt-222222222222") && !store.Remove("vt-222222222222")
      && new TrustedPeerStore(trustFolder).All().Count == 1);
File.WriteAllText(Path.Combine(trustFolder, "trusted-peers.json"), "{ not json");
Check("damaged list -> treated as empty, no crash", new TrustedPeerStore(trustFolder).All().Count == 0);

// ================= 3. the code =================
Section("pairing code");
byte[] n1 = PairingCode.NewNonce(), n2 = PairingCode.NewNonce();
string code = PairingCode.Compute(fpX, fpY, n1, n2);
Check("6 digits, shown as \"123 456\"", Regex.IsMatch(code, @"^\d{3} \d{3}$"), code);
Check("same certificates and numbers -> same code on both sides", PairingCode.Compute(fpX, fpY, n1, n2) == code);
int changed = Enumerable.Range(0, 50).Count(_ =>
    PairingCode.Compute(Convert.ToHexString(RandomNumberGenerator.GetBytes(32)).ToLowerInvariant(), fpY, n1, n2) != code);
Check("a different certificate (someone in the middle) gives a different code", changed >= 49, $"{changed}/50");
Check("commit is the SHA-256 of the random number", PairingCode.Commit(n1) == Convert.ToHexString(SHA256.HashData(n1)).ToLowerInvariant());

// ================= 4. two real computers =================
Section("two computers");
var sig = new Signature("Tester", "t@example.com", DateTimeOffset.Now);
string src = Path.Combine(root, "Thesis");
Repository.Init(src);
File.WriteAllText(Path.Combine(src, "Chapter1.txt"), "SECRET-CHAPTER-TEXT\n");
string first;
using (var r = new Repository(src))
{
    Commands.Stage(r, "Chapter1.txt");
    first = r.Commit("v1", sig, sig).Sha;
}
string repoKey = DhtKey.ForRepository(first);

NetworkNodeCoordinator Node(string name, int n)
{
    return new(IPAddress.Loopback, 48300 + n * 10 + 1, 48300 + n * 10 + 2, Path.Combine(root, "node-" + name),
               @"C:\x\Ventrail.exe", Array.Empty<IPEndPoint>(), name);
}

var S = Node("SENDER", 0);
var R = Node("RECEIVER", 1);
S.StartListening();
R.StartListening();
S.ProvideRepository(repoKey, src, "Thesis");
R.AddPeerByAddress("127.0.0.1:48302");
Check("not paired at first", !R.IsPaired(S.LocalPeerId) && !S.IsPaired(R.LocalPeerId));
Throws<NotPairedException>("not paired -> LIST is never sent", () => R.ListRepositories(S.LocalPeerId),
    ex => ex.PeerId == S.LocalPeerId && !ex.IdentityChanged && ex.Message.Contains("Pair with SENDER"));
Check("Connect (encrypted hello only) works before pairing", R.EstablishConnection(S.LocalPeerId));

// No approver on the sender: every request is declined.
Throws<VentrailException>("sender not accepting pairing -> clear message", () => R.PairWith(S.LocalPeerId, (_, _) => Task.FromResult(true)),
    ex => ex.Message.Contains("not accepting pairing"));

// The sender's user says no; the receiver's question closes by itself.
var senderCodes = new List<string>();
var receiverCodes = new List<string>();
bool receiverQuestionClosed = false;
S.PairingApprover = async (request, _) =>
{
    senderCodes.Add(request.Code);
    await Task.Delay(300);
    return false;
};
Throws<VentrailException>("sender says no -> receiver told, nobody paired", () => R.PairWith(S.LocalPeerId, async (c, cancel) =>
{
    receiverCodes.Add(c);
    try
    {
        await Task.Delay(Timeout.Infinite, cancel);
    }
    catch (OperationCanceledException)
    {
        receiverQuestionClosed = true;
    }
    return false;
}), ex => ex.Message.Contains("not allowed on SENDER") && !R.IsPaired(S.LocalPeerId) && !S.IsPaired(R.LocalPeerId));
Check("...and the receiver's code question was closed automatically", receiverQuestionClosed);
Check("both screens had shown the same code", senderCodes.Count == 1 && receiverCodes.Count == 1 && senderCodes[0] == receiverCodes[0],
      $"{senderCodes.FirstOrDefault()} / {receiverCodes.FirstOrDefault()}");

// The sender allows it, but the receiver's user cancels: nothing is saved on either side.
S.PairingApprover = (_, _) => Task.FromResult(true);
Check("receiver cancels -> false, nobody paired", !R.PairWith(S.LocalPeerId, async (_, _) => { await Task.Delay(200); return false; }));
await WaitFor(() => S.IsPaired(R.LocalPeerId), 1000);
Check("...the sender didn't save it either", !S.IsPaired(R.LocalPeerId) && !R.IsPaired(S.LocalPeerId));

// Both confirm.
senderCodes.Clear();
receiverCodes.Clear();
var pairedEvents = new List<string>();
S.PeerPaired += (_, p) => { lock (pairedEvents) { pairedEvents.Add("S:" + p.Name); } };
R.PeerPaired += (_, p) => { lock (pairedEvents) { pairedEvents.Add("R:" + p.Name); } };
S.PairingApprover = (request, _) => { senderCodes.Add(request.Code); return Task.FromResult(true); };
Check("both confirm -> paired", R.PairWith(S.LocalPeerId, (c, _) => { receiverCodes.Add(c); return Task.FromResult(true); }));
Check("paired on both computers", R.IsPaired(S.LocalPeerId) && S.IsPaired(R.LocalPeerId));
Check("same code on both screens", senderCodes.Single() == receiverCodes.Single(), senderCodes.Single());
await WaitFor(() => pairedEvents.Count == 2);
Check("both computers report the pairing (names)", pairedEvents.Contains("S:RECEIVER") && pairedEvents.Contains("R:SENDER"),
      string.Join(",", pairedEvents));
var offers = R.ListRepositories(S.LocalPeerId);
Check("after pairing: LIST works", offers.Count == 1 && offers[0].Name == "Thesis");

// What travels on the network is encrypted.
var wire = new MemoryStream();
R.TestWireTap = bytes => { lock (wire) { wire.Write(bytes); } };
var m = R.RequestVersion(S.LocalPeerId, repoKey);
string package = R.DownloadPackage(m, null, CancellationToken.None);
R.TestWireTap = null;
byte[] captured = wire.ToArray();
string asText = Encoding.ASCII.GetString(captured);
Check("a download over the encrypted connection works", File.Exists(package), $"{captured.Length} bytes on the wire");
Check("nothing readable on the wire: no requests, names, hashes or hello", captured.Length > 1000
      && !asText.Contains("MANIFEST") && !asText.Contains("BLOCK") && !asText.Contains("Thesis") && !asText.Contains("VENTRAIL")
      && !asText.Contains(m.PackageHash[..16]));
Check("the wire starts with a TLS handshake record", captured.Length > 0 && captured[0] == 0x16);
byte[] packed = File.ReadAllBytes(package);
Check("the package itself (sent as blocks) never appears on the wire as-is",
      captured.AsSpan().IndexOf(packed.AsSpan(packed.Length / 2, 64)) < 0);

// Kept after restarting.
S.StopListening();
R.StopListening();
var S2 = Node("SENDER", 0);
var R2 = Node("RECEIVER", 1);
Check("pairing kept after both restart", S2.IsPaired(R.LocalPeerId) && R2.IsPaired(S.LocalPeerId)
      && S2.Fingerprint == S.Fingerprint && R2.Fingerprint == R.Fingerprint);
S2.StartListening();
R2.StartListening();
S2.ProvideRepository(repoKey, src, "Thesis");
R2.AddPeerByAddress("127.0.0.1:48302");
Check("...and LIST works straight away", R2.ListRepositories(S.LocalPeerId).Count == 1);

// The sender forgets the receiver.
Check("forget", S2.Unpair(R.LocalPeerId) && !S2.IsPaired(R.LocalPeerId));
Throws<NotPairedException>("forgotten -> the receiver is told to pair again", () => R2.ListRepositories(S.LocalPeerId),
    ex => ex.Message.Contains("Pair again"));
S2.PairingApprover = (_, _) => Task.FromResult(true);
Check("pair again", R2.PairWith(S.LocalPeerId, (_, _) => Task.FromResult(true)) && R2.ListRepositories(S.LocalPeerId).Count == 1);

// A different computer answering as the paired one (here: the sender's certificate replaced).
S2.StopListening();
S2.Dispose();
File.Delete(Path.Combine(root, "node-SENDER", "node-identity.bin"));
var S3 = Node("SENDER", 0);
S3.StartListening();
S3.ProvideRepository(repoKey, src, "Thesis");
Check("new certificate on the 'sender'", S3.Fingerprint != S.Fingerprint && S3.LocalPeerId == S.LocalPeerId);
Throws<NotPairedException>("certificate changed -> refused with a warning, nothing asked", () => R2.ListRepositories(S.LocalPeerId),
    ex => ex.IdentityChanged && ex.Message.Contains("certificate changed"));

// ================= 5. the pairing exchange can't be cheated =================
Section("protocol");
using (var c = await TlsTestClient.ConnectAsync(48301))
{
    S3.PairingApprover = (_, _) => Task.FromResult(true);
    await c.ReadLineAsync();   // hello
    byte[] promised = PairingCode.NewNonce();
    await c.WriteLineAsync($"PAIR {PairingCode.Commit(promised)} vt-123456789abc MALLORY");
    string? nonce = await c.ReadLineAsync();
    await c.WriteLineAsync($"REVEAL {Convert.ToHexString(PairingCode.NewNonce()).ToLowerInvariant()}");   // a different number
    string? answer = await c.ReadLineAsync();
    Check("revealing a different random number than promised is refused", nonce!.StartsWith("NONCE ")
          && answer!.StartsWith("ERROR Pairing failed") && !S3.IsPaired("vt-123456789abc"), answer ?? "");
}
using (var plain = new TcpClient())
{
    await plain.ConnectAsync(IPAddress.Loopback, 48301);
    var stream = plain.GetStream();
    await stream.WriteAsync(Encoding.ASCII.GetBytes("LIST\n"));
    var buffer = new byte[256];
    int n;
    var clock = System.Diagnostics.Stopwatch.StartNew();
    try
    {
        // The sender waits for a TLS handshake that never comes, then hangs up (at most 15 s).
        n = await stream.ReadAsync(buffer).AsTask().WaitAsync(TimeSpan.FromSeconds(25));
    }
    catch (IOException)
    {
        n = 0;
    }
    Check("an unencrypted request gets no answer; the connection is closed", n == 0, $"{clock.Elapsed.TotalSeconds:F1} s");
}
using (var c = await TlsTestClient.ConnectAsync(48301))
{
    Check("the sender still serves after that", (await c.ReadLineAsync())?.StartsWith("VENTRAIL/2") == true);
}
S3.StopListening();
R2.StopListening();

// ================= 6. the Network page =================
Section("Network page (demo services)");
var vm = new MainDashboardViewModel(new MockRepositoryManager(), new IntelligentStorageEngine(@"C:\nope.zip"),
    new MockNetworkNodeCoordinator(), new SpecializedFileHandler(), new InMemoryRecentRepositoryStore(), true);
await vm.InitializeDashboardAsync(@"C:\Demo\Thesis");
vm.IsSharingEnabled = true;
var toggle = vm.ToggleSharingCommand.ExecuteAsync(null);
await WaitFor(() => vm.IsDialogOpen);
vm.ConfirmDialogCommand.Execute(null);
await toggle;
var supervisor = vm.ActivePeers.First(p => p.Title == "SUPERVISOR-LAPTOP");
Check("unpaired computer: shown, but nothing it shares", !supervisor.IsPaired && !supervisor.HasRepositories);
var connect = vm.ConnectPeerCommand.ExecuteAsync(supervisor);
await WaitFor(() => vm.IsDialogOpen);
Check("Pair shows the code large, with a way to say it doesn't match", vm.HasDialogCode && vm.DialogConfirmText == "Codes match"
      && vm.DialogCancelText == "Cancel", vm.DialogCode);
vm.CancelDialogCommand.Execute(null);
await connect;
Check("cancel -> not paired, said so", !vm.ActivePeers.First(p => p.Title == "SUPERVISOR-LAPTOP").IsPaired
      && vm.StatusText.Contains("cancelled"), vm.StatusText);
Check("the code is cleared when the dialog closes", !vm.HasDialogCode);
var other = vm.AskAsync("Something else", "No code here.", "OK", "Cancel");
Check("other dialogs show no code", vm.IsDialogOpen && !vm.HasDialogCode);
vm.CancelDialogCommand.Execute(null);
await other;

// Another computer asks this one (real node behind the page, so the approve dialog is used).
var nodeV = Node("PAGE-PC", 3);
var nodeW = Node("OTHER-PC", 4);
var page = new MainDashboardViewModel(new MockRepositoryManager(), new IntelligentStorageEngine(@"C:\nope.zip"),
    nodeV, new SpecializedFileHandler(), new InMemoryRecentRepositoryStore(), true);
nodeV.StartListening();
nodeW.StartListening();
nodeW.AddPeerByAddress("127.0.0.1:48332");
string? otherCode = null;
var asking = Task.Run(() => nodeW.PairWith(nodeV.LocalPeerId, (c, _) => { otherCode = c; return Task.FromResult(true); }));
await WaitFor(() => page.IsDialogOpen, 8000);
Check("incoming request -> dialog names the computer and shows the same code",
      page.DialogTitle == "OTHER-PC wants to pair" && page.DialogCode == otherCode && page.DialogConfirmText == "Allow",
      $"{page.DialogTitle} {page.DialogCode} / {otherCode}");
page.ConfirmDialogCommand.Execute(null);
Check("allowed -> paired", await asking && nodeV.IsPaired(nodeW.LocalPeerId));
await WaitFor(() => page.ToastMessage.Contains("Paired with OTHER-PC"));
Check("toast and activity log on the page", page.ToastMessage.Contains("Paired with OTHER-PC")
      && page.ActivityLog.Any(a => a.Text.Contains("encrypted")), page.ToastMessage);

// The asking computer cancels while this page is still asking: the dialog closes by itself.
nodeW.Unpair(nodeV.LocalPeerId);
nodeV.Unpair(nodeW.LocalPeerId);
var cancelling = Task.Run(() => nodeW.PairWith(nodeV.LocalPeerId, async (_, _) => { await Task.Delay(500); return false; }));
await WaitFor(() => page.IsDialogOpen, 8000);
Check("second request shows the dialog", page.IsDialogOpen);
Check("other side cancels -> false", !await cancelling);
await WaitFor(() => !page.IsDialogOpen, 8000);
Check("...and the dialog here closed by itself, nothing saved", !page.IsDialogOpen && !nodeV.IsPaired(nodeW.LocalPeerId));
nodeV.StopListening();
nodeW.StopListening();

try
{
    foreach (var f in Directory.GetFiles(root, "*", SearchOption.AllDirectories))
    {
        File.SetAttributes(f, FileAttributes.Normal);
    }

    Directory.Delete(root, true);
}
catch (Exception)
{
    // Only temporary test files.
}
Console.WriteLine($"\n{pass} passed, {fail} failed.");
