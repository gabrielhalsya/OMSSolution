namespace Oms.Application.DTOs.Orders;

public record CreateOrderItemDto(Guid ProductId, int Quantity);

public record CreateOrderRequestDto(
    Guid CustomerId,
    string ShippingAddress,
    List<CreateOrderItemDto> Items);

public record OrderItemResponseDto(
    Guid Id,
    Guid ProductId,
    string ProductName,
    decimal UnitPrice,
    int Quantity,
    decimal TotalPrice);

public record OrderResponseDto(
    Guid Id,
    Guid CustomerId,
    string Status,
    string ShippingAddress,
    decimal TotalAmount,
    DateTime CreatedAtUtc,
    DateTime? UpdatedAtUtc,
    uint Version,
    IReadOnlyList<OrderItemResponseDto> Items);

public record UpdateOrderStatusRequestDto(string Status);

public record OrderFilterDto(
    string? Status = null,
    Guid? CustomerId = null,
    DateTime? StartDate = null,
    DateTime? EndDate = null,
    int PageNumber = 1,
    int PageSize = 10);
