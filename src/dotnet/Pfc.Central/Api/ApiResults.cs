// SPDX-License-Identifier: GPL-3.0-only
using Pfc.Central.Contracts;

namespace Pfc.Central.Api;

internal static class ApiResults
{
    public static IResult Ok<T>(T value, int status = StatusCodes.Status200OK) => Results.Json(value, CentralJson.Options, statusCode: status);

    public static IResult Error(int status, string code, string message) => Ok(new ApiError(code, message), status);

    public static IResult Error(string code, string message) => Error(
        code switch
        {
            ErrorCodes.TooLarge => StatusCodes.Status413PayloadTooLarge,
            ErrorCodes.NotFound => StatusCodes.Status404NotFound,
            ErrorCodes.Forbidden => StatusCodes.Status403Forbidden,
            ErrorCodes.Unauthorized or ErrorCodes.InvalidCode => StatusCodes.Status401Unauthorized,
            ErrorCodes.RateLimited => StatusCodes.Status429TooManyRequests,
            ErrorCodes.InUse => StatusCodes.Status409Conflict,
            ErrorCodes.Conflict => StatusCodes.Status412PreconditionFailed,
            ErrorCodes.RevisionRequired => StatusCodes.Status428PreconditionRequired,
            _ => StatusCodes.Status400BadRequest,
        },
        code,
        message);
}
