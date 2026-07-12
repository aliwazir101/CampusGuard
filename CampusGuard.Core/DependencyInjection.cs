using CampusGuard.Core.Application.Common;
using CampusGuard.Core.Application.Common.Behaviors;
using Microsoft.Extensions.DependencyInjection;
using System.Reflection;

namespace CampusGuard.Core;

public static class DependencyInjection
{
    public static IServiceCollection AddApplicationServices(this IServiceCollection services)
    {
        // Register every IRequestHandler<,> in this assembly.
        var handlerInterface = typeof(IRequestHandler<,>);

        foreach (var type in Assembly.GetExecutingAssembly().GetTypes())
        {
            if (type.IsAbstract || type.IsInterface)
                continue;

            foreach (var contract in type.GetInterfaces())
            {
                if (contract.IsGenericType &&
                    contract.GetGenericTypeDefinition() == handlerInterface)
                {
                    services.AddTransient(contract, type);
                }
            }
        }

        // Pipeline behaviors, outermost first: Logging -> Performance -> Exception.
        services.AddTransient(typeof(IPipelineBehavior<,>), typeof(LoggingBehavior<,>));
        services.AddTransient(typeof(IPipelineBehavior<,>), typeof(PerformanceBehavior<,>));
        services.AddTransient(typeof(IPipelineBehavior<,>), typeof(ExceptionBehavior<,>));

        services.AddTransient<IMediator, Dispatcher>();

        return services;
    }
}
