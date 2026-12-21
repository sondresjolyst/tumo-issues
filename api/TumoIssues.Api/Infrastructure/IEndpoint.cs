namespace TumoIssues.Api.Infrastructure;

/// <summary>
/// A vertical slice's HTTP surface. Implementations map their own route(s).
/// </summary>
public interface IEndpoint
{
    void Map(IEndpointRouteBuilder app);
}

public static class EndpointExtensions
{
    /// <summary>
    /// Discovers every <see cref="IEndpoint"/> in the app assembly and maps it, then maps any registered as a service.
    /// Tests register extra ones that way.
    /// </summary>
    public static void MapEndpoints(this WebApplication app)
    {
        var endpointTypes = typeof(Program).Assembly.GetTypes()
            .Where(t => t is { IsClass: true, IsAbstract: false } && typeof(IEndpoint).IsAssignableFrom(t));

        foreach (var type in endpointTypes)
        {
            var endpoint = (IEndpoint)Activator.CreateInstance(type)!;
            endpoint.Map(app);
        }

        foreach (var endpoint in app.Services.GetServices<IEndpoint>())
            endpoint.Map(app);
    }
}
