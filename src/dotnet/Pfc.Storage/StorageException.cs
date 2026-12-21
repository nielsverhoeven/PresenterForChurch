// SPDX-License-Identifier: GPL-3.0-only
namespace Pfc.Storage;

/// <summary>Raised when the library cannot be opened or contains data this version cannot handle.</summary>
public sealed class StorageException : Exception
{
    /// <summary>Creates the exception.</summary>
    public StorageException(string message) : base(message) { }

    /// <summary>Creates the exception.</summary>
    public StorageException(string message, Exception inner) : base(message, inner) { }

    /// <summary>Creates the exception.</summary>
    public StorageException() { }
}
