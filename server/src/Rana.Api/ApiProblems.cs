using Rana.Api.Localization;

namespace Rana.Api;

/// <summary>
/// 오류 응답은 RFC 9457 Problem Details에 기계가 읽을 code와 params를 더한 모양이다.
/// detail은 요청의 언어로 만든 문구다. 클라이언트는 code와 params로 자기 언어의 문구를 만들어도 된다.
/// </summary>
public static class ApiProblems
{
    public static IResult From(ServiceError error, Localizer localizer)
    {
        var extensions = new Dictionary<string, object?> { ["code"] = error.Code };
        if (error.Params is { Count: > 0 })
        {
            extensions["params"] = error.Params;
        }

        return Results.Problem(
            statusCode: error.Status,
            detail: localizer.Text($"errors.{error.Code}", error.Params),
            extensions: extensions);
    }

    /// <summary>우리 코드를 거치지 않고 나간 오류(라우팅, 예외 처리기 등)에 붙일 code. 상태 코드로만 정한다.</summary>
    public static string CodeFor(int status) => status switch
    {
        StatusCodes.Status401Unauthorized => "unauthorized",
        StatusCodes.Status403Forbidden => "forbidden",
        StatusCodes.Status404NotFound => "not_found",
        StatusCodes.Status405MethodNotAllowed => "method_not_allowed",
        >= 500 => "internal_error",
        _ => "invalid_request",
    };

    /// <summary>
    /// AddProblemDetails의 CustomizeProblemDetails. 프레임워크가 만든 problem(처리하지 못한 예외의 500 등)에도 code와 요청 언어의 detail을 단다.
    /// 예외 메시지는 싣지 않는다. 이미 code가 있는 것(우리가 만든 오류)은 그대로 둔다.
    /// </summary>
    public static void AddMissingCode(ProblemDetailsContext context)
    {
        var problem = context.ProblemDetails;
        if (problem.Extensions.ContainsKey("code"))
        {
            return;
        }

        var code = CodeFor(problem.Status ?? context.HttpContext.Response.StatusCode);
        problem.Extensions["code"] = code;
        problem.Detail = context.HttpContext.RequestServices.GetRequiredService<Localizer>().Text($"errors.{code}");
    }
}

/// <summary>
/// 서비스가 돌려주는 오류. 서비스는 HTTP도 언어도 모르고 code와 params만 정한다.
/// 상태 코드는 함께 정해 두고, 문구는 HTTP 층에서 요청의 언어로 만든다 (locales의 errors.{code}).
/// </summary>
public sealed record ServiceError(int Status, string Code, IReadOnlyDictionary<string, object>? Params = null)
{
    public static ServiceError BadRequest(string code, IReadOnlyDictionary<string, object>? parameters = null) => new(StatusCodes.Status400BadRequest, code, parameters);
    public static ServiceError Unauthorized(string code) => new(StatusCodes.Status401Unauthorized, code);
    public static ServiceError Forbidden(string code) => new(StatusCodes.Status403Forbidden, code);
    public static ServiceError NotFound(string code) => new(StatusCodes.Status404NotFound, code);
    public static ServiceError Conflict(string code) => new(StatusCodes.Status409Conflict, code);
    public static ServiceError Locked(string code) => new(StatusCodes.Status423Locked, code);
}

/// <summary>성공하면 Value, 실패하면 Error.</summary>
public readonly record struct ServiceResult<T>(T? Value, ServiceError? Error)
{
    public static implicit operator ServiceResult<T>(T value) => new(value, null);
    public static implicit operator ServiceResult<T>(ServiceError error) => new(default, error);
}
