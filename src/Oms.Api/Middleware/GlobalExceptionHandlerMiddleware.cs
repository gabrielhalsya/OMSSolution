using System.Text.Json;
using FluentValidation;
using Microsoft.AspNetCore.Mvc;
using Oms.Domain.Exceptions;

namespace Oms.Api.Middleware;

public class GlobalExceptionHandlerMiddleware
{
    private readonly RequestDelegate _next;
    private readonly ILogger<GlobalExceptionHandlerMiddleware> _logger;

    public GlobalExceptionHandlerMiddleware(RequestDelegate next, ILogger<GlobalExceptionHandlerMiddleware> logger)
    {
        _next = next;
        _logger = logger;
    }

    public async Task InvokeAsync(HttpContext context)
    {
        try
        {
            await _next(context);
        }
        catch (Exception ex)
        {
            await HandleExceptionAsync(context, ex);
        }
    }

    private async Task HandleExceptionAsync(HttpContext context, Exception exception)
    {
        var correlationId = context.Items[CorrelationIdMiddleware.CorrelationIdHeader]?.ToString()
            ?? context.Response.Headers[CorrelationIdMiddleware.CorrelationIdHeader].ToString()
            ?? Guid.NewGuid().ToString("N");

        int statusCode;
        string title;
        string detail = exception.Message;
        string errorCode = "INTERNAL_SERVER_ERROR";
        IDictionary<string, string[]>? validationErrors = null;

        switch (exception)
        {
            case ValidationException valEx:
                statusCode = StatusCodes.Status400BadRequest;
                title = "Validation Failed";
                errorCode = "VALIDATION_FAILED";
                detail = "One or more validation errors occurred.";
                validationErrors = valEx.Errors
                    .GroupBy(e => e.PropertyName)
                    .ToDictionary(g => g.Key, g => g.Select(e => e.ErrorMessage).ToArray());
                _logger.LogWarning(valEx, "[{CorrelationId}] Validation error: {Errors}", correlationId, detail);
                break;

            case ArgumentException argEx:
                statusCode = StatusCodes.Status400BadRequest;
                title = "Bad Request";
                errorCode = "INVALID_ARGUMENT";
                _logger.LogWarning(argEx, "[{CorrelationId}] Argument error: {Message}", correlationId, argEx.Message);
                break;

            case UnauthorizedAccessException authEx:
                statusCode = StatusCodes.Status401Unauthorized;
                title = "Unauthorized";
                errorCode = "UNAUTHORIZED";
                _logger.LogWarning(authEx, "[{CorrelationId}] Unauthorized access attempt: {Message}", correlationId, authEx.Message);
                break;

            case EntityNotFoundException notFoundEx:
                statusCode = StatusCodes.Status404NotFound;
                title = "Resource Not Found";
                errorCode = notFoundEx.ErrorCode;
                _logger.LogWarning(notFoundEx, "[{CorrelationId}] Not found: {Message}", correlationId, notFoundEx.Message);
                break;

            case ConcurrencyConflictException conflictEx:
                statusCode = StatusCodes.Status409Conflict;
                title = "Concurrency Conflict";
                errorCode = conflictEx.ErrorCode;
                _logger.LogWarning(conflictEx, "[{CorrelationId}] Concurrency conflict: {Message}", correlationId, conflictEx.Message);
                break;

            case DuplicateIdempotencyRequestException idempotencyEx:
                statusCode = StatusCodes.Status409Conflict;
                title = "Duplicate Request";
                errorCode = idempotencyEx.ErrorCode;
                _logger.LogWarning(idempotencyEx, "[{CorrelationId}] Idempotency conflict for key {Key}", correlationId, idempotencyEx.IdempotencyKey);
                break;

            case InsufficientStockException stockEx:
                statusCode = StatusCodes.Status422UnprocessableEntity;
                title = "Insufficient Stock";
                errorCode = stockEx.ErrorCode;
                _logger.LogWarning(stockEx, "[{CorrelationId}] Insufficient stock for product {ProductId}", correlationId, stockEx.ProductId);
                break;

            case InvalidOrderStateTransitionException stateEx:
                statusCode = StatusCodes.Status422UnprocessableEntity;
                title = "Invalid Order State Transition";
                errorCode = stateEx.ErrorCode;
                _logger.LogWarning(stateEx, "[{CorrelationId}] Invalid state transition: {Message}", correlationId, stateEx.Message);
                break;

            case DomainException domainEx:
                statusCode = StatusCodes.Status422UnprocessableEntity;
                title = "Domain Error";
                errorCode = domainEx.ErrorCode;
                _logger.LogWarning(domainEx, "[{CorrelationId}] Domain exception: {Message}", correlationId, domainEx.Message);
                break;

            default:
                statusCode = StatusCodes.Status500InternalServerError;
                title = "An unexpected error occurred.";
                errorCode = "INTERNAL_SERVER_ERROR";
                detail = "An internal server error occurred. Please contact support with the correlation ID.";
                _logger.LogError(exception, "[{CorrelationId}] Unhandled exception occurred: {Message}", correlationId, exception.Message);
                break;
        }

        context.Response.ContentType = "application/problem+json";
        context.Response.StatusCode = statusCode;

        var problemDetails = new ProblemDetails
        {
            Status = statusCode,
            Title = title,
            Detail = detail,
            Instance = context.Request.Path
        };

        problemDetails.Extensions["correlationId"] = correlationId;
        problemDetails.Extensions["errorCode"] = errorCode;
        problemDetails.Extensions["timestamp"] = DateTime.UtcNow;

        if (validationErrors != null)
        {
            problemDetails.Extensions["errors"] = validationErrors;
        }

        var json = JsonSerializer.Serialize(problemDetails, new JsonSerializerOptions
        {
            PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
            WriteIndented = true
        });

        await context.Response.WriteAsync(json);
    }
}
