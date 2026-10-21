namespace Oms.Domain.Exceptions;

public abstract class DomainException : Exception
{
    public string ErrorCode { get; }

    protected DomainException(string message, string errorCode = "DOMAIN_ERROR") : base(message)
    {
        ErrorCode = errorCode;
    }
}

public class InsufficientStockException : DomainException
{
    public Guid ProductId { get; }
    public int RequestedQuantity { get; }
    public int AvailableStock { get; }

    public InsufficientStockException(Guid productId, int requestedQuantity, int availableStock)
        : base($"Insufficient stock for product {productId}. Requested: {requestedQuantity}, Available: {availableStock}.", "INSUFFICIENT_STOCK")
    {
        ProductId = productId;
        RequestedQuantity = requestedQuantity;
        AvailableStock = availableStock;
    }
}

public class InvalidOrderStateTransitionException : DomainException
{
    public string CurrentStatus { get; }
    public string AttemptedStatus { get; }

    public InvalidOrderStateTransitionException(string currentStatus, string attemptedStatus)
        : base($"Cannot transition order from status '{currentStatus}' to '{attemptedStatus}'.", "INVALID_STATE_TRANSITION")
    {
        CurrentStatus = currentStatus;
        AttemptedStatus = attemptedStatus;
    }
}

public class EntityNotFoundException : DomainException
{
    public EntityNotFoundException(string entityName, object id)
        : base($"{entityName} with identifier '{id}' was not found.", "NOT_FOUND")
    {
    }
}

public class OrderNotFoundException : EntityNotFoundException
{
    public OrderNotFoundException(Guid orderId) : base("Order", orderId)
    {
    }
}

public class ProductNotFoundException : EntityNotFoundException
{
    public ProductNotFoundException(Guid productId) : base("Product", productId)
    {
    }
}

public class ConcurrencyConflictException : DomainException
{
    public ConcurrencyConflictException(string message = "The record has been modified by another process. Please reload and retry.")
        : base(message, "CONCURRENCY_CONFLICT")
    {
    }
}

public class DuplicateIdempotencyRequestException : DomainException
{
    public string IdempotencyKey { get; }

    public DuplicateIdempotencyRequestException(string idempotencyKey, string message = "A request with this idempotency key is currently being processed or has already been fulfilled.")
        : base(message, "IDEMPOTENCY_CONFLICT")
    {
        IdempotencyKey = idempotencyKey;
    }
}
