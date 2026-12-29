// SPDX-License-Identifier: GPL-3.0-only
using System.Security.Cryptography;
using System.Text;
using Pfc.Central.Resources;
using Pfc.Domain;

namespace Pfc.Central.Services;

/// <summary>A request the server refuses; <see cref="Code"/> is one of <c>ErrorCodes</c> and the message may be shown to people.</summary>
public sealed class CentralException : Exception
{
    public CentralException(string code, string message)
        : base(message) => Code = code;

    public CentralException()
        : this(Contracts.ErrorCodes.BadRequest, "The request was refused.")
    {
    }

    public CentralException(string message)
        : this(Contracts.ErrorCodes.BadRequest, message)
    {
    }

    public CentralException(string message, Exception innerException)
        : base(message, innerException) => Code = Contracts.ErrorCodes.BadRequest;

    public string Code { get; }

    /// <summary>Key of the message in the text tables, for showing it in the language of the person; null when it has none.</summary>
    public string? TextKey { get; private init; }

    public IReadOnlyList<object?> TextArgumentList { get; private init; } = [];

    internal object?[] TextArguments => [.. TextArgumentList];

    /// <summary>A refusal with a text from the tables. <see cref="Exception.Message"/> is the English text (the sync API and the log).</summary>
    public static CentralException Refused(string code, string textKey, params object?[] arguments) =>
        new(code, UiStrings.Format(textKey, UiLanguages.Default, arguments)) { TextKey = textKey, TextArgumentList = arguments };
}

/// <summary>One page of a list and the number of entries in the whole list.</summary>
public sealed record PagedList<T>(IReadOnlyList<T> Items, int Total);

/// <summary>
/// The one process-wide write lock (design CS5): every write to the database or the blob folder happens while holding it, so
/// revisions are handed out in commit order and SQLite never sees two writers. Not re-entrant.
/// </summary>
public sealed class WriteGate : IDisposable
{
    private readonly SemaphoreSlim _lock = new(1, 1);

    public async Task<IDisposable> EnterAsync(CancellationToken cancellationToken = default)
    {
        await _lock.WaitAsync(cancellationToken);
        return new Releaser(_lock);
    }

    public void Dispose() => _lock.Dispose();

    private sealed class Releaser(SemaphoreSlim semaphore) : IDisposable
    {
        private SemaphoreSlim? _semaphore = semaphore;

        public void Dispose() => Interlocked.Exchange(ref _semaphore, null)?.Release();
    }
}

internal static class Secrets
{
    /// <summary>32 characters without 0, O, 1 and I.</summary>
    private const string Alphabet = "23456789ABCDEFGHJKLMNPQRSTUVWXYZ";

    /// <summary>A code of three groups of four characters.</summary>
    public static string NewCode() =>
        string.Join('-', RandomNumberGenerator.GetString(Alphabet, 4), RandomNumberGenerator.GetString(Alphabet, 4), RandomNumberGenerator.GetString(Alphabet, 4));

    public static string NormalizeCode(string? code) =>
        new([.. (code ?? string.Empty).Where(char.IsAsciiLetterOrDigit).Select(char.ToUpperInvariant)]);

    public static string Sha256(string value) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(value)));
}
