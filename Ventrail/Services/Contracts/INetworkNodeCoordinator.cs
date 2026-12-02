using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Ventrail.Models;

namespace Ventrail.Services.Contracts;

public interface INetworkNodeCoordinator
{
    int LocalPort { get; }        // TCP: version transfers
    int DiscoveryPort { get; }    // UDP: finding peers on the local network
    string LocalPeerId { get; }
    List<PeerNode> ConnectedPeers { get; }

    // Firewall check and permission.
    FirewallStatus CheckFirewall();

    // Shows the Windows admin prompt and adds Ventrail's allow rules. False if the user says No
    // to the prompt. includePublicNetworks also allows sharing while on a "Public" network.
    bool RequestFirewallPermission(bool includePublicNetworks);

    // Removes Ventrail's allow rules (admin prompt). False if the user says No.
    bool RemoveFirewallPermission();

    // Open the two ports so other computers can reach this one.
    bool IsListening { get; }
    bool StartListening();
    void StopListening();

    // Peer discovery (LAN broadcast + Kademlia DHT). All need listening to be on.
    // Raised (on a background thread) when a peer appears, disappears or connects.
    event EventHandler? PeersChanged;
    string DisplayName { get; }                     // this computer's name as other peers see it
    List<PeerNode> GetKnownPeers();                 // routing table snapshot, most recently seen first
    List<PeerNode> DiscoverPeers();                 // broadcast + DHT lookup, then GetKnownPeers()
    PeerNode? AddPeerByAddress(string address);     // for networks that block broadcasts
    // "This computer has a copy" (DhtKey.ForRepository); also lets others download it.
    void ProvideRepository(string repositoryKey, string repositoryPath, string name);
    List<PeerNode> FindProviders(string repositoryKey);

    // TCP hello check: the peer id must match. Transfers use the same connection.
    bool EstablishConnection(string targetPeerId);

    // Pairing. Every sharing connection is encrypted (TLS), and a computer only lists or sends
    // repositories to computers it has paired with. Pairing happens once per pair of computers:
    // both screens show the same 6-digit code and both people confirm it.
    string Fingerprint { get; }                     // SHA-256 of this computer's certificate
    bool IsPaired(string peerId);
    // Asks the other computer to pair. confirmCode shows the code here and returns whether the user
    // confirmed it matches; it is cancelled if the other computer declines first. False if this
    // user cancelled; throws if the other computer declined or did not answer.
    bool PairWith(string peerId, Func<string, CancellationToken, Task<bool>> confirmCode);
    bool Unpair(string peerId);                      // forget a paired computer
    // Asked when another computer wants to pair with this one; null declines every request.
    Func<PairingRequest, CancellationToken, Task<bool>>? PairingApprover { get; set; }
    event EventHandler<PairingRequest>? PeerPaired;   // raised (background thread) after pairing succeeds

    // Block streaming with SHA-256 checks (TCP).
    List<OfferedRepository> ListRepositories(string peerId);              // what a peer shares
    TransferManifest RequestVersion(string peerId, string repositoryKey);  // sizes + block fingerprints
    // Downloads and verifies every block; returns the verified package file. Resumes if interrupted.
    string DownloadPackage(TransferManifest manifest, IProgress<TransferProgress>? progress, CancellationToken cancel);
    bool TransferData(string peerId, string dataHash);                     // download a requested package
    long BytesSent { get; }
}
