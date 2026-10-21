using Oms.Application.Common;
using Oms.Application.DTOs.Orders;
using Oms.Application.DTOs.Products;
using Oms.Application.DTOs.Auth;

namespace Oms.Application.Interfaces;

public interface IOrderService
{
    Task<OrderResponseDto> CreateOrderAsync(
        CreateOrderRequestDto request,
        string? idempotencyKey = null,
        CancellationToken cancellationToken = default);

    Task<OrderResponseDto> GetOrderByIdAsync(Guid id, CancellationToken cancellationToken = default);

    Task<PagedResult<OrderResponseDto>> ListOrdersAsync(
        OrderFilterDto filter,
        CancellationToken cancellationToken = default);

    Task<OrderResponseDto> UpdateOrderStatusAsync(
        Guid id,
        UpdateOrderStatusRequestDto request,
        CancellationToken cancellationToken = default);

    Task<OrderResponseDto> CancelOrderAsync(
        Guid id,
        CancellationToken cancellationToken = default);
}

public interface IProductService
{
    Task<IReadOnlyList<ProductResponseDto>> GetAllProductsAsync(CancellationToken cancellationToken = default);
    Task<ProductResponseDto> GetProductByIdAsync(Guid id, CancellationToken cancellationToken = default);
    Task<ProductResponseDto> UpdateStockAsync(Guid id, int newStock, CancellationToken cancellationToken = default);
    Task<ProductResponseDto> CreateProductAsync(CreateProductRequestDto request, CancellationToken cancellationToken = default);
}

public interface IAuthService
{
    Task<AuthResponseDto> RegisterAsync(RegisterRequestDto request, CancellationToken cancellationToken = default);
    Task<AuthResponseDto> LoginAsync(LoginRequestDto request, CancellationToken cancellationToken = default);
}
