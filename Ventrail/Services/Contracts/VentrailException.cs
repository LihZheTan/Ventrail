using System;

namespace Ventrail.Services.Contracts;

/// <summary>
/// An error whose message is already written in plain language for the user
/// (e.g. "close the file in Word and try again"). The ViewModel shows it as-is,
/// without the generic "Something went wrong:" prefix.
/// </summary>
public class VentrailException : Exception
{
    public VentrailException(string message, Exception? inner = null) : base(message, inner) { }
}

/// <summary>
/// The other computer has not been paired with this one (or its certificate changed since), so
/// nothing is sent. The Network page answers it by offering to pair.
/// </summary>
public class NotPairedException : VentrailException
{
    public string PeerId { get; }

    // True when the computer was paired before but now shows a different certificate: it may have
    // reinstalled Ventrail, or it may be a different computer using the same name and address.
    public bool IdentityChanged { get; }

    public NotPairedException(string peerId, string message, bool identityChanged = false) : base(message)
    {
        PeerId = peerId;
        IdentityChanged = identityChanged;
    }
}
