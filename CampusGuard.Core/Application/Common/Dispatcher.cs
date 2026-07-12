using System.Collections.Concurrent;
using Microsoft.Extensions.DependencyInjection;

namespace CampusGuard.Core.Application.Common;

// ---------------------------------------------------------------------------
// In-house request dispatcher. Replaces the MediatR package (which moved to
// commercial licensing) with the ~100 lines of it this system actually uses:
// one Send(), typed handlers, and an ordered pipeline-behavior chain. The
// public shapes (IMediator, Send, IRequest<T>, IRequestHandler<,>,
// IPipelineBehavior<,>, RequestHandlerDelegate<T>) intentionally mirror the
// originals so every call site only swaps a using directive.
// ---------------------------------------------------------------------------

/// <summary>A request producing a <typeparamref name="TResponse"/>.</summary>
public interface IRequest<TResponse> { }

/// <summary>Continuation to the next pipeline step / final handler.</summary>
public delegate Task<TResponse> RequestHandlerDelegate<TResponse>();

/// <summary>Handles one request type.</summary>
public interface IRequestHandler<TRequest, TResponse>
    where TRequest : IRequest<TResponse>
{
    Task<TResponse> Handle(TRequest request, CancellationToken cancellationToken);
}

/// <summary>Cross-cutting step around handlers (logging, timing, ...).</summary>
public interface IPipelineBehavior<TRequest, TResponse>
    where TRequest : notnull
{
    Task<TResponse> Handle(
        TRequest request,
        RequestHandlerDelegate<TResponse> next,
        CancellationToken cancellationToken);
}

/// <summary>Sends a request through the behavior pipeline to its handler.</summary>
public interface IMediator
{
    Task<TResponse> Send<TResponse>(
        IRequest<TResponse> request,
        CancellationToken cancellationToken = default);
}

public sealed class Dispatcher : IMediator
{
    // One wrapper per concrete request type, built once via reflection and
    // cached - the hot path afterwards is dictionary lookup + virtual call.
    private static readonly ConcurrentDictionary<Type, object> Wrappers = new();

    private readonly IServiceProvider _services;

    public Dispatcher(IServiceProvider services)
    {
        _services = services;
    }

    public Task<TResponse> Send<TResponse>(
        IRequest<TResponse> request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);

        var wrapper = (WrapperBase<TResponse>)Wrappers.GetOrAdd(
            request.GetType(),
            static (requestType, responseType) =>
                Activator.CreateInstance(
                    typeof(Wrapper<,>).MakeGenericType(requestType, responseType))!,
            typeof(TResponse));

        return wrapper.Handle(request, _services, cancellationToken);
    }

    private abstract class WrapperBase<TResponse>
    {
        public abstract Task<TResponse> Handle(
            IRequest<TResponse> request, IServiceProvider services, CancellationToken ct);
    }

    private sealed class Wrapper<TRequest, TResponse> : WrapperBase<TResponse>
        where TRequest : IRequest<TResponse>
    {
        public override Task<TResponse> Handle(
            IRequest<TResponse> request, IServiceProvider services, CancellationToken ct)
        {
            var handler = services.GetRequiredService<IRequestHandler<TRequest, TResponse>>();
            var typed = (TRequest)request;

            RequestHandlerDelegate<TResponse> next = () => handler.Handle(typed, ct);

            // First-registered behavior ends up OUTERMOST (Logging wraps
            // Performance wraps Exception wraps the handler), matching the
            // previous registration order exactly.
            foreach (var behavior in services
                         .GetServices<IPipelineBehavior<TRequest, TResponse>>()
                         .Reverse())
            {
                var current = next;
                var b = behavior;
                next = () => b.Handle(typed, current, ct);
            }

            return next();
        }
    }
}
