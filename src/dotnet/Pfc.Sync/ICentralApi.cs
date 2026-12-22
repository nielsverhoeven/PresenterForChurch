// SPDX-License-Identifier: GPL-3.0-only
using System.Net;
using Pfc.Central.Contracts;

namespace Pfc.Sync;

/// <summary>The calls of sync protocol v1. Failures of the server or the network are a <see cref="CentralApiException"/>.</summary>
public interface ICentralApi
{
    /// <summary>Exchanges an enrolment code for a device token.</summary>
    Task<EnrolResponse> EnrolAsync(EnrolRequest request, CancellationToken cancellationToken = default);

    /// <summary>Facts about the server and this device.</summary>
    Task<ServerInfo> GetInfoAsync(CancellationToken cancellationToken = default);

    /// <summary>A page of items changed after <paramref name="since"/>.</summary>
    Task<ChangesResponse> GetChangesAsync(long since, int limit, CancellationToken cancellationToken = default);

    /// <summary>A page of items of the given kinds changed after <paramref name="since"/>.</summary>
    Task<ChangesResponse> GetChangesAsync(long since, int limit, IReadOnlyList<string> kinds, CancellationToken cancellationToken = default);

    /// <summary>Downloads a file to <paramref name="destinationPath"/>; the file appears only when size and hash are right.</summary>
    Task DownloadBlobAsync(BlobRef blob, string destinationPath, CancellationToken cancellationToken = default);

    /// <summary>Uploads a file under its SHA-256.</summary>
    Task UploadBlobAsync(string hash, Stream content, string contentType, CancellationToken cancellationToken = default);

    /// <summary>Sends local items.</summary>
    Task<PushResponse> PushAsync(PushRequest request, CancellationToken cancellationToken = default);
}

/// <summary>The server refused a call or could not be reached.</summary>
public sealed class CentralApiException : Exception
{
    /// <summary>Code of a call that did not reach the server.</summary>
    public const string Unreachable = "unreachable";

    /// <summary>Code of a call that took too long.</summary>
    public const string Timeout = "timeout";

    /// <summary>Creates the exception.</summary>
    public CentralApiException(string code, string message, HttpStatusCode? statusCode = null, Exception? inner = null)
        : base(message, inner)
    {
        Code = code;
        StatusCode = statusCode;
    }

    /// <summary>One of <see cref="ErrorCodes"/>, <see cref="Unreachable"/>, <see cref="Timeout"/> or "http_error".</summary>
    public string Code { get; }

    /// <summary>HTTP status, or null when there was no answer.</summary>
    public HttpStatusCode? StatusCode { get; }

    /// <summary>True when the failure concerns one item or file only, so that the run can go on with the rest.</summary>
    public bool ConcernsOneItem => Code is ErrorCodes.NotFound or ErrorCodes.HashMismatch or ErrorCodes.TooLarge or ErrorCodes.BlobMissing;
}
