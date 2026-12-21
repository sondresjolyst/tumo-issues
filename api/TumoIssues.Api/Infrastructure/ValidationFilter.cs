using System.Text.Json;
using FluentValidation;
using FluentValidation.Results;

namespace TumoIssues.Api.Infrastructure;

/// <summary>
/// Runs the registered FluentValidation validator for the request argument, returning a 400
/// ValidationProblem (ProblemDetails) when invalid. The error keys are camelCase like the request's JSON.
/// </summary>
public class ValidationFilter<T> : IEndpointFilter
{
    private readonly IValidator<T> _validator;

    public ValidationFilter(IValidator<T> validator)
    {
        _validator = validator;
    }

    public async ValueTask<object?> InvokeAsync(EndpointFilterInvocationContext context, EndpointFilterDelegate next)
    {
        var argument = context.Arguments.OfType<T>().FirstOrDefault();
        if (argument is not null)
        {
            var result = await _validator.ValidateAsync(argument);
            if (!result.IsValid)
                return result.ToValidationProblem();
        }

        return await next(context);
    }
}

public static class ValidationExtensions
{
    public static RouteHandlerBuilder WithValidation<T>(this RouteHandlerBuilder builder) =>
        builder.AddEndpointFilter<ValidationFilter<T>>();

    /// <summary>
    /// A 400 ValidationProblem for a failed validation. Each part of a nested key is camelCase, so
    /// <c>Actions[0].ColumnId</c> becomes <c>actions[0].columnId</c> like the request's JSON.
    /// </summary>
    public static IResult ToValidationProblem(this ValidationResult result)
    {
        ArgumentNullException.ThrowIfNull(result);
        return Results.ValidationProblem(result.Errors
            .GroupBy(e => string.Join('.', e.PropertyName.Split('.').Select(JsonNamingPolicy.CamelCase.ConvertName)))
            .ToDictionary(g => g.Key, g => g.Select(e => e.ErrorMessage).ToArray()));
    }
}
