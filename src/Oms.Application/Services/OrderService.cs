using System.Text.Json;
using Microsoft.Extensions.Logging;
using Oms.Application.Common;
using Oms.Application.DTOs.Orders;
using Oms.Application.Interfaces;
using Oms.Domain.Entities;
using Oms.Domain.Enums;
using Oms.Domain.Exceptions;
using Oms.Domain.Repositories;

namespace Oms.Application.Services;

public class OrderService : IOrderService
{
    private readonly IOrderRepository _orderRepository;
    private readonly IProductRepository _productRepository;
    private readonly IUnitOfWork _unitOfWork;
    private readonly IIdempotencyStore _idempotencyStore;
    private readonly IDistributedLockService _lockService;
    private readonly ILogger<OrderService> _logger;

    public OrderService(
        IOrderRepository orderRepository,
        IProductRepository productRepository,
        IUnitOfWork unitOfWork,
        IIdempotencyStore idempotencyStore,
        IDistributedLockService lockService,
        ILogger<OrderService> logger)
    {
        _orderRepository = orderRepository;
        _productRepository = productRepository;
        _unitOfWork = unitOfWork;
        _idempotencyStore = idempotencyStore;
        _lockService = lockService;
        _logger = logger;
    }

    public async Task<OrderResponseDto> CreateOrderAsync(
        CreateOrderRequestDto request,
        string? idempotencyKey = null,
        CancellationToken cancellationToken = default)
    {
        IDistributedLockHandle? lockHandle = null;

        if (!string.IsNullOrWhiteSpace(idempotencyKey))
        {
            // Scenario C: Distributed Lock on Idempotency-Key
            var lockKey = $"lock:order:idempotency:{idempotencyKey}";
            lockHandle = await _lockService.TryAcquireLockAsync(
                lockKey,
                expiryTime: TimeSpan.FromSeconds(30),
                waitTime: TimeSpan.FromSeconds(10),
                retryTime: TimeSpan.FromMilliseconds(200),
                cancellationToken);

            if (lockHandle == null || !lockHandle.IsAcquired)
            {
                _logger.LogWarning("Concurrent request detected for idempotency key {IdempotencyKey}", idempotencyKey);
                throw new DuplicateIdempotencyRequestException(
                    idempotencyKey,
                    "A request with this idempotency key is currently being processed by another worker.");
            }

            // Check if this idempotency key was already completed
            var existingRecord = await _idempotencyStore.GetAsync(idempotencyKey, cancellationToken);
            if (existingRecord != null)
            {
                if (existingRecord.Status == IdempotencyStatus.Completed && !string.IsNullOrEmpty(existingRecord.ResponsePayload))
                {
                    _logger.LogInformation("Returning cached idempotent response for key {IdempotencyKey}", idempotencyKey);
                    var cachedDto = JsonSerializer.Deserialize<OrderResponseDto>(existingRecord.ResponsePayload);
                    if (cachedDto != null)
                        return cachedDto;
                }
                else if (existingRecord.Status == IdempotencyStatus.Processing)
                {
                    _logger.LogWarning("Idempotency key {IdempotencyKey} is still in processing state", idempotencyKey);
                    throw new DuplicateIdempotencyRequestException(
                        idempotencyKey,
                        "A request with this idempotency key is already in progress.");
                }
            }

            // Record as Processing
            await _idempotencyStore.SetAsync(
                idempotencyKey,
                new IdempotencyRecord(idempotencyKey, IdempotencyStatus.Processing, null, null, DateTime.UtcNow),
                TimeSpan.FromHours(24),
                cancellationToken);
        }

        try
        {
            var productIds = request.Items.Select(i => i.ProductId).Distinct().ToList();
            var products = await _productRepository.GetByIdsAsync(productIds, cancellationToken);
            var productMap = products.ToDictionary(p => p.Id);

            // Verify all requested products exist
            foreach (var item in request.Items)
            {
                if (!productMap.ContainsKey(item.ProductId))
                {
                    throw new ProductNotFoundException(item.ProductId);
                }
            }

            // Scenario A: Concurrent Stock Deduction
            // Order items by ProductId to prevent deadlocks across concurrent orders containing multiple products
            var sortedItems = request.Items.OrderBy(i => i.ProductId).ToList();
            var deductedItems = new List<(Guid ProductId, int Quantity)>();

            await _unitOfWork.BeginTransactionAsync(cancellationToken);

            try
            {
                foreach (var item in sortedItems)
                {
                    // Atomic conditional deduction at DB level
                    var deducted = await _productRepository.DeductStockAtomicAsync(
                        item.ProductId,
                        item.Quantity,
                        cancellationToken);

                    if (!deducted)
                    {
                        var currentProduct = await _productRepository.GetByIdAsync(item.ProductId, cancellationToken);
                        var available = currentProduct?.StockQuantity ?? 0;
                        _logger.LogWarning("Stock deduction failed for product {ProductId}. Requested: {Qty}, Available: {Avail}",
                            item.ProductId, item.Quantity, available);

                        throw new InsufficientStockException(item.ProductId, item.Quantity, available);
                    }

                    deductedItems.Add((item.ProductId, item.Quantity));
                }

                // Construct Order and OrderItems
                var orderItems = request.Items.Select(item =>
                {
                    var product = productMap[item.ProductId];
                    return new OrderItem(
                        Guid.NewGuid(),
                        item.ProductId,
                        product.Name,
                        product.Price,
                        item.Quantity);
                }).ToList();

                var order = new Order(
                    Guid.NewGuid(),
                    request.CustomerId,
                    request.ShippingAddress,
                    orderItems);

                await _orderRepository.AddAsync(order, cancellationToken);
                await _unitOfWork.SaveChangesAsync(cancellationToken);
                await _unitOfWork.CommitTransactionAsync(cancellationToken);

                var responseDto = MapToResponseDto(order);

                // Cache successful response in Redis Idempotency Store
                if (!string.IsNullOrWhiteSpace(idempotencyKey))
                {
                    var payload = JsonSerializer.Serialize(responseDto);
                    await _idempotencyStore.SetAsync(
                        idempotencyKey,
                        new IdempotencyRecord(idempotencyKey, IdempotencyStatus.Completed, 201, payload, DateTime.UtcNow),
                        TimeSpan.FromHours(24),
                        cancellationToken);
                }

                return responseDto;
            }
            catch (Exception ex)
            {
                await _unitOfWork.RollbackTransactionAsync(cancellationToken);

                // Compensate any atomic stock deductions if transaction failed before commit
                foreach (var (productId, quantity) in deductedItems)
                {
                    try
                    {
                        await _productRepository.RestoreStockAtomicAsync(productId, quantity, cancellationToken);
                    }
                    catch (Exception restoreEx)
                    {
                        _logger.LogError(restoreEx, "Failed to restore stock during compensation for product {ProductId}", productId);
                    }
                }

                if (!string.IsNullOrWhiteSpace(idempotencyKey))
                {
                    await _idempotencyStore.SetAsync(
                        idempotencyKey,
                        new IdempotencyRecord(idempotencyKey, IdempotencyStatus.Failed, 500, ex.Message, DateTime.UtcNow),
                        TimeSpan.FromHours(1),
                        cancellationToken);
                }

                throw;
            }
        }
        finally
        {
            if (lockHandle != null)
            {
                await lockHandle.DisposeAsync();
            }
        }
    }

    public async Task<OrderResponseDto> GetOrderByIdAsync(Guid id, CancellationToken cancellationToken = default)
    {
        var order = await _orderRepository.GetByIdWithItemsAsync(id, cancellationToken);
        if (order == null)
        {
            throw new OrderNotFoundException(id);
        }

        return MapToResponseDto(order);
    }

    public async Task<PagedResult<OrderResponseDto>> ListOrdersAsync(
        OrderFilterDto filter,
        CancellationToken cancellationToken = default)
    {
        OrderStatus? statusFilter = null;
        if (!string.IsNullOrWhiteSpace(filter.Status) && Enum.TryParse<OrderStatus>(filter.Status, true, out var parsedStatus))
        {
            statusFilter = parsedStatus;
        }

        var (orders, totalCount) = await _orderRepository.GetListAsync(
            statusFilter,
            filter.CustomerId,
            filter.StartDate,
            filter.EndDate,
            filter.PageNumber,
            filter.PageSize,
            cancellationToken);

        var dtos = orders.Select(MapToResponseDto).ToList();
        return new PagedResult<OrderResponseDto>(dtos, totalCount, filter.PageNumber, filter.PageSize);
    }

    public async Task<OrderResponseDto> UpdateOrderStatusAsync(
        Guid id,
        UpdateOrderStatusRequestDto request,
        CancellationToken cancellationToken = default)
    {
        if (!Enum.TryParse<OrderStatus>(request.Status, true, out var newStatus))
        {
            throw new ArgumentException($"Invalid order status '{request.Status}'.", nameof(request.Status));
        }

        var order = await _orderRepository.GetByIdWithItemsAsync(id, cancellationToken);
        if (order == null)
        {
            throw new OrderNotFoundException(id);
        }

        // Scenario B: State machine validation + Optimistic Concurrency Control
        order.TransitionTo(newStatus);
        _orderRepository.Update(order);

        try
        {
            await _unitOfWork.SaveChangesAsync(cancellationToken);
        }
        catch (Microsoft.EntityFrameworkCore.DbUpdateConcurrencyException ex)
        {
            _logger.LogWarning(ex, "Concurrency conflict detected while updating status for Order {OrderId}", id);
            throw new ConcurrencyConflictException("The order status was updated concurrently by another user. Please reload the latest state.");
        }

        return MapToResponseDto(order);
    }

    public async Task<OrderResponseDto> CancelOrderAsync(
        Guid id,
        CancellationToken cancellationToken = default)
    {
        var order = await _orderRepository.GetByIdWithItemsAsync(id, cancellationToken);
        if (order == null)
        {
            throw new OrderNotFoundException(id);
        }

        // Validate cancellation state machine (Allowed only if Pending or Confirmed)
        order.Cancel();

        await _unitOfWork.BeginTransactionAsync(cancellationToken);

        try
        {
            // Restore inventory stock atomically for each ordered item
            foreach (var item in order.Items)
            {
                await _productRepository.RestoreStockAtomicAsync(item.ProductId, item.Quantity, cancellationToken);
            }

            _orderRepository.Update(order);

            // Optimistic concurrency check will fail if order was concurrently shipped or cancelled
            await _unitOfWork.SaveChangesAsync(cancellationToken);
            await _unitOfWork.CommitTransactionAsync(cancellationToken);

            _logger.LogInformation("Order {OrderId} cancelled successfully. Inventory restored.", id);
            return MapToResponseDto(order);
        }
        catch (Microsoft.EntityFrameworkCore.DbUpdateConcurrencyException ex)
        {
            await _unitOfWork.RollbackTransactionAsync(cancellationToken);
            _logger.LogWarning(ex, "Concurrency conflict during order cancellation for Order {OrderId}", id);
            throw new ConcurrencyConflictException("Order was updated concurrently during cancellation attempt.");
        }
        catch
        {
            await _unitOfWork.RollbackTransactionAsync(cancellationToken);
            throw;
        }
    }

    private static OrderResponseDto MapToResponseDto(Order order)
    {
        var items = order.Items.Select(i => new OrderItemResponseDto(
            i.Id,
            i.ProductId,
            i.ProductName,
            i.UnitPrice,
            i.Quantity,
            i.TotalPrice)).ToList();

        return new OrderResponseDto(
            order.Id,
            order.CustomerId,
            order.Status.ToString(),
            order.ShippingAddress,
            order.TotalAmount,
            order.CreatedAtUtc,
            order.UpdatedAtUtc,
            order.Version,
            items);
    }
}
