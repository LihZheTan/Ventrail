using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;

namespace Ventrail.Services.Implementations.Security;

/// <summary>One computer this computer has paired with.</summary>
public sealed class TrustedPeer
{
    public string PeerId { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;
    public string Fingerprint { get; set; } = string.Empty;   // SHA-256 of its certificate
    public DateTime PairedAt { get; set; }
}

/// <summary>
/// The computers this computer has paired with, kept in trusted-peers.json in the data folder.
/// A computer is recognised by its certificate fingerprint, not by its name or address, which
/// anyone on the network could copy.
/// </summary>
public sealed class TrustedPeerStore
{
    private readonly string? _file;
    private readonly object _gate = new();
    private List<TrustedPeer> _peers;

    public TrustedPeerStore(string folder)
    {
        _file = Path.Combine(folder, "trusted-peers.json");
        _peers = Load(_file);
    }

    /// <summary>The fingerprint saved for this peer id, or null if it was never paired.</summary>
    public string? FingerprintFor(string peerId)
    {
        lock (_gate)
        {
            return _peers.FirstOrDefault(p => p.PeerId == peerId)?.Fingerprint;
        }
    }

    public bool IsTrustedFingerprint(string fingerprint)
    {
        lock (_gate)
        {
            return _peers.Any(p => p.Fingerprint == fingerprint);
        }
    }

    public List<TrustedPeer> All()
    {
        lock (_gate)
        {
            return _peers.Select(p => new TrustedPeer
            {
                PeerId = p.PeerId, Name = p.Name, Fingerprint = p.Fingerprint, PairedAt = p.PairedAt
            }).ToList();
        }
    }

    /// <summary>Remembers a paired computer (replacing an older entry for the same peer id).</summary>
    public void Add(string peerId, string name, string fingerprint)
    {
        lock (_gate)
        {
            _peers.RemoveAll(p => p.PeerId == peerId);
            _peers.Add(new TrustedPeer { PeerId = peerId, Name = name, Fingerprint = fingerprint, PairedAt = DateTime.UtcNow });
            Save();
        }
    }

    public bool Remove(string peerId)
    {
        lock (_gate)
        {
            bool removed = _peers.RemoveAll(p => p.PeerId == peerId) > 0;
            if (removed)
            {
                Save();
            }

            return removed;
        }
    }

    private void Save()
    {
        if (_file is null)
        {
            return;
        }

        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(_file)!);
            string temp = _file + ".tmp";
            File.WriteAllText(temp, JsonSerializer.Serialize(_peers, new JsonSerializerOptions { WriteIndented = true }));
            File.Move(temp, _file, overwrite: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Kept in memory for this run.
        }
    }

    private static List<TrustedPeer> Load(string file)
    {
        try
        {
            if (File.Exists(file))
            {
                var list = JsonSerializer.Deserialize<List<TrustedPeer>>(File.ReadAllText(file)) ?? new();
                return list.Where(p => p.PeerId.Length > 0 && p.Fingerprint.Length == 64).ToList();
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException) { }
        return new();
    }
}
