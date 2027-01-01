using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace OmniGate.Api.Admin;

internal static class AdminErrors
{
    public static IResult Required(string field) =>
        Results.ValidationProblem(new Dictionary<string, string[]> { [field] = ["Is required."] });

    public static IResult Conflict(string detail) =>
        Results.Problem(detail, statusCode: StatusCodes.Status409Conflict);

    public static bool IsUniqueViolation(this DbUpdateException exception) =>
        exception.InnerException is PostgresException { SqlState: PostgresErrorCodes.UniqueViolation };
}
