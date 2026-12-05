using System;
using System.Collections.Generic;

#if !NET5_0_OR_GREATER
namespace System.Runtime.CompilerServices
{
    internal static class IsExternalInit { }
}
#endif

namespace Superslice
{
    /// <summary>One bad field of an <c>invalid_request</c> error.</summary>
    public sealed record FieldError(string Path, string Message);

    /// <summary>The application/problem+json body of an API error.</summary>
    public sealed record ApiProblem
    {
        public int Status { get; init; }
        public string? Code { get; init; }
        public string? Title { get; init; }
        public string? Type { get; init; }
        public IReadOnlyList<FieldError> Errors { get; init; } = Array.Empty<FieldError>();
        public TimeSpan? RetryAfter { get; init; }
        /// <summary>The raw response body.</summary>
        public string? Body { get; init; }
    }

    /// <summary>Base class of every error this library throws.</summary>
    public class SupersliceException : Exception
    {
        public SupersliceException(string message, ApiProblem? problem = null, Exception? inner = null)
            : base(message, inner) => Problem = problem ?? new ApiProblem();

        public ApiProblem Problem { get; }
        public int Status => Problem.Status;
        public string? Code => Problem.Code;
        public string? Title => Problem.Title;
        public IReadOnlyList<FieldError> Errors => Problem.Errors;
        public TimeSpan? RetryAfter => Problem.RetryAfter;
        public string? Body => Problem.Body;
    }

    /// <summary>401: the API key is missing, wrong, revoked or expired.</summary>
    public sealed class AuthenticationException : SupersliceException
    {
        public AuthenticationException(string message, ApiProblem problem) : base(message, problem) { }
    }

    /// <summary>403.</summary>
    public sealed class PermissionException : SupersliceException
    {
        public PermissionException(string message, ApiProblem problem) : base(message, problem) { }
    }

    /// <summary>404.</summary>
    public sealed class NotFoundException : SupersliceException
    {
        public NotFoundException(string message, ApiProblem problem) : base(message, problem) { }
    }

    /// <summary>409.</summary>
    public sealed class ConflictException : SupersliceException
    {
        public ConflictException(string message, ApiProblem problem) : base(message, problem) { }
    }

    /// <summary>429.</summary>
    public sealed class RateLimitException : SupersliceException
    {
        public RateLimitException(string message, ApiProblem problem) : base(message, problem) { }
    }

    /// <summary>400 and 413.</summary>
    public sealed class InvalidRequestException : SupersliceException
    {
        public InvalidRequestException(string message, ApiProblem problem) : base(message, problem) { }
    }

    /// <summary>402: a plan limit was reached.</summary>
    public sealed class PlanLimitException : SupersliceException
    {
        public PlanLimitException(string message, ApiProblem problem) : base(message, problem) { }
    }

    /// <summary>410: the slicer version named, or every version the organisation picked, has retired. Pick a newer version.</summary>
    public sealed class RetiredException : SupersliceException
    {
        public RetiredException(string message, ApiProblem problem) : base(message, problem) { }
    }

    /// <summary>5xx.</summary>
    public sealed class ServerException : SupersliceException
    {
        public ServerException(string message, ApiProblem problem) : base(message, problem) { }
    }

    /// <summary>The request never got an answer.</summary>
    public sealed class ConnectionException : SupersliceException
    {
        public ConnectionException(string message, Exception inner) : base(message, null, inner) { }
    }

    /// <summary>The request, or <c>Slices.WaitAsync</c>, ran out of time.</summary>
    public sealed class SupersliceTimeoutException : SupersliceException
    {
        public SupersliceTimeoutException(string message, Exception? inner = null) : base(message, null, inner) { }
    }

    /// <summary>A webhook signature did not verify.</summary>
    public sealed class WebhookSignatureException : SupersliceException
    {
        public WebhookSignatureException(string message) : base(message) { }
    }
}
