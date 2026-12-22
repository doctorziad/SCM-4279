using Grpc.Core;
using Grpc.Core.Interceptors;

namespace Scm4279.Tests;

/// <summary>Lets Service B do the work, then holds back one answer for longer than Service A waits (2 seconds in the tests).</summary>
public sealed class LateAnswerInterceptor : Interceptor
{
    public string? DelayNext { get; set; }

    public override async Task<TResponse> UnaryServerHandler<TRequest, TResponse>(
        TRequest request, ServerCallContext context, UnaryServerMethod<TRequest, TResponse> continuation)
    {
        var response = await continuation(request, context);
        if (DelayNext is not null && context.Method.EndsWith("/" + DelayNext, StringComparison.Ordinal))
        {
            DelayNext = null;
            await Task.Delay(TimeSpan.FromSeconds(3));
        }

        return response;
    }
}
