using System.Net;

namespace MilkiBotFramework.Platforms.QQ.Connecting;

public class QApiException : Exception
{
    public QApiException(string error, string? message) : this(error, message, null, null)
    {
    }

    internal QApiException(string error, string? message, HttpStatusCode? statusCode, string? traceId = null)
        : base(message == null ? error : $"{error}: {message}")
    {
        Code = int.TryParse(error, out var code) ? code : null;
        StatusCode = statusCode;
        TraceId = traceId;
    }

    public int? Code { get; }
    public HttpStatusCode? StatusCode { get; }
    public string? TraceId { get; }
}
